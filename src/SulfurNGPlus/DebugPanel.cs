using System;
using System.Linq;
using BepInEx.Configuration;
using PerfectRandom.Sulfur.Core;
using SulfurNGPlus.Profiles;
using SulfurNGPlus.Rules;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using static UnityEngine.GUILayout;

namespace SulfurNGPlus;

internal sealed class DebugPanel
{
    private const LockStatePadlock Lock = (LockStatePadlock)122;
    private readonly ConfigEntry<KeyboardShortcut> shortcut;
    private readonly Diagnostics log;
    private DeveloperSession? visit;
    private GameManager? owner;
    private Profile? overlay;
    private Expedition? snapshot;
    private int scene, cancelFrame = -1;
    private Action? queued;
    private Action? confirmation;
    private string question = "", message = "", environment = "";
    private Vector2 scroll;
    private int tab;
    private int[] draft = Array.Empty<int>();
    private Area selected;
    private string sin = "5", seed = "42", count = "10000";
    private EnhancementSample? sample;
    private bool sampling;
    private int weaponTier = 1;
    private string weaponMessage = "";
    public Profile? Current => visit?.Current;
    public bool IsOpen => owner != null;
    public bool Armed => visit?.Armed == true;

    public void Refresh(Profile profile)
    {
        visit?.Refresh(profile);
        draft = profile.Progress.Selection.Ranks.ToArray();
    }

    public DebugPanel(ConfigEntry<KeyboardShortcut> shortcut, Diagnostics log)
    {
        if (Enum.IsDefined(typeof(LockStatePadlock), Lock))
            throw new InvalidOperationException("Developer padlock is in use.");
        this.shortcut = shortcut;
        this.log = log;
    }

    public void Enter(ProfileStore store, Profile profile, Area lastArea)
    {
        Close();
        visit = new DeveloperSession(store, profile, log.Record);
        scene = SceneManager.GetActiveScene().handle;
        selected = lastArea;
        sin = profile.Progress.Selection.Sin.ToString();
        sample = null;
        tab = 0;
    }

    public void Leave()
    {
        Close();
        visit?.Close();
        visit = null;
        sample = null;
    }

    private static bool Pressed(KeyboardShortcut shortcut)
    {
        var keyboard = Keyboard.current;
        if (keyboard == null || shortcut.MainKey == KeyCode.None) return false;
        bool Read(KeyCode code, bool down)
        {
            var name = code.ToString().Replace("Control", "Ctrl").Replace("Alpha", "Digit");
            if (!Enum.TryParse<Key>(name, out var key) || !Enum.IsDefined(typeof(Key), key) || key == Key.None)
                return false;
            return down ? keyboard[key].wasPressedThisFrame : keyboard[key].isPressed;
        }
        return Read(shortcut.MainKey, true) && shortcut.Modifiers.All(m => Read(m, false));
    }

    public bool AllowCancel()
    {
        if (cancelFrame == Time.frameCount) return false;
        if (owner == null) return true;
        cancelFrame = Time.frameCount;
        Close();
        return false;
    }

