using System;
using BepInEx;
using ChillVibes.Sulfur.Framework;

namespace SulfurNGPlus.Npc;

[BepInPlugin("sulfur.ngplus.npc", "SULFUR NG+ / The Penitent", "0.9.0")]
[BepInProcess("Sulfur.exe")]
[BepInDependency("sulfur.ngplus.core", "0.9.0")]
[BepInDependency(NpcServiceRegistry.FrameworkGuid, BepInDependency.DependencyFlags.HardDependency)]
public sealed class NpcPlugin : BaseUnityPlugin
{
    private const string Service = "sulfur.ngplus.penance";
    private IDisposable? registration;

    private static bool Available(NpcServiceContext ctx) =>
        ctx.CharacterId == "sulfur.ngplus.penitent" && ctx.Actor != null && Plugin.CanOpen(ctx.GameManager);

    private void Awake()
    {
        registration = NpcServiceRegistry.Register(Service, ctx =>
        {
            var model = Available(ctx) ? Plugin.OpenBook(ctx.GameManager) : null;
            return model == null ? null : new BookPanel(model);
        }, Available);
        Logger.LogInfo("[NG+] adapter_registered " + Service);
    }

    private void OnDestroy() => registration?.Dispose();
}
