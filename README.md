# Ultimate BackBinds

**English** · [Português (Brasil)](README.pt-BR.md)

Gives the **4 extra buttons** of the **8BitDo Ultimate 2 Wireless** controller — **L4, R4, PL and
PR** — their own actions on Windows: keyboard shortcuts, media keys, text, mouse clicks, or opening
programs and commands. It can also **remap them to the controller's own buttons** (alone or combined,
e.g. R4 = L3 + R3) for games that don't accept a keyboard. Works **without Steam Input** and without
drivers. The experience is inspired by Logitech G Hub *bindings*.

> Independent project, not affiliated with 8BitDo. "8BitDo" and "Ultimate" are trademarks of their
> owners. [MIT License](LICENSE) © 2026 dellasaviagio — third-party notices in
> [`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md).

![Ultimate BackBinds: rear view of the controller and the binding editor](docs/images/editor.png)

**Status:** v0.8.1. v0.1–v0.7 were tested on real hardware by the author; mouse mode (v0.8) is being
validated. Interface in English, Portuguese (Brazil) and Spanish.

---

## Contents

1. [Why it exists](#why-it-exists)
2. [Features](#features)
3. [Requirements](#requirements)
4. [Install](#install)
5. [How to use](#how-to-use)
6. [Build from source](#build-from-source)
7. [How it works](#how-it-works)
8. [Dongle protocol](#dongle-protocol)
9. [Controller modes](#controller-modes)
10. [Design decisions](#design-decisions)
11. [Known limitations](#known-limitations)
12. [Version history and roadmap](#version-history-and-roadmap)

---

## Why it exists

The Ultimate 2 firmware only lets the extra buttons **repeat other controller buttons** (or
combinations of them). The firmware's mapping table accepts gamepad outputs only — there is no
keyboard key, mouse or command in that structure. Steam Input can assign other functions, but only
while Steam is open and configured for it.

Ultimate BackBinds reads the 4 buttons directly from the controller and runs the chosen action in
Windows, in any program or game.

## Features

- Tray icon; a window to configure; optional start with Windows.
- One action per extra button:
  - **Keyboard shortcut** — any keys together (e.g. `Ctrl + Shift + M`, `B + C`, `F11 + F12`, or just
    `Shift`), recorded by pressing it;
  - **Media key** (play/pause, next, previous, stop, volume +/−, mute);
  - **Type text** (line breaks → Enter);
  - **Mouse** (left, right, middle, back, forward, scroll up/down) — behaves exactly like the real button;
  - **Open program / file / website / command** (e.g. `notepad.exe`, `https://…`, `shutdown /h`);
  - **Controller button**: A, B, X, Y, LB, RB, LT, RT, L3, R3, View, Menu or D-pad — or several at once
    (held together while you hold the extra). Stored in the controller itself, so it works in any game
    and keeps working with the app closed. Each profile keeps its own mix (e.g. R4 = L3 + R3 on the
    controller and L4 = F12 on the PC) and the app activates the matching controller profile. Before
    the first write the app backs up the controller's configuration; "Restore the controller's
    original configuration" is in Settings.
- **How to trigger:** once per press · keep pressed while held · repeat while held (30–5000 ms).
- Simultaneous buttons work (e.g. L4 + PL together).
- **Profiles:** several sets of actions (e.g. "Work", "Racing game"). Switch from the selector at the
  top of the window or from the tray menu.
- **Automatic profile switching:** link programs to a profile (e.g. `eldenring.exe`); when the program
  comes to the foreground its profile activates, and the previous profile comes back when you leave it.
  A manual switch always wins.
- **Switch with the controller:** record a combination in Settings (e.g. View + Menu); holding it for
  1 second moves to the next profile, with a notification showing its name.
- **Mouse mode** (per profile, e.g. a "Desktop" profile): the analog sticks become a mouse — you choose
  which stick moves the pointer and the other scrolls (vertical and horizontal); **A = left click**,
  **B = right click** (hold to drag), **pressing the scroll stick = middle click**; pointer and scroll
  speed from 1 to 10. Works in every connection
  mode. **Note:** games also receive the sticks and the A/B buttons — use mouse mode in a desktop
  profile and switch profiles before playing (automatically by program, or with the controller
  combination).
- **Pause** all actions (and mouse mode) from the tray menu or Settings.
- Warning (banner + notification) when the official 8BitDo software is open.
- Automatic reconnection when the controller turns off/on or the dongle is unplugged, with
  "connected" / "disconnected" notifications (can be turned off).
- **Light, dark or system** theme.
- **Run as administrator** option, so actions also reach programs running as administrator (e.g. Task
  Manager).
- **Save/load a copy** of the configuration (profiles, actions, preferences) to move it to another PC.

![Profiles panel with mouse mode](docs/images/profiles-mouse-mode.png)

## Requirements

| Requirement | Details |
|---|---|
| Windows 10/11 x64 | Installer or portable exe; both include .NET (nothing else to install). |
| Controller | **8BitDo Ultimate 2 Wireless** (only this model so far). Update the controller and dongle firmware with the official 8BitDo app before first use. |
| Connection | 2.4G dongle or USB-C cable in **XInput** mode: everything works. **DirectInput** (dongle, power on with Home + B) and **Bluetooth**: PC actions work, "Controller button" doesn't (those modes have no configuration channel). |
| **XInput mode** | Recommended: power the controller on holding **Home** only. On the cable the controller is always XInput. |
| **Extras set to "N"** | In the 8BitDo software, leave L4, R4, PL and PR **unmapped ("N") in all 3 profiles**. The dongle reports the state *after* the firmware mapping: if an extra is mapped to another button, the app (and the game) sees that other button. |
| Official software closed | The 8BitDo app and BackBinds use the same dongle channel and can interfere with each other. |

## Install

Download from [Releases](../../releases). Two options, same features:

- **Installer** (`UltimateBackBinds-Setup-<version>.exe`, recommended): installs into
  `C:\Program Files\Ultimate BackBinds`, adds a Start menu entry and an uninstaller under "Installed
  apps". It asks for administrator confirmation (UAC) **once**, during installation. With it,
  "Run as administrator" + "Start with Windows" starts the app elevated **without a prompt** at every
  sign-in. Updates: since 0.8.2 the app tells you when a new version is out and installs it with one
  click on **Update** (see *Updates and privacy* below); you can also just run the new installer (it
  closes the running app). Uninstalling removes the autostart and keeps your settings.
- **Portable** (`UltimateBackBinds-win-x64.zip`): a single `.exe` that runs from any folder. In
  administrator mode Windows asks for confirmation at every start.

Windows may show "Windows protected your PC" (SmartScreen) because the app is not digitally signed
yet: click **More info → Run anyway**.

Your files: settings in `%APPDATA%\UltimateBackBinds\config.json`, log in
`%APPDATA%\UltimateBackBinds\log.txt`.

### Updates and privacy

The update check is the app's **only** network access. About 30 seconds after it starts and then once
a day, it asks the GitHub API for the latest release of this repository. That request carries no
account, cookie or identifier, only the app name and version as the User-Agent. When a newer version
exists you get a notification and a banner. Nothing is downloaded until you click **Update**. Then it
downloads the installer from this repository's release, checks its SHA-256 against the release's
`SHA256SUMS.txt`, and runs it silently. Windows asks for administrator confirmation once, unless the
app already runs as administrator. The installer closes the app and reopens it on the new version.
GitHub sees your IP address, as with any web request. The portable copy only links to the release page. Turn the check off in
**Settings → General → Check for updates automatically**; **Check now** still works on demand. The
hash proves the file arrived intact, not who built it: the app is not code-signed yet.

## How to use

1. Open **Ultimate BackBinds**. The status at the top should say **"Connected via the 2.4G dongle"**
   (or cable / Bluetooth / DirectInput).
2. **Pick a button:** click it on the rear view of the controller (or its label), or **press the
   extra button** while the window is focused. The editor opens on the right; **← Back** (or **Esc**)
   returns to the home screen.
3. Under **"What to do"**, choose the action. For a **keyboard shortcut** recording starts by itself:
   **hold the keys together and release** — it is recorded when you release the first one. Any keys
   combine, not only Ctrl/Shift/Alt/Win plus one key (e.g. **B + C**, **F11 + F12**). Windows shortcuts such as
   **Win**, **Win + Tab** and **Alt + Tab** are recorded without firing. **Esc** always cancels; to use
   Esc itself in the shortcut, click **Use Esc**.
4. Choose **how to trigger** (once / keep pressed / repeat).
5. Done — everything saves immediately. Use **Test** to fire it without the controller (for keyboard,
   mouse and text it waits 3 s so you can switch to the target window).
6. Close or minimize the window: the app keeps running in the **tray**. While the window is **in
   focus**, the extra buttons only select (they don't fire), on purpose.

Tray menu: **Open · Profile ▸ · Pause shortcuts · Exit**. **Settings** (top right): pause, unassign all buttons
of the profile, language, theme, start with Windows, close to tray, notifications, profile switch
combination, configuration copy, run as administrator, restore the controller's configuration.

### Programs running as administrator

Windows doesn't let a normal program send keys or clicks to windows running as administrator (Task
Manager, some games and launchers). For that, turn on **Settings → Run as administrator**: Windows
asks for confirmation (UAC) and the app restarts elevated. Installed with the **installer**, "Start
with Windows" then starts it elevated without a prompt (a scheduled task that only points to the copy
in `C:\Program Files`). The **portable** version asks for UAC at every elevated start — on purpose:
starting elevated without asking is only safe for an installation inside Program Files; anywhere else
another program could abuse it to gain administrator rights silently. The option only appears for
Windows administrator accounts and is off by default.

