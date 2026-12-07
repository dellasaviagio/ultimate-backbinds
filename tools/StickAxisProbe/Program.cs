// StickAxisProbe — passive diagnostic for the analog sticks. Read-only: opens the 8BitDo HID collections
// with GENERIC_READ (shared) and never writes; it sends nothing to the controller or the dongle.
//   - Vendor path (XInput, dongle or cable): reads the "read keys" replies the running BackBinds app asks
//     for (02 04 04 00 03 00 ..., HID delivers every input report to every open handle) and logs bytes
//     22..27 (expected: 4 stick bytes + 2 trigger bytes). XInputGetState is logged at the same time so
//     the byte order and direction can be matched against a known reference.
//   - Game-pad report path (DirectInput / Bluetooth): logs bytes 1..7 of report id 0x01.
// A guided timeline (beeps + prompts) asks for each stick direction; a summary per step is printed.
//
// Usage: StickAxisProbe [outputFile]   (keep BackBinds running in XInput mode — it drives the replies)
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
    [DllImport("xinput1_4.dll")] static extern int XInputGetState(int user, out XINPUT_STATE state);
    [StructLayout(LayoutKind.Sequential)] struct XINPUT_STATE { public uint Packet; public ushort Buttons; public byte LT, RT; public short LX, LY, RX, RY; }

    static readonly Stopwatch Clock = Stopwatch.StartNew();
    static StreamWriter _out;
    static readonly object Gate = new();
    static void Say(string s) { var line = $"[{Clock.Elapsed.TotalSeconds,6:0.0}s] {s}"; lock (Gate) { Console.WriteLine(line); _out?.WriteLine(line); _out?.Flush(); } }

    static readonly (int At, string Key, string Text)[] Steps =
    {
        (0, "centro", "PASSO 1: solte os dois analógicos (centro). Não toque neles."),
        (5, "esq-direita", "PASSO 2: analógico ESQUERDO todo para a DIREITA e segure."),
        (10, "esq-baixo", "PASSO 3: analógico ESQUERDO todo para BAIXO e segure."),
        (15, "esq-circulo", "PASSO 4: gire o ESQUERDO devagar em círculos, encostado na borda."),
        (23, "centro-2", "PASSO 5: solte tudo."),
        (27, "dir-direita", "PASSO 6: analógico DIREITO todo para a DIREITA e segure."),
        (32, "dir-baixo", "PASSO 7: analógico DIREITO todo para BAIXO e segure."),
        (37, "dir-circulo", "PASSO 8: gire o DIREITO devagar em círculos, encostado na borda."),
        (45, "fim", "PASSO 9: solte tudo. Termina em 3 s."),
    };
    const int EndAt = 48;

    // Per step: per source, per byte index → min / max / sum / count.
    sealed class Stat { public int Min = int.MaxValue, Max = int.MinValue; public long Sum; public int N; public void Add(int v) { Min = Math.Min(Min, v); Max = Math.Max(Max, v); Sum += v; N++; } public override string ToString() => N == 0 ? "-" : $"média {Sum / (double)N,7:0.0} (mín {Min}, máx {Max})"; }
    static readonly Dictionary<string, SortedDictionary<string, Stat>> Stats = new();
    static volatile string _step = "antes";
    static void Record(string field, int value)
    {
        lock (Gate)
        {
            if (!Stats.TryGetValue(_step, out var d)) Stats[_step] = d = new SortedDictionary<string, Stat>(StringComparer.Ordinal);
            if (!d.TryGetValue(field, out var s)) d[field] = s = new Stat();
            s.Add(value);
        }
    }

    static int _vendorReplies, _gamepadReports;

    static void Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args.Length > 0) _out = new StreamWriter(args[0], false, new UTF8Encoding(false));
        var (vendor, gamepad) = FindCollections();
        Say($"Vendor (XInput): {vendor ?? "não encontrado"}");
        Say($"Game-pad (DirectInput/Bluetooth): {gamepad ?? "não encontrado"}");
        if (vendor == null && gamepad == null) { Say("Nenhum controle 8BitDo encontrado. Ligue o controle e rode de novo."); return; }
        if (vendor != null) Say("Modo XInput: deixe o Ultimate BackBinds ABERTO (é ele que pede os dados ao dongle).");
        if (vendor != null) new Thread(() => ReadLoop(vendor, true)) { IsBackground = true }.Start();
        if (gamepad != null) new Thread(() => ReadLoop(gamepad, false)) { IsBackground = true }.Start();
        if (vendor != null) new Thread(XInputLoop) { IsBackground = true }.Start();

        int step = 0;
        while (Clock.Elapsed.TotalSeconds < EndAt)
        {
            if (step < Steps.Length && Clock.Elapsed.TotalSeconds >= Steps[step].At)
            {
                _step = $"{step + 1:00}-{Steps[step].Key}";
                Say(">>> " + Steps[step].Text);
                try { Console.Beep(880, 250); } catch { }
                step++;
            }
            Thread.Sleep(50);
        }
        _step = "depois";
        Say($"Fim. Respostas vendor lidas: {_vendorReplies}; relatórios game-pad: {_gamepadReports}.");
        lock (Gate)
        {
            foreach (var kv in Stats.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                if (kv.Key is "antes" or "depois") continue;
                Say($"== {kv.Key}");
                foreach (var f in kv.Value) Say($"   {f.Key,-12} {f.Value}");
            }
        }
    }

    static void ReadLoop(string path, bool vendor)
    {
        string name = vendor ? "vendor" : "gamepad";
        while (Clock.Elapsed.TotalSeconds < EndAt + 1)
        {
            try
            {
                using var h = CreateFile(path, 0x80000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if (h.IsInvalid) { Say($"{name}: abrir falhou: erro {Marshal.GetLastWin32Error()}"); Thread.Sleep(1000); continue; }
                using var fs = new FileStream(h, FileAccess.Read, 128, false);
                var buf = new byte[128];
                string last = "";
                while (true)
                {
                    int n = fs.Read(buf, 0, buf.Length);
                    if (n <= 0) { Say($"{name}: leitura devolveu 0 bytes"); break; }
                    if (vendor)
                    {
                        if (n < 28 || buf[0] != 0x02 || buf[1] != 0x04 || buf[2] != 0x04 || buf[3] != 0x00 || buf[4] != 0x03 || buf[5] != 0x00) continue;
                        Interlocked.Increment(ref _vendorReplies);
                        for (int i = 22; i <= 27; i++) Record($"vendor[{i}]", buf[i]);
                        string s = Convert.ToHexString(buf, 22, 6);
                        if (Differs(s, last)) { Say($"vendor[22..27] {Spaced(s)}"); last = s; }
                    }
                    else
                    {
                        if (n < 8 || buf[0] != 0x01) continue;
                        Interlocked.Increment(ref _gamepadReports);
                        for (int i = 1; i <= 7; i++) Record($"gamepad[{i}]", buf[i]);
                        string s = Convert.ToHexString(buf, 1, 7);
                        if (Differs(s, last)) { Say($"gamepad[1..7] {Spaced(s)}"); last = s; }
                    }
                }
            }
            catch (Exception ex) { Say($"{name}: ERRO de leitura: " + ex.Message); Thread.Sleep(1000); }
        }
    }

    static void XInputLoop()
    {
        try
        {
            while (Clock.Elapsed.TotalSeconds < EndAt + 1)
            {
                for (int u = 0; u < 4; u++)
                {
                    if (XInputGetState(u, out var st) != 0) continue;
                    Record($"xi{u}.LX", st.LX); Record($"xi{u}.LY", st.LY);
                    Record($"xi{u}.RX", st.RX); Record($"xi{u}.RY", st.RY);
                    Record($"xi{u}.LT", st.LT); Record($"xi{u}.RT", st.RT);
                }
                Thread.Sleep(10);
            }
        }
        catch (Exception ex) { Say("XInput indisponível: " + ex.Message); }
    }

    // Log only changes larger than a small jitter on any byte, to keep the file readable.
    static bool Differs(string a, string b)
    {
        if (b.Length != a.Length) return true;
        for (int i = 0; i < a.Length; i += 2)
            if (Math.Abs(Convert.ToInt32(a.Substring(i, 2), 16) - Convert.ToInt32(b.Substring(i, 2), 16)) > 24) return true;
        return false;
    }

    static string Spaced(string hex) => string.Join(' ', Enumerable.Range(0, hex.Length / 2).Select(i => hex.Substring(i * 2, 2)));

    static (string Vendor, string Gamepad) FindCollections()
    {
        string vendor = null, gamepad = null;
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
                if (!p.Contains("vid_2dc8", StringComparison.OrdinalIgnoreCase) && !p.Contains("2dc8_pid&", StringComparison.OrdinalIgnoreCase)) continue;
                var caps = Caps(p);
                if (caps == null) continue;
                if (caps.Value.UsagePage == 0xFF7A && caps.Value.InLen == 64) vendor ??= p;
                else if (caps.Value.UsagePage == 0x01 && caps.Value.Usage == 0x05 && caps.Value.InLen == 34) gamepad ??= p;
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return (vendor, gamepad);
    }

    static HIDP_CAPS? Caps(string path)
    {
        using var h = CreateFile(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (h.IsInvalid || !HidD_GetPreparsedData(h, out var pp)) return null;
        HidP_GetCaps(pp, out var c); HidD_FreePreparsedData(pp);
        return c;
    }
}
