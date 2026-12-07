using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UltimateBackBinds.UI.Localization;

namespace UltimateBackBinds.Core;

/// <summary>
/// Turns button-mask changes into actions: fires on press, holds keys while pressed, or repeats.
/// Called from the device thread; all state is guarded by a single lock.
/// </summary>
public sealed class BindingEngine : IDisposable
{
    private readonly object _gate = new();
    private readonly AppConfig _config;
    private readonly Dictionary<ExtraButton, ButtonBinding> _held = new();
    private readonly Dictionary<ExtraButton, Timer> _repeaters = new();
    private uint _lastMask;
    private bool _paused;
    private bool _disposed;

    public BindingEngine(AppConfig config) => _config = config;

    /// <summary>When true, presses are reported to the UI but no action runs (e.g. our own window is focused).</summary>
    public Func<bool> IsSuppressed { get; set; } = () => false;

    public event Action<ExtraButton, bool>? ButtonStateChanged;
    public event Action<ExtraButton>? ActionFired;

    /// <summary>Profiles were added/removed/renamed, their programs changed, the active one changed, or
    /// its bindings were reset. Raised on the calling (UI) thread, outside the lock, with the reason
    /// (manual and automatic switches are told apart for <see cref="ProfileSwitcher"/>).</summary>
    public event Action<ProfileChangeReason>? ProfilesChanged;

    public bool Paused
    {
        get { lock (_gate) return _paused; }
        set { lock (_gate) { _paused = value; if (value) ReleaseAll(); } }
    }

    /// <summary>Binding of the active profile.</summary>
    public ButtonBinding GetBinding(ExtraButton b)
    {
        lock (_gate) return _config.ActiveProfile.Get(b).Clone();
    }

    /// <summary>A "Botão do controle" binding of the active profile was set, changed or replaced.
    /// Raised on the calling (UI) thread, outside the lock.</summary>
    public event Action? ControllerBindingChanged;

    /// <summary>Changes a binding of the active profile.</summary>
    public void SetBinding(ExtraButton b, ButtonBinding binding)
    {
        bool controllerChanged;
        lock (_gate) controllerChanged = StoreBinding(b, binding);
        if (controllerChanged) ControllerBindingChanged?.Invoke();
    }

    /// <summary>Returns true when the old or the new binding is a controller-button binding.</summary>
    private bool StoreBinding(ExtraButton b, ButtonBinding binding)
    {
        Release(b);
        var previous = _config.ActiveProfile.Get(b);
        var stored = binding.Clone();
        stored.Mode = stored.EffectiveMode; // e.g. a mouse button is never stored as "Once"
        _config.ActiveProfile.Bindings[b] = stored;
        Log.Write($"Ação de {b} ({_config.ActiveProfile.Name}): {binding.Type}");
        _config.Save();
        return previous.Type == ActionType.Controller || binding.Type == ActionType.Controller;
    }

    /// <summary>Controller targets of each extra button in the active profile (empty = not remapped).</summary>
    public IReadOnlyDictionary<ExtraButton, IReadOnlyList<ControllerTarget>> ActiveControllerTargets()
    {
        lock (_gate)
            return ExtraButtons.All.ToDictionary(b => b, b => _config.ActiveProfile.Get(b).ControllerOutput);
    }

    /// <summary>Releases every held key/button without changing the mask state (used before a
    /// controller config write, during which the mask is not updated).</summary>
    public void ReleaseHeld()
    {
        lock (_gate) ReleaseAll();
    }

    // ------------------------------------------------------------------ profiles

    /// <param name="ActionCount">How many of the four buttons have an action.</param>
    /// <param name="Programs">Executable names that activate the profile automatically.</param>
    public sealed record ProfileInfo(string Id, string Name, bool IsDefault, int ActionCount, IReadOnlyList<string> Programs)
    {
        /// <summary>The name shown to the user: the default profile (stored as "Padrão") is shown in
        /// the session language.</summary>
        public string DisplayName => IsDefault ? Localizer.DefaultProfileName : Name;
    }

    private static ProfileInfo Info(Profile p) =>
        new(p.Id, p.Name, p.IsDefault, p.Bindings.Values.Count(b => b != null && !b.IsEmpty), p.Programs.ToList());