In this mode **"Open program / command" still starts programs as a normal user**, so the app's
settings can't be used as a shortcut to administrator rights. Even so, running any app as
administrator widens what malware in your account could do — turn it on only if you need actions in
elevated windows.

## Build from source

Requires the **.NET 10 SDK** (`winget install Microsoft.DotNet.SDK.10`). No NuGet packages.

```powershell
# build everything (app + tools)
dotnet build UltimateBackBinds.slnx -c Release

# run in development
src\UltimateBackBinds\bin\Release\net10.0-windows\UltimateBackBinds.exe
src\UltimateBackBinds\bin\Release\net10.0-windows\UltimateBackBinds.exe --minimized   # tray only

# release builds (version read from the .csproj)
powershell -ExecutionPolicy Bypass -File scripts\publish.ps1
#   -> dist\win-x64\UltimateBackBinds.exe            portable: one exe with .NET embedded (~72 MB)
#   -> dist\UltimateBackBinds-win-x64.zip             the portable build zipped
#   -> dist\UltimateBackBinds-Setup-<version>.exe     installer (Inno Setup)
```

The installer needs **Inno Setup 6** (`winget install JRSoftware.InnoSetup`); the script
`installer\UltimateBackBinds.iss` is compiled from a folder publish (`dist\win-x64-installer-files`).