    public void Tick(GameManager gm, string raw, Profile profile, Expedition? attempt)
    {
        environment = raw;
        snapshot = attempt;
        if (visit != null && scene != SceneManager.GetActiveScene().handle)
        {
            Close();
            visit.Disarm();
            scene = SceneManager.GetActiveScene().handle;
            return;
        }
        if (owner != null)
        {
            if (owner != gm ||
                gm.gameState != GameState.Paused || !gm.IsPlayerAtChurch || Current != profile ||
                Pressed(shortcut.Value) || Keyboard.current?.escapeKey.wasPressedThisFrame == true)
            {
                Close();
                return;
            }
            var next = queued;
            queued = null;
            try { next?.Invoke(); }
            catch (ArgumentException) when (visit?.LastSave != "FAILED")
            { message = "Invalid request. Check the ranks, cap and selected tier."; }
            catch (Exception error)
            {
                log.Error("developer_action", error);
                message = "Action failed. Check the log and reload the slot before retrying.";
                visit?.Close();
            }
            if (sampling && sample != null)
            {
                sample.Step();
                if (sample.Done == sample.Total)
                {
                    sampling = false;
                    log.Record($"event=sample source=simulation seed={sample.Seed} sin={sample.Rewards.Sin} count={sample.Done}");
                }
            }
            return;
        }
        if (cancelFrame == Time.frameCount || gm.gameState != GameState.Running || gm.PlayerControllerLocked || gm.IsPausePrevented ||
            !Pressed(shortcut.Value)) return;
        if (!gm.IsPlayerAtChurch)
        {
            overlay = overlay == null ? profile : null;
            return;
        }
        if (visit == null) return;
        owner = gm;
        draft = profile.Progress.Selection.Ranks.ToArray();
        message = "";
        gm.ModifyControllerLock(Lock, true);
        gm.ModifyCursorState(Lock, true);
        gm.ModifyGamePauseState(Lock, true);
        log.Record("event=modal_open source=developer");
    }

    public void Close()
    {
        queued = confirmation = null;
        sampling = false;
        overlay = null;
        var gm = owner;
        owner = null;
        if (gm == null) return;
        cancelFrame = Time.frameCount;
        // Release only locks owned by this panel, even after an intermediate failure.
        void Release(Action<LockStatePadlock, bool> release)
        {
            try { release(Lock, false); }
            catch (Exception e) { log.Error("unlock", e); }
        }
        Release(gm.ModifyGamePauseState);
        Release(gm.ModifyCursorState);
        Release(gm.ModifyControllerLock);
        log.Record("event=modal_close source=developer");
    }

    private void Queue(Action action, string? confirm = null)
    {
        if (queued != null) return;
        if (confirm == null) queued = action;
        else queued = () => { confirmation = action; question = confirm; };
    }

    private void EditButton(string text, Edit action, int tier = 0, int[]? ranks = null, bool confirm = false)
    {
        if (!Button(text)) return;
        var session = visit!;
        var expected = session.Current;
        var area = selected;
        var values = ranks?.ToArray();
        Queue(() =>
        {
            if (session != visit || expected != session.Current || !session.Armed) return;
            session.Execute(expected, action, tier, values, area);
            log.UpdateProfile(session.Current);
            message = session.LastDecision;
            draft = session.Current.Progress.Selection.Ranks.ToArray();
        }, confirm ? $"{text}? This changes the saved NG+ profile in slot {expected.Slot}." : null);
    }