    public IReadOnlyList<ProfileInfo> ListProfiles()
    {
        lock (_gate) return _config.Profiles.Select(Info).ToList();
    }

    public ProfileInfo ActiveProfile
    {
        get
        {
            lock (_gate) return Info(_config.ActiveProfile);
        }
    }

    /// <summary>
    /// Activates a profile. A manual switch (window, tray, controller combination) forgets any
    /// remembered profile; an automatic one stores <paramref name="autoReturnProfileId"/> (the profile
    /// to go back to; null when going back) so a start never begins in an automatic profile.
    /// </summary>
    public void SetActiveProfile(string id, ProfileChangeReason reason = ProfileChangeReason.Manual, string? autoReturnProfileId = null)
    {
        lock (_gate)
        {
            var profile = _config.Profiles.FirstOrDefault(p => p.Id == id);
            if (profile == null || profile.Id == _config.ActiveProfileId) return;
            ReleaseAll();
            _config.ActiveProfileId = profile.Id;
            _config.AutoReturnProfileId = reason == ProfileChangeReason.Automatic ? autoReturnProfileId : null;
            Log.Write(reason == ProfileChangeReason.Automatic ? $"Perfil ativo (automático): {profile.Name}" : $"Perfil ativo: {profile.Name}");
            _config.Save();
        }
        ProfilesChanged?.Invoke(reason);
    }

    /// <summary>Forgets the stored return profile (automatic switching turned off or overridden).</summary>
    public void ClearAutoReturnProfile()
    {
        lock (_gate)
        {
            if (_config.AutoReturnProfileId == null) return;
            _config.AutoReturnProfileId = null;
            _config.Save();
        }
    }

    /// <summary>Profiles in list order with their programs, for the switching rules.</summary>
    public IReadOnlyList<ProfileSwitchTarget> SwitchTargets()
    {
        lock (_gate) return _config.Profiles.Select(p => new ProfileSwitchTarget(p.Id, p.IsDefault, p.Programs.ToList())).ToList();
    }

    // ---------------- programs that activate a profile

    /// <summary>The profile (other than <paramref name="exceptId"/>) whose programs include the name, or null.</summary>
    public ProfileInfo? ProgramOwner(string program, string? exceptId = null)
    {
        if (ProgramNames.Normalize(program) is not string name) return null;
        lock (_gate)
        {
            var owner = _config.Profiles.FirstOrDefault(p => p.Id != exceptId && ProgramNames.Contains(p.Programs, name));
            return owner == null ? null : Info(owner);
        }
    }

    /// <summary>
    /// Links a program to a profile, moving it from the profile that had it (the caller confirms the
    /// move with the user first). Returns an error message for the user, or null.
    /// </summary>
    public string? AddProgram(string profileId, string program)
    {
        if (ProgramNames.Normalize(program) is not string name) return Localizer.Get("Profiles.InvalidProgramName");
        lock (_gate)
        {
            var profile = _config.Profiles.FirstOrDefault(p => p.Id == profileId);
            if (profile == null) return Localizer.Get("Profiles.NotFound");
            if (profile.IsDefault) return Localizer.Get("Profiles.DefaultHasNoPrograms");
            if (ProgramNames.Contains(profile.Programs, name)) return null;
            foreach (var other in _config.Profiles.Where(p => p != profile))
                if (other.Programs.RemoveAll(p => ProgramNames.Same(p, name)) > 0)
                    Log.Write($"Programa {name} saiu do perfil {other.Name}.");
            profile.Programs.Add(name);
            Log.Write($"Programa {name} ativa o perfil {profile.Name}.");
            _config.Save();
        }
        ProfilesChanged?.Invoke(ProfileChangeReason.Edit);
        return null;
    }

    public void RemoveProgram(string profileId, string program)
    {
        lock (_gate)
        {
            var profile = _config.Profiles.FirstOrDefault(p => p.Id == profileId);
            if (profile == null || profile.Programs.RemoveAll(p => ProgramNames.Same(p, program)) == 0) return;
            Log.Write($"Programa {program} não ativa mais o perfil {profile.Name}.");
            _config.Save();
        }
        ProfilesChanged?.Invoke(ProfileChangeReason.Edit);
    }

