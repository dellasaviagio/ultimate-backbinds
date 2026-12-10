using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using UltimateBackBinds.Core;
using UltimateBackBinds.Device;
using UltimateBackBinds.UI;
using UltimateBackBinds.UI.Localization;

namespace UltimateBackBinds;

public partial class App : Application
{
    /// <summary>A connection made this soon after start-up is not announced (the user just opened the app).</summary>
    private static readonly TimeSpan StartupQuietPeriod = TimeSpan.FromSeconds(5);

    /// <summary>A disconnection is announced only if it lasts this long (filters brief dropouts).</summary>
    private static readonly TimeSpan DisconnectGrace = TimeSpan.FromSeconds(2);

    private SingleInstance? _instance;
    private TrayIcon? _tray;
    private MainWindow? _window;
    private string[] _args = Array.Empty<string>();
    private readonly DateTime _startedAt = DateTime.UtcNow;

    private readonly DispatcherTimer _officialTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly DispatcherTimer _disconnectTimer = new();

    /// <summary>Automatic switches are announced only once the profile has stayed this long, so quick
    /// Alt+Tab sequences produce a single notification (or none, when they end where they started).</summary>
    private static readonly TimeSpan ProfileNoticeSettle = TimeSpan.FromSeconds(1.5);
    private readonly DispatcherTimer _profileNoticeTimer = new();
    private string? _announcedProfileId;
    private ProfileSwitchKind _pendingProfileNotice;
    private string? _pendingProfileId;
    private bool _everConnected, _announcedDisconnect;

    public AppConfig Config { get; private set; } = null!;
    public BindingEngine Engine { get; private set; } = null!;
    public DongleReader Reader { get; private set; } = null!;
    public ControllerRemap Remap { get; private set; } = null!;
    public ProfileSwitcher Switcher { get; private set; } = null!;
    public ControllerComboMonitor Combo { get; private set; } = null!;
    public MouseModeController MouseMode { get; private set; } = null!;
    public UpdateChecker Updates { get; private set; } = null!;
    private ForegroundWatcher? _foreground;

    /// <summary>Name of the running official 8BitDo process, or null.</summary>
    public string? OfficialSoftwareRunning { get; private set; }

    public event Action? OfficialSoftwareChanged;