    public void Draw()
    {
        if (overlay != null)
        {
            var s = overlay.Progress.Selection;
            GUI.Box(new Rect(12, 12, 480, 82), $"NG+ diagnostics | Slot {overlay.Slot} | {environment} | {Campaign.Resolve(environment)}\n" +
                $"NG+{s.Tier}   Selected Sin {s.Sin}/{s.Cap}   Read only\n" +
                (snapshot == null ? "No campaign attempt" : $"Run {snapshot.AttemptId:N}   Sin {snapshot.Selection.Sin}/{snapshot.Selection.Cap}"));
        }
        if (visit == null) return;
        if (visit.Armed) GUI.Box(new Rect(12, 12, 245, 30), $"TEST  |  Slot {visit.Current.Slot} armed");
        if (owner == null) return;

        var oldEnabled = GUI.enabled;
        var oldDepth = GUI.depth;
        float w = Mathf.Min(760, Screen.width - 24), h = Mathf.Min(720, Screen.height - 80);
        GUI.depth = -80;
        BeginArea(new Rect((Screen.width - w) / 2, (Screen.height - h) / 2, w, h), GUI.skin.box);
        try
        {
            var p = visit.Current;
            var state = p.Progress;
            Label($"SULFUR NG+    /    DEVELOPER    |    Slot {p.Slot}   rev {p.Revision}   gen {state.SlotGeneration:N}");
            Label($"NG+{state.Tier}     Sin {state.Selection.Sin}/{state.Selection.Cap}     " +
                $"Areas {state.Cleared.Count}/{Progression.RequiredAreas.Count}     {environment}     " +
                $"Save: {visit.LastSave}     {(p.TestModified ? "TEST DATA" : "")}");
            Label("Expedition hooks active: combat, passive loot/XP bonuses and weapon enhancement. TEST applies only to developer fixtures.");
            if (visit.Closed)
            {
                Label("Editing disabled. Reload this slot before continuing.");
            }
            else if (confirmation != null)
            {
                Label(question);
                if (Button("Confirm")) Queue(confirmation);
                if (Button("Back")) Queue(() => { });
                if (queued != null) confirmation = null;
            }
            else
            {
                if (!visit.Armed && Button($"Arm disposable slot {p.Slot} for this Church visit"))
                {
                    var session = visit;
                    Queue(() => session.Arm(p.Slot, state.SlotGeneration),
                        $"Confirm disposable save {p.Slot} / {state.SlotGeneration:N}. Test profile changes persist.");
                }
                int choice = Toolbar(tab, new[] { "Progression", "Sin ranks", "Enhancement rolls", "Test weapon" });
                if (choice != tab) Queue(() => { tab = choice; scroll = Vector2.zero; });
                scroll = BeginScrollView(scroll);
                try
                {
                    GUI.enabled = visit.Armed || tab == 2;
                    if (tab == 0) DrawProgress(state);
                    if (tab == 1) DrawRanks(state);
                    if (tab == 2) DrawSample();
                    if (tab == 3) DrawTestWeapon();
                }
                finally { EndScrollView(); GUI.enabled = oldEnabled; }
            }
            Label(message);
            BeginHorizontal();
            if (Button("Reset counters")) Queue(() => { log.Reset(); sample = null; sampling = false; message = "Counters reset."; });
            if (Button("Export diagnostics")) Queue(Export);
            if (Button("Close")) Queue(Close);
            EndHorizontal();
        }
        finally { EndArea(); GUI.enabled = oldEnabled; GUI.depth = oldDepth; }
    }

    private void DrawProgress(Progression p)
    {
        Label("FIXTURE SETUP   |   Changing tier clears ranks and area progress.");
        BeginHorizontal();
        if (p.Tier > 0) EditButton($"Set NG+{p.Tier - 1}", Edit.Tier, p.Tier - 1, confirm: true);
        if (p.Tier < 8) EditButton($"Set NG+{p.Tier + 1}", Edit.Tier, p.Tier + 1, confirm: true);
        EditButton("Reset NG+", Edit.Tier, confirm: true);
        EndHorizontal();
        if (p.Tier != 0)
        {
            EditButton("Allocate maximum Sin", Edit.Ranks, ranks: DeveloperSession.Allocate(p.Tier));
            Label("Select an area   |   [x] credited");
            var items = Progression.RequiredAreas;
            var cleared = p.Cleared;
            var labels = items.Select(a => (cleared.Contains(a) ? "[x] " : "[ ] ") + a).ToArray();
            selected = items[SelectionGrid((int)selected, labels, 2)];
            EditButton($"All except {selected}", Edit.AllExcept, confirm: true);
            EditButton("Reset areas", Edit.ResetAreas, confirm: true);
        }
        Label("SIMULATE EVENT   |   Uses the same eligibility checks as campaign progression.");
        if (p.Tier == 0) EditButton("Mark vanilla clear", Edit.FirstClear);
        else
        {
            EditButton($"Complete {selected}", Edit.ClearArea);
            EditButton("Complete all", Edit.ClearAll);
        }
    }

