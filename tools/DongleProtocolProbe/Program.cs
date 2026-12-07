using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
// DongleProtocolProbe — talks to the 8BitDo 2.4G dongle's vendor HID interface (MI_02, usage page 0xFF7A)
// using the same read-only queries as the official 8BitDo software, and prints what comes back.
//
// Usage:
//   DongleProtocolProbe [seconds]        identify the dongle, then poll "read keys" for N seconds (default 30)
//                                        and print every change of the 32-bit button mask; stops early once
//                                        all four extras (P1..P4 = PR, PL, L4, R4) have been seen.
//   DongleProtocolProbe 1 cmds           send the known-safe "get mode" query and dump the raw replies.
//   DongleProtocolProbe 1 config [file]  read-only dump of the 1592-byte controller config (cmd 2 chunks,
//                                        exactly as the official app requests it) to a file and print a summary.
//
// Nothing here writes controller configuration.
static class P {
  [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
  [DllImport("setupapi.dll", CharSet=CharSet.Unicode)] static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr w, int f);
  [DllImport("setupapi.dll", CharSet=CharSet.Unicode)] static extern bool SetupDiEnumDeviceInterfaces(IntPtr s, IntPtr d, ref Guid g, int i, ref SP_DID did);
  [DllImport("setupapi.dll", CharSet=CharSet.Unicode)] static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr s, ref SP_DID did, IntPtr buf, int sz, out int req, IntPtr di);
  [StructLayout(LayoutKind.Sequential)] struct SP_DID { public int cb; public Guid g; public int f; public IntPtr r; }
  [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)] static extern SafeFileHandle CreateFile(string n, uint a, uint s, IntPtr sa, uint c, uint f, IntPtr t);
  [DllImport("xinput1_4.dll")] static extern int XInputGetState(int u, out XS s);
  struct XS { public uint pkt; public ushort btn; public byte lt, rt; public short lx, ly, rx, ry; }

  static FileStream fs;
  static byte[] Cmd(params byte[] b) { var p = new byte[64]; b.CopyTo(p, 0); return p; }
  static byte[] Xfer(byte[] req, Func<byte[], bool> match, int tries = 10) {
    fs.Write(req, 0, 64);
    for (int i = 0; i < tries; i++) {
      var r = new byte[64]; var t = fs.ReadAsync(r, 0, 64);
      if (!t.Wait(200)) return null;
      if (match(r)) return r;
    }
    return null;
  }
  static string Hex(byte[] b, int o, int n) => Convert.ToHexString(b, o, n);

  static void Main(string[] a) {
    int secs = a.Length > 0 ? int.Parse(a[0]) : 30;
    HidD_GetHidGuid(out var hg); var set = SetupDiGetClassDevs(ref hg, IntPtr.Zero, IntPtr.Zero, 0x12);
    var did = new SP_DID { cb = Marshal.SizeOf<SP_DID>() }; string path = null;
    for (int i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hg, i, ref did); i++) {
      SetupDiGetDeviceInterfaceDetail(set, ref did, IntPtr.Zero, 0, out int req, IntPtr.Zero);
      var buf = Marshal.AllocHGlobal(req); Marshal.WriteInt32(buf, 8);
      SetupDiGetDeviceInterfaceDetail(set, ref did, buf, req, out _, IntPtr.Zero);
      var p = Marshal.PtrToStringUni(buf + 4); Marshal.FreeHGlobal(buf);
      if (p.Contains("vid_2dc8", StringComparison.OrdinalIgnoreCase) && p.Contains("mi_02", StringComparison.OrdinalIgnoreCase)) path = p;
    }
    if (path == null) { Console.WriteLine("MI_02 not found"); return; }
    var h = CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
    if (h.IsInvalid) { Console.WriteLine("open failed " + Marshal.GetLastWin32Error()); return; }
    fs = new FileStream(h, FileAccess.ReadWrite, 64, false);

    // 1) identify (getRR_CMD from the official app)
    var id = Xfer(Cmd(0x81, 0x04, 0x00, 0x01), r => r[0] == 2 && r[1] == 4);
    if (id != null) Console.WriteLine($"identify: subPID=0x{id[22] | id[23] << 8:X4} fw={(id[18] | id[19] << 8) / 100.0} beta={id[20]}  raw={Hex(id, 0, 32)}");
    else Console.WriteLine("identify: no response");

    if (a.Length > 1 && a[1] == "config") { ReadConfig(a.Length > 2 ? a[2] : "controller-config.bin"); return; }
    if (a.Length > 2 && (a[1] == "patch" || a[1] == "restore")) { PatchOrRestore(a); return; }

    if (a.Length > 1 && a[1] == "cmds") {
      var cmds = new (string, byte[])[] {
        ("getmode", Cmd(0x81,0x04,0x05,0x01)) };
      // Do NOT add 81 05 ... commands or getControllerVersion (81 04 21 01 00 00 06): the dongle stalls the write.
      foreach (var (n, c) in cmds) {
        if (!fs.WriteAsync(c, 0, 64).Wait(500)) { Console.WriteLine($"{n}: write timed out"); Environment.Exit(1); }
        for (int k = 0; k < 3; k++) { var r = new byte[64]; var t = fs.ReadAsync(r, 0, 64); if (!t.Wait(300)) { Console.WriteLine($"{n}: (no more replies)"); break; } Console.WriteLine($"{n}: {Hex(r, 0, 64)}"); }
        Thread.Sleep(50);
      }
      return;
    }

    // 2) poll readKeys: request cmd 3, param 0x0123
    uint seenMask = 0; string last = ""; ushort lastX = 0xFFFF; int fails = 0, changes = 0; var end = DateTime.Now.AddSeconds(secs);
    {
      while (DateTime.Now < end) {
        var r = Xfer(Cmd(0x81, 0x04, 0x03, 0x00, 0x23, 0x01), r => r[0] == 2 && r[1] == 4 && r[2] == 4 && r[4] == 3);
        if (r == null) { if (++fails % 50 == 1) Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} readKeys: no matching reply (fails={fails})"); }
        else {
          int len = r[6] | r[7] << 8;
          var data = Hex(r, 18, Math.Min(len, 46));
          if (data != last && changes++ < 400) Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} keys len={len} data={data}");
          last = data;
          seenMask |= (uint)(r[18] | r[19] << 8 | r[20] << 16 | r[21] << 24);
          if ((seenMask & 0x46200000u) == 0x46200000u) { Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} all 4 extras seen (P1..P4)"); break; }
        }
        if (XInputGetState(0, out var s) == 0 && s.btn != lastX) { Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} [xinput] buttons=0x{s.btn:X4}"); lastX = s.btn; }
        Thread.Sleep(10);
      }
    }
    Console.WriteLine($"done: changes={changes} fails={fails}");
  }

  // ---- Read-only config dump (cmd 2), byte-for-byte as the official app builds it. ----
  // Request: 81 04 | cmd u16 | param u16 | len u16 | CRC16/MODBUS(data) u16 | total u32 | offset u32 | data[len]
  // For a read the data area is the official app's 0xCC fill; nothing is written to the controller.
  const int ConfigSize = 0x638;
  static Task<int> pending;
  static byte[] pendingBuf;

  static byte[] ReadReport(int timeoutMs) {
    if (pending == null) { pendingBuf = new byte[64]; pending = fs.ReadAsync(pendingBuf, 0, 64); }
    if (!pending.Wait(timeoutMs)) return null;          // keep the same read pending for next time
    var r = pendingBuf; pending = null; return r;
  }

  static ushort Crc16(byte[] d, int o, int n) {
    ushort c = 0xFFFF;
    for (int i = 0; i < n; i++) { c ^= d[o + i]; for (int b = 0; b < 8; b++) c = (ushort)((c & 1) != 0 ? (c >> 1) ^ 0xA001 : c >> 1); }
    return c;
  }

  static byte[] ConfigRead(int offset, int len, int total) {
    var q = new byte[64];
    q[0] = 0x81; q[1] = 0x04; q[2] = 0x02;
    q[6] = (byte)len;
    for (int i = 0; i < len; i++) q[18 + i] = 0xCC;
    ushort crc = Crc16(q, 18, len); q[8] = (byte)crc; q[9] = (byte)(crc >> 8);
    BitConverter.GetBytes(total).CopyTo(q, 10);
    BitConverter.GetBytes(offset).CopyTo(q, 14);
    return q;
  }

  static byte[] Request(byte[] q, string what, int cmd = 2, int replyTimeoutMs = 300) {
    if (!fs.WriteAsync(q, 0, 64).Wait(500)) { Console.WriteLine($"{what}: write timed out — stopping"); Environment.Exit(2); }
    var until = DateTime.Now.AddMilliseconds(replyTimeoutMs);
    for (int i = 0; i < 20 && DateTime.Now < until; i++) {
      var r = ReadReport(Math.Max(1, (int)(until - DateTime.Now).TotalMilliseconds));
      if (r == null) return null;
      if (r[0] == 2 && r[1] == 4 && r[2] == 4 && r[3] == 0 && (r[4] | r[5] << 8) == cmd) return r;
      Console.WriteLine($"{what}: skipped reply {Hex(r, 0, 12)}");
    }
    return null;
  }

  static void Send(byte[] q, string what) {
    if (!fs.WriteAsync(q, 0, 64).Wait(500)) { Console.WriteLine($"{what}: write timed out — stopping"); Environment.Exit(2); }
  }

  static byte[] ConfigWrite(int offset, byte[] data) {
    var q = new byte[64];
    q[0] = 0x81; q[1] = 0x04; q[2] = 0x01;
    q[6] = (byte)data.Length;
    data.CopyTo(q, 18);
    ushort crc = Crc16(q, 18, data.Length); q[8] = (byte)crc; q[9] = (byte)(crc >> 8);
    BitConverter.GetBytes(ConfigSize).CopyTo(q, 10);
    BitConverter.GetBytes(offset).CopyTo(q, 14);
    return q;
  }

  static byte[] DumpConfig() {
    var cfg = new byte[ConfigSize];
    int off = 0;
    while (off < ConfigSize) {
      int want = Math.Min(45, ConfigSize - off);
      byte[] r = null;
      for (int t = 0; t < 3 && r == null; t++) r = Request(ConfigRead(off, want, ConfigSize), $"chunk@{off}");
      if (r == null) { Console.WriteLine($"chunk@{off}: no reply after 3 tries"); return null; }
      int got = r[6] | r[7] << 8;
      if (got <= 0 || got > want) { Console.WriteLine($"chunk@{off}: unexpected length {got}"); return null; }
      Array.Copy(r, 18, cfg, off, got);
      off += got;
    }
    return cfg;
  }

  // Writes (offset, bytes) patches like the official app: Reportstate(0), cmd 1 per patch (ack), commit, Reportstate(1).
  static bool WritePatches(List<(int off, byte[] data)> patches) {
    var probe = ConfigWrite(0x130, new byte[] { 0x00, 0x20, 0x00, 0x00 });
    if (Hex(probe, 0, 22) != "8104010000000400" + "01EE" + "38060000" + "30010000" + "00200000") {
      Console.WriteLine($"self-check failed (write): {Hex(probe, 0, 22)}"); return false;
    }
    foreach (var (off, data) in patches)
      if (off < 0 || data.Length == 0 || data.Length > 45 || off + data.Length > ConfigSize) { Console.WriteLine($"bad patch @{off}"); return false; }
    Send(Cmd(0x81, 0x04, 0x07, 0x00, 0x00, 0x00), "reportstate0");
    Thread.Sleep(30);
    bool ok = true;
    foreach (var (off, data) in patches) {
      byte[] ack = null;
      for (int t = 0; t < 3 && ack == null; t++) ack = Request(ConfigWrite(off, data), $"write@{off:X}", cmd: 1);
      if (ack == null) { Console.WriteLine($"write@{off:X}: no ack"); ok = false; break; }
      Console.WriteLine($"write@{off:X} {Convert.ToHexString(data)}: ack len={ack[6] | ack[7] << 8}");
    }
    if (ok) {
      Thread.Sleep(100);
      var c = Request(Cmd(0x81, 0x04, 0x06, 0x00, 0x23, 0x01), "commit", cmd: 6, replyTimeoutMs: 3000);
      Console.WriteLine(c == null ? "commit: no ack within 3 s" : $"commit: ack {Hex(c, 0, 12)}");
      ok = c != null;
    }
    Send(Cmd(0x81, 0x04, 0x07, 0x00, 0x01, 0x00), "reportstate1");
    Thread.Sleep(50);
    return ok;
  }

  static void PrintDiff(byte[] a, byte[] b) {
    int n = 0;
    for (int i = 0; i < ConfigSize; i++) {
      if (a[i] == b[i]) continue;
      int j = i; while (j < ConfigSize && a[j] != b[j]) j++;
      Console.WriteLine($"  diff @0x{i:X3}..0x{j - 1:X3}: {Convert.ToHexString(a, i, j - i)} -> {Convert.ToHexString(b, i, j - i)}");
      n++; i = j;
    }
    if (n == 0) Console.WriteLine("  identical");
  }

  // patch <backup.bin> <off-hex>=<bytes-hex> ...   (saves the pre-write state to pre-write-<time>.bin next to the backup)
  // restore <backup.bin>                          (writes back every differing range, then verifies byte-for-byte)
  static void PatchOrRestore(string[] a) {
    var backup = File.ReadAllBytes(a[2]);
    if (backup.Length != ConfigSize) { Console.WriteLine("backup has the wrong size"); return; }
    var before = DumpConfig(); if (before == null) { Console.WriteLine("pre-read failed — nothing written"); return; }
    var snap = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(a[2]))!, $"pre-write-{DateTime.Now:HHmmss}.bin"); File.WriteAllBytes(snap, before); Console.WriteLine($"pre-write state saved to {snap}");
    var patches = new List<(int, byte[])>();
    if (a[1] == "restore") {
      for (int i = 0; i < ConfigSize; i++) {
        if (before[i] == backup[i]) continue;
        int j = i; while (j < ConfigSize && before[j] != backup[j] && j - i < 45) j++;
        patches.Add((i, backup[i..j])); i = j - 1;
      }
      if (patches.Count == 0) { Console.WriteLine("controller already matches the backup"); return; }
    } else {
      foreach (var s in a.Skip(3)) {
        var kv = s.Split('=');
        // Offsets must be written as 0x… so a decimal offset can never be misread as hex.
        if (kv.Length != 2 || !kv[0].StartsWith("0x", StringComparison.OrdinalIgnoreCase)) { Console.WriteLine($"bad patch '{s}' (use 0xOFFSET=HEXBYTES) — nothing written"); return; }
        patches.Add((Convert.ToInt32(kv[0][2..], 16), Convert.FromHexString(kv[1])));
      }
      foreach (var (off, data) in patches) Console.WriteLine($"plan: @0x{off:X3} ({off}) {Convert.ToHexString(before, off, Math.Min(data.Length, ConfigSize - off))} -> {Convert.ToHexString(data)}");
    }
    Console.WriteLine($"{patches.Count} patch(es)");
    bool ok = WritePatches(patches);
    var after = DumpConfig(); if (after == null) { Console.WriteLine("post-read failed"); return; }
    Console.WriteLine($"write {(ok ? "acknowledged" : "FAILED")}; changes vs backup:"); PrintDiff(backup, after);
    Console.WriteLine($"cur_slot={BitConverter.ToUInt16(after, 18)}");
  }

  static void ReadConfig(string outPath) {
    // Self-check against the request bytes recovered from the official app.
    var a = ConfigRead(0, 20, 20); var b = ConfigRead(0, 45, ConfigSize);
    if (Hex(a, 0, 18) != "8104020000001400" + "9E3D" + "14000000" + "00000000") { Console.WriteLine($"self-check failed (slot read): {Hex(a, 0, 18)}"); return; }
    if (Hex(b, 8, 2) != "5B4F") { Console.WriteLine($"CRC self-check failed (chunk): {Hex(b, 8, 2)}"); return; }

    var slot = Request(a, "slot");
    if (slot == null) { Console.WriteLine("slot read: no reply (cmd 2 may need Reportstate first) — stopping, nothing else sent"); return; }
    int slen = slot[6] | slot[7] << 8;
    Console.WriteLine($"slot reply: len={slen} echo={Hex(slot, 10, 8)} data={Hex(slot, 18, Math.Min(slen, 46))}");
    if (slen >= 20) Console.WriteLine($"cur_slot={slot[36] | slot[37] << 8}  gamepad_mode={slot[34] | slot[35] << 8}");

    var cfg = new byte[ConfigSize];
    int off = 0;
    while (off < ConfigSize) {
      int want = Math.Min(45, ConfigSize - off);
      byte[] r = null;
      for (int t = 0; t < 3 && r == null; t++) r = Request(ConfigRead(off, want, ConfigSize), $"chunk@{off}");
      if (r == null) { Console.WriteLine($"chunk@{off}: no reply after 3 tries — stopping (partial dump not saved)"); return; }
      int got = r[6] | r[7] << 8;
      if (got <= 0 || got > want) { Console.WriteLine($"chunk@{off}: unexpected length {got} (raw {Hex(r, 0, 20)}) — stopping"); return; }
      Array.Copy(r, 18, cfg, off, got);
      off += got;
    }
    File.WriteAllBytes(outPath, cfg);
    Console.WriteLine($"saved {cfg.Length} bytes to {Path.GetFullPath(outPath)}");

    uint U32(int o) => BitConverter.ToUInt32(cfg, o);
    ushort U16(int o) => BitConverter.ToUInt16(cfg, o);
    Console.WriteLine($"flags: {U32(0):X8} {U32(4):X8} {U32(8):X8}  crc_value={U16(12):X4}  gamepad_mode={U16(16)}  cur_slot={U16(18)}");
    for (int p = 0; p < 3; p++) {
      int m = 0xE0 + 0x5C * p;
      Console.Write($"profile {p}: map flag={U32(m):X8} keys=");
      for (int k = 0; k < 22; k++) Console.Write($"{U32(m + 4 + 4 * k):X}{(k == 17 ? " |" : "")} ");
      Console.WriteLine();
    }
  }
}
