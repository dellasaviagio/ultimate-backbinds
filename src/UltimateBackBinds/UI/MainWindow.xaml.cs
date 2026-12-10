using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using UltimateBackBinds.Core;
using UltimateBackBinds.Device;
using UltimateBackBinds.UI.Localization;
using MouseAction = UltimateBackBinds.Core.MouseAction;

namespace UltimateBackBinds.UI;

public partial class MainWindow : Window
{
    /// <summary>While searching right after start-up, say "procurando" instead of "não encontrado".</summary>
    private static readonly TimeSpan SearchGrace = TimeSpan.FromSeconds(3);

    private readonly App _app;
    private readonly Dictionary<ExtraButton, ButtonHotspot> _hotspots = new();
    private DateTime? _firstShownAt;
    private ExtraButton? _selected;
    private ButtonBinding _editing = new();
    private bool _loading;
    private bool _reallyClosing;
    private volatile bool _isActive, _isMinimized, _isShown;
    private DispatcherTimer? _testTimer;
    private bool _capturing;
    private bool _restoring;
    /// <summary>Connected in DirectInput or Bluetooth: no vendor channel, so "Botão do controle" cannot
    /// be applied and the restore is unavailable (spec §2, v0.7).</summary>
    private bool _controllerChannelUnavailable;
    private readonly Dictionary<ControllerTarget, ToggleButton> _targetToggles = new();

    /// <summary>Action types in the order of the "Tipo de ação" items.</summary>
    private static readonly ActionType[] EditorTypes =
    {
        ActionType.None, ActionType.Controller, ActionType.KeyChord, ActionType.Media,
        ActionType.Text, ActionType.Mouse, ActionType.Run,
    };

    /// <summary>True while the window really is in front of the user: active, shown and not minimized
    /// (Windows can keep a minimized window active until the user clicks elsewhere). Read by the engine
    /// on the device thread.</summary>
    public bool IsActiveCached => _isActive && !_isMinimized && _isShown;

    public MainWindow(App app)
    {
        _app = app;
        InitializeComponent();

        using (var icon = AppIcon.Create()) Icon = AppIcon.ToImageSource(icon);

        BuildHotspots();
        BuildControllerTargets();
        foreach (MediaKey m in Enum.GetValues<MediaKey>()) MediaCombo.Items.Add(new ComboBoxItem { Content = Labels.Media(m), Tag = m });
        foreach (MouseAction m in Enum.GetValues<MouseAction>()) MouseCombo.Items.Add(new ComboBoxItem { Content = Labels.Mouse(m), Tag = m });
        LoadSettings();

        Activated += (_, _) => _isActive = true;
        Deactivated += (_, _) => _isActive = false;
        StateChanged += (_, _) => _isMinimized = WindowState == WindowState.Minimized;
        IsVisibleChanged += (_, _) => _isShown = IsVisible;
        Closing += OnClosing;
        PreviewKeyDown += OnPreviewKeyDown;

        _app.Reader.StateChanged += (s, i) => Dispatcher.BeginInvoke(() => UpdateStatus(s, i));
        _app.Engine.ButtonStateChanged += (b, pressed) => Dispatcher.BeginInvoke(() => OnButtonState(b, pressed));
        _app.Engine.ActionFired += b => Dispatcher.BeginInvoke(() => _hotspots[b].Flash());
        _app.OfficialSoftwareChanged += UpdateOfficialWarning;
        _app.Engine.ProfilesChanged += _ => OnProfilesChanged();
        _app.Switcher.StateChanged += RefreshProfiles;
        _app.Combo.RecordingProgress += (session, recorded) => Dispatcher.BeginInvoke(() => OnComboRecordingProgress(session, recorded));
        _app.Combo.RecordingFinished += (session, combo) => Dispatcher.BeginInvoke(() => OnComboRecordingFinished(session, combo));
        _app.Remap.StatusChanged += () => Dispatcher.BeginInvoke(UpdateRemapStatus);
        _app.MouseMode.ActiveChanged += _ => Dispatcher.BeginInvoke(UpdateMouseModeStatus);
        _app.Updates.StateChanged += () => Dispatcher.BeginInvoke(RefreshUpdateStatus);
        RefreshProfiles();
        UpdateMouseModeStatus();
        UpdateStatus(_app.Reader.State, _app.Reader.Info);
        UpdateOfficialWarning();
        UpdateRemapStatus();
        RefreshUpdateStatus();
    }

    // ------------------------------------------------------------------ window lifecycle

    public void ShowFromTray()
    {
        if (_firstShownAt == null)
        {
            // The "searching" grace period counts from the first time the window is seen
            // (after a --minimized start that can be much later than construction).
            _firstShownAt = DateTime.UtcNow;
            UpdateStatus(_app.Reader.State, _app.Reader.Info);
            var grace = new DispatcherTimer { Interval = SearchGrace };
            grace.Tick += (_, _) => { grace.Stop(); UpdateStatus(_app.Reader.State, _app.Reader.Info); };
            grace.Start();
        }
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    public void CloseForReal()
    {
        _reallyClosing = true;
        Close();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        FlushPendingMouseModeSave();
        if (_reallyClosing) return;
        e.Cancel = true;
        if (!_app.Config.CloseToTray)
        {
            // "Fechar para a bandeja" off: closing the window exits the app.
            Dispatcher.BeginInvoke(_app.ExitApp);
            return;
        }
        Hide(); // closing the window just sends it to the tray
        _app.ShowTrayHint();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _comboRecording != 0)
        {
            e.Handled = true; // Esc cancels the combination recording only
            CancelComboRecording(showMessage: true);
            return;
        }
        if (e.Key != Key.Escape || SidePanel.Visibility != Visibility.Visible) return;
        if (TypeCombo.IsDropDownOpen || MediaCombo.IsDropDownOpen || MouseCombo.IsDropDownOpen || ThemeCombo.IsDropDownOpen ||
            LanguageCombo.IsDropDownOpen || ProfileCombo.IsDropDownOpen || ProfileList.IsDropDownOpen) return;
        e.Handled = true;
        if (_nameEditMode != NameEditMode.None)
        {
            CloseNameEditor(); // Esc in the name form cancels it instead of leaving the panel
            return;
        }
        GoHome();
    }

    public void SetPaused(bool paused)
    {
        bool wasLoading = _loading;
        _loading = true;
        PauseCheck.IsChecked = paused;
        _loading = wasLoading;
        PausedText.Visibility = paused ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PauseCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _app.SetPaused(PauseCheck.IsChecked == true);
    }

    // ------------------------------------------------------------------ status

    private void UpdateStatus(ConnectionState state, DeviceInfo? info)
    {
        bool connected = state == ConnectionState.Connected;
        MainContent.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
        DisconnectedScreen.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
        _controllerChannelUnavailable = connected && info is { HasVendorChannel: false };

        switch (state)
        {
            case ConnectionState.Connected:
                ConnectionHeadline.Text = info == null ? Localizer.Get("Notify.ConnectedTitle") : ConnectionHeadlineText(info);
                ModelText.Text = info == null ? "" : ConnectionText(info);
                _app.SetTrayStatus(Localizer.Get("Status.TrayConnected"));
                break;

            case ConnectionState.NoResponse:
                DisconnectedTitle.Text = Localizer.Get("Disconnected.NoResponseTitle");
                DisconnectedText.Text = Localizer.Get("Disconnected.NoResponseText");
                SetSteps(Localizer.Get("Disconnected.NoResponseStep1"),
                         Localizer.Get("Disconnected.NoResponseStep2"),
                         Localizer.Get("Disconnected.NoResponseStep3"));
                StepsNote.Visibility = Visibility.Collapsed;
                _app.SetTrayStatus(Localizer.Get("Status.TrayNoResponse"));
                break;

            default:
                bool justOpened = _firstShownAt == null || DateTime.UtcNow - _firstShownAt < SearchGrace;
                DisconnectedTitle.Text = justOpened ? Localizer.Get("Disconnected.SearchingTitle") : Localizer.Get("Disconnected.NotFoundTitle");
                DisconnectedText.Text = Localizer.Get("Disconnected.NotFoundText");
                SetSteps(Localizer.Get("Disconnected.NotFoundStep1"),
                         Localizer.Get("Disconnected.NotFoundStep2"),
                         Localizer.Get("Disconnected.NotFoundStep3"));
                StepsNote.Text = Localizer.Get("Disconnected.OtherConnections");
                StepsNote.Visibility = Visibility.Visible;
                _app.SetTrayStatus(Localizer.Get("Status.TrayNotFound"));
                break;
        }
        UpdateRemapStatus(); // the remap indicators, the editor hint and the restore depend on the mode
    }