    protected override void OnStartup(StartupEventArgs e)
    {
        _args = e.Args;

        // Helper copy started by an elevated instance to open a program as the normal user.
        if (UnelevatedLauncher.HandleLaunchRequest(e.Args))
        {
            Shutdown();
            return;
        }

        // Uninstaller: remove this copy's autostart (Run entry / logon task) and quit, no window.
        if (HasArg(Autostart.RemoveArg))
        {
            Autostart.RemoveForUninstall();
            Shutdown();
            return;
        }

        // Installer/uninstaller: ask a running copy to exit normally and wait for it (exit code 1 if
        // it is still running after 15 s).
        if (HasArg(SingleInstance.ExitArg))
        {
            Shutdown(SingleInstance.RequestExit(TimeSpan.FromSeconds(15)) ? 0 : 1);
            return;
        }

        bool replacing = HasArg(Elevation.ReplaceArg);

        _instance = SingleInstance.Acquire(waitForPrevious: replacing);
        if (!_instance.IsFirst)
        {
            // Already running: ask the existing instance to show its window (unless this is a silent
            // autostart launch), then quit.
            if (!HasArg("--minimized")) _instance.SignalShow();
            Shutdown();
            return;
        }

        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;
        Config = AppConfig.Load();
        // Before any window, tray or notification text exists.
        Localizer.Initialize(Config.Language);
        Log.Write($"Ultimate BackBinds iniciado{(Elevation.IsElevated ? " (administrador)" : "")}, idioma {LanguageSetting.Code(Localizer.Language)}.");

        // Administrator mode: ask for UAC on every normal start. Declining keeps this session normal;
        // the setting stays on (Configurações shows the state) and the next start asks again.
        if (Config.RunElevated && !Elevation.IsElevated && !replacing && Elevation.CanElevateSameUser &&
            Elevation.RelaunchElevated(_args) == ElevationRequest.Started)
        {
            // The elevated copy waits for us (--replace) and takes over.
            _instance.Release();
            Shutdown();
            return;
        }

        // An automatic profile is never the starting point: start in the profile it replaced.
        if (Config.RestoreProfileBeforeAutomaticSwitch()) Config.Save();

        ThemeManager.Apply(Config.Theme);

        Engine = new BindingEngine(Config);
        // Created before every other ProfilesChanged listener, so they see the updated automatic state.
        _foreground = new ForegroundWatcher();
        Switcher = new ProfileSwitcher(Engine, _foreground);
        Switcher.Switched += OnProfileSwitched;
        Combo = new ControllerComboMonitor(Config.ProfileSwitchCombo);
        Combo.ComboHeld += () => Dispatcher.BeginInvoke(() =>
        {
            if (!_exiting) Switcher.SwitchToNextProfile();
        });
        Reader = new DongleReader();
        Reader.MaskChanged += Engine.OnMask;
        Reader.MaskChanged += Combo.OnMask;
        Reader.StateChanged += (state, info) => Dispatcher.BeginInvoke(() => OnConnectionChanged(state, info));
        // Mouse mode reads the sticks and the mask; it never talks to the controller.
        MouseMode = new MouseModeController(() => Reader.Sticks, new SystemMouseModeOutput(), Log.Write);
        Reader.MaskChanged += MouseMode.OnMask;
        Reader.StateChanged += (state, _) => MouseMode.SetConnected(state == ConnectionState.Connected);
        Combo.RecordingChanged += _ => MouseMode.SetRecording(Combo.IsRecording);
        Engine.ProfilesChanged += _ => UpdateMouseModeProfile();
        Engine.MouseModeChanged += UpdateMouseModeProfile;
        UpdateMouseModeProfile();
        Remap = new ControllerRemap(Engine, Reader);
        Remap.ApplyFailed += () => Dispatcher.BeginInvoke(() =>
        {
            if (!_exiting)
                _tray?.Notify(Localizer.Get("Notify.ApplyFailedTitle"), Localizer.Get("Notify.ApplyFailedText"), warning: true);
        });
        // Recognised-layout gate: once per session; TrayIcon.Notify honours "silence notifications".
        Remap.LayoutRejected += () => Dispatcher.BeginInvoke(() =>
        {
            if (!_exiting)
                _tray?.Notify(Localizer.Get("Notify.ApplyFailedTitle"), Localizer.Get("Remap.LayoutUnsupported"), warning: true);
        });

        // Update check (spec §3 Updates): automatic only while the setting is on; the window shows the state.
        Updates = new UpdateChecker(() => Config.CheckForUpdates);
        Updates.StateChanged += () => Dispatcher.BeginInvoke(OnUpdateStateChanged);

        _window = new MainWindow(this);
        Engine.IsSuppressed = () => _window.IsActiveCached || CaptureDialog.IsOpen;

        _tray = new TrayIcon(this);
        UpdateTrayProfiles();
        Engine.ProfilesChanged += _ => UpdateTrayProfiles();
        // The profile a burst of automatic switches is compared with: the last one the user saw
        // announced or chose. An edit (e.g. a binding save) keeps a pending notice unless it changed
        // the active profile too (e.g. the active profile was deleted).
        _announcedProfileId = Engine.ActiveProfile.Id;
        Engine.ProfilesChanged += reason =>
        {
            if (reason == ProfileChangeReason.Automatic) return;
            if (reason == ProfileChangeReason.Edit && _profileNoticeTimer.IsEnabled &&
                Engine.ActiveProfile.Id == _pendingProfileId) return;
            _profileNoticeTimer.Stop(); // a pending automatic notice is outdated by the user's own change
            _announcedProfileId = Engine.ActiveProfile.Id;
        };
        _profileNoticeTimer.Interval = ProfileNoticeSettle;
        _profileNoticeTimer.Tick += (_, _) => AnnounceSettledProfile();
        Switcher.StateChanged += UpdateTrayProfiles;
        Launcher.Failed += command => Dispatcher.BeginInvoke(() => OnLaunchFailed(command));
        RefreshAutostartInBackground(Config.RunElevated);
        if (Config.IsReadOnlyFallback)
            _tray.Notify(Localizer.Get("Notify.ConfigNotLoadedTitle"), Localizer.Get("Notify.ConfigNotLoadedText"), warning: true);

        _disconnectTimer.Interval = DisconnectGrace;
        _disconnectTimer.Tick += (_, _) => AnnounceDisconnect();
        _officialTimer.Tick += (_, _) => CheckOfficialSoftware();
        _officialTimer.Start();
        CheckOfficialSoftware();

        if (!HasArg("--minimized")) ShowMainWindow();
        Switcher.SetEnabled(Config.AutoSwitchByProgram); // then evaluates the foreground normally

        Remap.Start(); // applies the active profile's controller targets once the controller is connected
        MouseMode.Start();
        Reader.Start();
        Updates.Start();

        if (!_instance.ShowRequested.SafeWaitHandle.IsInvalid)
        {
            var listener = new Thread(() =>
            {
                try
                {
                    while (_instance.ShowRequested.WaitOne())
                        Dispatcher.BeginInvoke(ShowMainWindow);
                }
                catch (ObjectDisposedException)
                {
                }
            }) { IsBackground = true, Name = "ShowWindowListener" };
            listener.Start();
        }

        if (!_instance.ExitRequested.SafeWaitHandle.IsInvalid)
        {
            var exitListener = new Thread(() =>
            {
                try
                {
                    if (_instance.ExitRequested.WaitOne())
                    {
                        Log.Write("Pedido de encerramento recebido (instalador).");
                        Dispatcher.BeginInvoke(() => ExitApp());
                    }
                }
                catch (ObjectDisposedException)
                {
                }
            }) { IsBackground = true, Name = "ExitListener" };
            exitListener.Start();
        }
    }

