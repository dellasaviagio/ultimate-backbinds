using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using UltimateBackBinds.Core;
using UltimateBackBinds.UI.Localization;

namespace UltimateBackBinds.UI;

/// <summary>
/// Waits for the user to press a key combination and returns it when the keys are released. Any keys
/// combine (B + C, F11 + F12, Ctrl + K + C); a combination of only modifiers (e.g. just Shift) is
/// accepted too. Esc always cancels; "Usar Esc" records Esc itself. The rules live in
/// <see cref="ShortcutRecorder"/>.
///
/// While the dialog is focused, a low-level keyboard hook swallows the keys system-wide so shell
/// shortcuts (Win, Win+Tab, Alt+Tab…) are recorded instead of executed. The hook is removed whenever
/// the dialog loses focus (capture pauses and the partial combination is cleared) and installed
/// again when it is focused. If the hook cannot be installed, the dialog falls back to ordinary WPF
/// key events (shell shortcuts then still fire).
/// </summary>
public partial class CaptureDialog : Window
{
    private const int VK_SNAPSHOT = 0x2C;

    private static volatile bool _isOpen;

    private readonly ShortcutRecorder _recorder = new();
    private KeyboardCaptureHook? _hook;
    private bool _finished;
    private bool _usingFallback;

    /// <summary>
    /// True while a capture is actively listening (dialog focused). The engine suppresses actions
    /// meanwhile; a capture paused in the background does not block the bindings.
    /// </summary>
    public static bool IsOpen => _isOpen;

    /// <summary>Changes on every pause, so key events queued before it are ignored.</summary>
    private int _generation;

    public List<int>? Result { get; private set; }

    public CaptureDialog()
    {
        InitializeComponent();
        Activated += (_, _) => StartHook();
        Deactivated += (_, _) => PauseCapture(); // never swallow keys meant for another window
        Closed += (_, _) => { StopHook(); _isOpen = false; };
    }

    // ------------------------------------------------------------------ hook / fallback

    private void StartHook()
    {
        if (_finished) return;
        _isOpen = true;
        if (_hook != null || _usingFallback) return;
        try
        {
            _hook = new KeyboardCaptureHook();
            // The hook callback only decides to swallow; the recording logic (which may close the
            // dialog) runs afterwards on the dispatcher, outside the hook chain.
            int generation = _generation;
            _hook.KeyEvent += (vk, down) => Dispatcher.BeginInvoke(() =>
            {
                if (generation == _generation) OnKey(vk, down);
            });
        }
        catch (Exception ex)
        {
            Log.Write("Não foi possível capturar o teclado globalmente: " + ex.Message);
            _usingFallback = true;
            SystemHint.Text = Localizer.Get("Capture.FallbackHint");
            PreviewKeyDown += OnWpfKeyDown;
            PreviewKeyUp += OnWpfKeyUp;
        }
    }

    private void StopHook()
    {
        _hook?.Dispose();
        _hook = null;
    }

    /// <summary>Focus moved to another window: stop swallowing keys and forget the partial combination.</summary>
    private void PauseCapture()
    {
        StopHook();
        _isOpen = false;
        _generation++;
        if (_finished) return;
        _recorder.Clear();
        UpdateText();
    }

    private void OnWpfKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        OnKey(KeyInterop.VirtualKeyFromKey(RealKey(e)), true);
    }

    private void OnWpfKeyUp(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        int vk = KeyInterop.VirtualKeyFromKey(RealKey(e));
        // Print Screen only ever arrives as KeyUp through WPF.
        if (vk == VK_SNAPSHOT && !_recorder.Keys.Contains(vk)) OnKey(vk, true);
        OnKey(vk, false);
    }

    private static Key RealKey(KeyEventArgs e) => e.Key switch
    {
        Key.System => e.SystemKey,
        Key.ImeProcessed => e.ImeProcessedKey,
        Key.DeadCharProcessed => e.DeadCharProcessedKey,
        _ => e.Key,
    };

    // ------------------------------------------------------------------ recording

    private void OnKey(int vk, bool down)
    {
        if (_finished) return;
        switch (_recorder.Key(vk, down))
        {
            case ShortcutRecorderResult.Changed: UpdateText(); break;
            case ShortcutRecorderResult.Finished: Finish(_recorder.Keys.ToList()); break;
            case ShortcutRecorderResult.Cancelled: Finish(null); break;
        }
    }

    private void UpdateText()
    {
        var keys = _recorder.Keys;
        ComboText.Text = keys.Count == 0 ? "…" : KeyNames.Format(keys) + (_recorder.HasMainKey ? "" : " + …");
    }

    private void Finish(List<int>? keys)
    {
        if (_finished) return;
        _finished = true;
        StopHook();
        _isOpen = false;
        Result = keys is { Count: > 0 } ? keys : null;
        try { DialogResult = Result != null; }
        catch (InvalidOperationException) { Close(); } // not shown as a dialog (or already closing)
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e) => Finish(null);

    private void UseEscButton_Click(object sender, RoutedEventArgs e) =>
        Finish(_recorder.WithEscape());
}