    /// <summary>"Conectado pelo dongle 2.4G" / "pelo cabo USB" / "pelo dongle 2.4G (DirectInput)" /
    /// "pelo Bluetooth". Also the text of the "Controle conectado" notification.</summary>
    internal static string ConnectionHeadlineText(DeviceInfo info) => info.Mode switch
    {
        ConnectionMode.DirectInput => Localizer.Get("Home.ConnectedDirectInput"),
        ConnectionMode.Bluetooth => Localizer.Get("Home.ConnectedBluetooth"),
        _ => Localizer.Get(info.IsCable ? "Home.ConnectedCable" : "Home.ConnectedDongle"),
    };

    /// <summary>"model · firmware do dongle 1.06" through the dongle, "model · firmware 1.10" (the
    /// controller's) over the cable; only the model on the game-pad path, which reports no firmware.</summary>
    private static string ConnectionText(DeviceInfo info)
    {
        if (info.Firmware is not double firmware) return info.Model;
        // The firmware is a version number: always shown with a dot.
        var version = firmware.ToString("0.00", CultureInfo.InvariantCulture);
        return Localizer.Format(info.IsCable ? "Status.ModelAndFirmware" : "Status.ModelAndDongleFirmware", info.Model, version);
    }

    private void SetSteps(string a, string b, string c)
    {
        Step1.Text = a;
        Step2.Text = b;
        Step3.Text = c;
    }

    private void UpdateOfficialWarning() =>
        WarningBanner.Visibility = _app.OfficialSoftwareRunning != null ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>"Aplicando no controle…" / "Controle não atualizado — tentar de novo", the editor's
    /// "Botão do controle" availability hint and the restore section. In DirectInput/Bluetooth nothing
    /// is applied, so the apply indicators are hidden there.</summary>
    private void UpdateRemapStatus()
    {
        var status = _app.Remap.Status;
        bool vendor = !_controllerChannelUnavailable;
        RemapApplyingText.Visibility = vendor && status == ControllerRemapStatus.Applying ? Visibility.Visible : Visibility.Collapsed;
        RemapRetryButton.Visibility = vendor && status == ControllerRemapStatus.Failed ? Visibility.Visible : Visibility.Collapsed;
        RemapUnsupportedText.Visibility = vendor && status == ControllerRemapStatus.UnsupportedLayout ? Visibility.Visible : Visibility.Collapsed;
        // DirectInput/Bluetooth: only the unavailable hint (how the extra reports itself there is not claimed).
        ControllerUnavailableText.Visibility = vendor ? Visibility.Collapsed : Visibility.Visible;
        ControllerStoredHintText.Visibility = vendor ? Visibility.Visible : Visibility.Collapsed;
        UpdateControllerBackup();
    }

    private void RemapRetryButton_Click(object sender, RoutedEventArgs e) => _app.Remap.Retry();

    // ------------------------------------------------------------------ figure

    private void BuildHotspots()
    {
        var parts = new (ExtraButton Button, Shape Shape, Polyline Line, ContentControl Host)[]
        {
            (ExtraButton.R4, HotR4, LineR4, ChipR4),
            (ExtraButton.L4, HotL4, LineL4, ChipL4),
            (ExtraButton.PR, HotPR, LinePR, ChipPR),
            (ExtraButton.PL, HotPL, LinePL, ChipPL),
        };
        foreach (var (button, shape, line, host) in parts)
        {
            var chip = new ButtonChip(button);
            host.Content = chip;
            var hotspot = new ButtonHotspot(shape, line, chip);
            hotspot.SetBinding(_app.Engine.GetBinding(button));
            hotspot.Clicked += () => SelectButton(button);
            _hotspots[button] = hotspot;
        }
    }

    private void OnButtonState(ExtraButton b, bool pressed)
    {
        _hotspots[b].SetPressed(pressed);
        // While a profile-switch combination is being recorded, presses only record.
        if (pressed && IsActiveCached && MainContent.Visibility == Visibility.Visible &&
            _comboRecording == 0 && !_app.Combo.IsRecording) SelectButton(b);
    }

    // ------------------------------------------------------------------ navigation

    private void SelectButton(ExtraButton b)
    {
        if (_selected == b && EditorView.Visibility == Visibility.Visible && SidePanel.Visibility == Visibility.Visible) return;
        _selected = b;
        foreach (var (key, hotspot) in _hotspots) hotspot.SetSelected(key == b);
        _editing = _app.Engine.GetBinding(b);
        StopTest();
        ShowSidePanel(SidePanelView.Editor);
        LoadEditor();
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        ClearSelection();
        LoadSettings();
        ShowSidePanel(SidePanelView.Settings);
    }

    private void ProfilesButton_Click(object sender, RoutedEventArgs e)
    {
        ClearSelection();
        CloseNameEditor();
        ProfileStatus.Text = "";
        SelectInProfileList(_app.Engine.ActiveProfile.Id);
        ShowSidePanel(SidePanelView.Profiles);
    }

    private void BackButton_Click(object sender, RoutedEventArgs e) => GoHome();

    /// <summary>Back to the clean home screen: no selection, no side panel.</summary>
    private void GoHome()
    {
        FlushPendingMouseModeSave();
        ClearSelection();
        CloseNameEditor();
        CancelComboRecording(showMessage: false);
        SidePanel.Visibility = Visibility.Collapsed;
        HomeHint.Visibility = Visibility.Visible;
    }

    private void ClearSelection()
    {
        StopTest();
        _selected = null;
        foreach (var hotspot in _hotspots.Values) hotspot.SetSelected(false);
    }

    private enum SidePanelView { Editor, Settings, Profiles }

    private void ShowSidePanel(SidePanelView view)
    {
        if (view != SidePanelView.Profiles) FlushPendingMouseModeSave();
        if (view != SidePanelView.Profiles) CloseNameEditor(); // never leave a hidden name form open
        if (view != SidePanelView.Settings) CancelComboRecording(showMessage: false);
        SidePanel.Visibility = Visibility.Visible;
        EditorView.Visibility = view == SidePanelView.Editor ? Visibility.Visible : Visibility.Collapsed;
        SettingsView.Visibility = view == SidePanelView.Settings ? Visibility.Visible : Visibility.Collapsed;
        ProfilesView.Visibility = view == SidePanelView.Profiles ? Visibility.Visible : Visibility.Collapsed;
        HomeHint.Visibility = Visibility.Collapsed;
        (view switch { SidePanelView.Editor => EditorView, SidePanelView.Settings => SettingsView, _ => ProfilesView }).ScrollToTop();
    }

    // ------------------------------------------------------------------ profiles

    /// <summary>Row of the profile selector and of the profile list. <paramref name="Name"/> is the
    /// display name (the default profile in the session language).</summary>
    private sealed record ProfileItem(string Id, string Name, bool IsActive, bool IsDefault, int ActionCount,
        IReadOnlyList<string> Programs, bool IsAutomatic)
    {
        public string Label => !IsActive ? Name
            : IsAutomatic ? Localizer.Format("Profiles.ItemInUseAutomatic", Name)
            : Localizer.Format("Profiles.ItemInUse", Name);

        // Used by screen readers / UI Automation for the list and the drop-down items.
        public override string ToString() => Label;
    }

    private void OnProfilesChanged()
    {
        FlushPendingMouseModeSave();
        RefreshProfiles();
        foreach (var b in ExtraButtons.All) _hotspots[b].SetBinding(_app.Engine.GetBinding(b));
        if (_selected is ExtraButton selected && EditorView.Visibility == Visibility.Visible)
        {
            StopTest();
            _editing = _app.Engine.GetBinding(selected);
            LoadEditor();
        }
    }

    private void RefreshProfiles()
    {
        var active = _app.Engine.ActiveProfile;
        var automaticId = _app.Switcher.AutomaticProfileId;
        var items = _app.Engine.ListProfiles()
            .Select(p => new ProfileItem(p.Id, p.DisplayName, p.Id == active.Id, p.IsDefault, p.ActionCount, p.Programs, p.Id == automaticId))
            .ToList();
        ActiveProfileText.Text = "· " + Localizer.Format("Common.ProfileLine",
            active.Id == automaticId ? Localizer.Format("Profile.AutomaticLabel", active.DisplayName) : active.DisplayName);
        string? listed = (ProfileList.SelectedItem as ProfileItem)?.Id;

        bool wasLoading = _loading;
        _loading = true;
        ProfileCombo.ItemsSource = items;
        ProfileCombo.SelectedItem = items.FirstOrDefault(i => i.IsActive);
        ProfileList.DisplayMemberPath = nameof(ProfileItem.Label);
        if (_nameEditMode == NameEditMode.Rename && items.All(i => i.Id != _renamingId)) CloseNameEditor(); // deleted meanwhile
        ProfileList.ItemsSource = items;
        _loading = wasLoading;
        SelectInProfileList(listed ?? active.Id);
    }

