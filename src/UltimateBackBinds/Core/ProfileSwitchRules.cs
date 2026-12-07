using System;
using System.Collections.Generic;
using System.Linq;

namespace UltimateBackBinds.Core;

// Pure rules of automatic profile switching (spec §2 "Troca automática de perfil", §3 Profile
// switching, configuration schema). No Win32, WPF, logging or file access: tools/ProfileSwitchCheck
// links this file and asserts the rules offline.

/// <summary>Why the engine raised <c>ProfilesChanged</c>.</summary>
public enum ProfileChangeReason
{
    /// <summary>Profiles were created, renamed, deleted, cleared or their programs changed. The
    /// active profile can change too (deleting the active profile activates a neighbour).</summary>
    Edit,

    /// <summary>The user chose the active profile (window, tray, controller combination, import).</summary>
    Manual,

    /// <summary>Activated by the program in the foreground, or back to the remembered profile.</summary>
    Automatic,
}

/// <summary>What the switching rules need to know about a profile.</summary>
public sealed record ProfileSwitchTarget(string Id, bool IsDefault, IReadOnlyList<string> Programs);

/// <summary>A switch decided by <see cref="AutomaticProfileState"/>.</summary>
/// <param name="ProfileId">Profile to activate automatically.</param>
/// <param name="ReturnProfileId">Profile to go back to afterwards (null when this is the return itself).</param>
public sealed record AutomaticSwitch(string ProfileId, string? ReturnProfileId)
{
    public bool IsReturn => ReturnProfileId == null;
}

/// <summary>
/// The automatic state: which profile was activated by the foreground program and which one to go
/// back to. Decisions are taken only when the (debounced) foreground process changes, so a manual
/// switch made while the same program stays in front (our own window does not count) is kept.
/// </summary>
public sealed class AutomaticProfileState
{
    private string? _lastProcess;
    private bool _hasLastProcess;

    /// <summary>Profile activated automatically and still active, or null.</summary>
    public string? AutoProfileId { get; private set; }

    /// <summary>Profile to re-activate when the foreground leaves the linked programs.</summary>
    public string? ReturnProfileId { get; private set; }

    public bool IsAutomatic => AutoProfileId != null;

    /// <summary>Forgets the remembered profile (the active profile is now the user's choice).</summary>
    public void Clear()
    {
        AutoProfileId = null;
        ReturnProfileId = null;
    }

    /// <summary>The next foreground change is evaluated even if it is the same program as before
    /// (used when automatic switching is turned on and at start).</summary>
    public void ForgetForeground()
    {
        _lastProcess = null;
        _hasLastProcess = false;
    }

    /// <summary>
    /// The engine reported a change it did not get from these rules. A manual switch always forgets
    /// the remembered profile; any other change does so once the active profile is no longer the
    /// automatic one (e.g. it was deleted). Returns true when the state changed.
    /// </summary>
    public bool OnProfilesChanged(ProfileChangeReason reason, string activeProfileId)
    {
        if (reason == ProfileChangeReason.Automatic || !IsAutomatic) return false;
        if (reason == ProfileChangeReason.Edit && activeProfileId == AutoProfileId) return false;
        Clear();
        return true;
    }

