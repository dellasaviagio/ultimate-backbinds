using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using UltimateBackBinds.UI.Localization;

namespace UltimateBackBinds.Core;

/// <summary>Stored by name in config.json, so new values go at the end.</summary>
public enum ActionType { None, KeyChord, Media, Text, Mouse, Run, Controller }
public enum TriggerMode { Once, Hold, Repeat }
public enum MediaKey { PlayPause, Next, Previous, Stop, VolumeUp, VolumeDown, Mute }
public enum MouseAction { Left, Right, Middle, Back, Forward, WheelUp, WheelDown }
public enum AppTheme { System, Light, Dark }

public sealed class ButtonBinding
{
    public ActionType Type { get; set; } = ActionType.None;

    /// <summary>Virtual-key codes, modifiers first (Ctrl, Shift, Alt, Win), then the main key.</summary>
    public List<int> Keys { get; set; } = new();

    /// <summary>
    /// "Botão do controle": names of the standard controller buttons (<see cref="ControllerTarget"/>)
    /// this extra button outputs, held together. Written to the controller, never sent as PC input.
    /// </summary>
    public List<string> Controller { get; set; } = new();

    public MediaKey Media { get; set; } = MediaKey.PlayPause;
    public string Text { get; set; } = "";
    public MouseAction Mouse { get; set; } = MouseAction.Left;
    public string Command { get; set; } = "";
    public string Arguments { get; set; } = "";
    public TriggerMode Mode { get; set; } = TriggerMode.Once;
    public int RepeatIntervalMs { get; set; } = 100;

    /// <summary>"Hold" only makes sense for things that have a down and an up state.</summary>
    [JsonIgnore]
    public bool SupportsHold =>
        Type == ActionType.KeyChord ||
        (Type == ActionType.Mouse && Mouse is not (MouseAction.WheelUp or MouseAction.WheelDown));

    /// <summary>A mouse button (not the wheel): it works like the real button — held while the extra
    /// button is held — or repeats clicks; "Once" does not apply.</summary>
    [JsonIgnore]
    public bool IsMouseButton =>
        Type == ActionType.Mouse && Mouse is not (MouseAction.WheelUp or MouseAction.WheelDown);

    /// <summary>The trigger mode actually used: a mouse button set to "Once" works as "Hold".</summary>
    [JsonIgnore]
    public TriggerMode EffectiveMode =>
        IsMouseButton && Mode == TriggerMode.Once ? TriggerMode.Hold
        : Mode == TriggerMode.Hold && !SupportsHold ? TriggerMode.Once
        : Mode;

    [JsonIgnore]
    public bool IsEmpty =>
        Type == ActionType.None ||
        (Type == ActionType.KeyChord && Keys.Count == 0) ||
        (Type == ActionType.Text && Text.Length == 0) ||
        (Type == ActionType.Run && string.IsNullOrWhiteSpace(Command)) ||
        (Type == ActionType.Controller && ControllerTargets.Parse(Controller).Count == 0);

    /// <summary>Controller targets of a "Botão do controle" binding (empty for every other type).</summary>
    [JsonIgnore]
    public IReadOnlyList<ControllerTarget> ControllerOutput =>
        Type == ActionType.Controller ? ControllerTargets.Parse(Controller) : Array.Empty<ControllerTarget>();

    /// <summary>Short description shown on the chips ("Ctrl + Shift + M", "Abrir obs64").</summary>
    public string Summary() => Type switch
    {
        ActionType.None => Localizer.Get("Summary.None"),
        ActionType.Controller => ControllerOutput.Count == 0 ? Localizer.Get("Summary.NoTargets") : "🎮 " + ControllerTargets.Format(Controller),
        ActionType.KeyChord => Keys.Count == 0 ? Localizer.Get("Summary.NoShortcut") : KeyNames.Format(Keys),
        ActionType.Media => Labels.Media(Media),
        ActionType.Text => Text.Length == 0 ? Localizer.Get("Summary.EmptyText")
            : Localizer.Format("Summary.TypeText", Truncate(Text.Replace("\r", "").Replace("\n", "⏎"), 16)),
        ActionType.Mouse => Labels.Mouse(Mouse),
        ActionType.Run => string.IsNullOrWhiteSpace(Command) ? Localizer.Get("Summary.EmptyCommand")
            : Localizer.Format("Summary.Run", Truncate(ShortCommand(Command), 18)),
        _ => "",
    };

    public ButtonBinding Clone() => JsonSerializer.Deserialize<ButtonBinding>(JsonSerializer.Serialize(this, AppConfig.JsonOptions), AppConfig.JsonOptions)!;

