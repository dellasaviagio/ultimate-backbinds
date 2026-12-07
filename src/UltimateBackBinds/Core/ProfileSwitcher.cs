using System;
using System.Linq;

namespace UltimateBackBinds.Core;

/// <summary>How the switcher changed the profile (for the "Perfil: …" notification).</summary>
public enum ProfileSwitchKind
{
    /// <summary>A linked program came to the foreground.</summary>
    Automatic,

    /// <summary>The foreground left the linked programs: back to the remembered profile.</summary>
    Return,

    /// <summary>The controller combination was held (counts as a manual switch).</summary>
    Combination,
}

/// <summary>
/// Owns the automatic profile state (spec §3 Profile switching): applies the decisions of
/// <see cref="AutomaticProfileState"/> to the foreground reported by <see cref="ForegroundWatcher"/>,
/// activates profiles through the engine's normal path (held input released, controller targets
/// applied by <see cref="ControllerRemap"/>) and forgets the remembered profile on any manual switch.
/// UI thread only.
/// </summary>
public sealed class ProfileSwitcher : IDisposable
{
    private readonly BindingEngine _engine;
    private readonly ForegroundWatcher _watcher;
    private readonly AutomaticProfileState _state = new();
    private bool _enabled;

    /// <summary>The switcher activated a profile: its display name and how. UI thread.</summary>
    public event Action<string, ProfileSwitchKind>? Switched;

    /// <summary>The automatic state changed (the active profile is or stopped being automatic). UI thread.</summary>
    public event Action? StateChanged;

    /// <summary>Must be created on the UI thread before other <c>ProfilesChanged</c> listeners, so they
    /// already see the updated automatic state.</summary>
    public ProfileSwitcher(BindingEngine engine, ForegroundWatcher watcher)
    {
        _engine = engine;
        _watcher = watcher;
        _engine.ProfilesChanged += OnProfilesChanged;
        _watcher.ForegroundChanged += OnForeground;
    }

    /// <summary>Id of the profile activated automatically while it is still active, or null.</summary>
    public string? AutomaticProfileId => _state.AutoProfileId;

    /// <summary>"Trocar de perfil automaticamente pelo programa em foco". Turning it off keeps the
    /// current profile as the user's choice.</summary>
    public void SetEnabled(bool enabled)
    {
        if (enabled == _enabled) return;
        _enabled = enabled;
        if (enabled)
        {
            _state.ForgetForeground();
            _watcher.Start(); // also evaluates the current foreground
            return;
        }
        _watcher.Stop();
        if (_state.IsAutomatic)
        {
            _state.Clear();
            _engine.ClearAutoReturnProfile();
            StateChanged?.Invoke();
        }
    }

    private void OnForeground(string? processName, bool isOwnProcess)
    {
        if (!_enabled) return;
        bool wasAutomatic = _state.IsAutomatic;
        var decision = _state.OnForeground(processName, isOwnProcess, _engine.ActiveProfile.Id, _engine.SwitchTargets());
        if (decision == null)
        {
            if (wasAutomatic != _state.IsAutomatic)
            {
                _engine.ClearAutoReturnProfile();
                StateChanged?.Invoke();
            }
            return;
        }
        // The state is already updated, so ProfilesChanged listeners see "(automático)" correctly.
        _engine.SetActiveProfile(decision.ProfileId, ProfileChangeReason.Automatic, decision.ReturnProfileId);
        StateChanged?.Invoke();
        var active = _engine.ActiveProfile;
        Log.Write(decision.IsReturn
            ? $"Troca automática: de volta ao perfil {active.Name}."
            : $"Troca automática: {processName} ativou o perfil {active.Name}.");
        Switched?.Invoke(active.DisplayName, decision.IsReturn ? ProfileSwitchKind.Return : ProfileSwitchKind.Automatic);
    }

    private void OnProfilesChanged(ProfileChangeReason reason)
    {
        if (_state.OnProfilesChanged(reason, _engine.ActiveProfile.Id))
        {
            _engine.ClearAutoReturnProfile(); // already cleared by a manual switch; covers the rest
            StateChanged?.Invoke();
        }
    }

    /// <summary>The controller combination was held: activate the next profile in list order (wrapping).
    /// Counts as a manual switch.</summary>
    public void SwitchToNextProfile()
    {
        var current = _engine.ActiveProfile.Id;
        var next = ProfileCycle.Next(_engine.ListProfiles().Select(p => p.Id).ToList(), current);
        if (next == null || next == current) return;
        _engine.SetActiveProfile(next, ProfileChangeReason.Manual);
        var active = _engine.ActiveProfile;
        Log.Write($"Combinação do controle: perfil {active.Name}.");
        Switched?.Invoke(active.DisplayName, ProfileSwitchKind.Combination);
    }

    public void Dispose()
    {
        _engine.ProfilesChanged -= OnProfilesChanged;
        _watcher.ForegroundChanged -= OnForeground;
        _watcher.Stop();
    }
}