    /// <summary>
    /// A stable foreground window belongs to <paramref name="processName"/> (file name; null when it
    /// could not be read, which counts as "no match"). Returns the switch to make, or null. The state
    /// is updated as if the returned switch is made.
    /// </summary>
    public AutomaticSwitch? OnForeground(string? processName, bool isOwnProcess, string activeProfileId,
        IReadOnlyList<ProfileSwitchTarget> profiles)
    {
        if (isOwnProcess) return null; // the user can edit while a game runs
        var name = ProgramNames.Normalize(processName);
        if (_hasLastProcess && string.Equals(name, _lastProcess, StringComparison.OrdinalIgnoreCase)) return null;
        _lastProcess = name;
        _hasLastProcess = true;

        // The automatic profile stopped being active without these rules noticing: drop it.
        if (IsAutomatic && AutoProfileId != activeProfileId) Clear();

        var match = name == null ? null : profiles.FirstOrDefault(p => !p.IsDefault && ProgramNames.Contains(p.Programs, name));
        if (match != null)
        {
            if (match.Id == activeProfileId) return null; // already in use (by hand or automatically)
            // From one linked program to another: keep the first remembered profile ("Padrão" if it
            // was deleted meanwhile, the same rule as going back).
            var returnId = !IsAutomatic ? activeProfileId
                : profiles.Any(p => p.Id == ReturnProfileId) ? ReturnProfileId!
                : profiles.FirstOrDefault(p => p.IsDefault)?.Id ?? activeProfileId;
            AutoProfileId = match.Id;
            ReturnProfileId = returnId;
            return new AutomaticSwitch(match.Id, returnId);
        }

        if (!IsAutomatic) return null;
        var target = profiles.Any(p => p.Id == ReturnProfileId)
            ? ReturnProfileId!
            : profiles.FirstOrDefault(p => p.IsDefault)?.Id;
        Clear();
        return target == null || target == activeProfileId ? null : new AutomaticSwitch(target, null);
    }

    /// <summary>
    /// The profile a start begins in: an automatic activation is never the saved starting point, so
    /// the remembered profile becomes active again (the field is then cleared). A remembered profile
    /// that no longer exists means "Padrão", as when going back at runtime.
    /// </summary>
    public static string StartProfileId(IEnumerable<string> profileIds, string defaultProfileId, string activeProfileId,
        string? autoReturnProfileId)
    {
        if (autoReturnProfileId == null) return activeProfileId;
        return profileIds.Contains(autoReturnProfileId) ? autoReturnProfileId : defaultProfileId;
    }

    /// <summary>
    /// The remembered profile after <paramref name="deletedProfileId"/> was deleted: a deleted
    /// remembered profile becomes "Padrão" (the runtime return rule), anything else is kept.
    /// </summary>
    public static string? ReturnAfterDelete(string? autoReturnProfileId, string deletedProfileId, string defaultProfileId) =>
        autoReturnProfileId == deletedProfileId ? defaultProfileId : autoReturnProfileId;
}

public static class ProfileCycle
{
    /// <summary>The profile after the active one in list order, wrapping around; null for an empty list.</summary>
    public static string? Next(IReadOnlyList<string> profileIds, string activeProfileId)
    {
        if (profileIds.Count == 0) return null;
        int index = -1;
        for (int i = 0; i < profileIds.Count; i++)
            if (profileIds[i] == activeProfileId) { index = i; break; }
        return profileIds[(index + 1) % profileIds.Count];
    }
}

/// <summary>Executable names that activate a profile ("Programas que ativam este perfil").</summary>
public static class ProgramNames
{
    /// <summary>Longest name kept; longer entries are dropped.</summary>
    public const int MaxLength = 260;

    /// <summary>Trimmed file name without path (and without surrounding quotes), or null when empty or too long.</summary>
    public static string? Normalize(string? entry)
    {
        if (entry == null) return null;
        var name = entry.Trim().Trim('"').Trim();
        int slash = name.LastIndexOfAny(new[] { '\\', '/' });
        if (slash >= 0) name = name[(slash + 1)..].Trim();
        return name.Length == 0 || name.Length > MaxLength ? null : name;
    }

    public static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    public static bool Contains(IEnumerable<string> programs, string name) => programs.Any(p => Same(p, name));

    /// <summary>
    /// Normalizes the program lists of all profiles, in list order: names normalized, empty, too long
    /// and duplicate entries dropped, a name kept only in the first profile that lists it, and the
    /// default profile always empty. Returns one list per profile.
    /// </summary>
    public static List<List<string>> NormalizeAll(IReadOnlyList<(bool IsDefault, IEnumerable<string?>? Programs)> profiles)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<List<string>>(profiles.Count);
        foreach (var (isDefault, programs) in profiles)
        {
            var list = new List<string>();
            if (!isDefault && programs != null)
                foreach (var entry in programs)
                    if (Normalize(entry) is string name && taken.Add(name))
                        list.Add(name);
            result.Add(list);
        }
        return result;
    }
}