    private static string Truncate(string s, int n) => s.Length <= n ? s : s.Substring(0, n - 1) + "…";

    private static string ShortCommand(string c)
    {
        c = c.Trim().Trim('"');
        try { if (File.Exists(c)) return Path.GetFileNameWithoutExtension(c); } catch { }
        return c;
    }
}

/// <summary>A named set of actions for the four extra buttons.</summary>
public sealed class Profile
{
    public const int MaxNameLength = 40;
    /// <summary>Stored name of the default profile (config contract); shown localised through
    /// <see cref="Localizer.DefaultProfileName"/>.</summary>
    public const string DefaultName = "Padrão";

    public string Id { get; set; } = NewId();
    public string Name { get; set; } = DefaultName;

    /// <summary>The permanent base profile: always named "Padrão", cannot be renamed or deleted.</summary>
    public bool IsDefault { get; set; }

    /// <summary>
    /// Executable file names (e.g. "game.exe") that activate this profile while in the foreground.
    /// A name belongs to one profile only; always empty for the default profile.
    /// </summary>
    public List<string> Programs { get; set; } = new();

    /// <summary>"Modo mouse" of this profile (off by default; repaired on load).</summary>
    public MouseModeSettings MouseMode { get; set; } = new();

    public Dictionary<ExtraButton, ButtonBinding> Bindings { get; set; } = new();

    public static string NewId() => Guid.NewGuid().ToString("N");

    public ButtonBinding Get(ExtraButton b)
    {
        if (!Bindings.TryGetValue(b, out var binding))
            Bindings[b] = binding = new ButtonBinding();
        return binding;
    }

    /// <summary>Deep copy of the actions and the mouse mode with a new id. Programs are not copied (a
    /// program activates one profile only).</summary>
    public Profile CopyAs(string name) => new()
    {
        Name = name,
        MouseMode = MouseModeSettings.CopyOf(MouseMode),
        Bindings = Bindings.ToDictionary(kv => kv.Key, kv => kv.Value.Clone()),
    };
}

public sealed class AppConfig
{
    public List<Profile> Profiles { get; set; } = new();

    public string? ActiveProfileId { get; set; }

    /// <summary>
    /// Set while a profile activated automatically (by the program in the foreground) is active: the
    /// profile to go back to. At start it becomes the active profile again and is cleared.
    /// </summary>
    public string? AutoReturnProfileId { get; set; }

    /// <summary>"Trocar de perfil automaticamente pelo programa em foco".</summary>
    public bool AutoSwitchByProgram { get; set; } = true;

    /// <summary>"Read keys" mask of the controller combination that activates the next profile; 0 = off.</summary>
    public uint ProfileSwitchCombo { get; set; }

    /// <summary>Tray notification when the profile changes automatically or by the combination.</summary>
    public bool NotifyProfileSwitch { get; set; } = true;

    /// <summary>"Silenciar todas as notificações": no Windows notification from the app at all.</summary>
    public bool MuteNotifications { get; set; }

    /// <summary>
    /// Bindings of v0.1–v0.2 configs (before profiles). Read once and moved into a "Padrão" profile;
    /// never written again.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<ExtraButton, ButtonBinding>? Bindings { get; set; }

    /// <summary>Closing the window keeps the app running in the tray (otherwise it exits).</summary>
    public bool CloseToTray { get; set; } = true;

    /// <summary>Colour scheme of the window; "System" follows the Windows app theme.</summary>
    public AppTheme Theme { get; set; } = AppTheme.System;

    /// <summary>Tray notification when the controller connects or disconnects.</summary>
    public bool NotifyConnection { get; set; } = true;

    /// <summary>Relaunch as administrator so actions also reach elevated windows.</summary>
    public bool RunElevated { get; set; }

    /// <summary>"Idioma": "System" (follow Windows), "pt", "en" or "es"; unknown values mean "System".
    /// Takes effect at the next start.</summary>
    public string Language { get; set; } = LanguageSetting.System;

    /// <summary>"Procurar atualizações automaticamente": ask GitHub for the latest release ~30 s after
    /// start and every 24 h (default on; missing in older files → on). Machine-local: not carried by a
    /// config import, so an imported copy never turns network access back on.</summary>
    public bool CheckForUpdates { get; set; } = true;

    [JsonIgnore]
    public Profile ActiveProfile => Profiles.FirstOrDefault(p => p.Id == ActiveProfileId) ?? Profiles[0];

