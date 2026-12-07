// ConnectionStateProbe — passive diagnostic for the Bluetooth game-pad path. Read-only: opens the 8BitDo
// Bluetooth LE game-pad collection with GENERIC_READ (shared) and never writes. Over a guided timeline it
// logs (a) when input reports arrive and stop, (b) read errors, and (c) every change in the Windows device
// tree for that collection and its parents (presence, status/problem code, all device properties), so
// the signal that tells "idle" from "switched off" can be identified.
//
// Usage: ConnectionStateProbe [outputFile]
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

static class Program
{
    [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
    [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr p);
    [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr p);
    [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr p, out HIDP_CAPS c);
    [StructLayout(LayoutKind.Sequential)] struct HIDP_CAPS { public ushort Usage, UsagePage, InLen, OutLen, FeatLen; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] r; public ushort a, b, c, d, e, f, g, h, i, j; }
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr w, int f);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr s);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern bool SetupDiEnumDeviceInterfaces(IntPtr s, IntPtr d, ref Guid g, int i, ref SP_DID did);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr s, ref SP_DID did, IntPtr buf, int sz, out int req, IntPtr di);
    [StructLayout(LayoutKind.Sequential)] struct SP_DID { public int cb; public Guid g; public int f; public IntPtr r; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern SafeFileHandle CreateFile(string n, uint a, uint s, IntPtr sa, uint c, uint f, IntPtr t);
    [StructLayout(LayoutKind.Sequential)] struct DEVPROPKEY { public Guid fmtid; public uint pid; }
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_Interface_PropertyW(string path, ref DEVPROPKEY key, out uint type, byte[] buf, ref uint size, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Locate_DevNodeW(out uint inst, string id, uint flags);
    [DllImport("cfgmgr32.dll")] static extern int CM_Get_DevNode_Status(out uint status, out uint problem, uint inst, uint flags);
    [DllImport("cfgmgr32.dll")] static extern int CM_Get_Parent(out uint parent, uint inst, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_IDW(uint inst, StringBuilder buf, int len, uint flags);
    [DllImport("cfgmgr32.dll")] static extern int CM_Get_DevNode_Property_Keys(uint inst, [Out] DEVPROPKEY[] keys, ref uint count, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_DevNode_PropertyW(uint inst, ref DEVPROPKEY key, out uint type, byte[] buf, ref uint size, uint flags);

    static readonly Stopwatch Clock = Stopwatch.StartNew();
    static StreamWriter _out;
    static void Say(string s) { var line = $"[{Clock.Elapsed.TotalSeconds,6:0.0}s] {s}"; Console.WriteLine(line); _out?.WriteLine(line); _out?.Flush(); }

    static readonly (int At, string Text)[] Steps =
    {
        (0, "PASSO 1: controle LIGADO em Bluetooth, parado na mesa. Não toque nele."),
        (10, "PASSO 2: segure o L4 SEM mexer o controle."),
        (20, "PASSO 3: solte o L4. Pegue o controle na mão e mexa de leve."),
        (30, "PASSO 4: coloque na mesa e DESLIGUE o controle (segure o Home até apagar)."),
        (50, "PASSO 5: LIGUE o controle de novo (Home), ainda em Bluetooth."),
        (70, "PASSO 6: pode largar. Termina em 5 s."),
    };

    static int _reports, _readErrors;
    static string _lastButtons = "";

    static void Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args.Length > 0) _out = new StreamWriter(args[0], false, new UTF8Encoding(false));
        string path = FindBluetoothGamepad(out bool present);
        if (path == null) { Say("Nenhum controle 8BitDo pareado por Bluetooth foi encontrado (nem desligado)."); return; }
        Say($"Caminho: {path} (presente={present})");
        new Thread(() => ReadLoop(path)) { IsBackground = true }.Start();

        Dictionary<string, string> prev = null;
        int step = 0, lastCount = -1;
        while (Clock.Elapsed.TotalSeconds < 75)
        {
            if (step < Steps.Length && Clock.Elapsed.TotalSeconds >= Steps[step].At)
            {
                Say(">>> " + Steps[step].Text);
                try { Console.Beep(880, 250); } catch { }
                step++;
            }
            int count = Interlocked.Exchange(ref _reports, 0);
            if ((count == 0) != (lastCount == 0) || lastCount < 0) Say(count == 0 ? "relatórios: PARARAM" : $"relatórios: chegando ({count} em 0,5 s)");
            lastCount = count;

            var snap = Snapshot(path);
            if (prev == null) foreach (var kv in snap) Say($"  inicial {kv.Key} = {kv.Value}");
            else
            {
                foreach (var kv in snap) if (!prev.TryGetValue(kv.Key, out var old)) Say($"  NOVO    {kv.Key} = {kv.Value}"); else if (old != kv.Value) Say($"  MUDOU   {kv.Key}: {old} -> {kv.Value}");
                foreach (var kv in prev) if (!snap.ContainsKey(kv.Key)) Say($"  SUMIU   {kv.Key} (era {kv.Value})");
            }
            prev = snap;
            Thread.Sleep(500);
        }
        Say($"Fim. Erros de leitura: {_readErrors}.");
    }

    static void ReadLoop(string path)
    {
        while (true)
        {
            try
            {
                using var h = CreateFile(path, 0x80000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if (h.IsInvalid) { Say($"abrir falhou: erro {Marshal.GetLastWin32Error()}"); Thread.Sleep(1000); continue; }
                using var fs = new FileStream(h, FileAccess.Read, 64, false);
                var buf = new byte[64];
                while (true)
                {
                    int n = fs.Read(buf, 0, buf.Length);
                    if (n <= 0) { Say("leitura devolveu 0 bytes"); break; }
                    Interlocked.Increment(ref _reports);
                    if (n >= 11)
                    {
                        string b = $"{buf[8]:X2} {buf[9]:X2} {buf[10]:X2} hat={buf[1]:X2}";
                        if (b != _lastButtons) { Say($"botões: {b}"); _lastButtons = b; }
                    }
                }
            }
            catch (Exception ex) { Interlocked.Increment(ref _readErrors); Say("ERRO de leitura: " + ex.Message); Thread.Sleep(1000); }
        }
    }

    static string FindBluetoothGamepad(out bool present)
    {
        present = false;
        foreach (bool onlyPresent in new[] { true, false })
        {
            HidD_GetHidGuid(out var hg);
            var set = SetupDiGetClassDevs(ref hg, IntPtr.Zero, IntPtr.Zero, onlyPresent ? 0x12 : 0x10);
            try
            {
                var did = new SP_DID { cb = Marshal.SizeOf<SP_DID>() };
                for (int i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hg, i, ref did); i++)
                {
                    SetupDiGetDeviceInterfaceDetail(set, ref did, IntPtr.Zero, 0, out int req, IntPtr.Zero);
                    var buf = Marshal.AllocHGlobal(req); Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                    SetupDiGetDeviceInterfaceDetail(set, ref did, buf, req, out _, IntPtr.Zero);
                    string p = Marshal.PtrToStringUni(buf + 4); Marshal.FreeHGlobal(buf);
                    if (!p.Contains("2dc8_pid&", StringComparison.OrdinalIgnoreCase)) continue;
                    if (onlyPresent && !IsGamepadCollection(p)) continue;
                    present = onlyPresent;
                    return p;
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
        }
        return null;
    }

    static bool IsGamepadCollection(string path)
    {
        using var h = CreateFile(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (h.IsInvalid || !HidD_GetPreparsedData(h, out var pp)) return false;
        HidP_GetCaps(pp, out var c); HidD_FreePreparsedData(pp);
        return c.UsagePage == 0x01 && c.Usage == 0x05;
    }

    static bool InterfacePresent(string path)
    {
        HidD_GetHidGuid(out var hg);
        var set = SetupDiGetClassDevs(ref hg, IntPtr.Zero, IntPtr.Zero, 0x12);
        try
        {
            var did = new SP_DID { cb = Marshal.SizeOf<SP_DID>() };
            for (int i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hg, i, ref did); i++)
            {
                SetupDiGetDeviceInterfaceDetail(set, ref did, IntPtr.Zero, 0, out int req, IntPtr.Zero);
                var buf = Marshal.AllocHGlobal(req); Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                SetupDiGetDeviceInterfaceDetail(set, ref did, buf, req, out _, IntPtr.Zero);
                string p = Marshal.PtrToStringUni(buf + 4); Marshal.FreeHGlobal(buf);
                if (string.Equals(p, path, StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return false;
    }

    static Dictionary<string, string> Snapshot(string path)
    {
        var d = new Dictionary<string, string> { ["interface.present"] = InterfacePresent(path).ToString() };
        var idKey = new DEVPROPKEY { fmtid = new Guid("78c34fc8-104a-4aca-9ea4-524d52996e57"), pid = 256 };
        var buf = new byte[1024]; uint size = (uint)buf.Length;
        if (CM_Get_Device_Interface_PropertyW(path, ref idKey, out _, buf, ref size, 0) != 0) { d["interface.instanceId"] = "?"; return d; }
        string id = Encoding.Unicode.GetString(buf, 0, (int)size).TrimEnd('\0');
        if (CM_Locate_DevNodeW(out uint inst, id, 1 /* phantom too */) != 0) { d["node0"] = "não localizado"; return d; }
        for (int level = 0; level < 4; level++)
        {
            var sb = new StringBuilder(512); CM_Get_Device_IDW(inst, sb, sb.Capacity, 0);
            string p = $"node{level}";
            d[$"{p}.id"] = sb.ToString();
            int cr = CM_Get_DevNode_Status(out uint st, out uint prob, inst, 0);
            d[$"{p}.status"] = cr == 0 ? $"0x{st:X8} problema={prob}" : $"CR=0x{cr:X2}";
            uint count = 0; CM_Get_DevNode_Property_Keys(inst, null, ref count, 0);
            var keys = new DEVPROPKEY[count];
            if (count > 0 && CM_Get_DevNode_Property_Keys(inst, keys, ref count, 0) == 0)
                foreach (var k0 in keys)
                {
                    var k = k0; uint sz = 0; uint type;
                    CM_Get_DevNode_PropertyW(inst, ref k, out type, null, ref sz, 0);
                    var vb = new byte[Math.Max(sz, 1)];
                    if (CM_Get_DevNode_PropertyW(inst, ref k, out type, vb, ref sz, 0) == 0)
                        d[$"{p}.{{{k.fmtid}}} {k.pid}"] = Format(type, vb, (int)sz);
                }
            if (CM_Get_Parent(out uint parent, inst, 0) != 0) break;
            inst = parent;
        }
        return d;
    }

    static string Format(uint type, byte[] b, int n)
    {
        string s = type switch
        {
            0x11 => (n > 0 && b[0] != 0).ToString(),
            0x03 => b[0].ToString(),
            0x05 => BitConverter.ToUInt16(b, 0).ToString(),
            0x06 or 0x07 or 0x17 or 0x18 or 0x16 => $"0x{BitConverter.ToUInt32(b, 0):X8}",
            0x08 or 0x09 => BitConverter.ToUInt64(b, 0).ToString(),
            0x0D => new Guid(b.AsSpan(0, 16)).ToString(),
            0x10 => DateTime.FromFileTimeUtc(BitConverter.ToInt64(b, 0)).ToString("HH:mm:ss.fff"),
            0x12 or 0x19 or 0x2012 => Encoding.Unicode.GetString(b, 0, n).TrimEnd('\0').Replace('\0', '|'),
            _ => $"type 0x{type:X} " + Convert.ToHexString(b, 0, Math.Min(n, 32)),
        };
        return s.Length > 160 ? s[..160] + "…" : s;
    }
}