Repository layout:

```
ultimate-backbinds/
  UltimateBackBinds.slnx         solution (.NET 10)
  src/UltimateBackBinds/         the app (WPF + WinForms tray icon)
    App.xaml(.cs)                startup, single instance, lifecycle
    Core/                        model, config, binding engine, input sending, profiles, mouse mode, autostart
    Device/                      HID access (8BitDo vendor channel and standard game-pad report)
    UI/                          main window, editor, settings, tray, localisation (pt-BR, en, es)
  tools/                         offline checks (*Check) and read-only diagnostic probes
  installer/                     Inno Setup script
  scripts/publish.ps1            release builds
  docs/specification.md          product and technical specification
  docs/research/                 dongle protocol research and captures
```

## How it works

```
 2.4G dongle / cable (8BitDo vendor HID, page 0xFF7A)     DirectInput / Bluetooth (standard game-pad report)
        │  "read buttons" request ~100×/s                         │  input reports (read-only)
        ▼                                                         ▼
 DongleReader (own thread, overlapped I/O with timeouts, reconnection)
        │  button mask + sticks
        ▼
 BindingEngine (press/release edges per button; once / hold / repeat)      MouseModeController
        │                                   │                                (pointer, scroll, A/B clicks)
        ▼                                   ▼
 InputSender (SendInput: keys by scan code,  MainWindow (rear view, editor, settings)
 media by virtual key, Unicode text, mouse)  TrayIcon (Open / Profile / Pause / Exit)
 Launcher (ShellExecute; cmd /c fallback)
```

- **Reading:** `Device/DongleReader.cs` finds the HID interface with VID `0x2DC8`, usage page `0xFF7A`
  and 64-byte reports, opens it overlapped, identifies the dongle and polls every ~8 ms. Every write
  and read has a 250 ms timeout. In DirectInput/Bluetooth it reads the standard game-pad report
  (read-only, shared).
- **Engine:** `Core/BindingEngine.cs` compares the new mask with the previous one for each extra.
  "Keep pressed" sends key down on press and key up on release; "Repeat" uses a timer. Pausing,
  rebinding or losing the device releases everything held.
- **Sending:** `Core/InputSender.cs` uses `SendInput`. Ordinary keys go by **scan code** (games that
  read raw input/DirectInput accept it better); media/volume keys by virtual key; text as Unicode.
- **Interface:** WPF with the .NET Fluent theme (light/dark switched at run time); tray and
  notifications via WinForms `NotifyIcon`. Single instance (`Core/SingleInstance.cs`: named mutex and
  events whose permissions work between normal and elevated instances).
- **Shortcut recording:** `UI/KeyboardCaptureHook.cs` installs a low-level keyboard hook only while
  recording, so Win/Alt+Tab are recorded instead of executed.
- **Configuration:** readable JSON (`System.Text.Json`), saved atomically on every change, with a
  `.bak` of the previous version.

## Dongle protocol

Found by studying the official software and **validated on real hardware**. Details, method and
captures: [`docs/research/dongle-protocol.md`](docs/research/dongle-protocol.md).

Interface: dongle `VID 0x2DC8 / PID 0x310B` (XInput mode), interface `MI_02`, usage page `0xFF7A`,
64-byte input and output reports (the first byte sent is report ID `0x81`).