    /// <summary>Creates an empty profile with the given name. Returns an error message (and no id), or null.</summary>
    public string? CreateProfile(string name, out string? id)
    {
        id = null;
        name = (name ?? "").Trim();
        if (ValidateName(name) is string invalid) return invalid;
        lock (_gate)
        {
            if (NameTaken(name, exceptId: null)) return Localizer.Get("Profiles.NameTaken");
            var profile = new Profile { Name = name };
            _config.Profiles.Add(profile);
            id = profile.Id;
            Log.Write($"Perfil criado: {profile.Name}");
            _config.Save();
        }
        ProfilesChanged?.Invoke(ProfileChangeReason.Edit);
        return null;
    }

    /// <summary>1–40 characters and not a display name of the default profile in any language.</summary>
    /// <param name="currentName">The profile's name when renaming: a profile that already has a
    /// now-reserved name (from before v0.6) may keep it; only a new use of a reserved name is refused.</param>
    private static string? ValidateName(string name, string? currentName = null) =>
        name.Length == 0 ? Localizer.Get("Profiles.NameEmpty")
        : name.Length > Profile.MaxNameLength ? Localizer.Format("Profiles.NameTooLong", Profile.MaxNameLength)
        : Localizer.IsReservedProfileName(name) && !name.Equals(currentName, StringComparison.CurrentCultureIgnoreCase)
            ? Localizer.Format("Profiles.NameReserved", Localizer.DefaultProfileName)
        : null;


