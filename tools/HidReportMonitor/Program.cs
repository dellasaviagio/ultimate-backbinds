// HidReportMonitor — passive diagnostic: lists every HID collection of VID 0x2DC8 (8BitDo), reads input
// reports from the ones Windows lets us open, logs each change with a timestamp, and also logs XInput
// button changes so presses can be correlated. Reports in the SDL "Ultimate 2 enhanced" format
// (report id 0x04/0x01) are decoded (extras + battery). Read-only.
//
// Usage: HidReportMonitor [seconds] [v]     (v = also print every HID path on the system)
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
static class P {
  [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
  [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr p);
  [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr p);
  [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr p, out HIDP_CAPS c);
  [StructLayout(LayoutKind.Sequential)] struct HIDP_CAPS { public ushort Usage, UsagePage, InLen, OutLen, FeatLen; [MarshalAs(UnmanagedType.ByValArray, SizeConst=17)] public ushort[] r; public ushort a,b,c,d,e,f,g,h,i,j; }
  [DllImport("setupapi.dll", CharSet=CharSet.Unicode)] static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr w, int f);
  [DllImport("setupapi.dll", CharSet=CharSet.Unicode)] static extern bool SetupDiEnumDeviceInterfaces(IntPtr s, IntPtr d, ref Guid g, int i, ref SP_DID did);
  [DllImport("setupapi.dll", CharSet=CharSet.Unicode)] static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr s, ref SP_DID did, IntPtr buf, int sz, out int req, IntPtr di);
  [StructLayout(LayoutKind.Sequential)] struct SP_DID { public int cb; public Guid g; public int f; public IntPtr r; }
  [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)] static extern SafeFileHandle CreateFile(string n, uint a, uint s, IntPtr sa, uint c, uint f, IntPtr t);
  [DllImport("xinput1_4.dll")] static extern int XInputGetBatteryInformation(int u, byte t, out BAT b);
  [DllImport("xinput1_4.dll")] static extern int XInputGetState(int u, out XS s);
  struct BAT { public byte Type, Level; }
  struct XS { public uint pkt; public ushort btn; public byte lt, rt; public short lx, ly, rx, ry; }
  static string Decode(byte[] d, int n) {
    if (n < 15 || (d[0] != 4 && d[0] != 1)) return "";
    var b = new List<string>();
    if ((d[8] & 0x20) != 0) b.Add("PL"); if ((d[8] & 0x04) != 0) b.Add("PR");
    if ((d[10] & 0x01) != 0) b.Add("L4"); if ((d[10] & 0x02) != 0) b.Add("R4");
    return $"  => SDL-format: extras=[{string.Join(",", b)}] battery={d[14] & 0x7F}% charging={(d[14] >> 7)}";
  }
  static void Main(string[] a) {
    int secs = a.Length > 0 ? int.Parse(a[0]) : 4;
    for (int u = 0; u < 4; u++) if (XInputGetState(u, out var s) == 0) {
      XInputGetBatteryInformation(u, 0, out var b);
      Console.WriteLine($"XInput user {u}: battery type={b.Type} (0=disc,1=wired,2=alk,3=nimh,0xFF=unknown) level={b.Level} (0 empty..3 full)");
    }
    HidD_GetHidGuid(out var hg); var set = SetupDiGetClassDevs(ref hg, IntPtr.Zero, IntPtr.Zero, 0x12);
    var did = new SP_DID { cb = Marshal.SizeOf<SP_DID>() };
    var tasks = new List<Task>(); Console.WriteLine("set=" + set + " err=" + Marshal.GetLastWin32Error());
    for (int i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hg, i, ref did); i++) {
      SetupDiGetDeviceInterfaceDetail(set, ref did, IntPtr.Zero, 0, out int req, IntPtr.Zero);
      var buf = Marshal.AllocHGlobal(req); Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
      SetupDiGetDeviceInterfaceDetail(set, ref did, buf, req, out _, IntPtr.Zero);
      string path = Marshal.PtrToStringUni(buf + 4); Marshal.FreeHGlobal(buf);
      if (a.Length > 1) Console.WriteLine(path);
      // USB/dongle paths say "vid_2dc8"; Bluetooth LE (HOGP) paths say "vid&<source>2dc8_pid&6012".
      bool ble = path.Contains("2dc8_pid&", StringComparison.OrdinalIgnoreCase);
      if (!path.Contains("vid_2dc8", StringComparison.OrdinalIgnoreCase) && !ble) continue;
      var h = CreateFile(path, 0x80000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
      if (h.IsInvalid) h = CreateFile(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
      string caps = "?"; ushort inLen = 0;
      if (!h.IsInvalid && HidD_GetPreparsedData(h, out var pp)) { HidP_GetCaps(pp, out var c); inLen = c.InLen; caps = $"page=0x{c.UsagePage:X} usage=0x{c.Usage:X} in={c.InLen} out={c.OutLen} feat={c.FeatLen}"; HidD_FreePreparsedData(pp); }
      string tag = ble
        ? "ble_" + path.Substring(path.IndexOf("pid&", StringComparison.OrdinalIgnoreCase)).Split('_')[0].Replace('&', '_')
        : path.Substring(path.IndexOf("pid_", StringComparison.OrdinalIgnoreCase)).Split('#')[0];
      Console.WriteLine($"[{tag}] {caps} {(h.IsInvalid ? "OPEN FAILED " + Marshal.GetLastWin32Error() : "")}");
      if (h.IsInvalid || inLen == 0 || tag.Contains("col0")) continue;
      var fs = new FileStream(h, FileAccess.Read, inLen, false);
      tasks.Add(Task.Run(() => {
        try {
          string last = ""; int n = 0; var end = DateTime.Now.AddSeconds(secs); var rb = new byte[inLen];
          while (DateTime.Now < end) {
            var t = fs.ReadAsync(rb, 0, inLen); if (!t.Wait(500)) continue;
            var hex = Convert.ToHexString(rb, 0, t.Result);
            // SDL-format reports carry battery (byte 14) and motion data (15+) that change constantly:
            // compare only the input bytes 0..13 so button presses are not drowned out.
            var key = t.Result >= 15 && (rb[0] == 4 || rb[0] == 1) ? hex[..28] : hex;
            if (key != last && n++ < 300) Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} [{tag}] {hex}{Decode(rb, t.Result)}");
            last = key;
          }
          Console.WriteLine($"[{tag}] changes: {n}");
        } catch (Exception e) { Console.WriteLine($"[{tag}] read error: {e.InnerException?.Message ?? e.Message}"); }
      }));
    }
    tasks.Add(Task.Run(() => {
      ushort lb = 0xFFFF; var end = DateTime.Now.AddSeconds(secs);
      while (DateTime.Now < end) {
        if (XInputGetState(0, out var s) == 0 && s.btn != lb) { Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} [xinput] buttons=0x{s.btn:X4}"); lb = s.btn; }
        Thread.Sleep(5);
      }
    }));
    Task.WaitAll(tasks.ToArray(), (secs + 2) * 1000);
  }
}
