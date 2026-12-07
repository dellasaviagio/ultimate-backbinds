using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using UltimateBackBinds.UI.Localization;

namespace UltimateBackBinds.UI;

/// <summary>
/// Themed yes/no confirmation whose button captions come from the string tables (the system
/// MessageBox would show them in the Windows language instead of the app's). Esc always answers
/// with the cancel button; Enter answers with the default one.
/// </summary>
internal sealed class ConfirmationDialog : Window
{
    private bool _confirmed;

    private ConfirmationDialog(string title, string message, string confirmText, string cancelText, bool warning, bool confirmIsDefault)
    {
        Title = title;
        Width = 480;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "PanelBg");

        var text = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
        var body = new DockPanel();
        if (warning)
        {
            var icon = new TextBlock
            {
                Text = "", // Segoe Fluent Icons: Warning
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 28,
                Margin = new Thickness(0, 0, 16, 0),
                VerticalAlignment = VerticalAlignment.Top,
            };
            icon.SetResourceReference(TextBlock.ForegroundProperty, "Warn");
            DockPanel.SetDock(icon, Dock.Left);
            body.Children.Add(icon);
        }
        body.Children.Add(text);

        var confirm = new Button { Content = confirmText, MinWidth = 110, Padding = new Thickness(14, 6, 14, 6), IsDefault = confirmIsDefault };
        if (confirmIsDefault) confirm.SetResourceReference(StyleProperty, "AccentButtonStyle");
        confirm.Click += (_, _) => { _confirmed = true; Close(); };
        var cancel = new Button
        {
            Content = cancelText,
            MinWidth = 110,
            Padding = new Thickness(14, 6, 14, 6),
            Margin = new Thickness(8, 0, 0, 0),
            IsCancel = true,
            IsDefault = !confirmIsDefault,
        };
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        buttons.Children.Add(confirm);
        buttons.Children.Add(cancel);

        var root = new StackPanel { Margin = new Thickness(24, 22, 24, 20) };
        root.Children.Add(body);
        root.Children.Add(buttons);
        Content = root;

        Loaded += (_, _) => (confirmIsDefault ? confirm : cancel).Focus();
    }

    /// <summary>Asks a yes/no question ("Sim" / "Não" in the session language); the safe answer
    /// ("Não") is the default. Returns true for "Sim".</summary>
    public static bool Ask(Window? owner, string title, string message, bool warning = false) =>
        Ask(owner, title, message, Localizer.Get("Common.Yes"), Localizer.Get("Common.No"), warning, confirmIsDefault: false);

    /// <summary>Asks with custom button captions. Returns true when the confirm button was chosen.
    /// Safe from any thread (runs on the UI dispatcher).</summary>
    public static bool Ask(Window? owner, string title, string message, string confirmText, string cancelText,
        bool warning, bool confirmIsDefault)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess())
            return dispatcher.Invoke(() => Ask(owner, title, message, confirmText, cancelText, warning, confirmIsDefault));

        var dialog = new ConfirmationDialog(title, message, confirmText, cancelText, warning, confirmIsDefault);
        if (owner is { IsVisible: true })
        {
            dialog.Owner = owner;
        }
        else
        {
            // No visible owner (e.g. the window is in the tray): never leave the question hidden
            // behind other windows.
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dialog.ShowInTaskbar = true;
            dialog.Topmost = true;
            dialog.ContentRendered += (_, _) =>
            {
                dialog.Activate();
                dialog.Topmost = false;
            };
        }
        dialog.ShowDialog();
        return dialog._confirmed;
    }
}