    private bool NameTaken(string name, string? exceptId) =>
        _config.Profiles.Any(p => p.Id != exceptId && p.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase));

    /// <summary>Copies a profile (with all its actions) and returns the copy's id, or null.</summary>
    public string? DuplicateProfile(string id)
    {
        string copyId;
        lock (_gate)
        {
            var source = _config.Profiles.FirstOrDefault(p => p.Id == id);
            if (source == null) return null;
            var copy = source.CopyAs(UniqueName(Truncate(Localizer.Format("Profiles.CopyName", Info(source).DisplayName))));
            _config.Profiles.Insert(_config.Profiles.IndexOf(source) + 1, copy);
            copyId = copy.Id;
            _config.Save();
        }
        ProfilesChanged?.Invoke(ProfileChangeReason.Edit);
        return copyId;
    }

    /// <summary>Renames a profile. Returns an error message for the user, or null.</summary>
    public string? RenameProfile(string id, string name)
    {
        name = (name ?? "").Trim();
        lock (_gate)
        {
            var profile = _config.Profiles.FirstOrDefault(p => p.Id == id);
            if (profile == null) return Localizer.Get("Profiles.NotFound");
            if (profile.IsDefault) return Localizer.Get("Profiles.DefaultCannotBeRenamed");
            if (ValidateName(name, currentName: profile.Name) is string invalid) return invalid;
            if (NameTaken(name, exceptId: id)) return Localizer.Get("Profiles.NameTaken");
            profile.Name = name;
            _config.Save();
        }
        ProfilesChanged?.Invoke(ProfileChangeReason.Edit);
        return null;
    }

    /// <summary>Deletes a profile (never the last one). Returns an error message, or null.</summary>
    public string? DeleteProfile(string id)
    {
        lock (_gate)
        {
            if (_config.Profiles.Count <= 1) return Localizer.Get("Profiles.AtLeastOne");
            var profile = _config.Profiles.FirstOrDefault(p => p.Id == id);
            if (profile == null) return Localizer.Get("Profiles.NotFound");
            if (profile.IsDefault) return Localizer.Get("Profiles.DefaultCannotBeDeleted");
            int index = _config.Profiles.IndexOf(profile);
            if (profile.Id == _config.ActiveProfileId)
            {
                ReleaseAll();
                _config.ActiveProfileId = _config.Profiles[index == 0 ? 1 : index - 1].Id;
                _config.AutoReturnProfileId = null; // the automatic profile (if it was one) is gone
            }
            else
            {
                // The remembered profile is gone: going back now means "Padrão" (start agrees).
                var defaultId = _config.Profiles.First(p => p.IsDefault).Id;
                _config.AutoReturnProfileId = AutomaticProfileState.ReturnAfterDelete(_config.AutoReturnProfileId, profile.Id, defaultId);
            }
            _config.Profiles.Remove(profile);
            Log.Write($"Perfil excluído: {profile.Name}");
            _config.Save();
        }
        ProfilesChanged?.Invoke(ProfileChangeReason.Edit);
        return null;
    }

    // ---------------- mouse mode (its input is sent by MouseModeController, never by the bindings)

    /// <summary>A profile's "Modo mouse" settings changed. Raised on the calling (UI) thread, outside the lock.</summary>
    public event Action? MouseModeChanged;

    /// <summary>A copy of a profile's mouse-mode settings (defaults when the profile does not exist).</summary>
    public MouseModeSettings GetMouseMode(string profileId)
    {
        lock (_gate)
            return (_config.Profiles.FirstOrDefault(p => p.Id == profileId)?.MouseMode ?? new MouseModeSettings()).Clone();
    }

    /// <summary>The active profile's id and a copy of its mouse-mode settings, read together.</summary>
    public (string ProfileId, MouseModeSettings Settings) ActiveMouseMode()
    {
        lock (_gate)
        {
            var profile = _config.ActiveProfile;
            return (profile.Id, profile.MouseMode.Clone());
        }
    }

    /// <summary>Stores a profile's mouse-mode settings (normalized; mouse mode uses them at once) and
    /// saves the configuration unless <paramref name="save"/> is false — then the caller persists them
    /// later with <see cref="SaveConfig"/> (e.g. after a slider settles). Returns false when the profile
    /// no longer exists.</summary>
    public bool SetMouseMode(string profileId, MouseModeSettings settings, bool save = true)
    {
        lock (_gate)
        {
            var profile = _config.Profiles.FirstOrDefault(p => p.Id == profileId);
            if (profile == null) return false;
            var stored = MouseModeSettings.Normalize(settings.Clone());
            bool switched = stored.Enabled != profile.MouseMode.Enabled;
            profile.MouseMode = stored;
            if (switched) Log.Write($"Modo mouse {(stored.Enabled ? "ligado" : "desligado")} no perfil {profile.Name}.");
            if (save) _config.Save();
        }
        MouseModeChanged?.Invoke();
        return true;
    }

    /// <summary>Removes every action of the given profile (the one the user confirmed, even if the
    /// active profile changed meanwhile).</summary>
    public void ClearProfile(string id)
    {
        lock (_gate)
        {
            var profile = _config.Profiles.FirstOrDefault(p => p.Id == id);
            if (profile == null) return;
            if (profile.Id == _config.ActiveProfileId) ReleaseAll();
            profile.Bindings.Clear();
            Log.Write($"Todas as ações do perfil {profile.Name} foram removidas.");
            _config.Save();
        }
        ProfilesChanged?.Invoke(ProfileChangeReason.Edit);
    }

    /// <summary>Changes a binding only if <paramref name="profileId"/> is still the active profile.</summary>
    public bool SetBindingIfActive(string profileId, ExtraButton b, ButtonBinding binding)
    {
        bool controllerChanged;
        lock (_gate)
        {
            if (_config.ActiveProfileId != profileId) return false;
            controllerChanged = StoreBinding(b, binding);
        }
        if (controllerChanged) ControllerBindingChanged?.Invoke();
        return true;
    }

    private string UniqueName(string baseName)
    {
        if (!_config.Profiles.Any(p => p.Name.Equals(baseName, StringComparison.CurrentCultureIgnoreCase))) return baseName;
        for (int i = 2; ; i++)
        {
            var candidate = Truncate(baseName, $" {i}");
            if (!_config.Profiles.Any(p => p.Name.Equals(candidate, StringComparison.CurrentCultureIgnoreCase))) return candidate;
        }
    }

    private static string Truncate(string name, string suffix = "")
    {
        int room = Profile.MaxNameLength - suffix.Length;
        return (name.Length > room ? name[..room].TrimEnd() : name) + suffix;
    }

    // ------------------------------------------------------------------ export / import

    /// <summary>Writes a copy of the whole configuration to <paramref name="path"/>. Returns an error, or null.</summary>
    public string? ExportConfig(string path)
    {
        string json;
        lock (_gate)
        {
            if (_config.IsReadOnlyFallback)
                return Localizer.Get("Config.ExportReadOnly");
            json = _config.ToJson();
        }
        var tmp = path + ".tmp";
        try
        {
            // Written next to the target first, so a failure never truncates an existing file.
            File.WriteAllText(tmp, json);
            File.Move(tmp, path, overwrite: true);
            Log.Write($"Cópia da configuração salva em {Path.GetFileName(path)}.");
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (Exception) { /* best effort */ }
            Log.Write("Cópia da configuração não salva: " + ex.Message);
            return Localizer.Format("Config.ExportFailed", ex.Message);
        }
    }

    /// <summary>
    /// Replaces profiles and preferences with an imported configuration (see <see cref="AppConfig.ReplaceWith"/>),
    /// after copying the current config.json. Returns an error (nothing changed), or null and the copy's name.
    /// </summary>
    public string? ImportConfig(AppConfig imported, out string? copyName)
    {
        copyName = null;
        lock (_gate)
        {
            if (_config.IsReadOnlyFallback)
                return Localizer.Get("Config.ImportReadOnly");
            try
            {
                copyName = AppConfig.KeepCopyBeforeImport();
            }
            catch (Exception ex)
            {
                Log.Write("Importação cancelada: cópia da configuração atual não criada: " + ex.Message);
                return Localizer.Get("Config.ImportCopyFailed");
            }
            ReleaseAll();
            // Snapshot so a failed write leaves the session exactly as it was (nothing half-imported).
            var previous = System.Text.Json.JsonSerializer.Deserialize<AppConfig>(_config.ToJson(), AppConfig.JsonOptions)!;
            var previousReturn = _config.AutoReturnProfileId;
            _config.ReplaceWith(imported);
            if (!_config.Save())
            {
                _config.ReplaceWith(previous);
                _config.AutoReturnProfileId = previousReturn;
                Log.Write("Importação desfeita: a configuração importada não pôde ser gravada.");
                return Localizer.Get("Config.ImportNotSaved");
            }
            Log.Write($"Configuração importada ({_config.Profiles.Count} perfis); cópia anterior: {copyName ?? "nenhuma"}.");
        }
        ProfilesChanged?.Invoke(ProfileChangeReason.Manual); // the imported active profile is the user's choice
        return null;
    }

    /// <summary>Persists the configuration after an application setting changed. Returns false when
    /// it was not written (see <see cref="AppConfig.Save"/>).</summary>
    public bool SaveConfig()
    {
        lock (_gate) return _config.Save();
    }

    public void OnMask(uint mask)
    {
        lock (_gate)
        {
            if (_disposed) return; // a last device read can arrive while the app is exiting
            foreach (var b in ExtraButtons.All)
            {
                uint m = ExtraButtons.Mask(b);
                bool now = (mask & m) != 0, was = (_lastMask & m) != 0;
                if (now == was) continue;
                ButtonStateChanged?.Invoke(b, now);
                if (now) Press(b); else Release(b);
            }
            _lastMask = mask;
        }
    }

    private void Press(ExtraButton b)
    {
        Release(b); // never orphan a held key or a timer of this button
        if (_paused || IsSuppressed()) return;
        var binding = _config.ActiveProfile.Get(b).Clone();
        // A controller-button binding lives in the controller: it never sends PC input (its bit only
        // shows up while the controller has not been updated yet).
        if (binding.IsEmpty || binding.Type == ActionType.Controller) return;

        var mode = binding.EffectiveMode;

        try
        {
            switch (mode)
            {
                case TriggerMode.Once:
                    Execute(binding);
                    break;
                case TriggerMode.Hold:
                    Down(binding);
                    _held[b] = binding;
                    StartTypematicRepeat(b, binding);
                    break;
                case TriggerMode.Repeat:
                    Execute(binding);
                    int interval = Math.Clamp(binding.RepeatIntervalMs, 30, 5000);
                    Timer? repeater = null;
                    repeater = new Timer(_ =>
                    {
                        lock (_gate)
                        {
                            // Only this press's timer: a callback queued before a release and a new
                            // press must not fire the previous binding once more.
                            if (!_paused && _repeaters.TryGetValue(b, out var current) && ReferenceEquals(current, repeater))
                                Execute(binding);
                        }
                    }, null, interval, interval);
                    _repeaters[b] = repeater; // assigned under the lock, before any callback can run
                    break;
            }
            ActionFired?.Invoke(b);
        }
        catch (Exception ex)
        {
            Log.Write($"Erro ao executar ação de {b}: {ex}");
        }
    }

    private void Release(ExtraButton b)
    {
        if (_held.Remove(b, out var binding)) Up(binding);
        if (_repeaters.Remove(b, out var timer)) timer.Dispose();
    }

    private void ReleaseAll()
    {
        foreach (var b in ExtraButtons.All) Release(b);
    }

    /// <summary>Runs an action once (also used by the "Testar" button).</summary>
    public static void Execute(ButtonBinding binding)
    {
        switch (binding.Type)
        {
            case ActionType.KeyChord: InputSender.Chord(binding.Keys); break;
            case ActionType.Media: InputSender.Media(binding.Media); break;
            case ActionType.Text: InputSender.TypeText(binding.Text); break;
            case ActionType.Mouse: InputSender.MouseClick(binding.Mouse); break;
            case ActionType.Run: Task.Run(() => Launcher.Run(binding.Command, binding.Arguments)); break;
        }
    }

    /// <summary>
    /// A physical keyboard keeps re-sending a held key (typematic repeat); keys injected with
    /// SendInput do not, so text fields and games that rely on repeats saw a single press. While a
    /// shortcut is held, the main (last, non-modifier) key is re-sent as key-down only, after the
    /// Windows keyboard delay and at the Windows repeat rate, until the button is released.
    /// </summary>
    private void StartTypematicRepeat(ExtraButton b, ButtonBinding binding)
    {
        if (binding.Type != ActionType.KeyChord || binding.Keys.Count == 0) return;
        int mainKey = binding.Keys[^1];
        if (KeyNames.IsModifier(mainKey)) return; // modifiers do not auto-repeat in practice
        var (delay, period) = InputSender.TypematicTiming();
        _repeaters[b] = new Timer(_ =>
        {
            lock (_gate)
            {
                if (_paused || !_held.TryGetValue(b, out var held) || !ReferenceEquals(held, binding)) return;
                InputSender.KeyRepeat(mainKey);
            }
        }, null, delay, period);
    }

    private static void Down(ButtonBinding binding)
    {
        if (binding.Type == ActionType.KeyChord) InputSender.ChordDown(binding.Keys);
        else if (binding.Type == ActionType.Mouse) InputSender.MouseDown(binding.Mouse);
    }

    private static void Up(ButtonBinding binding)
    {
        if (binding.Type == ActionType.KeyChord) InputSender.ChordUp(binding.Keys);
        else if (binding.Type == ActionType.Mouse) InputSender.MouseUp(binding.Mouse);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            ReleaseAll();
        }
    }
}

