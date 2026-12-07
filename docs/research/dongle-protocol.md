# Research — 8BitDo Ultimate 2 Wireless dongle protocol

> Supporting research and evidence. Not a canonical authority: `../specification.md` governs.
> Collected 2026-12-01 on the author's hardware.

## Hardware and enumeration

- Controller: 8BitDo **Ultimate 2 Wireless** (label "8BitDo Ultimate 2 Wireless Controller"), extras
  L4, R4 (small buttons behind LB/RB) and PL, PR (rear paddles). BT / 2.4G switch on the back.
- Official software model ID for this controller: `PID_Ultimate2 = 0x6012`; the 2.4G receiver reports
  sub-PID `0x6013` (`PID_Ultimate2RR`). Dongle firmware 1.06.
- In **XInput mode** (power on holding Home) the dongle enumerates as `VID_2DC8&PID_310B`
  (`PID_Xinput` in the official app), composite:

| Interface | Windows device | HID caps |
|---|---|---|
| `MI_00` | Xbox 360 controller for Windows (XInput) | — |
| `IG_xx` | HID game controller (XInput HID shim) | page 0x01 usage 0x05, in = 15 |
| `MI_01 COL01` | HID keyboard | page 0x01 usage 0x06, in = 9, out = 2 (opened exclusively by Windows) |
| `MI_01 COL02` | Consumer control | page 0x0C usage 0x01, in = 3 |
| `MI_01 COL03` | HID mouse | page 0x01 usage 0x02, in = 8 (exclusive) |
| **`MI_02`** | **Vendor-defined HID** | **page 0xFF7A usage 0x01, in = 64, out = 64** |

- In **DirectInput mode** (Home + B) `joy.cpl` shows "8BitDo Ultimate 2 Wireless Controller" with
  24 buttons; extras map to L4 = 17, R4 = 18, PL = 6, PR = 3. During a mode switch the dongle briefly
  showed `PID_6013` with only a vendor HID (page 0xFFA0, 64/64).
- **DirectInput via the dongle, probed 2026-12-02** (`evidence/hid-probe/2026-12-02-dinput-dongle.txt`,
  read-only `tools/HidReportMonitor`): the only VID 2DC8 collection is `PID_6012`, page 0x01 usage
  0x05 (game pad), input 34 bytes, output 5, opened **shared** (read access) while BackBinds ran. Input
  reports use report id `0x01` in the SDL "Ultimate 2 enhanced" layout and arrive continuously
  (~130/s, motion data): byte 1 hat (`0x0F` = centred), bytes 2..5 sticks, `data[8] & 0x01` = A,
  **PL = `data[8] & 0x20`, PR = `data[8] & 0x04`, L4 = `data[10] & 0x01`, R4 = `data[10] & 0x02`**
  (confirmed press by press), battery `data[14] & 0x7F` (78 %), bytes 15+ motion. No vendor channel
  (`0xFF7A`) in this mode, so the v0.4 controller remap does not apply here.
- **Bluetooth, probed 2026-12-02** (`evidence/hid-probe/2026-12-02-bluetooth.txt`): Bluetooth LE
  HID-over-GATT; the device path has no `vid_2dc8` but `{00001812-…}_dev_vid&122dc8_pid&6012_rev&0001_<mac>`
  (enumeration must match both forms). Same collection (game pad, in 34 / out 5, shared) and the **same
  report layout and extra-button bits** as DirectInput via the dongle; bytes 12..13 read `12 60` in BT
  (0 via the dongle), battery `data[14] & 0x7F`. While the controller is on BT the idle dongle stays
  enumerated as `PID_6013` vendor-only (page 0xFFA0, 64/64, no reports).
- **Bluetooth connection state, probed 2026-12-06** (`evidence/hid-probe/2026-12-06-bluetooth-connection-state.txt`,
  `tools/ConnectionStateProbe`, read-only): with the controller still on the desk and with L4 held still,
  reports kept streaming (~60/s) for the 30 s observed. Switching it off: reports stop, ~1.4 s later the
  read fails ("O dispositivo não está conectado"), the HID interface leaves the present list and its
  devnode reports CR_NO_SUCH_DEVINST (parent BTHLE device: status flag change, connected property
  `{83da6326-…} 15` True→False). Switching on: interface back and reports within ~2.5 s. A paired but
  switched-off controller therefore has **no** present game-pad interface. Yet the app log of the same
  day shows several report pauses of > 1 s while connected (cause unknown: radio, power saving), so
  silence must not be treated as a disconnect (spec §3, game-pad path).