| Function | Request (64 bytes, rest zero) | Reply |
|---|---|---|
| Identify | `81 04 00 01` | `02 04 04 00 00 01 …` — firmware = `[18..19]`/100 (e.g. `0x006A` = 1.06); sub-PID = `[22..23]` (`0x6013`) |
| Read buttons | `81 04 03 00 23 01` | `02 04 04 00 03 00 <len=12> …` — from byte 18: u32 LE mask, sticks (4 B), triggers (2 B), 2 B |
| Mode | `81 04 05 01` | `02 04 04 00 05 01 …` — byte 18 = 1 in XInput mode |

Mask bits (state **after** the firmware mapping):

| Button | Bit | Internal output |
|---|---|---|
| PR | `0x02000000` | P1 |
| PL | `0x04000000` | P2 |
| L4 | `0x00200000` | P3 |
| R4 | `0x40000000` | P4 |
| A (reference) | `0x00002000` | — |
| R3 (reference) | `0x00000004` | — |

⚠ **Commands that stall the write** (the dongle doesn't answer and `WriteFile` stays pending): any
`81 05 …` and the "controller version" `81 04 21 01 00 00 06`. That is why all I/O has timeouts.

Controller writes ("Controller button") use only the configuration commands the official app uses for
the same feature, with a backup before the first write, read-back verification after every write and a
restore option. No macros, firmware updates or other writes.

## Controller modes

| | **XInput** (power on with Home, or cable) | **DirectInput** (power on with Home + B) / **Bluetooth** |
|---|---|---|
| How games see it | Xbox controller (best compatibility) | Generic controller (many games need Steam) |
| Extra buttons | Invisible to games; the app reads them through the 8BitDo channel | Ordinary HID buttons: `joy.cpl` shows L4 = 17, R4 = 18, PL = 6, PR = 3 |
| App reading | 8BitDo protocol (reads, and writes "Controller button") | Standard game-pad report, **read-only** |

## Design decisions

| Decision | Why |
|---|---|
| Separate background app, not firmware | The firmware only accepts gamepad outputs; keyboard/commands can't be stored in it. |
| Reads the dongle's vendor channel, without changing the controller mode | Works in the XInput mode people already use; games keep seeing the controller normally and extras set to "N" don't leak into games. |
| Minimal controller writes, only for "Controller button" | Same commands as the official app, tested on hardware; backup, read-back and restore. |
| No 8BitDo DLLs | Own code, x64, redistributable; no proprietary binaries in the repository. |
| All I/O with timeouts | Some commands stall the write (see protocol). |
| While the window is focused, buttons only select | Avoids firing actions inside the app while configuring. |
| Keys by scan code | More games accept synthetic input by scan code than by virtual key. |
| Self-contained builds: installer + portable | No runtime to install. The installer (Program Files) allows an elevated start without UAC at sign-in; the portable stays "download and run". |
| Checks the controller memory layout before writing | Other firmware might organise it differently: if it doesn't match the known layout, nothing is written. |

## Known limitations

- Only the **Ultimate 2 Wireless** (sub-PID `0x6012`/`0x6013`). Tested with controller firmware 1.10
  and dongle firmware 1.06.
- In **DirectInput** and **Bluetooth**, "Controller button" can't be applied (it is kept and applied
  at the next XInput connection).
- Windows running **as administrator** only receive actions with "Run as administrator" on.
- Ctrl + Alt + Del and Win + L can't be recorded (Windows handles them before any app).
- Games with **anti-cheat** may ignore or distrust synthetic input.
- Typical latency ~10 ms (poll every ~8 ms + USB round trip).
- An extra remapped to a controller button no longer reaches the app (the controller sends the target
  buttons instead): it doesn't light up or select in the figure.
- **Mouse mode** doesn't hide the sticks or A/B from games (that would need a driver).
- No **battery** level or **other controllers** yet.

## Version history and roadmap

- **v0.1** reading, binding engine, all action types, tray, autostart · **v0.2** rear-view home
  screen, notifications, administrator mode, themes · **v0.3** profiles · **v0.4** "Controller button"
  with combinations · **v0.5** automatic profile switching by program and by controller combination ·
  **v0.6** English and Spanish · **v0.7** DirectInput and Bluetooth · **v0.8** mouse mode ·
  **0.8.1** installer.

Roadmap (suggested order):

1. **Diagnostics** in Settings: record a few seconds of what the controller sends, for other firmware.
2. **Battery** level (available in the DirectInput/Bluetooth report; not found over the dongle yet).
3. Macros (controller and keyboard/mouse).
4. Other 8BitDo models — e.g. a setup that asks you to press each extra button, so the app learns
   where it is.

Bug reports are welcome in [Issues](../../issues) — include the model, connection mode and
`%APPDATA%\UltimateBackBinds\log.txt` if possible.