    /// <summary>
    /// Migrates pre-profile configs and repairs missing/duplicate ids, names, the active id and null
    /// values inside bindings. Returns true when a pre-profile ("Bindings") config was migrated.
    /// </summary>
    private bool Normalize()
    {
        bool migrated = false;
        Profiles ??= new List<Profile>();
        Profiles.RemoveAll(p => p == null);
        if (Profiles.Count == 0)
        {
            Profiles.Add(new Profile { Name = Profile.DefaultName, IsDefault = true, Bindings = Bindings ?? new() });
            migrated = Bindings != null;
            if (Bindings is { Count: > 0 }) Log.Write("Ações da versão anterior movidas para o perfil \"Padrão\".");
        }
        else if (Bindings != null)
        {
            Log.Write("Config com perfis e também com \"Bindings\" antigos: os antigos foram ignorados.");
        }
        Bindings = null;

        var ids = new HashSet<string>();
        foreach (var profile in Profiles)
        {
            profile.MouseMode = MouseModeSettings.Normalize(profile.MouseMode); // missing/null → off, defaults
            profile.Bindings ??= new();
            foreach (var key in profile.Bindings.Where(kv => kv.Value == null).Select(kv => kv.Key).ToList())
                profile.Bindings.Remove(key);
            foreach (var binding in profile.Bindings.Values)
            {
                binding.Keys ??= new();
                binding.Controller = ControllerTargets.Normalize(binding.Controller); // unknown names dropped
                binding.Text ??= "";
                binding.Command ??= "";
                binding.Arguments ??= "";
                if (binding.IsMouseButton && binding.Mode == TriggerMode.Once) binding.Mode = TriggerMode.Hold;
            }
            if (string.IsNullOrWhiteSpace(profile.Id) || !ids.Add(profile.Id))
            {
                profile.Id = Profile.NewId();
                ids.Add(profile.Id);
            }
            profile.Name = string.IsNullOrWhiteSpace(profile.Name) ? "Perfil" : profile.Name.Trim();
            if (profile.Name.Length > Profile.MaxNameLength) profile.Name = profile.Name[..Profile.MaxNameLength];
        }
        // Exactly one default profile, always named "Padrão": the flagged one, else one already named
        // so. If there is neither, a new empty "Padrão" is added instead of renaming a user's profile.
        // Any other profile using that name gets a numbered name. Every rename is logged.
        var firstProfile = Profiles[0]; // fallback for an unknown active id (never the inserted empty default)
        var defaultProfile = Profiles.FirstOrDefault(p => p.IsDefault)
            ?? Profiles.FirstOrDefault(p => p.Name.Equals(Profile.DefaultName, StringComparison.CurrentCultureIgnoreCase));
        if (defaultProfile == null)
        {
            defaultProfile = new Profile { Name = Profile.DefaultName };
            Profiles.Insert(0, defaultProfile);
            Log.Write("Perfil \"Padrão\" criado (vazio); os perfis existentes não foram alterados.");
        }
        foreach (var profile in Profiles) profile.IsDefault = profile == defaultProfile;
        if (defaultProfile.Name != Profile.DefaultName)
        {
            Log.Write($"Perfil padrão \"{defaultProfile.Name}\" renomeado para \"{Profile.DefaultName}\".");
            defaultProfile.Name = Profile.DefaultName;
        }
        int suffix = 2;
        foreach (var profile in Profiles.Where(p => !p.IsDefault && p.Name.Equals(Profile.DefaultName, StringComparison.CurrentCultureIgnoreCase)))
        {
            while (Profiles.Any(p => p.Name.Equals($"{Profile.DefaultName} {suffix}", StringComparison.CurrentCultureIgnoreCase))) suffix++;
            Log.Write($"Perfil \"{profile.Name}\" renomeado para \"{Profile.DefaultName} {suffix}\" (o nome Padrão é reservado).");
            profile.Name = $"{Profile.DefaultName} {suffix++}";
        }

        if (Profiles.All(p => p.Id != ActiveProfileId)) ActiveProfileId = firstProfile.Id;

        // Programs: file names only, each in one profile, none for "Padrão".
        var programs = ProgramNames.NormalizeAll(Profiles.Select(p => (p.IsDefault, (IEnumerable<string?>?)p.Programs)).ToList());
        for (int i = 0; i < Profiles.Count; i++) Profiles[i].Programs = programs[i];
        ProfileSwitchCombo = ControllerButtonMask.NormalizeCombo(ProfileSwitchCombo);
        Language = LanguageSetting.Normalize(Language);
        // An unknown remembered profile means "Padrão" (as when going back at runtime).
        if (AutoReturnProfileId != null && Profiles.All(p => p.Id != AutoReturnProfileId)) AutoReturnProfileId = defaultProfile.Id;
        return migrated;
    }