    private void SelectInProfileList(string id)
    {
        var items = ProfileList.ItemsSource as IEnumerable<ProfileItem> ?? Enumerable.Empty<ProfileItem>();
        bool wasLoading = _loading;
        _loading = true;
        ProfileList.SelectedItem = items.FirstOrDefault(i => i.Id == id) ?? items.FirstOrDefault(i => i.IsActive);
        _loading = wasLoading;
        UpdateProfileCard();
    }

    /// <summary>Fills the card of the profile picked in the drop-down and enables its actions.</summary>
    private void UpdateProfileCard()
    {
        var item = ProfileList.SelectedItem as ProfileItem;
        int count = ProfileList.Items.Count;
        bool fixedProfile = item is { IsDefault: true };
        ProfileCardName.Text = item?.Name ?? "";
        ProfileCardSummary.Text = item == null ? ""
            : item.ActionCount switch
            {
                0 => Localizer.Get("Profiles.SummaryNone"),
                1 => Localizer.Get("Profiles.SummaryOne"),
                var n => Localizer.Format("Profiles.SummaryMany", n),
            };
        InUseBadge.Visibility = item is { IsActive: true } ? Visibility.Visible : Visibility.Collapsed;
        ActivateProfileButton.Visibility = item is { IsActive: false } ? Visibility.Visible : Visibility.Collapsed;
        RenameProfileButton.IsEnabled = item != null && !fixedProfile;
        DuplicateProfileButton.IsEnabled = item != null;
        DeleteProfileButton.IsEnabled = item != null && !fixedProfile && count > 1;
        RenameProfileButton.ToolTip = fixedProfile ? Localizer.Get("Profiles.DefaultCannotBeRenamed") : Localizer.Get("Profiles.RenameTooltip");
        DeleteProfileButton.ToolTip = fixedProfile ? Localizer.Get("Profiles.DefaultCannotBeDeleted") : Localizer.Get("Profiles.DeleteTooltip");
        DefaultProfileHint.Visibility = fixedProfile ? Visibility.Visible : Visibility.Collapsed;
        UpdateProgramsList(item);
        LoadMouseModeCard(item);
    }

    // ---------------- mouse mode of a profile

    private bool _loadingMouseMode;

    /// <summary>Slider changes are applied at once but written to config.json only once the slider
    /// settles (or the card, panel, profile or app closes), not on every step.</summary>
    private static readonly TimeSpan MouseModeSaveDelay = TimeSpan.FromMilliseconds(400);
    private DispatcherTimer? _mouseModeSaveTimer;
    private bool _mouseModeSavePending;

    /// <summary>Writes a slider change that is still waiting for its delayed save.</summary>
    public void FlushPendingMouseModeSave()
    {
        _mouseModeSaveTimer?.Stop();
        if (!_mouseModeSavePending) return;
        _mouseModeSavePending = false;
        _app.Engine.SaveConfig();
    }

    private void ScheduleMouseModeSave()
    {
        _mouseModeSavePending = true;
        if (_mouseModeSaveTimer == null)
        {
            _mouseModeSaveTimer = new DispatcherTimer { Interval = MouseModeSaveDelay };
            _mouseModeSaveTimer.Tick += (_, _) => FlushPendingMouseModeSave();
        }
        _mouseModeSaveTimer.Stop();
        _mouseModeSaveTimer.Start();
    }

    /// <summary>"· Modo mouse" at the end of the status detail while mouse mode is active.</summary>
    private void UpdateMouseModeStatus() =>
        MouseModeStatusText.Visibility = _app.MouseMode.IsActive ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Shows the "Modo mouse" settings of the profile in the card.</summary>
    private void LoadMouseModeCard(ProfileItem? item)
    {
        FlushPendingMouseModeSave(); // another profile (or a refresh): keep what the slider changed
        MouseModeSection.Visibility = item == null ? Visibility.Collapsed : Visibility.Visible;
        if (item == null) return;
        var settings = _app.Engine.GetMouseMode(item.Id);
        _loadingMouseMode = true;
        try
        {
            MouseModeEnabledCheck.IsChecked = settings.Enabled;
            PointerStickLeft.IsChecked = settings.PointerStick == MouseStick.Left;
            PointerStickRight.IsChecked = settings.PointerStick == MouseStick.Right;
            PointerSpeedSlider.Value = settings.PointerSpeed;
            ScrollSpeedSlider.Value = settings.ScrollSpeed;
        }
        finally
        {
            _loadingMouseMode = false;
        }
        UpdateMouseModeControls();
    }

    /// <summary>The controls below the checkbox are disabled while it is off; the speeds show their level.</summary>
    private void UpdateMouseModeControls()
    {
        MouseModeOptions.IsEnabled = MouseModeEnabledCheck.IsChecked == true;
        PointerSpeedValue.Text = ((int)PointerSpeedSlider.Value).ToString(CultureInfo.CurrentCulture);
        ScrollSpeedValue.Text = ((int)ScrollSpeedSlider.Value).ToString(CultureInfo.CurrentCulture);
    }

    private void MouseModeField_Changed(object sender, RoutedEventArgs e) => SaveMouseModeCard(saveNow: true);

