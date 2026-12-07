using System;
using System.Collections.Generic;
using System.Linq;
using UltimateBackBinds.Core;
using UltimateBackBinds.UI.Localization;
using WinForms = System.Windows.Forms;

namespace UltimateBackBinds.UI;

/// <summary>Notification-area icon with Abrir / Perfil / Pausar atalhos / Sair (localised).</summary>

internal sealed class TrayIcon : IDisposable
{
    private readonly App _app;
    private readonly WinForms.NotifyIcon _icon;
    private readonly WinForms.ToolStripMenuItem _pauseItem;
    private readonly WinForms.ToolStripMenuItem _profilesItem = new(Localizer.Get("Common.Profile"));
    private System.Drawing.Icon _normal = AppIcon.Create(false);
    private System.Drawing.Icon _paused = AppIcon.Create(true);
    private bool _balloonShown;
    private bool _isPaused;
    private string? _status;
    private string? _profileName;
    private bool _profileAutomatic;

    /// <summary>NotifyIcon tooltip limit kept by this app (older Windows Forms versions allow 63).</summary>
    private const int MaxTooltip = 63;

    public TrayIcon(App app)
    {
        _app = app;
        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add(Localizer.Get("Tray.Open"), null, (_, _) => _app.ShowMainWindow());
        menu.Items.Add(_profilesItem);
        _pauseItem = new WinForms.ToolStripMenuItem(Localizer.Get("Common.PauseShortcuts"), null, (_, _) => _app.SetPaused(!_app.Engine.Paused));
        menu.Items.Add(_pauseItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(Localizer.Get("Tray.Exit"), null, (_, _) => _app.ExitApp());

        _icon = new WinForms.NotifyIcon
        {
            Icon = _normal,
            Text = "Ultimate BackBinds",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) => { if (e.Button == WinForms.MouseButtons.Left) _app.ShowMainWindow(); };
    }

    /// <summary>"Perfil" submenu: one item per profile, the active one checked (and marked
    /// "(automático)" when it was activated by the program in the foreground); also the tooltip.</summary>
    public void SetProfiles(IReadOnlyList<BindingEngine.ProfileInfo> profiles, string activeId, string? automaticId)
    {
        var active = profiles.FirstOrDefault(p => p.Id == activeId);
        _profileName = active?.DisplayName;
        _profileAutomatic = active != null && active.Id == automaticId;
        UpdateText();
        // May be called from one of these items' own Click handler: rebuild after it returns.
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => RebuildProfiles(profiles, activeId, automaticId));
    }

    private void RebuildProfiles(IReadOnlyList<BindingEngine.ProfileInfo> profiles, string activeId, string? automaticId)
    {
        var old = new List<WinForms.ToolStripItem>();
        foreach (WinForms.ToolStripItem item in _profilesItem.DropDownItems) old.Add(item);
        _profilesItem.DropDownItems.Clear();
        foreach (var item in old) item.Dispose();
        foreach (var profile in profiles)
        {
            var id = profile.Id;
            var label = id == automaticId ? Localizer.Format("Profile.AutomaticLabel", profile.DisplayName) : profile.DisplayName;
            var item = new WinForms.ToolStripMenuItem(label.Replace("&", "&&"))
            {
                Checked = id == activeId,
            };
            item.Click += (_, _) => _app.Engine.SetActiveProfile(id);
            _profilesItem.DropDownItems.Add(item);
        }
    }

    public void SetPaused(bool paused)
    {
        _pauseItem.Checked = paused;
        _icon.Icon = paused ? _paused : _normal;
        _isPaused = paused;
        UpdateText();
    }

    public void SetStatus(string status)
    {
        _status = status;
        UpdateText();
    }

    /// <summary>"Ultimate BackBinds — conectado" plus the active profile on a second line; the profile
    /// name is shortened when the whole text would not fit.</summary>
    private void UpdateText()
    {
        var header = _status != null ? Localizer.Format("Tray.TooltipStatus", _status) : "Ultimate BackBinds";
        if (_isPaused) header = Localizer.Format("Tray.TooltipPaused", header);
        if (header.Length > MaxTooltip) header = header[..MaxTooltip];
        var line = "";
        if (_profileName is string name)
        {
            // Room left for the name once the localised "Perfil: … (automático)" wording is counted.
            int room = MaxTooltip - header.Length - 1 - ProfileLine("").Length;
            if (name.Length > room) name = room > 1 ? name[..(room - 1)] + "…" : "";
            if (name.Length > 0) line = "\n" + ProfileLine(name);
        }
        _icon.Text = header + line;
    }

    private string ProfileLine(string name) =>
        Localizer.Format("Common.ProfileLine", _profileAutomatic ? Localizer.Format("Profile.AutomaticLabel", name) : name);

    /// <summary>Shown once, the first time the window is closed to the tray.</summary>
    public void ShowStillRunningHint()
    {
        if (_balloonShown || _app.Config.MuteNotifications) return;
        _balloonShown = true;
        _icon.ShowBalloonTip(3000, "Ultimate BackBinds", Localizer.Get("Tray.StillRunningHint"), WinForms.ToolTipIcon.Info);
    }

    /// <summary>Short Windows notification (shown as a toast on Windows 10/11); nothing when the user
    /// muted the app's notifications.</summary>
    public void Notify(string title, string text, bool warning = false)
    {
        if (_app.Config.MuteNotifications) return;
        _icon.ShowBalloonTip(4000, title, text, warning ? WinForms.ToolTipIcon.Warning : WinForms.ToolTipIcon.Info);
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _normal.Dispose();
        _paused.Dispose();
    }
}
