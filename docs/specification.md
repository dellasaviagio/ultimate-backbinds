# Ultimate BackBinds — Specification

> Canonical. Single proportionate specification covering Project Foundation, UX / Experience,
> Technical Architecture and Implementation Guide (see `README.md` in this folder for the rationale).
> Supporting research: `research/dongle-protocol.md`. User-facing overview: `../README.md`.

## 1. Foundation

**Problem.** The 8BitDo Ultimate 2 Wireless has four extra buttons (L4, R4, PL, PR). Its firmware can
only map them to other gamepad outputs; it cannot store keyboard, mouse or command actions. Steam
Input can, but only inside Steam.

**Outcome.** A lightweight Windows tray app that gives each extra button its own action, system-wide,
with a G Hub–style binding experience, without Steam or drivers. Since v0.4 an extra button can also
be remapped to standard controller buttons (alone or combined), written to the controller the same
way the official app does, so it also serves games without keyboard binding.

**Primary user.** A PC player using the controller through its 2.4G dongle in XInput mode (the
author), and later anyone with the same controller (public GitHub release).

**Product principles.**
- Works with the controller as the user already uses it (dongle + XInput); never asks to switch modes.
- Minimal, reversible controller writes (user decision 2026-12-01, after a verified hardware test):
  the app writes only what the "Botão do controle" action needs (§3 Controller remap), backs up the
  controller configuration before its first write, verifies every write by reading it back and offers
  a restore. It never writes firmware, macros or the other buttons' mappings of a profile already in
  use.
- Download-and-run: one self-contained executable, no vendor binaries, no extra installs.
- Fail safe: on disconnect, pause or rebinding, every held key/mouse button is released.

**Supported scope (v0.1–v0.4).** Ultimate 2 Wireless (sub-PID 0x6012/0x6013) via 2.4G dongle in XInput mode.

**Supported scope (v0.7, hardware probe with the user 2026-12-02, `research/dongle-protocol.md`).**
The same controller also in **DirectInput** (dongle, power on with Home + B) and over **Bluetooth**
(switch on BT): the app reads the controller's standard game-pad report (read-only) and the four extras
get their PC actions there too. **Cable (USB-C)** always uses the XInput path (the controller switches
to it when the cable is plugged in), so it is covered by the v0.1–v0.4 path. In DirectInput and
Bluetooth there is no vendor channel: "Botão do controle" cannot be applied (§2).

**Supported scope (v0.8, user decision 2026-12-07).** **Modo mouse**: a profile can turn the analog
sticks into a mouse (one stick moves the pointer, the other scrolls; A/B click; since 0.8.2 clicking
the scroll stick is the middle click), in every connection
mode. The sticks are read from the data the app already receives (read-only, probe 2026-12-07); nothing
new is sent to or written to the controller.

**Updates (0.8.2, user decisions 2026-12-10).** The app checks GitHub Releases for a newer version
(on by default, can be turned off) and, when installed, updates in one click after the user asks
(download, SHA-256 verification, silent installer with one UAC prompt). This is the only network
access of the app; nothing about the user or the machine is sent beyond what any web request
reveals (the IP address). Never updates without a click.

**Out of scope until explicitly planned.** Battery level, other controllers, controller macros, keyboard/mouse macros, stick-direction targets,
firmware updates (localisation is planned: §2 Language).

**Planned (user, 2026-12-01).** v0.5: automatic profile switch by the program in the foreground and
profile switch by a controller combination (§2 "Troca automática de perfil"). v0.6: localisation
PT/EN/ES. v0.7: DirectInput and Bluetooth (above). Other 8BitDo models stay out of scope (no hardware
to validate).

**Recorded future improvements (not planned yet).** A signed build installed in Program Files using `uiAccess` so elevated windows are reachable without
running as administrator (would replace administrator mode).

## 2. UX / Experience

- **Entry points:** tray icon (left click = open window; menu = Abrir · Perfil ▸ (one checked item per
  profile) · Pausar atalhos · Sair) and the main window. Closing the window hides it to the tray
  (balloon hint shown once) while "Fechar para a bandeja do sistema" is on (default); with it off,
  closing the window exits the app. `--minimized` starts in the tray only (used by autostart). A second
  launch shows the existing window.