    private void MouseModeSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if ((int)Math.Round(e.OldValue) == (int)Math.Round(e.NewValue)) return;
        SaveMouseModeCard(saveNow: false);
    }

    /// <summary>Applies the card's "Modo mouse" settings to the profile shown at once; the checkbox
    /// and the stick choice are saved at once, slider steps after <see cref="MouseModeSaveDelay"/>.</summary>
    private void SaveMouseModeCard(bool saveNow)
    {
        if (_loadingMouseMode || !IsInitialized) return;
        UpdateMouseModeControls();
        if (ProfileList.SelectedItem is not ProfileItem item) return;
        var settings = new MouseModeSettings
        {
            Enabled = MouseModeEnabledCheck.IsChecked == true,
            PointerStick = PointerStickRight.IsChecked == true ? MouseStick.Right : MouseStick.Left,
            PointerSpeed = (int)Math.Round(PointerSpeedSlider.Value),
            ScrollSpeed = (int)Math.Round(ScrollSpeedSlider.Value),
        };
        if (!_app.Engine.SetMouseMode(item.Id, settings, save: saveNow))
        {
            ProfileStatus.Text = Localizer.Get("Profiles.NotFound");
            return;
        }
        if (saveNow)
        {
            _mouseModeSaveTimer?.Stop();
            _mouseModeSavePending = false; // the whole configuration was just written
        }
        else
        {
            ScheduleMouseModeSave();
        }
    }

    // ---------------- programs that activate a profile

    private void UpdateProgramsList(ProfileItem? item)
    {
        bool hasList = item is { IsDefault: false };
        ProgramsSection.Visibility = hasList ? Visibility.Visible : Visibility.Collapsed;
        DefaultProgramsHint.Visibility = item is { IsDefault: true } ? Visibility.Visible : Visibility.Collapsed;
        AutoSwitchOffHint.Visibility = hasList && !_app.Config.AutoSwitchByProgram ? Visibility.Visible : Visibility.Collapsed;
        ProgramsList.Children.Clear();
        ProgramsEmptyText.Visibility = hasList && item!.Programs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!hasList) return;
        foreach (var program in item!.Programs)
        {
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var remove = new Button
            {
                Content = Localizer.Get("Common.Remove"),
                Padding = new Thickness(10, 3, 10, 3),
                Margin = new Thickness(8, 0, 0, 0),
                ToolTip = Localizer.Format("Profiles.RemoveProgramTooltip", program),
            };
            AutomationProperties.SetName(remove, Localizer.Format("Profiles.RemoveProgramName", program));
            var profileId = item.Id;
            remove.Click += (_, _) => RemoveProgram(profileId, program);
            DockPanel.SetDock(remove, Dock.Right);
            var name = new TextBlock { Text = program, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            name.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
            row.Children.Add(remove);
            row.Children.Add(name);
            ProgramsList.Children.Add(row);
        }
    }

    /// <summary>Programs with a visible window running now, then "Procurar .exe…".</summary>
    private void AddProgramButton_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileList.SelectedItem is not ProfileItem { IsDefault: false } item) return;
        IReadOnlyList<RunningProgram> running;
        try
        {
            running = WindowProcesses.ListVisible();
        }
        catch (Exception ex)
        {
            Log.Write("Lista de programas abertos: " + ex.Message);
            running = Array.Empty<RunningProgram>();
        }

        var menu = new ContextMenu { PlacementTarget = AddProgramButton, Placement = PlacementMode.Bottom };
        var available = running.Where(p => !ProgramNames.Contains(item.Programs, p.Name)).Take(40).ToList();
        if (available.Count == 0)
            menu.Items.Add(new MenuItem { Header = new TextBlock { Text = Localizer.Get("Profiles.NoOtherPrograms") }, IsEnabled = false });
        foreach (var program in available)
        {
            var title = program.WindowTitle.Length > 50 ? program.WindowTitle[..49] + "…" : program.WindowTitle;
            // TextBlock headers: names with "_" must not become access keys.
            var entry = new MenuItem { Header = new TextBlock { Text = $"{program.Name} — {title}" } };
            AutomationProperties.SetName(entry, $"{program.Name}, {title}");
            var name = program.Name;
            entry.Click += (_, _) => AddProgram(item.Id, item.Name, name);
            menu.Items.Add(entry);
        }
        menu.Items.Add(new Separator());
        var browse = new MenuItem { Header = new TextBlock { Text = Localizer.Get("Profiles.BrowseExe") } };
        AutomationProperties.SetName(browse, Localizer.Get("Profiles.BrowseExeName"));
        browse.Click += (_, _) => BrowseProgram(item.Id, item.Name);
        menu.Items.Add(browse);
        menu.IsOpen = true;
    }

    private void BrowseProgram(string profileId, string profileName)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = Localizer.Get("Profiles.BrowseExeTitle"),
            Filter = Localizer.Get("Dialog.FilterExe"),
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != true) return;
        if (ProgramNames.Normalize(dialog.FileName) is string name) AddProgram(profileId, profileName, name);
    }

    /// <summary>Adds the program; a name that activates another profile is moved after confirmation.</summary>
    private void AddProgram(string profileId, string profileName, string program)
    {
        var owner = _app.Engine.ProgramOwner(program, exceptId: profileId);
        if (owner != null)
        {
            if (!ConfirmationDialog.Ask(this, Localizer.Get("Profiles.MoveProgramTitle"),
                    Localizer.Format("Profiles.MoveProgramQuestion", program, owner.DisplayName, profileName)))
                return;
        }
        var error = _app.Engine.AddProgram(profileId, program);
        SelectInProfileList(profileId);
        ProfileStatus.Text = error ?? (owner != null
            ? Localizer.Format("Profiles.ProgramMoved", program, profileName, owner.DisplayName)
            : Localizer.Format("Profiles.ProgramAdded", program, profileName));
    }

    private void RemoveProgram(string profileId, string program)
    {
        _app.Engine.RemoveProgram(profileId, program);
        SelectInProfileList(profileId);
        ProfileStatus.Text = Localizer.Format("Profiles.ProgramRemoved", program);
    }

    /// <summary>Arrow keys on the closed selector open it instead of switching profile on every press.</summary>
    /// <remarks>Used by the profile and language selectors (a language change asks to restart).</remarks>
    private void ClosedSelector_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not ComboBox combo || combo.IsDropDownOpen || e.Key is not (Key.Up or Key.Down or Key.Left or Key.Right)) return;
        e.Handled = true;
        combo.IsDropDownOpen = true;
    }

    private void SupportLink_Click(object sender, RoutedEventArgs e) => ProjectLinks.OpenSupportPage();

    private void ProfileCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ProfileCombo.SelectedItem is not ProfileItem item || item.IsActive) return;
        _app.Engine.SetActiveProfile(item.Id);
    }

    private void ProfileList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        ProfileStatus.Text = "";
        UpdateProfileCard();
    }

    private void ActivateProfileButton_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileList.SelectedItem is not ProfileItem item) return;
        _app.Engine.SetActiveProfile(item.Id);
        ProfileStatus.Text = Localizer.Format("Profiles.Activated", item.Name);
    }

    private void DuplicateProfileButton_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileList.SelectedItem is not ProfileItem item) return;
        if (_app.Engine.DuplicateProfile(item.Id) is string id)
        {
            SelectInProfileList(id);
            ProfileStatus.Text = Localizer.Get("Profiles.Duplicated");
        }
    }

    private void DeleteProfileButton_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileList.SelectedItem is not ProfileItem item) return;
        if (!ConfirmationDialog.Ask(this, Localizer.Get("Profiles.Delete"),
                Localizer.Format("Profiles.DeleteQuestion", item.Name), warning: true))
            return;
        var error = _app.Engine.DeleteProfile(item.Id);
        ProfileStatus.Text = error ?? Localizer.Format("Profiles.Deleted", item.Name);
        SelectInProfileList(_app.Engine.ActiveProfile.Id);
    }

    // ---------------- name form (create / rename)

    private enum NameEditMode { None, Create, Rename }

    private NameEditMode _nameEditMode;
    private string? _renamingId;

    private void NewProfileButton_Click(object sender, RoutedEventArgs e) => OpenNameEditor(NameEditMode.Create);

    private void RenameProfileButton_Click(object sender, RoutedEventArgs e) => OpenNameEditor(NameEditMode.Rename);

    private void OpenNameEditor(NameEditMode mode)
    {
        var item = ProfileList.SelectedItem as ProfileItem;
        if (mode == NameEditMode.Rename && item is not { IsDefault: false }) return;
        _nameEditMode = mode;
        _renamingId = mode == NameEditMode.Rename ? item!.Id : null;
        NameEditorTitle.Text = mode == NameEditMode.Create ? Localizer.Get("Profiles.NewNameTitle") : Localizer.Format("Profiles.RenameTitle", item!.Name);
        NameConfirmButton.Content = mode == NameEditMode.Create ? Localizer.Get("Profiles.Create") : Localizer.Get("Profiles.SaveName");
        ProfileNameInput.Text = mode == NameEditMode.Create ? "" : item!.Name;
        NameEditorError.Visibility = Visibility.Collapsed;
        ProfileStatus.Text = "";
        NameEditor.Visibility = Visibility.Visible;
        ProfileCard.Visibility = Visibility.Collapsed;
        ProfileList.IsEnabled = false;
        NewProfileButton.IsEnabled = false;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            ProfileNameInput.Focus();
            ProfileNameInput.SelectAll();
        });
    }

    private void CloseNameEditor()
    {
        _nameEditMode = NameEditMode.None;
        _renamingId = null;
        NameEditor.Visibility = Visibility.Collapsed;
        ProfileCard.Visibility = Visibility.Visible;
        ProfileList.IsEnabled = true;
        NewProfileButton.IsEnabled = true;
    }

    private void NameCancelButton_Click(object sender, RoutedEventArgs e) => CloseNameEditor();

    private void NameConfirmButton_Click(object sender, RoutedEventArgs e) => ConfirmNameEditor();

    private void ProfileNameInput_TextChanged(object sender, TextChangedEventArgs e) =>
        NameEditorError.Visibility = Visibility.Collapsed;

    private void ProfileNameInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        ConfirmNameEditor();
    }

    private void ConfirmNameEditor()
    {
        string? error;
        string? selectId;
        string message;
        if (_nameEditMode == NameEditMode.Create)
        {
            error = _app.Engine.CreateProfile(ProfileNameInput.Text, out var id);
            selectId = id;
            if (error == null && id != null) _app.Engine.SetActiveProfile(id); // ready to configure right away
            message = Localizer.Get("Profiles.Created");
        }
        else if (_nameEditMode == NameEditMode.Rename && _renamingId != null)
        {
            error = _app.Engine.RenameProfile(_renamingId, ProfileNameInput.Text);
            selectId = _renamingId;
            message = Localizer.Get("Profiles.Renamed");
        }
        else
        {
            CloseNameEditor();
            return;
        }

        if (error != null)
        {
            NameEditorError.Text = error;
            NameEditorError.Visibility = Visibility.Visible;
            ProfileNameInput.Focus();
            return;
        }
        CloseNameEditor();
        if (selectId != null) SelectInProfileList(selectId);
        ProfileStatus.Text = message;
    }

    // ------------------------------------------------------------------ editor

    private void LoadEditor()
    {
        if (_selected is not ExtraButton b) return;
        _loading = true;
        EditorTitle.Text = b.ToString();
        EditorSubtitle.Text = Labels.ExtraButtonDescription(b);

        TypeCombo.SelectedIndex = Array.IndexOf(EditorTypes, _editing.Type);
        var targets = ControllerTargets.Parse(_editing.Controller);
        foreach (var (target, toggle) in _targetToggles) toggle.IsChecked = targets.Contains(target);
        ChordText.Text = _editing.Keys.Count == 0 ? "—" : KeyNames.Format(_editing.Keys);
        MediaCombo.SelectedIndex = (int)_editing.Media;
        MouseCombo.SelectedIndex = (int)_editing.Mouse;
        TextToType.Text = _editing.Text;
        CommandInput.Text = _editing.Command;
        ArgsInput.Text = _editing.Arguments;
        RepeatInput.Text = _editing.RepeatIntervalMs.ToString(CultureInfo.InvariantCulture);
        var mode = _editing.EffectiveMode;
        ModeOnce.IsChecked = mode == TriggerMode.Once;
        ModeHold.IsChecked = mode == TriggerMode.Hold;
        ModeRepeat.IsChecked = mode == TriggerMode.Repeat;
        TestStatus.Text = "";
        UpdatePanels();
        _loading = false;
    }

    private void UpdatePanels()
    {
        var t = _editing.Type;
        ControllerPanel.Visibility = t == ActionType.Controller ? Visibility.Visible : Visibility.Collapsed;
        if (t == ActionType.Controller)
            ControllerSelectionText.Text = _editing.ControllerOutput.Count == 0
                ? Localizer.Get("Editor.NoTargets")
                : "🎮 " + ControllerTargets.Format(_editing.Controller);
        TestButton.Visibility = t == ActionType.Controller ? Visibility.Collapsed : Visibility.Visible;
        KeyPanel.Visibility = t == ActionType.KeyChord ? Visibility.Visible : Visibility.Collapsed;
        MediaPanel.Visibility = t == ActionType.Media ? Visibility.Visible : Visibility.Collapsed;
        TextPanel.Visibility = t == ActionType.Text ? Visibility.Visible : Visibility.Collapsed;
        MousePanel.Visibility = t == ActionType.Mouse ? Visibility.Visible : Visibility.Collapsed;
        RunPanel.Visibility = t == ActionType.Run ? Visibility.Visible : Visibility.Collapsed;
        ModePanel.Visibility = t is ActionType.None or ActionType.Controller ? Visibility.Collapsed : Visibility.Visible;

        // A mouse button works like the real button (held while held) or repeats clicks: no "Uma vez".
        bool mouseButton = _editing.IsMouseButton;
        ModeOnce.Visibility = mouseButton ? Visibility.Collapsed : Visibility.Visible;
        var holdKey = mouseButton ? "Editor.ModeMouseButton" : "Editor.ModeHold";
        ModeHoldText.Text = Localizer.Get(holdKey);
        AutomationProperties.SetName(ModeHold, Localizer.Get(holdKey));
        ModeHold.IsEnabled = _editing.SupportsHold;
        var wanted = _editing.EffectiveMode;
        bool wasLoading = _loading;
        _loading = true;
        ModeOnce.IsChecked = wanted == TriggerMode.Once;
        ModeHold.IsChecked = wanted == TriggerMode.Hold;
        ModeRepeat.IsChecked = wanted == TriggerMode.Repeat;
        _loading = wasLoading;
        _editing.Mode = wanted;
    }

    private void TypeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || _selected == null || TypeCombo.SelectedIndex < 0) return;
        _editing.Type = EditorTypes[TypeCombo.SelectedIndex];
        UpdatePanels();
        Commit();
        if (_editing.Type == ActionType.KeyChord && _editing.Keys.Count == 0)
        {
            var target = _selected;
            // Only if the same button is still being edited when this runs.
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () => { if (_selected == target) RecordShortcut(); });
        }
    }

    private void AnyField_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || _selected == null) return;
        if (MediaCombo.SelectedItem is ComboBoxItem { Tag: MediaKey media }) _editing.Media = media;
        if (MouseCombo.SelectedItem is ComboBoxItem { Tag: MouseAction mouse }) _editing.Mouse = mouse;
        _editing.Text = TextToType.Text;
        _editing.Command = CommandInput.Text;
        _editing.Arguments = ArgsInput.Text;
        if (int.TryParse(RepeatInput.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ms))
            _editing.RepeatIntervalMs = Math.Clamp(ms, 30, 5000);
        _editing.Mode = ModeHold.IsChecked == true ? TriggerMode.Hold
                      : ModeRepeat.IsChecked == true ? TriggerMode.Repeat
                      : TriggerMode.Once;
        UpdatePanels();
        Commit();
    }

    private void Commit()
    {
        if (_selected is not ExtraButton b) return;
        _app.Engine.SetBinding(b, _editing);
        _hotspots[b].SetBinding(_editing);
    }

    // ---------------- controller targets ("Botão do controle")

    /// <summary>Toggle buttons for the targets, laid out like the controller (Xbox layout).</summary>
    private void BuildControllerTargets()
    {
        const int columns = 7, rows = 6;
        for (int c = 0; c < columns; c++) ControllerTargetGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
        for (int r = 0; r < rows; r++) ControllerTargetGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var layout = new (ControllerTarget Target, int Column, int Row)[]
        {
            (ControllerTarget.LT, 0, 0), (ControllerTarget.LB, 1, 0), (ControllerTarget.RB, 5, 0), (ControllerTarget.RT, 6, 0),
            (ControllerTarget.View, 2, 1), (ControllerTarget.Menu, 4, 1),
            (ControllerTarget.L3, 1, 2),
            (ControllerTarget.Y, 5, 2), (ControllerTarget.X, 4, 3), (ControllerTarget.B, 6, 3), (ControllerTarget.A, 5, 4),
            (ControllerTarget.Up, 2, 3), (ControllerTarget.Left, 1, 4), (ControllerTarget.Right, 3, 4), (ControllerTarget.Down, 2, 5),
            (ControllerTarget.R3, 4, 5),
        };
        foreach (var (target, column, row) in layout)
        {
            var toggle = new ToggleButton
            {
                Content = ControllerTargets.Label(target),
                Margin = new Thickness(2),
                Padding = new Thickness(0, 4, 0, 4),
                MinHeight = 32,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                ToolTip = Labels.ControllerTargetName(target),
            };
            AutomationProperties.SetName(toggle, Labels.ControllerTargetName(target));
            Grid.SetColumn(toggle, column);
            Grid.SetRow(toggle, row);
            toggle.Checked += ControllerTarget_Changed;
            toggle.Unchecked += ControllerTarget_Changed;
            ControllerTargetGrid.Children.Add(toggle);
            _targetToggles[target] = toggle;
        }
    }

    private void ControllerTarget_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || _selected == null) return;
        _editing.Controller = ControllerTargets.All
            .Where(t => _targetToggles[t].IsChecked == true)
            .Select(t => t.ToString())
            .ToList();
        UpdatePanels();
        Commit();
    }

    private void RecordButton_Click(object sender, RoutedEventArgs e) => RecordShortcut();

    private void RecordShortcut()
    {
        if (_selected is not ExtraButton target || _capturing) return;
        _capturing = true;
        try
        {
            // The profile can be switched from the tray while the dialog is open: the recording only
            // applies to the profile it was started for.
            var profileId = _app.Engine.ActiveProfile.Id;
            var binding = _editing.Clone();
            var dialog = new CaptureDialog { Owner = this };
            if (dialog.ShowDialog() == true && dialog.Result is { Count: > 0 } keys)
            {
                binding.Keys = keys;
                if (_app.Engine.SetBindingIfActive(profileId, target, binding) && _selected == target)
                {
                    _editing = binding;
                    ChordText.Text = KeyNames.Format(keys);
                    _hotspots[target].SetBinding(binding);
                }
                else
                {
                    TestStatus.Text = Localizer.Get("Editor.ProfileChangedDuringRecording");
                }
            }
        }
        finally
        {
            _capturing = false;
        }
    }

    private void BrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = Localizer.Get("Editor.BrowseTitle"),
            Filter = Localizer.Get("Dialog.FilterRunnable"),
        };
        if (dialog.ShowDialog(this) == true) CommandInput.Text = dialog.FileName; // triggers AnyField_Changed
    }

    private void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selected == null) return;
        _editing = new ButtonBinding();
        Commit();
        LoadEditor();
    }

    // ------------------------------------------------------------------ settings

    private void UnbindAllButton_Click(object sender, RoutedEventArgs e)
    {
        var profile = _app.Engine.ActiveProfile;
        if (ConfirmationDialog.Ask(this, Localizer.Get("Settings.UnbindAllTitle"),
                Localizer.Format("Settings.UnbindAllQuestion", profile.DisplayName), warning: true))
            _app.Engine.ClearProfile(profile.Id); // the profile named in the question
    }

    private void CloseToTrayCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _app.SetCloseToTray(CloseToTrayCheck.IsChecked == true);
    }

    private void LoadSettings()
    {
        _loading = true;
        PauseCheck.IsChecked = _app.Engine.Paused;
        CloseToTrayCheck.IsChecked = _app.Config.CloseToTray;
        ThemeCombo.SelectedIndex = (int)_app.Config.Theme;
        LanguageCombo.SelectedIndex = Array.IndexOf(LanguageSetting.All, LanguageSetting.Normalize(_app.Config.Language));
        UpdateLanguageStatus();
        NotifyCheck.IsChecked = _app.Config.NotifyConnection;
        AutoSwitchCheck.IsChecked = _app.Config.AutoSwitchByProgram;
        NotifyProfileSwitchCheck.IsChecked = _app.Config.NotifyProfileSwitch;
        MuteNotificationsCheck.IsChecked = _app.Config.MuteNotifications;
        UpdateNotificationChecks();
        CheckForUpdatesCheck.IsChecked = _app.Config.CheckForUpdates;
        RefreshUpdateStatus();
        CancelComboRecording(showMessage: false);
        ComboStatus.Visibility = Visibility.Collapsed;
        UpdateComboText();
        ElevatedCheck.IsChecked = _app.Config.RunElevated;
        ElevatedCheck.IsEnabled = Elevation.CanElevateSameUser || _app.Config.RunElevated;
        ElevatedStatus.Text = ElevationStatusText();
        SetAutostartStatus(null);
        RefreshAutostartCheck();
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = $"Ultimate BackBinds {version?.ToString(3)}";
        if (!_restoring) RestoreStatus.Visibility = Visibility.Collapsed;
        ConfigCopyStatus.Visibility = Visibility.Collapsed;
        UpdateControllerBackup();
        _loading = false;
    }

    // ---------------- configuration copy (export / import)

    private static string ConfigFileFilter => Localizer.Get("Dialog.FilterConfig");

    /// <summary>Success in the accent colour, failures in the warning colour.</summary>
    private void ShowConfigCopyStatus(string message, bool success)
    {
        ConfigCopyStatus.Text = message;
        ConfigCopyStatus.SetResourceReference(TextBlock.ForegroundProperty, success ? "Accent" : "Warn");
        ConfigCopyStatus.Visibility = Visibility.Visible;
    }

    private void ExportConfigButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = Localizer.Get("Settings.ExportConfigName"),
            Filter = ConfigFileFilter,
            DefaultExt = ".json",
            AddExtension = true,
            FileName = $"UltimateBackBinds-config-{DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.json",
        };
        if (dialog.ShowDialog(this) != true) return;
        var error = _app.Engine.ExportConfig(dialog.FileName);
        ShowConfigCopyStatus(error ?? Localizer.Format("Settings.ConfigSaved", System.IO.Path.GetFileName(dialog.FileName)), error == null);
    }

    private void ImportConfigButton_Click(object sender, RoutedEventArgs e)
    {
        if (_app.Config.IsReadOnlyFallback)
        {
            ShowConfigCopyStatus(Localizer.Get("Config.ImportReadOnly"), success: false);
            return;
        }
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = Localizer.Get("Settings.ImportConfigName"),
            Filter = ConfigFileFilter,
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != true) return;

        var imported = AppConfig.ParseImport(dialog.FileName, out var parseError);
        if (imported == null)
        {
            ShowConfigCopyStatus(parseError ?? Localizer.Get("Config.FileUnreadable"), success: false);
            return;
        }

        int profiles = imported.Profiles.Count;
        int runActions = imported.RunActionCount;
        var message =
            Localizer.Format("Settings.ImportQuestion", System.IO.Path.GetFileName(dialog.FileName),
                profiles == 1 ? Localizer.Get("Settings.ImportProfileCountOne") : Localizer.Format("Settings.ImportProfileCountMany", profiles)) +
            "\n\n" +
            (runActions == 0 ? ""
                : (runActions == 1 ? Localizer.Get("Settings.ImportRunWarningOne") : Localizer.Format("Settings.ImportRunWarningMany", runActions)) + "\n\n") +
            Localizer.Get("Settings.ImportElevationUnchanged");
        if (!ConfirmationDialog.Ask(this, Localizer.Get("Settings.ImportConfigName"), message, warning: runActions > 0)) return;

        var error = _app.ImportConfig(imported, out var copyName);
        if (error != null)
        {
            ShowConfigCopyStatus(error, success: false);
            return;
        }
        LoadSettings();
        var done = copyName != null ? Localizer.Format("Settings.ImportDone", copyName) : Localizer.Get("Settings.ImportDoneNoCopy");
        if (_app.LanguageChangePending) done += " " + Localizer.Get("Settings.LanguagePendingRestart");
        ShowConfigCopyStatus(done, success: true);
    }

    // ---------------- controller backup / restore

    private void UpdateControllerBackup()
    {
        var takenAt = ControllerBackup.TakenAt;
        RestoreControllerButton.IsEnabled = takenAt != null && !_restoring && !_controllerChannelUnavailable &&
                                            _app.Remap.Status != ControllerRemapStatus.Restoring;
        RestoreUnavailableText.Visibility = _controllerChannelUnavailable ? Visibility.Visible : Visibility.Collapsed;
        ControllerBackupText.Text = takenAt is DateTime t
            ? Localizer.Format("Settings.BackupTakenAt", t.ToString("d", CultureInfo.CurrentCulture), t.ToString("t", CultureInfo.CurrentCulture))
            : Localizer.Get("Settings.NoBackup");
    }

    /// <summary>Restore progress/success in the accent colour, failures in the warning colour.</summary>
    private void ShowRestoreStatus(string message, bool success)
    {
        RestoreStatus.Text = message;
        RestoreStatus.SetResourceReference(TextBlock.ForegroundProperty, success ? "Accent" : "Warn");
        RestoreStatus.Visibility = Visibility.Visible;
    }

    private async void RestoreControllerButton_Click(object sender, RoutedEventArgs e)
    {
        if (_restoring || _controllerChannelUnavailable || ControllerBackup.TakenAt is not DateTime takenAt) return;
        if (!ConfirmationDialog.Ask(this, Localizer.Get("Settings.RestoreController"),
                Localizer.Format("Settings.RestoreQuestion",
                    takenAt.ToString("d", CultureInfo.CurrentCulture), takenAt.ToString("t", CultureInfo.CurrentCulture))))
            return;

        _restoring = true;
        UpdateControllerBackup();
        ShowRestoreStatus(Localizer.Get("Settings.Restoring"), success: true);
        try
        {
            var result = await _app.Remap.RestoreAsync();
            ShowRestoreStatus(result.Message, result.Success);
        }
        catch (Exception ex)
        {
            Log.Write("Restaurar controle: " + ex);
            ShowRestoreStatus(Localizer.Get("Settings.RestoreUnexpected"), success: false);
        }
        finally
        {
            _restoring = false;
            UpdateControllerBackup();
        }
    }

    private void ThemeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ThemeCombo.SelectedIndex < 0) return;
        _app.SetTheme((AppTheme)ThemeCombo.SelectedIndex);
    }

    // ---------------- language

    private void LanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || LanguageCombo.SelectedIndex < 0) return;
        if (!_app.SetLanguage(LanguageSetting.All[LanguageCombo.SelectedIndex], out var language))
        {
            // Not saved: show the stored choice again and say why (no restart offer, no pending note).
            _loading = true;
            LanguageCombo.SelectedIndex = Array.IndexOf(LanguageSetting.All, LanguageSetting.Normalize(_app.Config.Language));
            _loading = false;
            UpdateLanguageStatus(Localizer.Get("Settings.LanguageNotSaved"));
            return;
        }
        UpdateLanguageStatus();
        if (language == Localizer.Language || RestartBlocked) return;
        // Asked only once the drop-down has closed and the selection has settled.
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => OfferRestart(language));
    }

    /// <summary>A controller restore or a combination recording is running: never restart then (the
    /// saved language waits for the next start and the pending note says so).</summary>
    private bool RestartBlocked =>
        _restoring || _app.Remap.Status == ControllerRemapStatus.Restoring || _comboRecording != 0 || _app.Combo.IsRecording;

    /// <summary>Offers to restart, in the newly chosen language (the one the user can read for sure).
    /// "Depois" is the default answer (Enter and Esc).</summary>
    private void OfferRestart(AppLanguage language)
    {
        // The choice may have changed again, or a blocking operation started, while this was queued.
        if (LanguageCombo.IsDropDownOpen)
        {
            // Still closing: ask once the drop-down is really gone.
            Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => OfferRestart(language)));
            return;
        }
        if (!IsVisible || RestartBlocked || !_app.LanguageChangePending ||
            LanguageSetting.Resolve(_app.Config.Language, Localizer.WindowsUiCulture) != language)
            return;
        bool restartNow = ConfirmationDialog.Ask(this,
            Localizer.GetIn(language, "Language.RestartTitle"),
            Localizer.GetIn(language, "Language.RestartQuestion"),
            Localizer.GetIn(language, "Language.RestartNow"),
            Localizer.GetIn(language, "Language.RestartLater"),
            warning: false, confirmIsDefault: false);
        if (!restartNow || RestartBlocked) return;
        if (_app.Restart()) return; // this instance is exiting
        UpdateLanguageStatus(Localizer.Get("Language.RestartFailed"));
    }

    /// <summary>Tells that a newly chosen language waits for the next start (or shows a problem).</summary>
    private void UpdateLanguageStatus(string? problem = null)
    {
        var text = problem ?? (_app.LanguageChangePending ? Localizer.Get("Settings.LanguagePendingRestart") : null);
        LanguageStatus.Text = text ?? "";
        LanguageStatus.SetResourceReference(TextBlock.ForegroundProperty, problem != null ? "Warn" : "Accent");
        LanguageStatus.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private string ElevationStatusText() =>
        Elevation.IsElevated ? Localizer.Get("Settings.ElevatedNow")
        : !Elevation.CanElevateSameUser ? Localizer.Get("Elevation.AdminAccountsOnly")
        : _app.Config.RunElevated ? Localizer.Get("Settings.ElevationDeclined")
        : "";

    /// <summary>Reads the autostart state off the UI thread (it may query the Task Scheduler).</summary>
    private async void RefreshAutostartCheck()
    {
        AutostartCheck.IsEnabled = false;
        bool enabled = await Task.Run(() => Autostart.IsEnabled);
        _loading = true;
        AutostartCheck.IsChecked = enabled;
        _loading = false;
        AutostartCheck.IsEnabled = true;
    }

    private async void AutostartCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool wanted = AutostartCheck.IsChecked == true;
        bool elevated = _app.Config.RunElevated;
        AutostartCheck.IsEnabled = false;
        var (error, enabled) = await Task.Run(() => (Autostart.Set(wanted, elevated), Autostart.IsEnabled));
        SetAutostartStatus(error);
        _loading = true;
        AutostartCheck.IsChecked = enabled;
        _loading = false;
        AutostartCheck.IsEnabled = true;
    }

    private void SetAutostartStatus(string? message)
    {
        AutostartStatus.Text = message ?? "";
        AutostartStatus.Visibility = message == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void NotifyCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _app.SetNotifyConnection(NotifyCheck.IsChecked == true);
    }

    private void AutoSwitchCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _app.SetAutoSwitchByProgram(AutoSwitchCheck.IsChecked == true);
        UpdateProfileCard();
    }

    private void NotifyProfileSwitchCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _app.SetNotifyProfileSwitch(NotifyProfileSwitchCheck.IsChecked == true);
    }

    private void MuteNotificationsCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        UpdateNotificationChecks();
        _app.SetMuteNotifications(MuteNotificationsCheck.IsChecked == true);
    }

    // ---------------- updates (spec §3 Updates)

    /// <summary>Newer version whose banner the user closed; shown again at the next start, for a newer
    /// version, or after "Procurar agora".</summary>
    private ReleaseVersion? _dismissedUpdate;

    private void CheckForUpdatesCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _app.SetCheckForUpdates(CheckForUpdatesCheck.IsChecked == true);
    }

    private void CheckNowButton_Click(object sender, RoutedEventArgs e)
    {
        _dismissedUpdate = null;
        var updates = _app.Updates;
        Task.Run(() => updates.CheckAsync(manual: true));
    }

    private void UpdateInstallButton_Click(object sender, RoutedEventArgs e)
    {
        // Disabled at once (a double click must not queue a second install); the next state change
        // re-enables it when the update fails or the installer closes without updating.
        UpdateInstallButton.IsEnabled = false;
        var updates = _app.Updates;
        Task.Run(updates.InstallAsync);
    }

    private void UpdatePageButton_Click(object sender, RoutedEventArgs e) =>
        ProjectLinks.OpenReleasePage(_app.Updates.State.Release?.PageUrl);

    private void UpdateDismissButton_Click(object sender, RoutedEventArgs e)
    {
        _dismissedUpdate = _app.Updates.State.Release?.Version;
        RefreshUpdateStatus();
    }

    /// <summary>The Settings line ("Versão 0.8.2 · Você está na versão mais recente") and the home banner,
    /// as described by <see cref="UpdateRules.Describe"/>.</summary>
    private void RefreshUpdateStatus()
    {
        var updates = _app.Updates;
        var state = updates.State;
        var view = updates.Describe(_dismissedUpdate);
        var release = state.Release;
        var current = updates.CurrentVersion.ToString();
        var version = release?.Version.ToString() ?? "";

        UpdateStatusText.Text = view.StatusKey == null
            ? Localizer.Format("Update.CurrentVersion", current)
            : Localizer.Format("Update.StatusLine", current, Localizer.Format(view.StatusKey, version));
        CheckNowButton.IsEnabled = view.CheckNowEnabled;

        if (!view.ShowBanner || release == null)
        {
            UpdateBanner.Visibility = Visibility.Collapsed;
            return;
        }
        UpdateBannerTitle.Text = Localizer.Format("Update.Available", version);
        UpdateBannerDetail.Text = view.DetailKey == null ? "" : Localizer.Format(view.DetailKey, state.DownloadPercent ?? 0);
        UpdateBannerDetail.Visibility = view.DetailKey == null ? Visibility.Collapsed : Visibility.Visible;
        UpdateBannerDetail.SetResourceReference(TextBlock.ForegroundProperty, view.DetailIsWarning ? "Warn" : "Muted");

        UpdateProgress.Visibility = view.ShowProgress ? Visibility.Visible : Visibility.Collapsed;
        UpdateProgress.IsIndeterminate = view.ProgressIndeterminate;
        UpdateProgress.Value = state.DownloadPercent ?? 0;

        UpdateInstallButton.Visibility = view.ShowInstall ? Visibility.Visible : Visibility.Collapsed;
        UpdateInstallButton.IsEnabled = view.InstallEnabled;
        AutomationProperties.SetName(UpdateInstallButton, Localizer.Format("Update.InstallName", version));
        UpdatePageButton.Visibility = view.ShowPage ? Visibility.Visible : Visibility.Collapsed;
        UpdateDismissButton.Visibility = view.ShowDismiss ? Visibility.Visible : Visibility.Collapsed;
        UpdateBanner.Visibility = Visibility.Visible;
    }

    /// <summary>The individual notification choices do not apply while everything is muted.</summary>
    private void UpdateNotificationChecks()
    {
        bool muted = MuteNotificationsCheck.IsChecked == true;
        NotifyCheck.IsEnabled = !muted;
        NotifyProfileSwitchCheck.IsEnabled = !muted;
    }

    // ---------------- controller combination that switches profile

    /// <summary>Id of the recording this window is waiting for (0 = none). Results of any other
    /// recording (e.g. one cancelled with Esc while its result was on the way) are ignored.</summary>
    private int _comboRecording;

    private void UpdateComboText()
    {
        if (_comboRecording != 0) return; // the live recording is shown instead
        uint combo = _app.Config.ProfileSwitchCombo;
        ComboText.Text = combo == 0 ? Localizer.Get("Settings.ComboOff") : Labels.ControllerCombo(combo);
        SetRecordComboButton(recording: false);
        RemoveComboButton.IsEnabled = combo != 0;
    }

    private void SetRecordComboButton(bool recording)
    {
        RecordComboButton.Content = recording ? Localizer.Get("Settings.CancelRecording") : Localizer.Get("Settings.RecordCombo");
        AutomationProperties.SetName(RecordComboButton,
            recording ? Localizer.Get("Settings.CancelRecordingName") : Localizer.Get("Settings.RecordComboName"));
    }

    private void ShowComboStatus(string message, bool success)
    {
        ComboStatus.Text = message;
        ComboStatus.SetResourceReference(TextBlock.ForegroundProperty, success ? "Accent" : "Warn");
        ComboStatus.Visibility = Visibility.Visible;
    }

    private void RecordComboButton_Click(object sender, RoutedEventArgs e)
    {
        if (_comboRecording != 0)
        {
            CancelComboRecording(showMessage: true);
            return;
        }
        int session = _app.Combo.StartRecording();
        if (session == 0) return; // exiting
        _comboRecording = session;
        SetRecordComboButton(recording: true);
        RemoveComboButton.IsEnabled = false;
        ShowComboStatus(Localizer.Get("Settings.ComboRecordingHint"), success: true);
        ComboText.Text = Localizer.Get("Settings.ComboHoldButtons");
    }

    private void OnComboRecordingProgress(int session, uint recorded)
    {
        if (session != _comboRecording || _comboRecording == 0) return;
        ComboText.Text = ControllerButtonMask.CountKnown(recorded) == 0 ? Localizer.Get("Settings.ComboHoldButtons") : Labels.ControllerCombo(recorded);
    }

    private void OnComboRecordingFinished(int session, uint combo)
    {
        if (session != _comboRecording || _comboRecording == 0) return; // cancelled meanwhile: no change
        _comboRecording = 0;
        if (combo == 0)
        {
            ShowComboStatus(Localizer.Get("Settings.ComboTooFew"), success: false);
        }
        else
        {
            _app.SetProfileSwitchCombo(combo);
            ShowComboStatus(Localizer.Format("Settings.ComboRecorded", Labels.ControllerCombo(combo)), success: true);
        }
        UpdateComboText();
    }

    private void CancelComboRecording(bool showMessage)
    {
        if (_comboRecording == 0) return;
        _comboRecording = 0; // a result already on its way is ignored
        _app.Combo.CancelRecording();
        UpdateComboText();
        if (showMessage) ShowComboStatus(Localizer.Get("Settings.ComboCancelled"), success: false);
        else ComboStatus.Visibility = Visibility.Collapsed;
    }

    private void RemoveComboButton_Click(object sender, RoutedEventArgs e)
    {
        CancelComboRecording(showMessage: false);
        _app.SetProfileSwitchCombo(0);
        ShowComboStatus(Localizer.Get("Settings.ComboRemoved"), success: true);
        UpdateComboText();
    }

    private void ElevatedCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var message = _app.SetRunElevated(ElevatedCheck.IsChecked == true);
        if (!IsLoaded) return; // the app is restarting elevated
        _loading = true;
        ElevatedCheck.IsChecked = _app.Config.RunElevated;
        _loading = false;
        ElevatedStatus.Text = message ?? ElevationStatusText();
    }

    // ------------------------------------------------------------------ test

    private void TestButton_Click(object sender, RoutedEventArgs e)
    {
        if (_editing.IsEmpty) { TestStatus.Text = Localizer.Get("Editor.TestFirst"); return; }
        StopTest();
        var binding = _editing.Clone();

        // Keyboard, text and mouse go to the focused window, so give the user time to switch to it.
        bool needsTarget = binding.Type is ActionType.KeyChord or ActionType.Text or ActionType.Mouse;
        if (!needsTarget)
        {
            BindingEngine.Execute(binding);
            TestStatus.Text = binding.Type == ActionType.Run ? Localizer.Get("Editor.TestOpening") : Localizer.Get("Editor.TestFired");
            return;
        }

        int remaining = 3;
        TestStatus.Text = Localizer.Format("Editor.TestCountdown", remaining);
        _testTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _testTimer.Tick += (_, _) =>
        {
            remaining--;
            if (remaining > 0) { TestStatus.Text = Localizer.Format("Editor.TestCountdown", remaining); return; }
            StopTest();
            Task.Run(() => BindingEngine.Execute(binding));
            TestStatus.Text = Localizer.Get("Editor.TestFired");
        };
        _testTimer.Start();
    }

    private void StopTest()
    {
        _testTimer?.Stop();
        _testTimer = null;
    }
}

