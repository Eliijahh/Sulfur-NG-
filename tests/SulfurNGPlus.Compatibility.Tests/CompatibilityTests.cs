using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using Mono.Cecil;
using SulfurNGPlus;
using Xunit;

namespace SulfurNGPlus.Compatibility.Tests;

public sealed class CompatibilityTests
{
    private static string Meta(string key) =>
        typeof(CompatibilityTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a => a.Key == key).Value!;

    private static string SulfurDir => Path.GetFullPath(Meta("SulfurDir"));
    private static string RepoRoot => Path.GetFullPath(Meta("RepoRoot"));
    private static string PluginDll => Path.GetFullPath(Meta("PluginDll"));
    private static string PackDir => Path.GetFullPath(Meta("PackDir"));
    private static string Managed => Path.Combine(SulfurDir, "Sulfur_Data", "Managed");

    private static AssemblyDefinition Read(string path) => AssemblyDefinition.ReadAssembly(path);

    [Fact]
    public void A06_GameProbeAcceptsInstalledBuildAndRejectsIncompatibleFixture()
    {
        string managed = Managed;
        var reports = new List<string>();
        var warnings = new List<string>();
        Assert.True(GameProbe.Check(managed, reports.Add, warnings.Add),
            "Installed game probe failed: " + string.Join("; ", warnings));
        Assert.Equal(3, reports.Count);
        Assert.DoesNotContain(warnings, w => w.IndexOf("missing", StringComparison.OrdinalIgnoreCase) >= 0);

        string missing = Path.Combine(Path.GetTempPath(), "opencode", "compat-missing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(missing);
        try
        {
            var badWarnings = new List<string>();
            Assert.False(GameProbe.Check(missing, _ => { }, badWarnings.Add));
            Assert.Equal(3, badWarnings.Count);
            Assert.All(badWarnings, warning => Assert.Contains("cannot inspect assembly", warning));
        }
        finally { Directory.Delete(missing, true); }
    }

    [Fact]
    public void A06_SmokeScriptCoversPluginDiscoveryFrameworkPackAndAllHooks()
    {
        string script = Path.Combine(RepoRoot, "tests", "Smoke.ps1");
        var info = new ProcessStartInfo("powershell.exe",
            $"-NoProfile -File \"{script}\" -SulfurDir \"{SulfurDir}\" -Plugin \"{PluginDll}\" -Pack \"{PackDir}\"")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = RepoRoot
        };
        using var process = Process.Start(info)!;
        string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, output);
        Assert.Contains("BepInEx discovery: sulfur.ngplus.core", output);
        Assert.Contains("PASS: sulfur.ngplus.npc", output);
        Assert.Contains("7 profile/input, 8 campaign, 5 combat, 5 reward and 16 weapon hook signatures", output);
        Assert.Contains("8 IL sequences", output);
        Assert.Contains("game metadata and missing-assembly handling", output);
    }

    [Fact]
    public void A06_FrameworkRegistrationApiMatchesInstalledFramework()
    {
        string framework = Path.Combine(SulfurDir, "BepInEx", "plugins", "NpcFramework", "NpcFramework.dll");
        using var asm = Read(framework);
        var registry = asm.MainModule.GetType("ChillVibes.Sulfur.Framework.NpcServiceRegistry")
            ?? throw new Xunit.Sdk.XunitException("NpcServiceRegistry missing.");
        var register = registry.Methods.Where(m => m.Name == "Register" && m.IsStatic).ToArray();
        Assert.Single(register);
        var p = register[0].Parameters;
        Assert.Equal(3, p.Count);
        Assert.Equal("System.String", p[0].ParameterType.FullName);
        Assert.Equal("System.IDisposable", register[0].ReturnType.FullName);
        Assert.Contains("NpcServiceContext", p[1].ParameterType.FullName);
        Assert.Contains("NpcServiceContext", p[2].ParameterType.FullName);
    }

    [Fact]
    public void A07_ExactNativeIlContractsAndRankMethods()
    {
        using var level = Read(Path.Combine(Managed, "PerfectRandom.Sulfur.LevelGeneration.dll"));
        using var core = Read(Path.Combine(Managed, "PerfectRandom.Sulfur.Core.dll"));

        var mutateType = level.MainModule.GetType("LevelGeneration.FinalizeAndMutateUnitsNode")
            ?? throw new Xunit.Sdk.XunitException("FinalizeAndMutateUnitsNode missing.");
        var mutate = mutateType.Methods.Where(m => m.Name == "MutateEnemies").ToArray();
        Assert.Single(mutate);
        Assert.True(mutate[0].IsStatic);
        Assert.Equal("LevelGeneration.LevelGenerationContext,Unity.Mathematics.Random&,System.Collections.Generic.List`1<PerfectRandom.Sulfur.Core.Units.Unit>,System.Single",
            string.Join(",", mutate[0].Parameters.Select(x => x.ParameterType.FullName)));

        var iter = level.MainModule.GetTypes().Single(t => t.FullName == "LevelGeneration.SpawnEnemiesNode/<Execute>d__8");
        var instructions = iter.Methods.Single(m => m.Name == "MoveNext").Body.Instructions;
        int products = 0, roomLimits = 0;
        for (int i = 0; i < instructions.Count; i++)
        {
            if (instructions[i].OpCode.Name == "ldfld" && instructions[i].Operand is FieldReference f && f.Name == "packDensity")
            {
                if (i >= 1 && instructions[i - 1].OpCode.Name == "ldloc.1" &&
                    i + 1 < instructions.Count && instructions[i + 1].OpCode.Name == "call" &&
                    instructions[i + 1].Operand is MethodReference rm && rm.Name == "CeilToInt") roomLimits++;
                if (i + 2 < instructions.Count && instructions[i + 1].OpCode.Name == "mul" &&
                    instructions[i + 2].OpCode.Name == "call" && instructions[i + 2].Operand is MethodReference cm &&
                    cm.Name == "CeilToInt") products++;
            }
        }
        Assert.Equal(1, products);
        Assert.Equal(1, roomLimits);
        Assert.Contains(instructions, ins => ins.Operand is FieldReference f && f.Name == "packBudget" &&
            ins.OpCode.Name is "ldfld" or "ldflda");
        Assert.DoesNotContain(instructions, ins => ins.Operand is FieldReference f && f.Name == "packBudget" &&
            ins.OpCode.Name is "stfld" or "stsfld");

        var fileAccess = core.MainModule.GetType("PerfectRandom.Sulfur.Core.FileAccess_PC")!;
        Assert.Single(fileAccess.Methods, m => m.Name == "WriteToDisk" &&
            string.Join(",", m.Parameters.Select(p => p.ParameterType.FullName)) ==
            "System.String,PerfectRandom.Sulfur.Core.SulfurSaveState,System.Action`1<PerfectRandom.Sulfur.Core.SaveResults>");
        var item = core.MainModule.GetType("PerfectRandom.Sulfur.Core.Items.InventoryItem")!;
        foreach (string rank in new[] { "GetRankLevelProgress", "GetRankLevelProgressNormalized", "get_IsMaxRank" })
            Assert.Single(item.Methods, m => m.Name == rank && m.Parameters.Count == 0 && m.HasBody);
    }

    [Fact]
    public void A07_TranspilersOnlyInsertLocalCallsAndDoNotMutateSharedDefinitions()
    {
        using var plugin = Read(PluginDll);
        var patches = new[] {
            ("SulfurNGPlus.Combat.DensityPatch", "ScaleValue"),
            ("SulfurNGPlus.Passives.ItemDropPatch", "ScaleChanceValue"),
            ("SulfurNGPlus.Passives.RareLootPatch", "AdjustTicket")
        };
        foreach (var (typeName, helper) in patches)
        {
            var type = plugin.MainModule.GetType(typeName) ?? throw new Xunit.Sdk.XunitException(typeName + " missing");
            var transpiler = type.Methods.Single(m => m.Name == "Transpiler");
            Assert.True(transpiler.HasBody);
            bool callsHelper = false;
            foreach (var ins in transpiler.Body.Instructions)
            {
                if (ins.Operand is MethodReference mr && mr.Name == helper) callsHelper = true;
                if (ins.OpCode.Name == "ldstr" && ins.Operand is string text && text == helper) callsHelper = true;
                if ((ins.OpCode.Name == "stfld" || ins.OpCode.Name == "stsfld") && ins.Operand is FieldReference f &&
                    (f.DeclaringType.Name.Contains("SpawnEnemiesNode") || f.DeclaringType.Name == "ItemDefinition" ||
                     f.DeclaringType.Name == "LootManager" || f.DeclaringType.Name == "UnitSO" ||
                     f.DeclaringType.Name == "InventoryData"))
                    throw new Xunit.Sdk.XunitException($"{typeName} writes shared field {f.FullName}");
            }
            Assert.True(callsHelper, typeName + " does not reference helper " + helper);
        }
    }
}