- **Home screen (connected):** title, connection status — a headline per connection (user report
  2026-12-02: it always said "dongle"): "Conectado pelo dongle 2.4G", "Conectado pelo cabo USB" (the
  identify reply over the cable carries sub-PID 0x6012 and the controller's own firmware; through the
  dongle 0x6013 and the dongle's firmware), "Conectado pelo dongle 2.4G (DirectInput)", "Conectado pelo
  Bluetooth"; then the detail "model · firmware do dongle 1.06" (dongle), "model · firmware 1.10"
  (cable) or only the model (DirectInput/Bluetooth, no firmware); "· Atalhos pausados" while paused.
  The "Controle conectado" notification uses the same headline as its text. And, on the right, the profile selector ("Perfil" + drop-down of profiles), a "Gerenciar
  perfis" button and "Configurações";
  the controller's **rear view** as the central element, drawn after the official app's "Back" view
  (reference print of the official app supplied by the user on 2026-12-01) and therefore mirrored: R4 and PR on the viewer's
  left, L4 and PL on the right. Only the four extras are highlighted; bumpers, triggers, sliders,
  label, connection switch (drawn without "BT"/"2.4G" labels; the status row names the mode) and
  contacts are muted context. Each extra has a clickable hotspot on the
  figure, a callout line and a minimal chip (button name + current action). Hotspots light while
  pressed; chip and hotspot highlight on hover, keyboard focus or selection. Footer: the focus hint.
  Chips are keyboard-focusable buttons with accessible names. Chips and editor always show the
  **active profile**.
- **Side panel:** hidden on the home screen; opens on the right for the editor, the profiles or the
  settings. Each starts with "← Voltar", which (like Esc in the main window) returns to the clean home
  screen — except while the profile name form is open, where Esc only cancels the form. Leaving the
  Perfis view closes an open name form.
- **Profiles:** each profile is a name plus its own actions for the four buttons; exactly one is
  active and only its actions fire. The "Perfis" view has a drop-down of profiles (the active one
  marked "(em uso)") with a "+ Novo" button beside it, and a card for the selected profile: name,
  "Em uso" badge, "N de 4 botões com ação", the primary "Usar este perfil" (only when not in use) and
  full-width "Renomear", "Duplicar" ("Cópia de …", right after the original) and "Excluir perfil"
  (confirmation; never the last profile; deleting the active one activates its neighbour). "Novo" and
  "Renomear" open a name form in place of the card ("Nome do novo perfil" / "Novo nome para …",
  focused field, "Criar perfil"/"Salvar nome" and "Cancelar"; Enter confirms, Esc cancels; 1–40
  characters, unique ignoring case; errors shown in the form). A new profile becomes the one in use
  right away so its buttons can be configured on the figure. Switching profiles releases anything held. The first start of v0.3 moves
  the existing actions into a profile named "Padrão". **"Padrão" is the fixed base profile**
  (user decision 2026-12-01): its name cannot be edited (read-only field, "Renomear" disabled, a hint
  explains it) and it cannot be deleted; it can be duplicated and its actions edited like any other.
  No other profile may use the name "Padrão".
- **Troca automática de perfil (v0.5, user decisions 2026-12-01):**
  - *By program.* Each non-default profile card has "Programas que ativam este perfil": a list of
    executable names (e.g. `eldenring.exe`; case-insensitive, file name only) with "Remover" per item and
    "Adicionar programa…", which offers the programs with a visible window running now (name + window
    title) and "Procurar .exe…" (Open dialog). A name can belong to only one profile (adding it elsewhere
    asks to move it). "Padrão" has no list (hint: it is the fallback). Setting "Trocar de perfil
    automaticamente pelo programa em foco" (Geral, default on).
    Having no foreground window at all (e.g. a game recreating its window) is not a change.
    Rules: when the foreground window's process matches a profile that is not active, that profile is
    activated *automatically* and the profile active before it is remembered. When the foreground moves
    to a process that matches no profile, and the active profile is still the one activated
    automatically, the remembered profile is re-activated ("volta ao anterior"); if it no longer exists,
    "Padrão". A manual switch (window, tray, controller combination) while a profile is automatic keeps
    the user's choice and forgets the remembered one. Moving from one linked program to another switches
    directly and keeps the first remembered profile. Our own window never triggers a switch (so the
    user can edit while a game runs); a foreground change must be stable for 300 ms (Alt+Tab passes
    through other windows). Only a *change* of foreground program counts: returning to the same program,
    or leaving it for our window and back, changes nothing (so a manual choice made from our window is
    kept). Turning the setting off keeps the current profile and forgets the remembered one. Duplicating
    a profile does not copy its programs. Switching profiles here works exactly like a manual switch
    (release held input, controller targets applied).
  - *By controller combination.* Settings → "Trocar de perfil pelo controle": off by default; "Gravar
    combinação" asks to hold the buttons on the controller and records every button held together
    (at least 2 known buttons; ends 1 s after full release or at 6 s; Esc cancels without changes); the combination is shown as names
    ("View + Menu", "L4 + R4"); "Remover" turns it off. Holding exactly that set (other buttons may not
    be pressed) for 1 s activates the **next profile** in list order (wrapping), counts as a manual
    switch, and fires again only after one of its buttons is released. It also works while "Pausar
    atalhos" is on (it changes profiles, not actions). Unknown mask bits are ignored. Hint: the game also sees these
    buttons; prefer buttons without actions; an extra set to "Botão do controle" is reported as its
    target buttons.
  - *Notification.* "Perfil: <nome>" tray notification on automatic and combination switches (setting
    "Avisar quando o perfil trocar sozinho ou pelo controle", default on). A combination switch is
    announced at once; automatic switches are announced only after the profile has stayed 1.5 s, so
    a quick Alt+Tab sequence gives one notification for the profile that stays, or none when it ends
    on the profile last announced or chosen by the user (user request 2026-12-02). The status row and
    tray tooltip always show the active profile; an automatic one is marked "(automático)".
- **Modo mouse (v0.8, user decisions 2026-12-07):** a per-profile setting, so switching profiles —
  manually, automatically by program or by the controller combination — turns it on and off (typical
  use: a "Área de trabalho" profile with it on and a game profile with it off). The profile card in
  "Perfis" gets a "Modo mouse" section: checkbox "Usar os analógicos como mouse neste perfil" (default
  off); "Analógico do ponteiro": Esquerdo (default) · Direito, with the note that the other stick
  scrolls the page (up/down and sideways); sliders "Velocidade do ponteiro" and "Velocidade da rolagem"
  (1–10, default 5); the line "A = clique esquerdo · B = clique direito (segure para arrastar) · apertar
  o analógico de rolagem = clique do meio"; and the
  warning (Warn colour) "Os jogos também recebem os analógicos e os botões A e B. Use o modo mouse num
  perfil para a área de trabalho e troque de perfil antes de jogar — automaticamente pelo programa ou
  pela combinação do controle." The controls below the checkbox are disabled while it is off. Every
  change is saved immediately. Mouse mode is **active** while the active profile has it on, the
  controller is connected (any mode), "Pausar atalhos" is off and no combination is being recorded; it
  also works over our own window (so the app can be used with the controller). A and B press and
  release the left/right mouse button like the real button (hold to drag); pressing the stick that
  scrolls (L3 or R3, user request 2026-12-08) presses and releases the middle button the same way
  (click, open in a new tab, autoscroll while held); clicking the pointer stick does nothing in mouse
  mode. An extra set to "Botão do
  controle" with A or B as target clicks too (the controller reports the target). While active, the
  status detail ends with "· Modo mouse". "Duplicar" copies the setting; a configuration copy carries it.
- **Not connected:** while the controller is not connected the whole window shows only a connection
  screen: "Procurando o controle…" during the first 3 s after opening, then "Controle não encontrado"
  with the steps (dongle in USB, switch on 2.4G, power on holding Home) and a note that the USB-C cable
  works too and that DirectInput (Home + B) / Bluetooth give only the PC actions; "O dongle não está
  respondendo" with recovery steps for the no-response state.
- **Official software warning:** a banner on every screen while any process whose name starts with
  "8BitDo" runs (checked every 3 s by the app, independent of the window), plus a tray notification
  when it starts.
- **Notifications:** tray notifications "Controle conectado" / "Controle desconectado" (setting, default
  on). A connection in the first 5 s after start-up is not announced; a disconnection is announced only
  if it lasts 2 s. **"Silenciar todas as notificações do app"** (Settings → Geral, default off; user
  request 2026-12-02) suppresses every app notification, warnings included (the status row, banner and
  tray tooltip still show the state); while it is on, the two individual notification choices are
  disabled.
- **Settings:** Atalhos (Pausar atalhos; "Desvincular todos os botões do perfil", with confirmation,
  clears the active profile only), Tema (Seguir o sistema · Claro · Escuro; default system, follows
  Windows changes live), Geral (Iniciar com o Windows, Fechar para a bandeja do sistema, connection
  notifications, profile-switch notifications, mute all notifications, "Procurar atualizações
  automaticamente" — below), Cópia da configuração (below), Administrador ("Executar como administrador"
  with a two-line explanation), version.
- **Updates (0.8.2, user decisions 2026-12-10: notify + one click; check on by default; ships in 0.8.2):**
  Settings → Geral has the checkbox "Procurar atualizações automaticamente" (default on; its tooltip
  says that only GitHub is contacted to read the latest version number and that nothing personal is
  sent), a status line with the current version and the result ("Você está na versão mais recente",
  "Versão X disponível", "Falha ao procurar atualizações") and "Procurar agora" (works even with the
  setting off; it also brings back a dismissed banner). The setting is machine-local: a configuration
  copy does not carry it (like "Executar como administrador"), so an import never turns network access
  on. When a newer version is known the window's top row (every screen, beside the official-software
  warning) shows a banner "Versão X disponível" with
  "Atualizar" (installed copy) or "Abrir página da versão" (portable copy or no verifiable installer)
  and a dismiss button (hidden until the next start or a newer version); progress (download,
  verification) and errors ("Falha na verificação do download", "O instalador foi fechado sem atualizar") appear in the
  banner. The tray shows one notification per new version per session (respecting "Silenciar
  notificações"). After a failed attempt the banner also offers "Abrir página da versão". "Atualizar"
  closes nothing itself (it is disabled while a check is running): the installer closes the app and reopens it on the
  new version; declining the UAC prompt (or cancelling setup) leaves the app running with "O instalador
  foi fechado sem atualizar" and "Atualizar" available again. A second click while an update is
  running does nothing.
- **Settings → Cópia da configuração (user request 2026-12-01):** "Salvar cópia…" writes the whole
  configuration (same JSON as `config.json`) to a file chosen in a Save dialog (default
  `UltimateBackBinds-config-<date>.json`). "Carregar cópia…" opens a file, refuses files over 1 MB,
  invalid JSON or without profiles (message in the Warn colour), repairs it like a loaded config, then
  asks for confirmation naming the file, the profile count and — as a warning — how many "Abrir
  programa / comando" actions it contains. On Yes it copies the current file to
  `config.json.pre-import-<yyyyMMdd-HHmmss>.bak` (no copy → nothing changes), releases held input and
  replaces profiles (with their programs), active profile, theme, notification settings,
  close-to-tray and the v0.5 switching settings (`AutoReturnProfileId` is cleared); **"Executar
  como administrador" is never imported** (machine-local). Window, tray and the controller targets of the
  new active profile follow through the normal profile-change path. Export is written to a `.tmp`
  next to the target and then moved (a failure never truncates an existing file). Both are refused
  while the current config is in the read-only fallback. A file whose `Profiles` has no non-null entry
  (and no legacy `Bindings`) counts as "sem perfis".
- **Selecting a button:** click its hotspot or chip, or press the physical button while the window is
  focused. While the window (or the shortcut capture) is focused, physical presses select only; they
  never fire actions. "Focused" means active, shown and **not minimized**: Windows can keep a minimized
  window active until the user clicks elsewhere, and that must not swallow the extra buttons (user
  report 2026-12-02: mouse actions did nothing until a real click on the desktop).
- **Editor (side panel):** action type (Nenhuma · Botão do controle · Atalho de teclado · Tecla de
  mídia · Digitar texto · Clique de mouse · Abrir programa / comando), type-specific fields, trigger mode
  (Uma vez · Manter pressionado enquanto seguro · Repetir a cada N ms), Testar, Limpar.
  "Manter" is enabled only for keyboard shortcuts and mouse buttons (not wheel). **Mouse buttons**
  (esquerdo, direito, meio, voltar, avançar; user decision 2026-12-02) work exactly like the real
  button: the only modes are "Mesmo comportamento do mouse" (down while the extra is held, up on release — a
  tap is one click) and "Repetir" (repeated clicks); "Uma vez" is not offered, and a stored "Once" for a
  mouse button is treated and normalized as Hold. The wheel keeps Uma vez / Repetir.
  Every change is saved immediately.
- **Botão do controle (v0.4, user request 2026-12-01):** the extra button acts as one or more standard
  controller buttons, chosen as toggle buttons laid out like the controller: A, B, X, Y, LB, RB, LT,
  RT, L3, R3, View, Menu and D-pad ↑ ↓ ← →. Selecting several makes a **combination** that is held
  together while the extra button is held (e.g. R4 = L3 + R3; verified on hardware). At least one
  target is required; until then the binding counts as "Nenhuma". The chip shows the targets joined
  with " + " (e.g. "🎮 L3 + R3"). Trigger mode and "Testar" are hidden for this type; a hint explains
  that the mapping is stored in the controller, works in any game, keeps working with the app closed
  (until another profile is applied) and that this button no longer selects itself on the figure nor
  lights its hotspot (the controller reports the target buttons instead). Each BackBinds profile keeps
  its own mix of PC actions and controller targets; activating a profile applies its controller
  targets automatically — the user never presses the controller's Profile button.
  **v0.7:** while the controller is connected in DirectInput or Bluetooth, "Botão do controle" cannot
  be applied (no vendor channel): the type stays selectable for editing, the editor shows the hint
  "Disponível com o dongle 2.4G no modo XInput ou com o cabo USB" and the stored targets are kept and
  applied the next time the controller connects through the XInput path. No apply, slot check or
  restore runs in those modes (the restore button is disabled with the same hint; the "applying" row
  and its retry link are hidden; the "stored in the controller" hint is replaced by the unavailable
  hint).
- **Controller write feedback:** while applying, the status row shows "Aplicando no controle…"; a
  failure shows a tray notification "Não foi possível aplicar no controle" and the status row keeps
  "Controle não atualizado — tentar de novo" (a link that retries). Applying is postponed while the
  official 8BitDo software is running (its banner explains it) and while the controller is not
  connected; it runs as soon as possible after that.
- **Settings → Controle:** "Restaurar configuração original do controle" (confirmation) writes back the
  backup taken before BackBinds first wrote to the controller, verifies it and reports the result;
  shows when the backup was taken. Disabled when no backup exists. One line explains that the official
  app's Reset is the last resort.
- **Shortcut capture:** modal dialog "Pressione a combinação agora…"; shows the combination live;
  records on the first key released; **any keys combine** (user request 2026-12-08: B + C, F11 + F12,
  Ctrl + K + C — not only modifiers plus one key): modifiers first (Ctrl, Shift, Alt, Win), then every
  other key in the order it was pressed; the hint line gives these examples; **Esc always cancels**
  (also "Cancelar"); "Usar Esc" records Esc together with the keys being held; modifier-only combos
  allowed; no countdown. The combination ends at the first release (releasing Ctrl first in Ctrl + K + C
  records Ctrl + K); in the fallback without the hook, Print Screen is added like any other key. The
  rules are `Core/ShortcutRecorder` (offline: `tools/ShortcutRecorderCheck`). While open, keys are
  captured system-wide so Win, Win+Tab, Alt+Tab etc. are recorded instead of executed (Ctrl+Alt+Del and
  Win+L cannot be captured). While the capture window is not focused, capturing pauses (keys are not
  swallowed and the partial combination is cleared); it resumes when the window is focused again.
  Selecting "Atalho de teclado" with nothing recorded opens the capture automatically.
- **Administrator mode (opt-in):** Windows blocks simulated input to elevated windows (UIPI). With
  "Executar como administrador" on, the app relaunches itself through UAC. Declining when switching it
  on reverts the setting; declining at a later start keeps that session normal, leaves the setting on
  and asks again at the next start (the settings panel shows the state). Offered only to Windows
  administrator accounts (a standard user would elevate as another account with another profile).
  Autostart uses an elevated logon task (no UAC prompt at sign-in) **only for a folder install inside
  Program Files** (exe and native WPF libraries side by side, writable by administrators only) — what
  the installer (§4 Release, user request 2026-12-07) produces. The
  single-file release extracts native libraries to the user's temp folder and a user folder is
  writable by any normal program, so a silent elevated start would let such a program run code as
  administrator; in those cases the Run entry is used and the app asks for UAC when it starts, with a
  notice in the settings. **Residual risk (needs the user's explicit acceptance):** administrator
  mode — with or without the logon task — lets any program already running as the same user get code
  run as administrator, without a separate UAC prompt of its own: (a) by editing `config.json`, whose
  "Abrir programa / comando" entries the elevated instance runs on the next button press; (b) through
  the user's environment (`HKCU\Environment`), inherited by the logon task and by every UAC-consented
  relaunch — e.g. the .NET profiler variables (`CORECLR_ENABLE_PROFILING` / `CORECLR_PROFILER_PATH`);
  `DOTNET_STARTUP_HOOKS` is disabled in the build (`StartupHookSupport=false`); (c) for the
  single-file release, through the native libraries it extracts to the user's temp folder. With the
  logon task this happens at sign-in with no prompt at all. In other words, administrator mode makes
  the app a bridge from the user's normal programs to administrator rights; it is off by default.
  **User decision (2026-12-01): keep the mode opt-in and harden it** — while elevated, "Abrir
  programa / comando" always starts as the normal user (closes the code-execution part of route (a);
  keyboard, text and mouse actions edited into `config.json` can still type into elevated windows when
  the user presses a button, which is inherent to the mode); routes (b) and (c) remain after each
  UAC-consented start until a signed `uiAccess` build replaces the mode (see recorded
  future improvements; the free open-source signing route needs a public repository and an external
  application). Turning the mode off takes effect on the next start.
- **Support link:** a "Sobre" section in the settings only (user request 2026-12-01: removed from the
  home footer) (version, one line, "Apoiar no Buy Me a Coffee") open
  `https://buymeacoffee.com/dsgio` in the default browser through the ordinary Run path (de-elevated
  in administrator mode). Requested by the user 2026-12-01.
- **Profile selector keyboard:** arrow keys on the closed selector open its list instead of switching
  the profile on every key press.
- **Testar:** media and run actions fire immediately; keyboard, text and mouse fire after a 3-second
  countdown so the user can focus the target window.
- **Feedback:** the hotspot fills while pressed and flashes briefly when an action runs.
- **Language (localisation, user decision 2026-12-01):** the UI is available in **Português (Brasil)**,
  **English** and **Español**. Settings → "Idioma" (first section): "Seguir o Windows" (default) ·
  Português (Brasil) · English · Español. "Seguir o Windows" uses `CultureInfo.CurrentUICulture`:
  `pt*` → Portuguese, `es*` → Spanish, `en*` and anything else → English. Changing the setting saves it
  and asks to restart ("Reiniciar agora" / "Depois", in the newly chosen language); "Reiniciar agora"
  restarts the app keeping its elevation (and the window open). Everything the user sees is localised:
  XAML text, tooltips, accessible names, dialogs and confirmations, tray menu, tooltip and
  notifications, status texts, action/target/key/media/mouse names, error messages, and dates/numbers
  formatted with the UI culture. Not localised: the log file, config values, executable names. The
  default profile is stored as "Padrão" (unchanged config contract) but **displayed** as "Padrão" /
  "Default" / "Predeterminado"; those three display names are reserved for it (creating or renaming
  another profile to any of them is refused, ignoring case; a profile that already had one of those
  names before v0.6 is not renamed). Missing translations fall back to Portuguese, never to a key name.
  When the chosen setting resolves to the language already running, it is saved without a prompt;
  "Depois" leaves a note in Settings until the restart; an import that changes the language says so in
  its success message (no prompt). All confirmations use the app's own themed dialog
  (`UI/ConfirmationDialog`, localised buttons, the safe choice is the default and Esc cancels) instead
  of the system MessageBox, whose buttons follow the Windows language. The restart prompt's default is
  "Depois"; it is not offered during a controller restore or a combination recording, nor when the
  setting could not be saved (read-only fallback → a warning instead). Recorded key names other than
  the app's own special cases come from Windows (`GetKeyNameText`) in the keyboard layout's language. Dates and numbers follow the
  user's regional format when it is the same language, else pt-BR / en-US / es-419.

## 3. Technical architecture

- **Stack:** C# / .NET 10, WPF (Fluent `ThemeMode` Light/Dark set at runtime), WinForms `NotifyIcon`
  for the tray and its notifications.
  No NuGet dependencies. Target `net10.0-windows`, x64.
- **Device layer (`src/UltimateBackBinds/Device`)** — two input paths, one active at a time: the
  **vendor path** below (XInput via dongle or cable) is preferred; the **game-pad report path**
  (v0.7) is used only while no vendor interface is present.
  - Locate the HID interface with VID `0x2DC8`, usage page `0xFF7A`, 64-byte input and output reports.
  - Open read/write, shared, **overlapped**; every write and read is bounded by a 250 ms timeout.
  - Identify with `81 04 00 01`; then poll `81 04 03 00 23 01` every ~8 ms (1 ms timer resolution).
  - Accept only replies matching `02 04 04 00 <cmd lo> <cmd hi>`; button mask = u32 LE at byte 18.
  - Extra-button bits: PR `0x02000000`, PL `0x04000000`, L4 `0x00200000`, R4 `0x40000000`.
  - 25 consecutive misses → state NoResponse and mask reset to 0; >600 → reopen. I/O errors → close,
    publish mask 0, rescan every ~1–1.5 s.
  - Never send `81 05 …` or `81 04 21 …` (they stall the write); do not send unknown commands without
    a timeout.
  - LT/RT (v0.7 fix, probe 2026-12-02): the readKeys reply never sets the `0x4000`/`0x8000` bits; the
    app derives them from the analog triggers in the same reply (RT = byte 26, LT = byte 27, 0..255):
    pressed at ≥ 0x80, released below 0x60 (hysteresis), so combinations with LT/RT can be recorded.
  - Sticks (v0.8, probe 2026-12-07): reply bytes 22 LX, 23 LY, 24 RX, 25 RY (u8, centre ≈ 0x80/0x7F,
    X grows to the right, Y grows downward).
- **Game-pad report path (`Device`, v0.7)** — evidence `research/dongle-protocol.md` (probe 2026-12-02).
  - Locate HID interfaces of the controller in DirectInput/Bluetooth: device path containing
    `vid_2dc8&pid_6012` (dongle) or `2dc8_pid&6012` (Bluetooth LE HID-over-GATT path
    `{00001812-…}_dev_vid&<src>2dc8_pid&6012…`), usage page 0x01 usage 0x05, input report length 34.
  - Open **read-only** (GENERIC_READ), shared, overlapped; reads bounded by a 250 ms timeout. **Nothing
    is ever written to this interface** (no output or feature reports, no vendor commands).
  - Accept only input reports with report id `0x01` and length ≥ 15; ignore bytes 14+ (battery,
    motion). Decode to the same readKeys mask the engine uses: `data[8]` A 0x01→0x2000, B 0x02→0x1000,
    PR 0x04→0x02000000, X 0x08→0x10, Y 0x10→0x20, PL 0x20→0x04000000, LB 0x40→0x400, RB 0x80→0x800;
    `data[9]` LT 0x01→0x4000, RT 0x02→0x8000, View 0x04→0x8, Menu 0x08→0x1, Home 0x10→0x20000,
    L3 0x20→0x2, R3 0x40→0x4; `data[10]` L4 0x01→0x00200000, R4 0x02→0x40000000; hat `data[1]`
    (0 ↑, 1 ↑→, 2 →, 3 ↓→, 4 ↓, 5 ↓←, 6 ←, 7 ↑←, other = centred) → ↑ 0x200, ↓ 0x100, ← 0x80, → 0x40.
  - Reports usually stream with the motion data (~60–130/s); the mask is published only when it
    changes. No report for 1 s → not in use / lost (close, mask 0, rescan; when several candidate paths
    exist, try the others before the ones that just went silent or failed, until each has had a turn).
    Exception — a connected **Bluetooth** controller: **silence is not a loss** (its reports were seen to
    pause while it was on, app log 2026-12-06): the session stays connected, held input is released
    (mask 0) after 5 s of silence and restored by the next report, and while silent the app checks every
    ~1–1.5 s that the interface is still in the device list (presence only, no open) — gone → lost. A
    switched-off Bluetooth controller fails the read about 1.5 s after its last report and its interface
    leaves the list (Bluetooth probe 2026-12-06). DirectInput through the dongle keeps the 1 s rule
    (power-off there not probed). I/O errors or a gone interface → close, mask 0, rescan every ~1–1.5 s,
    the same as the vendor path. While this path is active the app keeps checking for a
    vendor interface every ~1–1.5 s and switches to it when one appears (mask 0 published first).
  - Sticks (v0.8, probe 2026-12-07): report bytes 2 LX, 3 LY, 4 RX, 5 RY (u8, centre 0x7F, X grows to
    the right, Y grows downward); the rest of bytes 6+ stays ignored.
  - Connection info: model "8BitDo Ultimate 2 Wireless" (same name as the vendor path), mode DirectInput (dongle path) or Bluetooth (BLE
    path), no firmware version.
- **Mouse mode (`Core`, v0.8)** — evidence `research/dongle-protocol.md` ("Analog sticks").
  - *Input:* the device layer keeps a thread-safe snapshot of the four stick bytes from whichever path
    is active, updated with every accepted reply/report, and resets it to centre whenever it publishes
    mask 0 for a loss, no-response, path switch or the Bluetooth 5 s silence; on the vendor path also
    after every poll without a reply and while a controller config operation pauses polling. The
    snapshot carries the time of its last update; the mouse mode treats a snapshot older than 250 ms as
    centred (review 2026-12-07: over Bluetooth a link drop is only declared after 1.5–5 s), so a tilted
    stick never keeps moving the pointer on stale data — the mask, held input and connection rules are
    not affected by this. Normalized axis =
    (v − 127.5) / 127.5 clamped to [−1, 1] (Y positive = down, the screen direction). No new command,
    no write; the vendor poll and the game-pad reads are unchanged.
  - *Loop:* while mouse mode is active (§2), a dedicated background thread ticks every ~8 ms and reads
    the latest snapshot; while inactive it waits (no busy loop). Per stick: radial dead zone 0.15
    (magnitude m = min(1, |v|); m ≤ 0.15 → 0; else m' = (m − 0.15) / 0.85) and quadratic response: output
    = direction × m'².
  - *Pointer:* velocity = output × (300 + 250 · (level − 1)) px/s for "Velocidade do ponteiro" level
    1–10; fractional pixels accumulate per axis and the whole part is sent as one relative
    `MOUSEEVENTF_MOVE` per tick (Windows pointer speed and "Enhance pointer precision" still apply).
  - *Scroll (the other stick):* rate = output × (2 + 2 · (level − 1)) notches/s for "Velocidade da
    rolagem" 1–10, accumulated in wheel units (120 per notch); stick up → wheel up (positive
    `MOUSEEVENTF_WHEEL`), stick right → positive `MOUSEEVENTF_HWHEEL`; an amount is sent when the
    accumulator reaches ±30 units (the remainder is kept). Accumulators are cleared when the stick
    returns to the dead zone and when mouse mode stops.
  - *Clicks:* edges of A (`0x2000`) and B (`0x1000`) in the published mask → left/right button down on
    press and up on release; the click bit of the scroll stick (R3 `0x4` with the pointer on the left
    stick, L3 `0x2` with it on the right; same bits on both device paths) → middle button, likewise.
    Switching the pointer stick while the middle button is held releases it once. Clicks are tracked by the mouse mode itself (not by the bindings and not suppressed
    while our window is focused). Whenever mouse mode stops (profile switch to a profile without it,
    pause, disconnect, combination recording, setting turned off, exit) it releases any button it holds
    and stops moving; after exit no input is sent. The combination detector and the bindings see the
    same mask as before.
  - Simulated input follows the same UIPI rule as the other actions (elevated windows need
    administrator mode).
- **Controller remap (`Device/ControllerConfig*`, v0.4)** — protocol and hardware evidence in
  `research/dongle-protocol.md` ("Config / macro write path", test 2026-12-01).
  - Commands (only these): config read cmd 2 and config write cmd 1
    (`81 04 | cmd u16 | 00 00 | len u16 | CRC-16/MODBUS(data) u16 | total 0x638 u32 | offset u32 | data`,
    len ≤ 45, read data area filled with 0xCC as the official app does), commit `81 04 06 00 23 01`
    (ack cmd 6, wait ≤ 3 s), Reportstate `81 04 07 00 <0|1> 00` before/after a write. Replies are
    matched by cmd; stray replies (e.g. Reportstate's) are skipped. Never cmd 0x14, macros (0x102–0x104)
    or any other write.
  - All config I/O runs on the device thread between `readKeys` polls (polling pauses meanwhile; the
    mask is not updated during an apply, held actions are released first).
  - Layout used: `flag[3]` @0 (enabled = `0x20200911`), `cur_slot` u16 @18 (0–2 custom profile, 3 =
    controller default profile, not writable), `map_key[s]` @0xE0 + 0x5C·s = u32 flag + `key[22]` u32.
    Extras: `key[18]` PR, `key[19]` PL, `key[20]` L4, `key[21]` R4; 0 = unmapped (BackBinds sees the
    button). Target codes (Xbox naming, OR'ed for a combination): A 0x2000, B 0x1000, X 0x10, Y 0x20,
    LB 0x400, RB 0x800, LT 0x4000, RT 0x8000, L3 0x2, R3 0x4, View 0x8, Menu 0x1, ↑ 0x200, ↓ 0x100,
    ← 0x80, → 0x40. `crc_value` @12 is never touched (the official app does not maintain it either).
  - **Desired state** of the active profile = for each extra, the OR of its targets, or 0.
  - **Recognised-layout gate (user decision 2026-12-02; other firmware versions may differ):** a full
    config read is used for an apply only if it matches the known layout — length `0x638`;
    `cur_slot` 0–3; each `flag[s]` and `map_key[s].flag` (s = 0–2) is `0`, `0xFFFFFFFF` (erased) or
    `0x20200911`; a slot whose `map_key` flag is `0xFFFFFFFF` has all 22 keys `0xFFFFFFFF` and its
    `flag[s]` is not `0x20200911` (an enabled slot over an erased map is rejected — review 2026-12-02:
    writing extras into it would leave a state the gate itself refuses later); every other
    slot's 22 keys are `0` or an OR of known target codes (A 0x2000, B 0x1000, X 0x10, Y 0x20, LB 0x400,
    RB 0x800, LT 0x4000, RT 0x8000, L3 0x2, R3 0x4, View 0x8, Menu 0x1, Share 0x10000, Home 0x20000,
    ↑ 0x200, ↓ 0x100, ← 0x80, → 0x40). Otherwise **nothing is written and no backup is saved**: the
    apply stops for the session (no retries; until the app restarts), the log records the first
    mismatching offset, and — only when the apply would have written something (the desired state has a
    target, or BackBinds owns the extras because the backup exists) — the status row and a notification say "Botão do controle" cannot be used with this controller's memory format
    (different firmware or official-app settings BackBinds does not know; suggest updating with the
    official app); PC actions keep working. A restore requires both the current read and the backup to
    pass the gate. The original config in `evidence/controller-config/2026-12-01-original.bin` passes.
  - **Apply** (on app start, controller connect, profile switch, binding change and retry):
    1. Read the full 1592-byte config; on failure stop (nothing written).
    2. If `%APPDATA%\UltimateBackBinds\controller-backup.bin` does not exist and the plan has
       patches, save this read there (atomic write, plus its `.sha256` sidecar) **right before the
       first write**; it is never overwritten automatically.
    3. Slot: if `cur_slot` is 0–2 and its flag is enabled, use it and write only its `key[18..21]`
       (16 bytes). Otherwise, only if the desired state has a non-zero entry, enable slot 0: write
       `flag[0]`, `map_key[0].flag` = `0x20200911`, `map_key[0].key[0..17]` = the identity table
       (A 0x2000, B 0x1000, X 0x10, Y 0x20, LB 0x400, RB 0x800, LT 0x4000, RT 0x8000, L3 0x2, R3 0x4,
       View 0x8, Menu 0x1, Share 0x10000, Home 0x20000, ↑ 0x200, ↓ 0x100, ← 0x80, → 0x40 — the official
       app's Reset leaves A↔B and X↔Y swapped, verified on hardware), its extras, and `cur_slot` = 0
       (activates the profile without the Profile button; verified). All-zero desired state on the
       controller default profile → nothing to write.
    4. Skip every write whose bytes already match the read (no flash wear on repeated applies).
    5. Reportstate(0), cmd 1 chunks (ack each, ≤ 3 tries), commit, Reportstate(1); then read the
       written ranges back and compare. Mismatch or missing ack → one full retry, then failure
       (logged with offsets, user notified); the backup stays untouched.
  - The active `cur_slot` is re-read every ~5 s while connected (20-byte read); a change (Profile
    button pressed on the controller) triggers an apply to the new slot.
  - **Restore:** read the config, write every range that differs from `controller-backup.bin`
    (≤ 45-byte chunks), commit, read back and require byte-for-byte equality. After a restore the
    app does not apply controller targets again until the next profile switch, binding change or
    retry (so the restored state can be checked).
  - Applies run one at a time; a newer request supersedes a queued one. Not while the official app
    runs. Releasing held actions, pause and exit do not change the controller.
  - BackBinds owns the four extras of the slot it uses **once it has written to the controller**
    (i.e. `controller-backup.bin` exists): from then on a profile without controller targets writes
    them back to 0 (also clearing extras remaps made earlier with the official app; the backup keeps
    them). Before that (no backup yet), an all-zero desired state never writes, so upgrading users who
    never chose "Botão do controle" keep their controller untouched (review decision 2026-12-01).
  - Robustness (review 2026-12-01): held actions are released before the first read of an apply or
    restore; a read pass that hits any timeout is discarded and restarted (a late reply can never be
    taken for another chunk), each read reply must report length ≤ requested and each write ack
    length = bytes written (verified on hardware); if an attempt sent any chunk, a commit is always
    sent before success is reported; exit requests are honoured between patches (no commit after a
    stop request; Reportstate(1) still sent) and no new attempt starts after stop; the controller
    disappearing mid-apply keeps the apply pending (no failure notice) — but 3 consecutive device
    faults during applies are reported as a failure (notice + retry link); closing the official app
    queues an apply. `IsApplyWritable` is checked against the plan's slot (enabling: `flag[0]`,
    `map_key[0]`, `cur_slot`; otherwise only that slot's `key[18..21]`). The backup has a SHA-256
    sidecar (`controller-backup.bin.sha256`) verified before a restore; the restore confirmation says
    it also undoes official-app changes made since the backup. If the Profile button moves the controller to its default profile while the active profile
    has targets, the next slot check re-enables and re-activates slot 0 (the user asked not to manage
    controller profiles by hand). A slot counts as enabled by `flag[s]`. The backup is saved only
    when two consecutive full reads match. The post-restore pause lasts for the session only.
  - Restore is the one write allowed outside the apply fields: it writes back whatever ranges differ
    from the backup (cmd 1 only), so the controller returns to its pre-BackBinds state.
- **Engine (`Core/BindingEngine`)**: edge detection per button against the previous mask; trigger modes
  Once / Hold / Repeat (30–5000 ms). Hold sends key-down on press and key-up on release and, for
  keyboard shortcuts, also emulates a keyboard's typematic repeat: the main (last, non-modifier) key
  is re-sent as key-down only after the Windows keyboard delay (`SPI_GETKEYBOARDDELAY`, 250–1000 ms)
  at the Windows repeat rate (`SPI_GETKEYBOARDSPEED`, ~2.5–30/s, minimum 30 ms), because injected keys
  get no auto-repeat. Each press first releases anything left from the same button; Repeat and Hold
  timer callbacks act only for their own press; after `Dispose` (exit) no input is sent; suppression predicate (window focused) and pause; single lock;
  release-all on pause, rebinding, disconnect, profile switch, profile deletion and unbind-all.
  Writes that follow a modal dialog are bound to the profile they started for (unbind-all clears the
  profile named in the confirmation; a recorded shortcut is discarded if the active profile changed
  meanwhile, e.g. from the tray).
  Bindings are read from and written to the active profile. Profile operations (list, activate,
  create, duplicate, rename, delete, clear) save the config and raise `ProfilesChanged` on the calling
  (UI) thread after releasing the lock.
- **Localisation (`UI/Localization`):** plain C# string tables (one per language, same keys) — no
  satellite assemblies or resource generators, so the single-file publish is unchanged; a XAML markup
  extension resolves keys; formatted strings use named or indexed placeholders that must match across
  languages. The language is resolved once at start (before any window or tray text is created).
  `tools/LocalizationCheck` (offline, links only the tables) asserts: every key exists in all three
  languages, no empty value, placeholders identical per key, no unused/duplicate keys where detectable,
  and the three default-profile display names are distinct; it prints ALL PASS and exits 0.
- **Profile switching (`Core/ForegroundWatcher`, `Core/ProfileSwitcher`, v0.5):**
  `SetWinEventHook(EVENT_SYSTEM_FOREGROUND, WINEVENT_OUTOFCONTEXT)` on the UI thread (no polling, no
  hook DLL); the process image name comes from `GetWindowThreadProcessId` +
  `OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION)` + `QueryFullProcessImageName`; failure (protected
  process) = "no match". A 300 ms dispatcher timer debounces changes. `ProfileSwitcher` owns the
  automatic state (`AutoProfileId`, `ReturnProfileId`), calls the engine's normal activation and
  distinguishes automatic from manual switches; the engine raises `ProfilesChanged` with the reason so
  the remembered profile is dropped on any manual switch. The combination detector reads the full
  readKeys mask (all buttons, post-mapping, §3 Device layer) on the device thread: it compares
  `mask == combo` (exact set), starts a 1 s timer, fires once per hold, and hands the switch to the UI
  thread. Button names for the mask: A 0x2000, B 0x1000, X 0x10, Y 0x20, LB 0x400, RB 0x800,
  LT 0x4000, RT 0x8000, L3 0x2, R3 0x4, View 0x8, Menu 0x1, Share 0x10000, Home 0x20000, Up 0x200,
  Down 0x100, Left 0x80, Right 0x40, PR 0x02000000, PL 0x04000000, L4 0x00200000, R4 0x40000000;
  unknown bits are ignored when recording. Nothing is sent to the dongle beyond the existing readKeys
  poll.
- **Output (`Core/InputSender`, `Launcher`)**: `SendInput`; regular keys as scan codes, media/volume
  keys as virtual keys, text as Unicode (newline → Enter); mouse buttons, X buttons and wheel. The
  extended (E0) flag comes from `MapVirtualKey(MAPVK_VK_TO_VSC_EX)` **plus an explicit list** —
  arrows, Home, End, Page Up/Down, Insert, Delete, Windows/Applications, Numpad Divide, Num Lock,
  right Ctrl/Alt — because Windows does not report E0 for keys that share a scan code with the
  numeric keypad (otherwise Left would be sent and shown as Num 4). Key names use the keyboard
  layout, with Portuguese names for the arrows and Page Up/Down. Run: `ShellExecute` with arguments;
  on `Win32Exception` fall back to hidden `cmd.exe /c`. **While elevated** (process token elevated, or
  its state unreadable — fail closed — and a split UAC token exists), Run goes through
  `Core/UnelevatedLauncher` instead: duplicate the desktop shell's (explorer's) token, refuse if that
  token is itself elevated, and start a short-lived copy of this executable with
  `CreateProcessWithTokenW` (user's profile environment and folder) and the arguments
  `--launch <command> <arguments>` (each Base64 UTF-8, `-` = empty). That copy handles the request
  before the single-instance check, runs the ordinary Run path as the user and exits; it refuses if
  it is itself elevated (no relaunch loop) and ignores malformed requests. `CreateProcessWithTokenW` limits the command line to 1024 characters, so very long commands/arguments (roughly 650+ characters) are refused in administrator mode with the usual notice. With UAC off or the
  built-in Administrator account (token type "default") there is no lower identity and the ordinary
  path is used. If de-elevation fails the command is **not** run (fail closed); every failed Run (any
  mode) logs and shows a tray notification, at most one per 10 s. The Pause key is sent as a virtual
  key (its E1 scan sequence cannot be sent as one scan code); media keys inside a chord and Print
  Screen have explicit Portuguese names.
- **Theme (`UI/ThemeManager`, `UI/Themes/{Dark,Light}.xaml`):** our palette dictionary is swapped
  together with the Fluent `ThemeMode`; all colours are referenced with `DynamicResource` /
  `SetResourceReference`. "System" reads `HKCU\...\Themes\Personalize\AppsUseLightTheme` and
  re-applies on `SystemEvents.UserPreferenceChanged`.
- **Shortcut capture (`UI/KeyboardCaptureHook`):** `WH_KEYBOARD_LL`, installed only while the capture
  dialog is open, on the UI thread. It swallows non-injected key events; a key-up is swallowed only if
  its key-down was, keys already held when it starts pass through, and the callback never throws.
  Installed when the dialog is activated, removed on record, cancel, close or loss of focus, and
  installed again (with a fresh snapshot of held keys) when the dialog is focused again; key events
  queued before a pause are discarded. Bindings are suppressed only while the capture is actively
  listening. If the hook cannot be installed, the dialog falls back to WPF key events.
- **Official software (`Core/OfficialSoftware`):** process-name prefix `8BitDo`, polled every 3 s by
  `App`. The official executable is `8BitDo Ultimate Software V2.exe` (manifest `asInvoker`).
- **Elevation (`Core/Elevation`):** `IsElevated` from the process token; relaunch with the `runas` verb
  and `--replace`, which makes the new instance wait up to 20 s for the old one to release the
  single-instance mutex. ERROR_CANCELLED (1223) means UAC was declined. .NET startup hooks are disabled
  in the build (`StartupHookSupport=false`) so `DOTNET_STARTUP_HOOKS` cannot inject code.
- **Persistence:** `%APPDATA%\UltimateBackBinds\config.json` (enum names as strings; atomic write);
  log `%APPDATA%\UltimateBackBinds\log.txt` (rotated at 512 KB). Autostart (`Core/Autostart`): normal
  mode uses `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` value `UltimateBackBinds` =
  `"<exe>" --minimized`; administrator mode (created only while elevated and for a folder install in
  Program Files) uses the Task Scheduler task `UltimateBackBinds-<user SID>` (logon trigger and
  principal = current user, `HighestAvailable`, no time limit), registered **in memory through the Task
  Scheduler COM API** (`Schedule.Service` → `RegisterTask` with the XML as a string, late bound, no
  extra dependency). No file is involved: the 0.8.1 review found that a temp XML file handed to
  `schtasks /XML` could be swapped through a symbolic link before schtasks reopened it. Query and
  delete use `schtasks` (off the UI thread, 10 s limit). Only one mechanism is active at a time: if
  the task cannot be removed (not elevated) it is kept, the Run entry is removed and the user is told
  (settings message or tray notification). A silent second instance
  (`--minimized`) does not pop up the running instance's window.
- **Config safety:** a transient read error (I/O, access) is retried; if the file still cannot be
  read, the session runs on defaults **without ever saving** over it and a tray notification says so.
  Only a JSON parse error starts fresh, after a timestamped `config.json.bad-<date>` copy. Every save
  keeps the previous version as `config.json.bak`; if `config.json` is missing but a valid `.tmp` or
  `.bak` exists (interrupted save), it is restored. Each binding change is logged by button and action type (never the typed text).
- **Updates (`Core/UpdateRules` pure, `Core/UpdateChecker`; 0.8.2):** the only network access.
  Check: `GET https://api.github.com/repos/dellasaviagio/ultimate-backbinds/releases/latest` over HTTPS
  with `User-Agent: UltimateBackBinds/<version>` and no token, cookie, identifier or query string; ~30 s
  after start and every 24 h while `CheckForUpdates` is on, or on demand; 15 s timeout; failures are
  logged and silent except on demand; the API request follows no redirect. A release counts only if
  `draft` and `prerelease` are present and false and its tag
  (`v<major>.<minor>.<patch>`) is numerically greater than the running version. One-click needs the
  assets `UltimateBackBinds-Setup-<version>.exe` and `SHA256SUMS.txt` with download URLs under
  `https://github.com/dellasaviagio/ultimate-backbinds/releases/download/` ending in `/<asset name>`
  (no query or fragment), a listed installer size ≤ 300 MB and a `SHA256SUMS.txt` with no malformed or
  conflicting line (otherwise page only); download redirects are followed
  manually (max 5), HTTPS only, hosts `github.com`, `objects.githubusercontent.com`,
  `release-assets.githubusercontent.com`; size caps 64 KB (sums) and 300 MB (installer), 5 min timeout.
  Installed copy = the running exe is in `%ProgramFiles%\Ultimate BackBinds\` (otherwise only the
  release page under `https://github.com/dellasaviagio/ultimate-backbinds/releases/` is offered, opened
  through the Run path, de-elevated in administrator mode; the part after the prefix may only contain
  `[A-Za-z0-9._~/-]`, so the cmd fallback of the Run path can never see shell characters). Where the
  installer is saved depends on elevation (review 2026-12-10, finding B1/M1): **elevated** (administrator
  mode) → a new random folder under `<install dir>\updates\` in Program Files (writable by
  administrators only, so no user-level process can plant links or swap files; the uninstaller deletes
  `{app}\updates`), and `%LOCALAPPDATA%` is never touched; **not elevated** → a new random folder under
  `%LOCALAPPDATA%\UltimateBackBinds\updates\` (cleaned at start and after an attempt). The file is
  reopened with read-only sharing; its final path (`GetFinalPathNameByHandle`) must equal the expected
  path and neither it nor any folder from the updates root down may be a reparse point; the handle stays
  open while the SHA-256 is compared with the `SHA256SUMS.txt` line (one leading UTF-8 BOM ignored) and
  while the installer starts. Any mismatch deletes it and runs nothing. It is started with `/SILENT
  /SUPPRESSMSGBOXES /NORESTART` and **without** `runas` (finding M2): not elevated, Inno Setup raises its
  own UAC prompt and reopens the app as the original, unelevated user; elevated, it starts without a
  prompt and the app reopens elevated, as administrator mode wants. The app watches the installer
  process: if it exits while the app is still running (UAC declined, setup cancelled or failed), the
  banner says the installer closed without updating and offers "Atualizar" and the release page again.
  Residual risks: the hash file comes from the same release, so it proves integrity, not authorship (no
  code signing yet); not elevated, a same-user process could swap the file before Inno Setup reads it,
  but that crosses no privilege boundary (the UAC prompt shows the file actually run); once the
  installer closes the app, the held handle is released and Inno Setup relies on its own internal
  checksums; when `%LOCALAPPDATA%` is reached through a junction or symbolic link (moved AppData), the
  final-path check always fails, so one-click is refused ("Falha na verificação do download") and only
  the release page works (fails safe).
- **Process model:** single instance (`Core/SingleInstance`: named mutex `UltimateBackBinds.SingleInstance`
  and auto-reset event `UltimateBackBinds.ShowWindow`, created with the explicit security descriptor
  `D:(A;;GA;;;AU)(A;;GA;;;SY)S:(ML;;NW;;;ME)` so normal and elevated instances can reach each other;
  falls back to the default descriptor), plus the auto-reset event `UltimateBackBinds.Exit` (same
  descriptor; installer use, v0.8.1): when signalled the running instance exits through its normal
  exit path (held input released, a controller write finishes first). Command-line switches handled
  before the single-instance check, without any window: `--exit` **opens** (never creates) the mutex
  and the event, signals it and waits up to 15 s for the instance to go away (exit code 0, or 1 if it
  is still running or has no exit signal); `--remove-autostart` removes the current user's Run entry
  and every account's `UltimateBackBinds-*` logon task (the uninstaller is elevated) **only when their
  program path equals this executable** (exact path comparison; a portable copy elsewhere keeps its
  own) and exits. Residual risk (accepted, review 2026-12-07): any process in the session can signal
  the exit event and close the app, elevated or not — a nuisance only, through the normal exit path. Device polling on a dedicated background thread; UI
  updates marshalled through the WPF dispatcher.

### Configuration schema

```json
{
  "Profiles": [
    {
      "Id": "32 hex characters",
      "Name": "Padrão",
      "IsDefault": true,
      "Programs": [],
      "MouseMode": { "Enabled": false, "PointerStick": "Left | Right", "PointerSpeed": 5, "ScrollSpeed": 5 },
      "Bindings": {
        "L4": {
      "Type": "KeyChord | Media | Text | Mouse | Run | Controller | None",
      "Keys": [17, 16, 77],
      "Controller": ["L3", "R3"],
      "Media": "PlayPause | Next | Previous | Stop | VolumeUp | VolumeDown | Mute",
      "Text": "",
      "Mouse": "Left | Right | Middle | Back | Forward | WheelUp | WheelDown",
      "Command": "", "Arguments": "",
      "Mode": "Once | Hold | Repeat",
      "RepeatIntervalMs": 100
        }
      }
    }
  ],
  "ActiveProfileId": "id of one profile",
  "AutoReturnProfileId": null,
  "AutoSwitchByProgram": true,
  "ProfileSwitchCombo": 0,
  "NotifyProfileSwitch": true,
  "MuteNotifications": false,
  "Language": "System | pt | en | es",
  "CloseToTray": true,
  "Theme": "System | Light | Dark",
  "NotifyConnection": true,
  "RunElevated": false,
  "CheckForUpdates": true
}
```
Settings added in v0.2/v0.3 are optional; missing values take the defaults (`true`, `System`, `true`,
`false`). v0.5 fields are optional too: `Programs` (per profile; executable file names, e.g.
`"game.exe"`; normalized to trimmed file names without path, max 260 characters, empty/duplicate
entries dropped, a name kept only in the first profile that lists it, always empty for "Padrão"),
`AutoSwitchByProgram` (default `true`), `ProfileSwitchCombo` (u32 readKeys mask, `0` = off; masks with
fewer than 2 known button bits are treated as `0`), `NotifyProfileSwitch` (default `true`),
`MuteNotifications` (default `false`; carried by config import), `CheckForUpdates` (0.8.2, default
`true`; missing → `true`; machine-local, not carried by config import) and
`Language` (default `"System"`; unknown values → `"System"`; carried by config import) and
`AutoReturnProfileId` — set while an automatic profile is active (the profile to go back to). An
automatic activation is never the saved starting point: at start, a non-null `AutoReturnProfileId`
becomes `ActiveProfileId` again ("Padrão" if that profile no longer exists, as at runtime) and the
field is cleared; deleting the remembered profile while another one is automatic makes "Padrão" the
profile to return to; the foreground is then
evaluated normally. v0.4 ignores these fields. Loading normalizes the file: a v0.1–v0.2 top-level `"Bindings"` object (no `Profiles`) becomes
the profile "Padrão" and is never written again; missing/duplicate ids get new ids, blank names
become "Perfil", names are cut to 40 characters, exactly one profile is the default (the flagged one,
else one named "Padrão"; if neither exists a new empty "Padrão" is added — a user's profile is never
renamed to become the default) and it is always named "Padrão" (another profile using that name
becomes the next free "Padrão N"; every such rename is logged), an unknown `ActiveProfileId` points to the first
profile of the file (never to a newly added empty "Padrão"), and null bindings / null `Keys`, `Text`, `Command`, `Arguments` are repaired. A migrated
pre-profile file is copied once to `config.json.v02.bak` and the migrated config is saved immediately
(stable profile id). Every save keeps the previous version as `config.json.bak` (one generation).
An import keeps the replaced file as `config.json.pre-import-<timestamp>.bak` (never overwritten);
copying it over `config.json` undoes the import.
**Rollback to v0.2:** v0.2 does not understand profiles and would start empty; copy
`config.json.v02.bak` over `config.json` before running v0.2.
`Keys` are virtual-key codes, modifiers first in the order Ctrl (0x11), Shift (0x10), Alt (0x12), Win (0x5B),
then the other keys in press order (since 0.8.2 any number of them; earlier versions send such a list
as it is). Keys are pressed in list order and released in reverse.
`MouseMode` (v0.8, optional per profile): missing or null → off with the defaults (Left, 5, 5); speeds
are clamped to 1–10 and an unknown stick name becomes `Left`; copied by "Duplicar". Earlier versions
ignore the unknown member (System.Text.Json default) and drop it if they save.
`Controller` (v0.4, optional) lists target names `A B X Y LB RB LT RT L3 R3 View Menu Up Down Left
Right`; unknown names are dropped on load and an empty list behaves as "None". v0.3 cannot parse the
`Controller` type (it would start fresh after its `.bad` copy), so the first v0.4 start copies the
existing file once to `config.json.v03.bak`. **Rollback to v0.3:** copy `config.json.v03.bak` over
`config.json`, and use "Restaurar configuração original do controle" first if the controller should
lose the v0.4 remaps.

## 4. Implementation guide

- **Layout:** `src/UltimateBackBinds/{Core,Device,UI}`, diagnostics in `tools/`, release script in
  `scripts/publish.ps1`, solution `UltimateBackBinds.slnx` at the project root.
- **Build:** `dotnet build UltimateBackBinds.slnx -c Release` must produce 0 warnings and 0 errors.
- **Release:** `scripts/publish.ps1` (version from the csproj) → (1) portable: self-contained
  single-file `dist/win-x64/UltimateBackBinds.exe` and `dist/UltimateBackBinds-win-x64.zip`; (2) the
  folder build `dist/win-x64-installer-files/` (single-file exe with the native WPF libraries beside it,
  `IncludeNativeLibrariesForSelfExtract=false`); (3) when Inno Setup 6 is installed (build tool only,
  `winget install JRSoftware.InnoSetup`), the installer `dist/UltimateBackBinds-Setup-<version>.exe`
  from `installer/UltimateBackBinds.iss`; (4) `dist/SHA256SUMS.txt` (sha256sum format, LF: the
  Setup exe and the zip), uploaded with them to every GitHub release (the in-app update needs it).
  Every build carries `LICENSE` and
  `THIRD-PARTY-NOTICES.md` (the zip, the portable folder and the installed folder).
  `dist/`, `bin/`, `obj/` are never committed.
- **License (user decision 2026-12-07):** MIT, "Copyright (c) 2026 dellasaviagio" (`LICENSE`).
  `THIRD-PARTY-NOTICES.md` carries the MIT notice of the embedded .NET / WPF runtime and the
  not-affiliated-with-8BitDo notice. A new runtime dependency must add its notice there.
- **Installer (user request 2026-12-07):** per-machine install (UAC once) into
  `Program Files\Ultimate BackBinds` (no folder page: the installer exists for that
  administrators-only location; a folder forced with `/DIR` outside Program Files gets no logon task
  and the app keeps asking for UAC in administrator mode), x64, Windows 10+, wizard in Português (Brasil) / English /
  Español, Start menu shortcut, optional desktop shortcut, "Launch" at the end (as the original user),
  uninstall entry (name, version, icon). Before installing, and after the uninstall is confirmed, it
  closes a running copy in its session through `UltimateBackBinds.Exit` and waits up to 15 s (only then
  ends the process, in that session only); a running copy without the exit signal (portable ≤ 0.8.0)
  does not use the installed files and is left alone. A silent upgrade reopens the app (`--minimized`,
  as the original user) when it had closed it. Uninstall runs `UltimateBackBinds.exe
  --remove-autostart` only when the installed exe is in Program Files (otherwise the [Code] section
  removes a Run entry for that exe itself, so no binary from a user-writable folder runs elevated),
  removes the program files and shortcuts and **keeps `%APPDATA%\UltimateBackBinds`** (settings, log,
  controller backup). The installer is not signed (SmartScreen warns, as for the portable exe).
- **Installer validation (2026-12-07, elevated shell, this PC):** silent install → files in Program
  Files (users read/execute only), Start menu entry, uninstall entry 0.8.1; installed app in
  administrator mode with autostart on → logon task created for the Program Files exe, Run entry
  removed, no UAC notice; `schtasks /Run` of the task → app running as administrator without a prompt;
  silent upgrade over a running app → it exits through the exit signal ("Pedido de encerramento");
  silent uninstall over a running app → exits the same way, task removed, files/shortcut/uninstall entry
  gone, config kept; a Run entry for a portable copy is kept, one for the installed copy is removed.
- **Vendor material:** never commit 8BitDo binaries, PDBs or decompiled source (`.gitignore` enforces
  `*.dll`, `*.pdb`, `decompiled/`). Reverse-engineering helpers live in `tools/reverse-engineering`
  (local only, not published).
- **Public repository (user decisions 2026-12-07):** GitHub `dellasaviagio/ultimate-backbinds`,
  public, containing only the product: `src/`, `tools/` (without `reverse-engineering/`),
  `installer/`, `scripts/`, `docs/specification.md`, `docs/research/`, `docs/images/`, `README.md`
  (English), `README.pt-BR.md`, `LICENSE`, `THIRD-PARTY-NOTICES.md`, `UltimateBackBinds.slnx`,
  `.gitignore`. Agent workflow records, internal docs and `evidence/` stay local (`.gitignore`).
  `ControllerLayoutCheck` and `GamepadReportCheck` report SKIPPED for their evidence-based parts
  when `evidence/` is absent (public checkout); with it present a missing file still fails.
  Releases carry the Setup exe, the portable zip and `SHA256SUMS.txt`, with SHA-256 hashes and
  VirusTotal links in the notes. Release tags are `v<major>.<minor>.<patch>` (the update check
  depends on it).
- **Naming:** user-facing strings come from the localisation tables (Portuguese is the reference
  language); code, comments and identifiers in English; log messages stay in Portuguese.
- **Manual validation (no automated tests yet):** with the controller on (dongle, XInput, extras "N"),
  verify connection status, each button lights its hotspot, and each action type fires in each mode in
  an external window; verify release on pause and on controller power-off while holding; verify the
  not-connected screen and notifications on power-off/on; v0.7: in DirectInput (Home + B) and over
  Bluetooth the status names the mode, each extra lights its hotspot and fires its action, a profile
  combination works, "Botão do controle" shows the unavailable hint and nothing is written to the
  controller; plugging the cable switches to the XInput path; LT alone records as "LT" and RT as "RT"
  in a combination (byte assignment), the eight d-pad directions record correctly in DirectInput, and
  holding L4 > 2 s in Hold mode over Bluetooth stays held in the app (e.g. a held key keeps repeating in Notepad), with the controller still on the desk, and the status does not flicker (a hold over 5 s while reports pause is released by design); switching the controller off over Bluetooth shows "procurando" within ~2 s; record Win+Tab and Alt+Tab without the shell
  reacting; Esc cancels and "Usar Esc" records Esc; administrator mode reaches an elevated window
  (e.g. Task Manager) and its autostart starts without a UAC prompt; light/dark/system themes.
- **UI evidence:** rendered screenshots live in `../evidence/screenshots/`. UI Automation can drive
  the window: the chips ("Configurar R4" ...), "Configurações", "Voltar", "Escolher tema",
  "Tipo de ação" and "Gravar atalho" have automation names; v0.4 adds the target toggles ("Botão A" …,
  "Direcional para cima" …), "Controle não atualizado — tentar de novo" and "Restaurar configuração
  original do controle".
- **Changing the protocol layer:** validate new commands first with `tools/DongleProtocolProbe`,
  record findings in `research/dongle-protocol.md`, and keep the timeout discipline.
- **Controller remap validation (v0.4):** with the controller on the default profile, assign R4 =
  L3 + R3 and PL = A in a profile → the profile LED lights, joy.cpl/XInput shows the targets and L4/PR
  still fire PC actions; switch to a profile without targets → extras report themselves again;
  "Restaurar configuração original" → `DongleProtocolProbe 1 config` matches the backup byte for
  byte. The config layout encoder is checked offline against
  `../evidence/controller-config/2026-12-01-original.bin` by `tools/ControllerLayoutCheck` (run by the
  audit; exit code 0 = all assertions pass).
- **Mouse mode validation (v0.8):** in a profile with "Modo mouse" on, over the dongle (XInput) and
  over Bluetooth: the chosen stick moves the pointer in the right directions, slowly when tilted a
  little and fast at full tilt, and stays still when released; the other stick scrolls a long page up/
  down and a wide one sideways; A clicks and A held drags a window; B opens a context menu; pressing
  the scroll stick middle-clicks (a link opens in a new tab; held in a browser it autoscrolls) and the
  pointer stick's click does nothing; the speeds
  change the feel; switching to a profile without it (manually, by program and by the combination)
  stops it at once, also while A is held (the button is released); "Pausar atalhos" stops it; the status
  shows "· Modo mouse"; switching the pointer stick swaps the roles; over Bluetooth a stick held at
  full tilt for > 2 s keeps moving the pointer, and switching the controller off while tilted stops it
  at once. Offline: `tools/MouseModeCheck`
  (pure: stick decode on both paths with the probed vectors, dead zone/curve, speed levels, pointer and
  scroll accumulators and signs, `MouseMode` normalization and duplication) must print ALL PASS.
- **Profile switching validation (v0.5):** link `notepad.exe` to a profile → focusing Notepad activates
  it ("(automático)", notification), focusing another program returns to the previous profile, our own
  window changes nothing, a manual switch during Notepad is kept; exit while automatic → next start
  begins in the remembered profile. Record a combination (e.g. View + Menu) → holding it 1 s cycles to
  the next profile once per hold; a different/extra button pressed does not fire. Offline:
  `tools/ProfileSwitchCheck` (pure rules: automatic/return/manual override, combo exact match, timing,
  normalization) must print ALL PASS.
- **Shortcut capture validation (0.8.2):** record B + C, F11 + F12 and Ctrl + K + C (shown live and saved
  in that order, modifiers first); "Testar" and the extra button send them (e.g. in a text field B + C
  types "bc"; held in "Manter", the last key auto-repeats); Ctrl + C, just Shift, Win + Tab and "Usar
  Esc" still record as before; Esc cancels with keys held. Offline: `tools/ShortcutRecorderCheck` must
  print ALL PASS.
- **Update validation (0.8.2):** offline `tools/UpdateCheck` (release JSON, version order, URL and host
  allow-lists, `SHA256SUMS.txt` parsing, install kind) must print ALL PASS. With the setting on, the log
  shows one check after start; with it off, none until "Procurar agora". With a newer release published
  (needs the next release after 0.8.2, or a test against a published one): installed copy → banner →
  "Atualizar" → download, verification, one UAC prompt, silent install, app reopens on the new
  version with its settings, unelevated when administrator mode is off (Task Manager "Elevated" = No)
  and elevated when it is on; the installer runs and finishes while the app holds its read-only handle;
  declining UAC leaves it running with "O instalador foi fechado sem atualizar" and allows a retry; a portable
  copy offers only the release page; offline/no network → no message on the automatic check, a status
  line on "Procurar agora".