- **Analog sticks, probed 2026-12-07** (`tools/StickAxisProbe`, read-only/passive; evidence
  `evidence/hid-probe/2026-12-07-sticks-{xinput,bluetooth}.txt`):
  - *Vendor path (XInput via dongle):* readKeys reply bytes **22 LX, 23 LY, 24 RX, 25 RY**, u8 0..255,
    centred `80 7F 80 7F`, **X grows to the right, Y grows downward** (matched against XInputGetState,
    whose Y is positive upward); full 0..255 reached on both sticks in circles. A released right stick
    briefly read RY 117 (spring settle) → a dead zone is required. XInput itself reported 0 near the
    centre (its own dead zone). Bytes 26/27 stayed 0 (triggers untouched).
  - *Game-pad report path (Bluetooth; DirectInput via dongle has the same layout, probe 2026-12-02):*
    report id 0x01 bytes **2 LX, 3 LY, 4 RX, 5 RY**, u8 0..255, centred `7F 7F 7F 7F`, X grows to the
    right; RY grows downward (right stick held down → 0xFC); LY not held down in the run, but the left
    circle traced the same order as on the vendor path (down → left → up → right), so LY grows downward
    too (also SDL's layout). Full range reached on the left stick.
- **USB-C cable, probed 2026-12-02** (`evidence/hid-probe/2026-12-02-cable.txt`, dongle unplugged): the
  controller enumerates **exactly like the dongle in XInput mode** (`PID_310B`, same composite, vendor
  `MI_02` 0xFF7A 64/64). The same push reports carry the readKeys mask (A `0x2000`, L4 `0x00200000`,
  R4 `0x40000000`, PL `0x04000000`, PR `0x02000000`) and BackBinds' periodic query was answered over the
  cable — the existing vendor path covers the cable without changes. Over the cable the identify reply
  carries **sub-PID `0x6012` and firmware 1.10 (the controller's own)**; through the dongle `0x6013`
  and the dongle's firmware 1.06 (BackBinds log 2026-12-02) — this tells cable from dongle. Assumption
  (one dongle firmware observed): a dongle answering `0x6012` would be shown as the cable. Dongle and
  cable plugged at the same time: not probed; the app uses whichever vendor interface it finds first. Powering on
  in DirectInput and then plugging the cable switches the controller to `PID_310B` as well
  (`evidence/hid-probe/2026-12-02-cable-after-dinput.txt`): over the cable it is always the XInput path.
  That run also confirms the standard-button mask bits in push reports; **LT/RT were analog only (vendor
  bytes 26/27) — their mask bits `0x4000`/`0x8000` stayed 0 in push reports**.
- **DirectInput / Bluetooth standard buttons** (`evidence/hid-probe/2026-12-02-dinput-standard-buttons.txt`):
  `data[8]`: A 0x01, B 0x02, PR 0x04, X 0x08, Y 0x10, PL 0x20, LB 0x40, RB 0x80; `data[9]`: LT 0x01,
  RT 0x02 (digital, near full travel), View 0x04, Menu 0x08, Home 0x10, L3 0x20, R3 0x40; `data[10]`:
  L4 0x01, R4 0x02; `data[1]` hat (0x0F centred; read as standard 0 up … 6 left); `data[7]` LT and
  `data[6]` RT analog (from the press order); capture button not seen. Matches SDL's layout.
- **Dongle directly in a PC port vs in the charging base** (`evidence/hid-probe/2026-12-02-dongle-direct-usb.txt`):
  no difference (same enumeration, same readKeys bits).
- When the controller is off, the `0x310B` device disappears (re-enumerates on power-on).

## Packet format (official app, `8BitDoAdvance.dll`)

Requests are built by an internal packet builder (`sub_1040d290`) from a 16-byte struct
`{ u16 cmd; u16 param; u32 a; u32 0; u32 b }` prefixed by `0x04`. For the Ultimate 2 family
(global PID in `{0x6009, 0x2028, 0x6012, 0x600F, 0x600B, 0x2062}`) the 64-byte report is:

```
[0] = 0x81 (report id)   [1] = 0x04   [2..3] = cmd   [4..5] = param   [6..] = rest of struct, zero-padded
```

`_WriteHidAdvance@8` zero-pads to 64 bytes and issues `WriteFile(handle, buf, 64)`.
Replies are read with `_ReadHidAdvance@8` (64 bytes) and validated by `sub_1040bcd0`:
`r[0] == 0x02`, `r[1] == 0x04`, `u16 r[2..3] == 4`, `u16 r[4..5] == cmd`; payload length is
`r[6..9]` (masked to 16 bits for this family); payload starts at **byte 18**.

## Commands

| Name in official app | Request | Reply / meaning | Status |
|---|---|---|---|
| `getRR_CMD` (identify) | `81 04 00 01` | `02 04 04 00 00 01`, fw `u16 [18..19]`/100, sub-PID `u16 [22..23]` | ✅ used |
| `readKeys` (isPro2 path) | `81 04 03 00 23 01` | `02 04 04 00 03 00`, len 12; payload: u32 buttons, 4 B sticks (`80 7F 80 7F` centred), 2 B triggers, 2 B | ✅ used |
| `getmode_CMD` | `81 04 05 01` | `02 04 04 00 05 01`, `[18] = 1` in XInput mode | ✅ safe |
| `getControllerVersion_CMD` | `81 04 21 01 00 00 06` | **write stalls** | ⚠ avoid |
| `getPID_CMD`, `getmode_CMD1`, `getUltimate2Color`, `getSuperButton` | `81 05 …` | **write stalls** | ⚠ avoid |
| `Reportstate` | `81 04 07 00 <state> 00` | used by the official app around macro recording (`0` before reading keys, `1` after) | not needed, untested |

The `readKeys` reply can also be 24 bytes for some models (12 extra bytes copied to the caller);
the Ultimate 2 dongle returned 12.

## Button mask (reply bytes 18..21, little-endian)

Values match the firmware mapping table bitmasks (`Ultimate2_4Advance2UI`), i.e. the mask is the
**post-mapping output**. Extras mapped to themselves ("N") produce the internal P1–P4 outputs, which
XInput does not expose — so games do not see them.

| Physical | Mask | Internal output | Firmware map index |
|---|---|---|---|
| PR | `0x02000000` | P1 | 18 |
| PL | `0x04000000` | P2 | 19 |
| L4 | `0x00200000` | P3 | 20 |
| R4 | `0x40000000` | P4 | 21 |

Other observed bits: A `0x00002000`, R3 `0x00000004`. Full gamepad table from the official app:
A 8192, B 4096, X 16, Y 32, LB 1024, LT 16384, L3 2, RB 2048, RT 32768, R3 4, Up 512, Down 256,
Left 128, Right 64, Home 131072, Select 8, Start 1, Share 65536.

## Experiment log

1. **Passive read of all HID collections** (`tools/HidReportMonitor`, capture `captures/01-…`):
   the XInput HID shim reported A and R3 only; L4/PL/PR produced nothing; `MI_02` silent when idle.
   → extras are not in any standard report in XInput mode.
2. **Identify + readKeys over `MI_02`** (`tools/DongleProtocolProbe`): dongle replied immediately,
   no mode switch required; gamepad kept working (A still visible in XInput).
3. **Capture `captures/02-…`:** A → `0x2000`; L4 → `0x00200000`; PL → `0x04000000`;
   PR → `0x02000000`; **R4 → `0x00000004` (R3)** and XInput also saw R3 → R4 was mapped to R3 in the
   active profile. L4 + PL together → `0x04200000` (simultaneous presses OK).
4. User reset the bindings to "N". **Capture `captures/03-…`:** all four extras distinct, R4 →
   `0x40000000`, no XInput leakage.
5. **Battery:** `getmode` has no battery; version queries stall; the official app shows no battery
   for this model (its battery exports `GetBattery`/`ReadBAT` are for 8BitDo keyboards, and the main
   window hides the battery icon unconditionally). XInput reports "wired, full" while docked (4 levels max).
   Open lead: SDL's enhanced report (`data[14]` = percent, bit 7 = charging) exists for PID `0x6012`
   over USB/Bluetooth, not for `0x310B`; capture Steam's USB traffic if Steam shows a percentage.

## Config / macro write path (static analysis only, not yet probed)

Found by reading the decompiled official app and `8BitDoAdvance.dll` (2026-12-01); **nothing below has
been sent to hardware**. Classes `Ultimate2_4Advance2` / `Ultimate2_4Advance2UI`.

- Config struct `custom_config_record_t_u2`, 1592 B (0x638): `flag[3]` @0 (per profile; on
  `0x20200911`, off `0x20190000`), `crc_value` @12, `gamepad_mode` @16, `cur_slot` @18,
  `map_key[3]` @0xE0 (0x5C each: u32 flag + `key[22]` u32), `record_macro_fun[3]` @500 (216 B each).
- `key[i]` order: A, B, X, Y, LB, RB, LT, RT, L3, R3, Select, Start, Share, Home, Up, Down, Left, Right,
  P1(PR)=18, P2(PL)=19, P3(L4)=20, P4(R4)=21. Value = one output code (table above); 0 = unmapped.
  One target per button — no combinations (some codes, e.g. right-stick 0x0800000x, are not bitmasks).
- Data request: `81 04 | cmd u16 | param u16 | len u16 | CRC16/MODBUS(data) u16 | total u32 | offset u32 | data`.
  Ack `02 04 04 00 <cmd>`.

| Purpose | Request | Notes |
|---|---|---|
| Write config bytes | cmd `0001`, len ≤ 45, total 0x638 | ack cmd 1, 30 retries |
| Read config bytes | cmd `0002`, len ≤ 45, total 0x638 | data from reply byte 18 |
| Commit | `81 04 06 00 23 01` | poll ack cmd 6 ~3 s |
| Reportstate | `81 04 07 00 <0/1> 00` | sent before/after every write; no reply read |
| Set platform | `81 04 14 00 <mode> 00` | sent by the app on load (3 = XInput) |
| Erase / write / read macro | cmd `0104` / `0103` / `0102`, param `<slot> <mode>`, 4096 B per macro | ≤ 32 B chunks |

- Remap PL→A for profile 0 = 4-byte write of `key[19]` at offset 0x130, then commit; the app does not
  rewrite `crc_value` on a single-key write. Default profile (app `S_Setting == -1`) is never written.
- Macros: up to 4 per profile, ≤ 200 steps of 10 B (`ms`, u16 button mask, trigger, left/right stick),
  assigned by `key_map` (e.g. P1 = PR); erase-then-write, so an interrupted write leaves a header
  pointing at erased flash.
- Reset (`clearConfig`) rewrites the full struct with defaults; macro flash is not erased.
- A remapped extra changes the `readKeys` mask (post-mapping), so BackBinds no longer sees that extra.
- Profiles: the app never sets `cur_slot`; it writes `flag[N] = 0x20200911` (+ `map_key[N].flag`) with
  "Load to Profile N" and tells the user to press the controller's Profile button. Reset/Delete write
  flags = **0**. `cur_slot` 0–2 = custom profile, 3 = default/off (inferred). `crc_value` is computed over
  an earlier struct state and never maintained by partial writes → firmware very likely ignores it.
- `key[0..3]` are positions with Nintendo names (A=east, B=south, X=north, Y=west); values are Xbox
  output codes, so the XInput identity table is `0x1000, 0x2000, 0x20, 0x10, …`.

**Hardware read, 2026-12-01** (`DongleProtocolProbe 1 config`, backup
`evidence/controller-config/2026-12-01-original.bin`, SHA-256 825B200B…80A7): cmd 2 answers with no
Reportstate/0x14. Header `flag = 0, 0, FFFFFFFF`, `crc_value 6C4F`, `gamepad_mode 3`, `cur_slot 3`;
`map_key[0..1]` flag 0 with identity keys and extras 0; `map_key[2]` erased (FF) — unexplained, Reset
should have written it. Pressing the Profile button changed nothing (no enabled profile).

**Supervised write test, 2026-12-01** (user present and authorizing; `DongleProtocolProbe 1 patch|restore`,
logs `evidence/controller-config/2026-12-01-write-test-*.txt`):

1. Wrote `flag[0]` and `map_key[0].flag` = `0x20200911`, `key[19]` (PL) = 0x2000, `key[21]` (R4) = 0x6.
   Every cmd 1 chunk acked (reply len = bytes written); commit acked (`02 04 04 00 06 00`);
   Reportstate(0) answers with a cmd 7 reply that must be skipped. Read-back matched.
2. **Writing `cur_slot` = 0 (offset 18) + commit activates profile 0 immediately: the profile LED lit**
   — no Profile button press needed. (An operator error first wrote 0x6C4F to `cur_slot`; it was
   acked and corrected to 3 right away with no visible effect.)
3. With profile 0 active: PL → mask 0x2000, XInput A; **R4 → mask 0x6, XInput L3 + R3 held together
   (OR'ed codes work)**; L4 → its own P3 bit 0x00200000, nothing in XInput (BackBinds keeps it).
4. Face buttons in profile 0 (identity table left by the official Reset): A → B, B → A, X → Y, Y → X.
   So `key[0..3]` = physical A, B, X, Y and the correct identity is `0x2000, 0x1000, 0x10, 0x20`; the
   official app's Reset table is swapped for XInput.
5. Restore (5 differing ranges written back, commit) → full re-read identical to the backup
   (SHA-256 825B200B…80A7).

- Still unknown: whether cmd 1 is staged until commit (all writes here were committed); whether
  Reportstate(0) pauses gamepad output (not observed as a problem).

## External references

- SDL `src/joystick/hidapi/SDL_hidapi_8bitdo.c` (zlib): Ultimate 2 enhanced report (report id 0x04 USB,
  0x01 BT): PL = `data[8] & 0x20`, PR = `data[8] & 0x04`, L4 = `data[10] & 0x01`, R4 = `data[10] & 0x02`,
  battery = `data[14] & 0x7F`. Handles PID `0x6012`/`0x6011`, not `0x310B`. Firmware v1.03+ sends
  34-byte reports. Potential basis for the DirectInput/Bluetooth path.
- Steam beta (June 2025) added paddle/L4/R4 binding for the Ultimate 2 Wireless.