    private bool HasArg(string name) => _args.Any(a => a.Equals(name, StringComparison.OrdinalIgnoreCase));

    public void ShowMainWindow() => _window?.ShowFromTray();

    public void SetPaused(bool paused)
    {
        Engine.Paused = paused;
        MouseMode.SetPaused(paused);
        _tray?.SetPaused(paused);
        _window?.SetPaused(paused);
    }

    internal void SetTrayStatus(string status) => _tray?.SetStatus(status);

    internal void ShowTrayHint() => _tray?.ShowStillRunningHint();

    // ------------------------------------------------------------------ settings

    public void SetTheme(AppTheme theme)
    {
        Config.Theme = theme;
        Engine.SaveConfig();
        ThemeManager.Apply(theme);
    }

    /// <summary>Imports a configuration copy and applies its theme. Returns an error, or null and the
    /// name of the copy kept of the previous configuration.</summary>
    public string? ImportConfig(AppConfig imported, out string? copyName)
    {
        var error = Engine.ImportConfig(imported, out copyName);
        if (error == null)
        {
            ThemeManager.Apply(Config.Theme);
            Combo.SetCombo(Config.ProfileSwitchCombo);
            Switcher.SetEnabled(Config.AutoSwitchByProgram);
        }
        return error;
    }

    public void SetCloseToTray(bool enabled)
    {
        Config.CloseToTray = enabled;
        Engine.SaveConfig();
    }

    /// <summary>The active profile's "Modo mouse" (after a switch, an import or a settings change).</summary>
    private void UpdateMouseModeProfile()
    {
        if (_exiting) return;
        var (profileId, settings) = Engine.ActiveMouseMode();
        MouseMode.SetProfile(profileId, settings);
    }

    private void UpdateTrayProfiles() => _tray?.SetProfiles(Engine.ListProfiles(), Engine.ActiveProfile.Id, Switcher.AutomaticProfileId);

