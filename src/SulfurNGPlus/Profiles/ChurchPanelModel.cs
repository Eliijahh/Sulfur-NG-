using System;
using System.Linq;
using SulfurNGPlus.Rules;

namespace SulfurNGPlus.Profiles;

internal enum BookAction { Add, Remove, Reset, Progression, Back, Cancel, Apply }

// One draft per service activation. Draw only queues input; Tick owns edits and writes.
internal sealed class ChurchPanelModel : IDisposable
{
    private readonly ProfileStore store;
    private readonly Func<Profile?> current;
    private readonly Func<Modifier, bool> available;
    private readonly Action<Profile> publish;
    private readonly Action<Exception> error;
    private readonly Action release;
    private (BookAction Action, Modifier Id)? pending;
    public Profile Original { get; }
    public SinSelection Draft { get; private set; }
    public bool Checklist { get; private set; }
    public bool Closed { get; private set; }
    public string Error { get; private set; } = "";
    public bool CanApply => SinSelection.Definitions.All(d => Draft.Ranks[(int)d.Id] == 0 || available(d.Id));
    public bool HooksReady => SinSelection.Definitions.All(d => available(d.Id));
    public bool CanAdd(Modifier id) => available(id) && Draft.CanIncrease(id);
    public bool Available(Modifier id) => available(id);

    public ChurchPanelModel(ProfileStore store, Profile original, Func<Profile?> current,
        Func<Modifier, bool> available, Action<Profile> publish, Action<Exception> error, Action release)
    {
        if (original.Progress.Tier == 0 || original.Progress.Active != null)
            throw new InvalidOperationException("A Church visit requires an unlocked profile at rest.");
        this.store = store;
        Original = original;
        Draft = new SinSelection(original.Progress.Tier, original.Progress.Selection.Ranks);
        this.current = current;
        this.available = available;
        this.publish = publish;
        this.error = error;
        this.release = release;
    }

    public void Queue(BookAction action, Modifier id = default)
    {
        if (!Closed && pending == null) pending = (action, id);
    }

    public void Tick()
    {
        if (Closed) return;
        if (current() != Original || Original.Progress.Active != null || Original.Progress.Tier != Draft.Tier)
        { Dispose(); return; }
        if (!pending.HasValue) return;
        var (action, id) = pending.Value;
        pending = null;
        Error = "";
        if (action == BookAction.Cancel) { Dispose(); return; }
        if (Checklist) { if (action == BookAction.Back) Checklist = false; return; }
        switch (action)
        {
            case BookAction.Progression: Checklist = true; break;
            case BookAction.Reset: Draft = SinSelection.Empty(Draft.Tier); break;
            case BookAction.Add:
            case BookAction.Remove:
                var ranks = Draft.Ranks.ToArray();
                if (action == BookAction.Add ? !CanAdd(id) : ranks[(int)id] == 0) return;
                ranks[(int)id] += action == BookAction.Add ? 1 : -1;
                Draft = new SinSelection(Draft.Tier, ranks);
                break;
            case BookAction.Apply:
                if (!CanApply) { Error = "Remove unavailable ranks before applying."; return; }
                var p = Original.Progress;
                var next = new Progression(p.SlotGeneration, p.Selection, p.Cleared);
                if (!next.TryApply(new SinSelection(p.Tier, Draft.Ranks, available))) return;
                Profile saved;
                try { saved = store.Commit(Original, next, Original.TestModified); }
                catch (Exception e)
                {
                    Error = "Save failed. Draft retained. Check the log before retrying.";
                    error(e);
                    return;
                }
                publish(saved);
                Dispose();
                break;
        }
    }

    public void Dispose()
    {
        if (Closed) return;
        Closed = true;
        pending = null;
        release();
    }
}