    private void DrawRanks(Progression p)
    {
        if (p.Tier == 0) { Label("Unlock NG+ first."); return; }
        int used = SinSelection.Definitions.Sum(d => d.Cost * draft[(int)d.Id]);
        Label($"Draft: {used}/{p.Selection.Cap} Sin. Apply to save. Maximum fills one row within the cap.");
        bool editable = GUI.enabled;
        foreach (var d in SinSelection.Definitions)
        {
            int i = (int)d.Id;
            int limit = Math.Min(d.MaxRank, draft[i] + (p.Selection.Cap - used) / d.Cost);
            BeginHorizontal();
            Label($"{d.Id}    {draft[i]}/{d.MaxRank}    ({d.Cost} Sin/rank)", Width(290));
            GUI.enabled = editable && draft[i] > 0;
            if (Button("-")) draft[i]--;
            GUI.enabled = editable && draft[i] < limit;
            if (Button("+")) draft[i]++;
            if (Button("Max")) draft[i] = limit;
            GUI.enabled = editable;
            EndHorizontal();
        }
        EditButton("Apply ranks", Edit.Ranks, ranks: draft);
        EditButton("Allocate maximum Sin", Edit.Ranks, ranks: DeveloperSession.Allocate(p.Tier));
        EditButton("Clear modifiers", Edit.Ranks, ranks: new int[draft.Length], confirm: true);
    }

    private void DrawTestWeapon()
    {
        var runtime = Plugin.Current?.WeaponRuntime;
        if (runtime == null || !runtime.Installed)
        {
            Label("Weapon hooks unavailable. Test weapon controls disabled.");
            return;
        }
        Label("TEST WEAPON   |   Uses the equipped rank-capable gun's definition and the normal pickup binding path.");
        Label("Spawned pickups can enter native saves. Use a disposable slot.");
        BeginHorizontal();
        for (int i = 0; i <= 4; i++)
        {
            string label = i == 0 ? "Standard" : "+" + i;
            if (Button(label) && weaponTier != i) { weaponTier = i; weaponMessage = ""; }
        }
        EndHorizontal();
        string tierLabel = weaponTier == 0 ? "Standard" : "+" + weaponTier;
        if (Button($"Spawn {tierLabel} test weapon"))
            Queue(() =>
            {
                runtime.SpawnTestWeapon(weaponTier, out var result);
                weaponMessage = result;
                message = result;
            });
        Label(weaponMessage);
        int cap = runtime.EquippedEnhancementCap();
        Label(cap > 0 ? $"Equipped enhanced weapon cap: rank {cap}. Pick up a spawned weapon before editing it." :
            "Pick up a spawned enhanced weapon first, then reopen this tab to edit its rank.");
        BeginHorizontal();
        foreach (int rank in new[] { 1, 2, 5, 6, 7 })
            if (Button($"Rank {rank}"))
                Queue(() =>
                {
                    runtime.SetEquippedRank(rank, out var result);
                    weaponMessage = result;
                    message = result;
                });
        EndHorizontal();
    }

    private void DrawSample()
    {
        Label("Private RNG. No items or profile changes.");
        BeginHorizontal();
        Label("Sin 0-40"); sin = TextField(sin, 2, Width(60));
        Label("Seed"); seed = TextField(seed, 11, Width(100));
        Label("Rolls"); count = TextField(count, 7, Width(100));
        EndHorizontal();
        if (Button("Simulate enhancement rolls")) Queue(() =>
        {
            if (!int.TryParse(sin, out int s) || s < 0 || s > 40 || !int.TryParse(seed, out int n) ||
                !int.TryParse(count, out int total) || total < 1 || total > 1000000)
            { message = "Use Sin 0-40, an integer seed and 1-1000000 rolls."; return; }
            sample = new EnhancementSample(s, n, total);
            sampling = true;
            message = "";
        });
        if (sample == null) return;
        Label($"Sin {sample.Rewards.Sin}   Seed {sample.Seed}   {sample.Done}/{sample.Total} rolls");
        for (int i = 0; i < 5; i++)
        {
            decimal pct = sample.Rewards.EnhancementPercent[i];
            Label($"{EnhancementLabels.Label(i)}:   expected {pct}% ({pct * sample.Done / 100:0.##})     observed {sample.Counts[i]}");
        }
    }

    private void Export()
    {
        try { message = "Exported " + log.Export(environment, sample); }
        catch (Exception e) { log.Error("export", e); message = "Export failed. Check directory permissions."; }
    }
}