    /// <summary>
    /// An automatic activation is never the starting point: the remembered profile (if it still
    /// exists; otherwise "Padrão") becomes active again and the field is cleared. Returns true when
    /// something changed.
    /// </summary>
    public bool RestoreProfileBeforeAutomaticSwitch()
    {
        if (AutoReturnProfileId == null) return false;
        var defaultId = (Profiles.FirstOrDefault(p => p.IsDefault) ?? Profiles[0]).Id;
        ActiveProfileId = AutomaticProfileState.StartProfileId(Profiles.Select(p => p.Id), defaultId, ActiveProfileId ?? "", AutoReturnProfileId);
        AutoReturnProfileId = null;
        return true;
    }

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Directory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "UltimateBackBinds");

    public static string FilePath => Path.Combine(Directory, "config.json");

    /// <summary>
    /// True when the file exists but could not be read (or backed up): saving is then disabled for this
    /// session, so the user's file is never replaced by defaults.
    /// </summary>
    [JsonIgnore]
    public bool IsReadOnlyFallback { get; private set; }

    public static AppConfig Load()
    {
        var config = LoadFile();
        if (config.Normalize() && !config.IsReadOnlyFallback && File.Exists(FilePath))
        {
            // First start after a pre-profile version: keep that file for a rollback, then save the
            // migrated config right away so the new profile keeps a stable id.
            try { File.Copy(FilePath, FilePath + ".v02.bak", overwrite: false); } catch (Exception ex) { Log.Write("Cópia v0.2 não criada: " + ex.Message); }
            config.Save();
        }
        return config;
    }

    private static AppConfig LoadFile()
    {
        if (!File.Exists(FilePath) && !RestoreInterruptedSave()) return new AppConfig();
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                var loaded = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(FilePath), JsonOptions) ?? new AppConfig();
                if (!loaded.UsesControllerActions()) KeepPreControllerCopy();
                return loaded;
            }
            catch (JsonException ex)
            {
                // Really invalid: keep a timestamped copy, then start fresh.
                var backup = $"{FilePath}.bad-{DateTime.Now:yyyyMMdd-HHmmss}";
                try
                {
                    File.Copy(FilePath, backup, overwrite: false);
                    Log.Write($"Config inválida ({ex.Message}); cópia guardada em {Path.GetFileName(backup)}. Criando uma nova.");
                    return new AppConfig();
                }
                catch (Exception copyEx)
                {
                    Log.Write($"Config inválida e sem cópia de segurança ({copyEx.Message}); o arquivo não será sobrescrito.");
                    return new AppConfig { IsReadOnlyFallback = true };
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Usually transient (antivirus, sync tools): retry before giving up.
                if (attempt < 5) { Thread.Sleep(200 * attempt); continue; }
                Log.Write("Não consegui ler a config; ela não será sobrescrita nesta sessão: " + ex.Message);
                return new AppConfig { IsReadOnlyFallback = true };
            }
        }
    }

    /// <summary>
    /// v0.3 cannot parse the "Controller" action type, so the first start of a version that has it
    /// keeps the readable file once as config.json.v03.bak (for a rollback), before anything is saved.
    /// </summary>
    private bool UsesControllerActions() =>
        (Profiles ?? new List<Profile>()).Where(p => p?.Bindings != null).SelectMany(p => p.Bindings.Values)
            .Concat(Bindings?.Values ?? Enumerable.Empty<ButtonBinding>())
            .Any(b => b?.Type == ActionType.Controller);

    private static void KeepPreControllerCopy()
    {
        var copy = FilePath + ".v03.bak";
        try
        {
            if (!File.Exists(copy)) File.Copy(FilePath, copy, overwrite: false);
        }
        catch (Exception ex)
        {
            Log.Write("Cópia v0.3 não criada: " + ex.Message);
        }
    }

    /// <summary>
    /// config.json missing but a save left .tmp (new content) or .bak (previous content) behind:
    /// put back the first one that parses. Returns true when config.json exists again.
    /// </summary>
    private static bool RestoreInterruptedSave()
    {
        foreach (var candidate in new[] { FilePath + ".tmp", FilePath + ".bak" })
        {
            try
            {
                if (!File.Exists(candidate)) continue;
                JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(candidate), JsonOptions);
                File.Copy(candidate, FilePath, overwrite: false);
                Log.Write($"Config restaurada de {Path.GetFileName(candidate)}.");
                return true;
            }
            catch (Exception ex)
            {
                Log.Write($"Não deu para restaurar {Path.GetFileName(candidate)}: {ex.Message}");
            }
        }
        return File.Exists(FilePath);
    }

    // ------------------------------------------------------------------ export / import

    /// <summary>Largest file accepted by <see cref="ParseImport"/>.</summary>
    public const long MaxImportBytes = 1024 * 1024;

    /// <summary>The configuration as written to config.json.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    /// <summary>
    /// Reads a configuration copy chosen by the user. Returns null and a message when the file is too
    /// large, not valid JSON or has no profiles/bindings. The result is repaired like a loaded config.
    /// </summary>
    public static AppConfig? ParseImport(string path, out string? error)
    {
        error = null;
        try
        {
            string json;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                // Length checked on the open stream, and the read is bounded by it.
                if (stream.Length > MaxImportBytes)
                {
                    error = Localizer.Get("Config.ImportTooLarge");
                    return null;
                }
                using var reader = new StreamReader(stream);
                var buffer = new char[MaxImportBytes + 1];
                int read = reader.ReadBlock(buffer, 0, buffer.Length);
                if (read > MaxImportBytes)
                {
                    error = Localizer.Get("Config.ImportTooLarge");
                    return null;
                }
                json = new string(buffer, 0, read);
            }
            var imported = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
            bool hasProfiles = imported?.Profiles != null && imported.Profiles.Any(p => p != null);
            if (imported == null || (!hasProfiles && imported.Bindings == null))
            {
                error = Localizer.Get("Config.ImportNoProfiles");
                return null;
            }
            imported.Normalize();
            imported.RestoreProfileBeforeAutomaticSwitch(); // a copy made while automatic starts in the remembered profile
            return imported;
        }
        catch (JsonException)
        {
            error = Localizer.Get("Config.ImportInvalid");
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            error = Localizer.Get("Config.ImportNotFound");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            error = Localizer.Format("Config.ImportReadFailed", ex.Message);
        }
        return null;
    }

    /// <summary>How many "Abrir programa / comando" actions the configuration has (shown before an import).</summary>
    [JsonIgnore]
    public int RunActionCount => Profiles.Sum(p => p.Bindings.Values.Count(b => b.Type == ActionType.Run));

    /// <summary>
    /// Takes profiles (with their programs) and preferences (the language included) from an imported
    /// configuration.
    /// "Executar como administrador" and "Procurar atualizações automaticamente" are machine-local and
    /// never imported; the imported active profile
    /// is a manual choice, so no automatic state is kept.
    /// </summary>
    public void ReplaceWith(AppConfig imported)
    {
        Profiles = imported.Profiles;
        ActiveProfileId = imported.ActiveProfileId;
        AutoReturnProfileId = null;
        Theme = imported.Theme;
        NotifyConnection = imported.NotifyConnection;
        CloseToTray = imported.CloseToTray;
        AutoSwitchByProgram = imported.AutoSwitchByProgram;
        ProfileSwitchCombo = imported.ProfileSwitchCombo;
        NotifyProfileSwitch = imported.NotifyProfileSwitch;
        MuteNotifications = imported.MuteNotifications;
        Language = imported.Language;
    }

    /// <summary>Copies config.json before an import replaces it. Returns the copy's file name, or null.</summary>
    public static string? KeepCopyBeforeImport()
    {
        if (!File.Exists(FilePath)) return null;
        var stamp = $"{FilePath}.pre-import-{DateTime.Now:yyyyMMdd-HHmmss}";
        var copy = stamp + ".bak";
        for (int n = 2; File.Exists(copy); n++) copy = $"{stamp}-{n}.bak"; // never overwrite an earlier copy
        File.Copy(FilePath, copy, overwrite: false);
        return Path.GetFileName(copy);
    }

    /// <summary>Atomic save; the previous version is kept as config.json.bak. Returns false when
    /// nothing was written (read-only fallback session or a write failure, which is logged).</summary>
    public bool Save()
    {
        if (IsReadOnlyFallback)
        {
            Log.Write("Config não salva: o arquivo original não pôde ser lido nesta sessão.");
            return false;
        }
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, ToJson());
            if (!File.Exists(FilePath))
            {
                File.Move(tmp, FilePath);
                return true;
            }
            try
            {
                File.Replace(tmp, FilePath, FilePath + ".bak", ignoreMetadataErrors: true);
            }
            catch (IOException)
            {
                // Replace may fail after moving config.json to .bak; only copy what is still there.
                if (File.Exists(FilePath)) File.Copy(FilePath, FilePath + ".bak", overwrite: true);
                File.Move(tmp, FilePath, overwrite: true);
            }
            return true;
        }
        catch (Exception ex)
        {
            Log.Write("Falha ao salvar config: " + ex.Message);
            return false;
        }
    }

}
