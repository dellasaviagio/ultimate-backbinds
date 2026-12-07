using System.Linq;
using UltimateBackBinds.Core;

namespace UltimateBackBinds.UI.Localization;

/// <summary>Localised display names of media keys, mouse actions, buttons and combinations.</summary>
public static class Labels
{
    public static string Media(MediaKey m) => m switch
    {
        MediaKey.PlayPause => Localizer.Get("Media.PlayPause"),
        MediaKey.Next => Localizer.Get("Media.Next"),
        MediaKey.Previous => Localizer.Get("Media.Previous"),
        MediaKey.Stop => Localizer.Get("Media.Stop"),
        MediaKey.VolumeUp => Localizer.Get("Media.VolumeUp"),
        MediaKey.VolumeDown => Localizer.Get("Media.VolumeDown"),
        MediaKey.Mute => Localizer.Get("Media.Mute"),
        _ => m.ToString(),
    };

    public static string Mouse(MouseAction m) => m switch
    {
        MouseAction.Left => Localizer.Get("Mouse.Left"),
        MouseAction.Right => Localizer.Get("Mouse.Right"),
        MouseAction.Middle => Localizer.Get("Mouse.Middle"),
        MouseAction.Back => Localizer.Get("Mouse.Back"),
        MouseAction.Forward => Localizer.Get("Mouse.Forward"),
        MouseAction.WheelUp => Localizer.Get("Mouse.WheelUp"),
        MouseAction.WheelDown => Localizer.Get("Mouse.WheelDown"),
        _ => m.ToString(),
    };

    /// <summary>Where the extra button is on the controller ("Botão atrás do LB").</summary>
    public static string ExtraButtonDescription(ExtraButton b) => b switch
    {
        ExtraButton.L4 => Localizer.Get("ExtraButton.L4"),
        ExtraButton.R4 => Localizer.Get("ExtraButton.R4"),
        ExtraButton.PL => Localizer.Get("ExtraButton.PL"),
        ExtraButton.PR => Localizer.Get("ExtraButton.PR"),
        _ => b.ToString(),
    };

    /// <summary>Accessible name of a "Botão do controle" target toggle (screen readers do not read
    /// arrows well).</summary>
    public static string ControllerTargetName(ControllerTarget t) => t switch
    {
        ControllerTarget.Up => Localizer.Get("ControllerTarget.Up"),
        ControllerTarget.Down => Localizer.Get("ControllerTarget.Down"),
        ControllerTarget.Left => Localizer.Get("ControllerTarget.Left"),
        ControllerTarget.Right => Localizer.Get("ControllerTarget.Right"),
        _ => Localizer.Format("ControllerTarget.Button", t),
    };

    /// <summary>A profile-switch combination as shown to the user ("View + Menu"); the D-pad
    /// directions are localised, the other button names are the controller's own.</summary>
    public static string ControllerCombo(uint mask) =>
        string.Join(" + ", ControllerButtonMask.Names(mask).Select(ComboButtonName));

    private static string ComboButtonName(string name) => name switch
    {
        "Up" => Localizer.Get("ComboButton.Up"),
        "Down" => Localizer.Get("ComboButton.Down"),
        "Left" => Localizer.Get("ComboButton.Left"),
        "Right" => Localizer.Get("ComboButton.Right"),
        _ => name,
    };
}