public static class Launcher
{
    /// <summary>Raised (on any thread) with the command when it could not be opened.</summary>
    public static event Action<string>? Failed;

    /// <summary>
    /// Opens a file, folder, URL or program through the shell; if the shell can't resolve it
    /// (e.g. "shutdown /h"), runs it as a hidden cmd.exe command line instead.
    /// </summary>
    public static bool Run(string command, string arguments)
    {
        command = (command ?? "").Trim();
        arguments ??= "";
        if (command.Length == 0) return false;
        if (Elevation.MustLaunchUnelevated)
        {
            // Administrator mode: never start the user's commands elevated (config.json can be edited
            // by any program running as the user). Fail closed when de-elevation is not possible.
            if (UnelevatedLauncher.TryRun(command, arguments)) return true;
            Log.Write($"\"{command}\" não foi aberto: não deu para abri-lo sem privilégios de administrador.");
            Failed?.Invoke(command);
            return false;
        }
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = command.Trim('"'),
                Arguments = arguments,
                UseShellExecute = true,
            })?.Dispose();
            return true;
        }
        catch (Win32Exception)
        {
            try
            {
                var line = arguments.Length > 0 ? $"{command} {arguments}" : command;
                Process.Start(new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = "/c " + line,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                })?.Dispose();
                return true;
            }
            catch (Exception ex)
            {
                Log.Write($"Falha ao executar \"{command}\": {ex.Message}");
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Falha ao abrir \"{command}\": {ex.Message}");
        }
        Failed?.Invoke(command);
        return false;
    }
}