/// <summary>
/// Minimal callout next to the figure: the button name and its current action. It is a real
/// Button (templated down to its box) so it is reachable with Tab/Enter and by screen readers.
/// </summary>
internal sealed class ButtonChip : Button
{
    private readonly Border _box;
    private readonly TextBlock _summary;

    public ButtonChip(ExtraButton button)
    {
        var template = new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };
        Template = template;
        Cursor = Cursors.Hand;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        var description = Labels.ExtraButtonDescription(button);
        // "Configurar R4 (botão atrás do RB)": only the first letter is lowered (button names stay).
        description = description.Length == 0 ? description : char.ToLower(description[0], CultureInfo.CurrentCulture) + description[1..];
        ToolTip = Localizer.Format("Chip.Tooltip", button, description);
        AutomationProperties.SetName(this, Localizer.Format("Chip.Name", button));


        var name = new TextBlock { Text = button.ToString(), FontSize = 17, FontWeight = FontWeights.SemiBold };
        name.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
        _summary = new TextBlock { FontSize = 15, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) };

        var stack = new StackPanel();
        stack.Children.Add(name);
        stack.Children.Add(_summary);
        _box = new Border
        {
            Padding = new Thickness(12, 6, 12, 7),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1.5),
            Child = stack,
        };
        Content = _box;
        SetHighlighted(false);
    }

    public void SetSummary(ButtonBinding binding)
    {
        _summary.Text = binding.Summary();
        _summary.SetResourceReference(TextBlock.ForegroundProperty, binding.IsEmpty ? "Muted" : "Accent");
        AutomationProperties.SetHelpText(this, _summary.Text);
    }

    public void SetHighlighted(bool highlighted)
    {
        _box.SetResourceReference(Border.BackgroundProperty, highlighted ? "CardBgSelected" : "CardBg");
        _box.SetResourceReference(Border.BorderBrushProperty, highlighted ? "Accent" : "CardBorder");
    }
}