    public void SetAutoSwitchByProgram(bool enabled)
    {
        Config.AutoSwitchByProgram = enabled;
        Engine.SaveConfig();
        Switcher.SetEnabled(enabled);
    }

    public void SetNotifyProfileSwitch(bool enabled)
    {
        Config.NotifyProfileSwitch = enabled;
        Engine.SaveConfig();
    }

    /// <summary>"Procurar atualizações automaticamente". Turning it on checks at once if nothing was
    /// checked yet in this session.</summary>
    public void SetCheckForUpdates(bool enabled)
    {
        Config.CheckForUpdates = enabled;
        Engine.SaveConfig();
        Log.Write(enabled ? "Procura automática de atualizações ligada." : "Procura automática de atualizações desligada.");
        if (enabled) Updates.OnAutomaticEnabled();
    }

    private ReleaseVersion? _announcedUpdate;

    /// <summary>One tray notification per newer version per session (honours "Silenciar notificações").</summary>
    private void OnUpdateStateChanged()
    {
        if (_exiting) return;
        var state = Updates.State;
        if (state.Phase != UpdatePhase.Available || state.Release is not { } release || _announcedUpdate == release.Version) return;
        _announcedUpdate = release.Version;
        _tray?.Notify(Localizer.Get("Notify.UpdateAvailableTitle"), Localizer.Format("Notify.UpdateAvailableText", release.Version.ToString()));
    }

    public void SetMuteNotifications(bool muted)
    {
        Config.MuteNotifications = muted;
        Engine.SaveConfig();
    }

    /// <summary>Stores the profile-switch combination (0 = off) and starts watching for it.</summary>
    public void SetProfileSwitchCombo(uint combo)
    {
        Config.ProfileSwitchCombo = ControllerButtonMask.NormalizeCombo(combo);
        Engine.SaveConfig();
        Combo.SetCombo(Config.ProfileSwitchCombo);
        Log.Write(Config.ProfileSwitchCombo == 0
            ? "Combinação para trocar de perfil removida."
            : $"Combinação para trocar de perfil: {ControllerButtonMask.Format(Config.ProfileSwitchCombo)}.");
    }

    /// <summary>"Perfil: nome" when the profile changed by itself or by the controller combination. The
    /// combination is announced at once (the user asked for it); automatic switches wait until the
    /// profile settles.</summary>
    private void OnProfileSwitched(string displayName, ProfileSwitchKind kind)
    {
        if (_exiting) return;
        if (kind == ProfileSwitchKind.Combination)
        {
            _profileNoticeTimer.Stop();
            _announcedProfileId = Engine.ActiveProfile.Id;
            ShowProfileNotice(displayName, kind);
            return;
        }
        _pendingProfileNotice = kind;
        _pendingProfileId = Engine.ActiveProfile.Id;
        _profileNoticeTimer.Stop();
        _profileNoticeTimer.Start();
    }

    private void AnnounceSettledProfile()
    {
        _profileNoticeTimer.Stop();
        if (_exiting) return;
        var active = Engine.ActiveProfile;
        if (active.Id == _announcedProfileId) return; // the burst ended where it started
        _announcedProfileId = active.Id;
        ShowProfileNotice(active.DisplayName, _pendingProfileNotice);
    }

    private void ShowProfileNotice(string displayName, ProfileSwitchKind kind)
    {
        if (!Config.NotifyProfileSwitch) return;
        _tray?.Notify(Localizer.Format("Common.ProfileLine", displayName), kind switch
        {
            ProfileSwitchKind.Automatic => Localizer.Get("Notify.ProfileSwitchedAutomatic"),
            ProfileSwitchKind.Return => Localizer.Get("Notify.ProfileSwitchedReturn"),
            _ => Localizer.Get("Notify.ProfileSwitchedCombination"),
        });
    }

    private DateTime _lastLaunchFailureNotice = DateTime.MinValue;

