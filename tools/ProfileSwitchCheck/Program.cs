using System;
using System.Collections.Generic;
using System.Linq;
using UltimateBackBinds.Core;

// ProfileSwitchCheck — offline assertions for automatic profile switching (spec §2 "Troca automática
// de perfil", §3 Profile switching, configuration schema, §4). Pure computation on the linked rule
// files; it never touches Windows, the configuration, the log or a HID device.
// Exit code 0 only if every assertion passes.
static class Program
{
    private static int _failures;
    private static int _checks;

    private static void Check(string name, bool ok, string detail = "")
    {
        _checks++;
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}{(detail.Length > 0 ? "  -- " + detail : "")}");
        if (!ok) _failures++;
    }

    private const string Default = "padrao";
    private const string Game = "game";
    private const string Editor = "editor";
    private const string Work = "work";

    private static List<ProfileSwitchTarget> Profiles(bool withEditor = true)
    {
        var list = new List<ProfileSwitchTarget>
        {
            new(Default, true, Array.Empty<string>()),
            new(Game, false, new[] { "eldenring.exe", "Game2.EXE" }),
            new(Work, false, Array.Empty<string>()),
        };
        if (withEditor) list.Add(new ProfileSwitchTarget(Editor, false, new[] { "notepad.exe" }));
        return list;
    }

    private static string Show(AutomaticSwitch? s) => s == null ? "none" : $"{s.ProfileId} (return {s.ReturnProfileId ?? "-"})";

    private static int Main()
    {
        AutomaticRules();
        StartRestore();
        Cycle();
        Normalization();
        Masks();
        ComboDetection();
        ComboRecording();

        Console.WriteLine();
        if (_failures == 0)
        {
            Console.WriteLine($"ALL PASS ({_checks} checks)");
            return 0;
        }
        Console.WriteLine($"{_failures} of {_checks} checks FAILED");
        return 1;
    }

    private static void AutomaticRules()
    {
        var profiles = Profiles();

        // Auto activate + remember the previous profile; return when focus leaves.
        var state = new AutomaticProfileState();
        var s = state.OnForeground("ELDENRING.EXE", false, Work, profiles);
        Check("auto: linked program activates its profile (case-insensitive)", s is { ProfileId: Game, ReturnProfileId: Work }, Show(s));
        Check("auto: state is automatic", state.IsAutomatic && state.AutoProfileId == Game && state.ReturnProfileId == Work);
        s = state.OnForeground("eldenring.exe", false, Game, profiles);
        Check("auto: same program again does nothing", s == null, Show(s));
        s = state.OnForeground("explorer.exe", false, Game, profiles);
        Check("auto: non-matching program returns to the previous profile", s is { ProfileId: Work, IsReturn: true }, Show(s));
        Check("auto: state cleared after the return", !state.IsAutomatic && state.ReturnProfileId == null);
        s = state.OnForeground("chrome.exe", false, Work, profiles);
        Check("auto: non-matching program without automatic state does nothing", s == null, Show(s));

        // Own window ignored (also does not count as leaving the program).
        state = new AutomaticProfileState();
        state.OnForeground("eldenring.exe", false, Default, profiles);
        s = state.OnForeground(null, true, Game, profiles);
        Check("own window: no switch", s == null && state.IsAutomatic, Show(s));
        s = state.OnForeground("eldenring.exe", false, Game, profiles);
        Check("own window: back to the same program does nothing", s == null && state.AutoProfileId == Game, Show(s));

        // Manual switch while automatic: kept, the remembered profile forgotten.
        state = new AutomaticProfileState();
        state.OnForeground("eldenring.exe", false, Default, profiles);
        bool changed = state.OnProfilesChanged(ProfileChangeReason.Manual, Work);
        Check("manual: forgets the remembered profile", changed && !state.IsAutomatic && state.ReturnProfileId == null);
        s = state.OnForeground(null, true, Work, profiles);
        s ??= state.OnForeground("eldenring.exe", false, Work, profiles);
        Check("manual: back to the same program (via own window) keeps the user's choice", s == null, Show(s));
        s = state.OnForeground("explorer.exe", false, Work, profiles);
        Check("manual: leaving the program does not return", s == null, Show(s));
        s = state.OnForeground("eldenring.exe", false, Work, profiles);
        Check("manual: a later new focus of the program activates again", s is { ProfileId: Game, ReturnProfileId: Work }, Show(s));

        // Automatic and edit events.
        state = new AutomaticProfileState();
        state.OnForeground("eldenring.exe", false, Default, profiles);
        Check("events: automatic reason keeps the state", !state.OnProfilesChanged(ProfileChangeReason.Automatic, Game) && state.IsAutomatic);
        Check("events: edit keeps the state while the automatic profile is active", !state.OnProfilesChanged(ProfileChangeReason.Edit, Game) && state.IsAutomatic);
        Check("events: edit that changed the active profile (deleted) clears", state.OnProfilesChanged(ProfileChangeReason.Edit, Work) && !state.IsAutomatic);

        // Linked -> linked keeps the first return.
        state = new AutomaticProfileState();
        state.OnForeground("eldenring.exe", false, Work, profiles);
        s = state.OnForeground("notepad.exe", false, Game, profiles);
        Check("linked->linked: switches directly", s is { ProfileId: Editor, ReturnProfileId: Work }, Show(s));
        s = state.OnForeground("game2.exe", false, Editor, profiles);
        Check("linked->linked: keeps the first remembered profile", s is { ProfileId: Game, ReturnProfileId: Work }, Show(s));
        s = state.OnForeground("explorer.exe", false, Game, profiles);
        Check("linked->linked: return goes to the first remembered profile", s is { ProfileId: Work, IsReturn: true }, Show(s));

        // Linked -> linked after the remembered profile was deleted: remember "Padrão" instead.
        state = new AutomaticProfileState();
        state.OnForeground("eldenring.exe", false, Work, profiles);
        var profilesWithoutWork = profiles.Where(p => p.Id != Work).ToList();
        s = state.OnForeground("notepad.exe", false, Game, profilesWithoutWork);
        Check("linked->linked: deleted remembered profile becomes Padrao", s is { ProfileId: Editor, ReturnProfileId: Default }, Show(s));

        // Program of the profile already in use by hand: no automatic state.
        state = new AutomaticProfileState();
        s = state.OnForeground("eldenring.exe", false, Game, profiles);
        Check("already active: nothing to do and not automatic", s == null && !state.IsAutomatic, Show(s));

        // Missing return profile -> Padrão.
        state = new AutomaticProfileState();
        state.OnForeground("notepad.exe", false, Work, profiles);
        var withoutWork = profiles.Where(p => p.Id != Work).ToList();
        s = state.OnForeground("explorer.exe", false, Editor, withoutWork);
        Check("return: missing remembered profile goes to Padrao", s is { ProfileId: Default, IsReturn: true }, Show(s));

        // Unreadable process (protected) = no match.
        state = new AutomaticProfileState();
        state.OnForeground("eldenring.exe", false, Default, profiles);
        s = state.OnForeground(null, false, Game, profiles);
        Check("unreadable process counts as no match", s is { ProfileId: Default, IsReturn: true }, Show(s));

        // Padrão never matches, even if it lists a program.
        state = new AutomaticProfileState();
        var defaultWithProgram = new List<ProfileSwitchTarget> { new(Default, true, new[] { "x.exe" }), new(Work, false, Array.Empty<string>()) };
        s = state.OnForeground("x.exe", false, Work, defaultWithProgram);
        Check("Padrao (default) is never activated by a program", s == null, Show(s));

        // ForgetForeground: the same program is evaluated again (switching turned back on).
        state = new AutomaticProfileState();
        state.OnForeground("eldenring.exe", false, Game, profiles);
        state.ForgetForeground();
        s = state.OnForeground("eldenring.exe", false, Work, profiles);
        Check("turned on again: current program is evaluated", s is { ProfileId: Game }, Show(s));
    }

    private static void StartRestore()
    {
        var ids = new[] { Default, Game, Work };
        Check("start: remembered profile becomes active", AutomaticProfileState.StartProfileId(ids, Default, Game, Work) == Work);
        Check("start: missing remembered profile starts in Padrao (as the runtime return)",
            AutomaticProfileState.StartProfileId(ids, Default, Game, "gone") == Default);
        Check("start: no remembered profile keeps the saved active", AutomaticProfileState.StartProfileId(ids, Default, Work, null) == Work);

        Check("delete: deleting the remembered profile makes it Padrao",
            AutomaticProfileState.ReturnAfterDelete(Work, Work, Default) == Default);
        Check("delete: deleting another profile keeps the remembered one",
            AutomaticProfileState.ReturnAfterDelete(Work, Editor, Default) == Work);
        Check("delete: nothing remembered stays empty", AutomaticProfileState.ReturnAfterDelete(null, Work, Default) == null);
        // Runtime and start agree: a deleted remembered profile returns to Padrao in both.
        var runtime = new AutomaticProfileState();
        runtime.OnForeground("notepad.exe", false, Work, Profiles());
        var afterDelete = Profiles().Where(p => p.Id != Work).ToList();
        var back = runtime.OnForeground("explorer.exe", false, Editor, afterDelete);
        Check("delete: runtime return and start agree on Padrao",
            back?.ProfileId == Default &&
            AutomaticProfileState.StartProfileId(afterDelete.Select(p => p.Id), Default, Editor,
                AutomaticProfileState.ReturnAfterDelete(Work, Work, Default)) == Default);
    }

    private static void Cycle()
    {
        var ids = new[] { "a", "b", "c" };
        Check("next profile: in list order", ProfileCycle.Next(ids, "a") == "b");
        Check("next profile: wraps around", ProfileCycle.Next(ids, "c") == "a");
        Check("next profile: unknown active starts at the first", ProfileCycle.Next(ids, "x") == "a");
        Check("next profile: empty list", ProfileCycle.Next(Array.Empty<string>(), "a") == null);
    }

    private static void Normalization()
    {
        Check("program name: path stripped", ProgramNames.Normalize(@"C:\Games\Elden Ring\eldenring.exe") == "eldenring.exe");
        Check("program name: forward slashes and quotes", ProgramNames.Normalize("  \"D:/x/Game.exe\"  ") == "Game.exe");
        Check("program name: empty dropped", ProgramNames.Normalize("   ") == null && ProgramNames.Normalize(@"C:\dir\") == null && ProgramNames.Normalize(null) == null);
        Check("program name: 260 characters kept", ProgramNames.Normalize(new string('a', 256) + ".exe")?.Length == 260);
        Check("program name: over 260 characters dropped", ProgramNames.Normalize(new string('a', 257) + ".exe") == null);

        var lists = ProgramNames.NormalizeAll(new (bool, IEnumerable<string?>?)[]
        {
            (true, new[] { "padrao.exe" }),
            (false, new[] { "game.exe", @"C:\x\GAME.EXE", "", null, "tool.exe" }),
            (false, new[] { "Tool.exe", "other.exe", new string('b', 300) }),
            (false, null),
        });
        Check("normalize: default profile emptied", lists[0].Count == 0, string.Join(",", lists[0]));
        Check("normalize: duplicates and empty entries dropped", lists[1].SequenceEqual(new[] { "game.exe", "tool.exe" }), string.Join(",", lists[1]));
        Check("normalize: a name stays only in the first profile", lists[2].SequenceEqual(new[] { "other.exe" }), string.Join(",", lists[2]));
        Check("normalize: missing list becomes empty", lists[3].Count == 0);
        Check("normalize: a name listed only by the default is free for others",
            ProgramNames.NormalizeAll(new (bool, IEnumerable<string?>?)[] { (true, new[] { "a.exe" }), (false, new[] { "a.exe" }) })[1].SequenceEqual(new[] { "a.exe" }));
    }

    private const uint View = 0x8, Menu = 0x1, A = 0x2000, L4 = 0x00200000, R4 = 0x40000000;

    private static void Masks()
    {
        Check("names: View + Menu", ControllerButtonMask.Format(View | Menu) == "View + Menu", ControllerButtonMask.Format(View | Menu));
        Check("names: L4 + R4", ControllerButtonMask.Format(L4 | R4) == "L4 + R4", ControllerButtonMask.Format(L4 | R4));
        uint unknownBit = 0x00400000; // not in the table
        Check("names: unknown bits ignored", ControllerButtonMask.Format(View | unknownBit) == "View");
        Check("names: table has 22 buttons with distinct bits",
            ControllerButtonMask.Buttons.Count == 22 && ControllerButtonMask.Buttons.Select(b => b.Bit).Distinct().Count() == 22);
        Check("combo setting: fewer than 2 known buttons is off", ControllerButtonMask.NormalizeCombo(View) == 0 && ControllerButtonMask.NormalizeCombo(View | unknownBit) == 0);
        Check("combo setting: unknown bits dropped", ControllerButtonMask.NormalizeCombo(View | Menu | unknownBit) == (View | Menu));
        Check("combo setting: 0 stays off", ControllerButtonMask.NormalizeCombo(0) == 0);
    }

    private static void ComboDetection()
    {
        uint combo = View | Menu;
        var d = new ControllerComboDetector();
        d.SetCombo(combo, 0);

        var due = d.OnMask(View, 0);
        Check("combo: one button alone does not start", due == null);
        due = d.OnMask(combo, 100);
        Check("combo: exact set starts the 1 s hold", due == 1100, due?.ToString() ?? "null");
        Check("combo: not before 1 s", !d.Tick(1099));
        Check("combo: fires at 1 s", d.Tick(1100));
        Check("combo: fires once per hold", !d.Tick(5000) && d.OnMask(combo | 0x400000 /* unknown */, 5000) == null && !d.Tick(9000));
        d.OnMask(View, 9100); // one button released: re-armed
        due = d.OnMask(combo, 9200);
        Check("combo: re-armed after a release", due == 10200 && d.Tick(10200));

        d = new ControllerComboDetector();
        d.SetCombo(combo, 0);
        due = d.OnMask(combo | A, 0);
        Check("combo: an extra button prevents it", due == null && !d.Tick(2000));
        due = d.OnMask(combo, 2000);
        Check("combo: releasing the extra button starts the hold", due == 3000);
        d.OnMask(combo | A, 2500);
        Check("combo: extra button during the hold cancels it", !d.Tick(3000) && d.DueAt == null);
        d.OnMask(combo, 3100);
        Check("combo: hold restarts from the new exact match", !d.Tick(4000) && d.Tick(4100));

        d = new ControllerComboDetector();
        d.SetCombo(combo, 0);
        d.OnMask(combo, 0);
        d.OnMask(0, 500);
        Check("combo: released before 1 s does not fire", !d.Tick(1000));

        d = new ControllerComboDetector();
        d.SetCombo(View, 0);
        Check("combo: single-button combination is off", d.Combo == 0 && d.OnMask(View, 0) == null);

        d = new ControllerComboDetector();
        d.SetCombo(combo, combo); // set while held (e.g. right after recording)
        Check("combo: held while set must be released first", d.OnMask(combo, 0) == null && !d.Tick(5000));
        d.OnMask(0, 5000);
        Check("combo: then works normally", d.OnMask(combo, 5100) == 6100 && d.Tick(6100));
    }

    private static void ComboRecording()
    {
        var r = new ControllerComboRecorder(0, 0);
        Check("record: waits while nothing is pressed", r.Tick(5999) == ComboRecordingState.Recording);
        Check("record: ends after 6 s", r.Tick(6000) == ComboRecordingState.Finished && r.Result == 0);

        r = new ControllerComboRecorder(0, 0);
        r.OnMask(View, 100);
        r.OnMask(View | Menu, 300);
        r.OnMask(Menu, 600);
        Check("record: the buttons held together (largest set)", r.Recorded == (View | Menu));
        var state = r.OnMask(0, 700);
        Check("record: release does not end at once", state == ComboRecordingState.Recording && r.Tick(1699) == ComboRecordingState.Recording);
        Check("record: ends after 1 s released", r.Tick(1700) == ComboRecordingState.Finished && r.Result == (View | Menu));

        r = new ControllerComboRecorder(0, 0);
        r.OnMask(View, 100);
        r.OnMask(0, 200);
        r.OnMask(Menu, 900); // pressed again before 1 s: the release timer restarts
        r.OnMask(0, 1000);
        Check("record: a press within 1 s keeps recording", r.Tick(1900) == ComboRecordingState.Recording && r.Tick(2000) == ComboRecordingState.Finished);

        r = new ControllerComboRecorder(0, 0);
        r.OnMask(View, 100);
        r.OnMask(0, 200);
        r.OnMask(Menu, 400); // tapped one after the other, never held together
        r.OnMask(0, 500);
        Check("record: tapping View then Menu is not \"View + Menu\"",
            r.Tick(1500) == ComboRecordingState.Finished && r.Result == 0 && r.Recorded == Menu,
            ControllerButtonMask.Format(r.Recorded));

        r = new ControllerComboRecorder(0, 0);
        r.OnMask(View | Menu | A, 100);
        r.OnMask(View | Menu, 200); // releasing one button does not shrink the recorded set
        Check("record: a smaller set afterwards keeps the largest", r.Recorded == (View | Menu | A));

        r = new ControllerComboRecorder(0, 0);
        r.OnMask(View | Menu, 100);
        r.OnMask(0, 200);
        r.OnMask(L4 | R4, 500); // same size, later: wins the tie
        Check("record: on a tie the latest set wins", r.Recorded == (L4 | R4));

        r = new ControllerComboRecorder(0, 0);
        r.OnMask(L4, 100);
        r.OnMask(0, 200);
        Check("record: fewer than 2 buttons gives no combination", r.Tick(1200) == ComboRecordingState.Finished && r.Result == 0);

        r = new ControllerComboRecorder(0, 0);
        r.OnMask(L4 | 0x00400000, 100);
        Check("record: unknown bits ignored", r.Recorded == L4);

        r = new ControllerComboRecorder(0, 0);
        r.OnMask(L4 | R4, 100);
        Check("record: still held at 6 s ends with what was recorded", r.Tick(6000) == ComboRecordingState.Finished && r.Result == (L4 | R4));
    }
}