/// <summary>One extra button on the rear view: its shape, callout line and chip, kept in sync.</summary>
internal sealed class ButtonHotspot
{
    private readonly Shape _shape;
    private readonly Polyline _line;
    private readonly ButtonChip _chip;
    private readonly DispatcherTimer _flashTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private bool _selected, _pressed, _hover, _flash;

    public event Action? Clicked;

    public ButtonHotspot(Shape shape, Polyline line, ButtonChip chip)
    {
        _shape = shape;
        _line = line;
        _chip = chip;
        _shape.Cursor = Cursors.Hand;
        _shape.StrokeThickness = 2;
        _shape.ToolTip = chip.ToolTip;

        foreach (UIElement element in new UIElement[] { shape, chip })
        {
            element.MouseEnter += (_, _) => { _hover = true; Refresh(); };
            element.MouseLeave += (_, _) => { _hover = false; Refresh(); };
        }
        shape.MouseLeftButtonUp += (_, _) => Clicked?.Invoke();
        chip.Click += (_, _) => Clicked?.Invoke();
        chip.GotKeyboardFocus += (_, _) => { _hover = true; Refresh(); };
        chip.LostKeyboardFocus += (_, _) => { _hover = chip.IsMouseOver; Refresh(); };
        _flashTimer.Tick += (_, _) => { _flashTimer.Stop(); _flash = false; Refresh(); };
        Refresh();
    }

    public void SetBinding(ButtonBinding binding) => _chip.SetSummary(binding);
    public void SetSelected(bool selected) { _selected = selected; Refresh(); }
    public void SetPressed(bool pressed) { _pressed = pressed; Refresh(); }

    /// <summary>Brief highlight when the button's action runs.</summary>
    public void Flash()
    {
        _flash = true;
        _flashTimer.Stop();
        _flashTimer.Start();
        Refresh();
    }

    private void Refresh()
    {
        bool active = _pressed || _flash;
        bool emphasis = _selected || _hover;
        _shape.SetResourceReference(Shape.FillProperty, active ? "Accent" : emphasis ? "AccentSoft" : "HotspotFill");
        _shape.SetResourceReference(Shape.StrokeProperty, "Accent");
        _shape.StrokeThickness = emphasis ? 3 : 2;
        _line.SetResourceReference(Shape.StrokeProperty, emphasis || active ? "Accent" : "Callout");
        _chip.SetHighlighted(emphasis || active);
    }
}