    /// <summary>"Abrir programa" failed: tell the user (at most every 10 s, to survive "Repetir").</summary>
    private void OnLaunchFailed(string command)
    {
        if (DateTime.UtcNow - _lastLaunchFailureNotice < TimeSpan.FromSeconds(10)) return;
        _lastLaunchFailureNotice = DateTime.UtcNow;
        var name = command.Length > 60 ? command[..59] + "…" : command;
        _tray?.Notify(Localizer.Get("Notify.LaunchFailedTitle"), Elevation.MustLaunchUnelevated
            ? Localizer.Format("Notify.LaunchFailedElevated", name)
            : Localizer.Format("Notify.LaunchFailed", name), warning: true);
    }

    public void SetNotifyConnection(bool enabled)
    {
        Config.NotifyConnection = enabled;
        Engine.SaveConfig();
    }

    /// <summary>Turns administrator mode on (relaunching through UAC) or off. Returns a message for the user, or null.</summary>
    public string? SetRunElevated(bool enabled)
    {
        if (!enabled)
        {
            Config.RunElevated = false;
            Engine.SaveConfig();
            RefreshAutostartInBackground(elevated: false);
            return Elevation.IsElevated ? Localizer.Get("Elevation.StillElevatedUntilRestart") : null;
        }

        if (!Elevation.CanElevateSameUser)
            return Localizer.Get("Elevation.AdminAccountsOnly");

        Config.RunElevated = true;
        Engine.SaveConfig();
        if (Elevation.IsElevated)
        {
            RefreshAutostartInBackground(elevated: true);
            return null;
        }

        switch (Elevation.RelaunchElevated(_args.Where(a => !a.Equals("--minimized", StringComparison.OrdinalIgnoreCase))))
        {
            case ElevationRequest.Started:
                // The elevated copy re-registers autostart as a scheduled task on start-up.
                ExitApp(releaseInstanceFirst: true);
                return null;
            case ElevationRequest.Cancelled:
                Config.RunElevated = false;
                Engine.SaveConfig();
                return Localizer.Get("Elevation.Cancelled");
            default:
                Config.RunElevated = false;
                Engine.SaveConfig();
                return Localizer.Get("Elevation.RelaunchFailed");
        }
    }

    /// <summary>
    /// Saves the "Idioma" setting (used from the next start) and gives the language it resolves to.
    /// Returns false — and keeps the previous setting — when it could not be saved (read-only
    /// fallback session or a write failure); a restart would then lose the choice.
    /// </summary>
    public bool SetLanguage(string setting, out AppLanguage language)
    {
        language = Localizer.Language;
        if (Config.IsReadOnlyFallback) return false;
        var previous = Config.Language;
        Config.Language = LanguageSetting.Normalize(setting);
        if (!Engine.SaveConfig())
        {
            Config.Language = previous;
            Log.Write($"Idioma {LanguageSetting.Normalize(setting)} não salvo.");
            return false;
        }
        Log.Write($"Idioma escolhido: {Config.Language}.");
        language = LanguageSetting.Resolve(Config.Language, Localizer.WindowsUiCulture);
        return true;
    }

    /// <summary>The language a saved setting will use at the next start differs from this session's.</summary>
    public bool LanguageChangePending =>
        LanguageSetting.Resolve(Config.Language, Localizer.WindowsUiCulture) != Localizer.Language;

