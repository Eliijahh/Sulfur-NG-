using System.Runtime.CompilerServices;
using PerfectRandom.Sulfur.Core;
using SulfurNGPlus.Profiles;
using UnityEngine;

[assembly: InternalsVisibleTo("SulfurNGPlus.Npc")]

namespace SulfurNGPlus;

public sealed partial class Plugin
{
    private ChurchPanelModel? book;

    private Profile? ChurchProfile(Component manager)
    {
        var gm = GameManager.Instance;
        if (!ready || gm == null || gm != manager || !gm.IsPlayerAtChurch || gm.isDestroyingLastLevel ||
            (gm.gameState != GameState.Running && gm.gameState != GameState.Paused) ||
            bound == null || bound != SulfurSaveState.active || bound.HARDCORE_DEAD ||
            bound.loadResult != LoadResults.OK || profile == null || bound.slotIndex != profile.Slot ||
            campaign == null || campaign.Active != null || profile.Progress.Tier == 0 || panel?.IsOpen == true)
            return null;
        return profile;
    }

    internal static bool CanOpen(Component manager) =>
        instance != null && instance.book == null && instance.ChurchProfile(manager) != null;

    internal static ChurchPanelModel? OpenBook(Component manager)
    {
        var core = instance;
        if (core == null || core.book != null) return null;
        var original = core.ChurchProfile(manager);
        if (original == null) return null;
        core.book = new ChurchPanelModel(core.store, original, () => core.ChurchProfile(manager),
            // A rank is selectable only when both combat and passive reward hook groups are installed.
            _ => core.ExpeditionHooksReady,
            saved =>
            {
                core.campaign = core.NewSession(saved);
                core.Publish();
                core.panel?.Refresh(saved);
                core.diagnostics.Record("event=commit source=book result=OK");
            }, e => core.diagnostics.Error("book_apply", e),
            () =>
            {
                core.book = null;
                core.diagnostics.Record("event=modal_close source=book");
            });
        core.diagnostics.Record("event=modal_open source=book");
        return core.book;
    }
}