    /// <summary>
    /// Restarts the app (to apply a new language): starts a new instance of this executable — with
    /// this process's elevation, which a child process inherits — that waits for this one to release
    /// the single-instance mutex (<see cref="Elevation.ReplaceArg"/>) and opens its window; then exits.
    /// Returns false (and keeps running) when the new instance could not be started.
    /// </summary>
    public bool Restart()
    {
        var path = Environment.ProcessPath;
        if (string.IsNullOrEmpty(path)) return false;
        var args = _args
            .Where(a => !a.Equals("--minimized", StringComparison.OrdinalIgnoreCase) &&
                        !a.Equals(Elevation.ReplaceArg, StringComparison.OrdinalIgnoreCase))
            .Append(Elevation.ReplaceArg);
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                Arguments = string.Join(" ", args.Select(QuoteArgument)),
                UseShellExecute = false,
            })?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Write("Falha ao reiniciar o app: " + ex.Message);
            return false;
        }
        Log.Write("Reiniciando o app para trocar o idioma.");
        ExitApp(releaseInstanceFirst: true);
        return true;
    }

    private static string QuoteArgument(string a) => a.Contains(' ') ? "\"" + a + "\"" : a;

    /// <summary>Re-registers autostart off the UI thread; a problem is shown as a notification.</summary>
    private void RefreshAutostartInBackground(bool elevated)
    {
        System.Threading.Tasks.Task.Run(() => Autostart.Refresh(elevated)).ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully && t.Result is string problem)
                Dispatcher.BeginInvoke(() => _tray?.Notify(Localizer.Get("Settings.Autostart"), problem, warning: true));
        });
    }

    // ------------------------------------------------------------------ notifications

    private void OnConnectionChanged(ConnectionState state, DeviceInfo? info)
    {
        if (state == ConnectionState.Connected)
        {
            _disconnectTimer.Stop();
            bool announce = _announcedDisconnect || (!_everConnected && DateTime.UtcNow - _startedAt > StartupQuietPeriod);
            if (announce && Config.NotifyConnection)
                _tray?.Notify(Localizer.Get("Notify.ConnectedTitle"),
                    info == null ? Localizer.Get("Notify.ConnectedText") : UI.MainWindow.ConnectionHeadlineText(info));
            _announcedDisconnect = false;
            _everConnected = true;
        }
        else if (_everConnected && !_announcedDisconnect && !_disconnectTimer.IsEnabled)
        {
            _disconnectTimer.Start();
        }
    }

    private void AnnounceDisconnect()
    {
        _disconnectTimer.Stop();
        if (Reader.State == ConnectionState.Connected) return;
        _announcedDisconnect = true;
        if (Config.NotifyConnection)
            _tray?.Notify(Localizer.Get("Notify.DisconnectedTitle"), Localizer.Get("Notify.DisconnectedText"), warning: true);
    }

    private void CheckOfficialSoftware()
    {
        var running = OfficialSoftware.FindRunning();
        if (running == OfficialSoftwareRunning) return;
        bool started = OfficialSoftwareRunning == null && running != null;
        OfficialSoftwareRunning = running;
        Remap?.SetOfficialSoftwareRunning(running != null); // controller writes wait while it runs
        if (started)
        {
            Log.Write($"Software oficial detectado: {running}");
            _tray?.Notify(Localizer.Get("Notify.OfficialSoftwareTitle"), Localizer.Get("Notify.OfficialSoftwareText"), warning: true);

        }
        OfficialSoftwareChanged?.Invoke();
    }

    // ------------------------------------------------------------------ shutdown

    public void ExitApp() => ExitApp(releaseInstanceFirst: false);

    private bool _exiting;

    private void ExitApp(bool releaseInstanceFirst)
    {
        if (_exiting) return;
        _exiting = true;
        Log.Write("Encerrando.");
        _officialTimer.Stop();
        _disconnectTimer.Stop();
        _profileNoticeTimer.Stop();
        Updates?.Dispose(); // cancels a check or download; closes a verified installer's handle
        _window?.FlushPendingMouseModeSave(); // a slider change still waiting for its delayed save
        MouseMode.Dispose(); // releases a held click; no mouse-mode input after this
        Switcher.Dispose(); // no automatic switch while exiting (the remembered profile stays saved)
        _foreground?.Dispose();
        Combo.Dispose();
        Remap.Dispose(); // queues nothing more; a write already running finishes before the reader stops
        Reader.Stop();
        Engine.Dispose(); // releases held keys
        // Hand over to the replacing (elevated) instance only once we no longer read or send input.
        if (releaseInstanceFirst) _instance?.Release();
        _tray?.Dispose();
        _window?.CloseForReal();
        ThemeManager.Shutdown();
        _instance?.Dispose();
        Shutdown();
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Write("Erro não tratado: " + e.Exception);
        e.Handled = true;
    }
}
