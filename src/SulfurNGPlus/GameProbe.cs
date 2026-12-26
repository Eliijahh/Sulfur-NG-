using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Mono.Cecil;

namespace SulfurNGPlus;

// Read metadata without loading game assemblies or invoking Unity/game code.
internal static class GameProbe
{
    public static bool Check(string managedDir, Action<string> report, Action<string> warn)
    {
        const string core = "PerfectRandom.Sulfur.Core.";
        const string gameplay = "PerfectRandom.Sulfur.Gameplay.";
        bool ok = CheckAssembly("Core", "25B1AF485FB96C8F",
            (core + "GameManager", "CompleteLevel", 0),
            ("AchievementManager", "OnCompleteEnvironment", 2),
            (core + "SulfurSaveState", "GetGameProgress", 1),
            (core + "Items.InventoryItem", "GetRankLevelProgress", 0));
        ok &= CheckAssembly("Gameplay", "E33C92D8820C911B",
            (gameplay + "WitchBossController", "WitchDeath", 1));
        ok &= CheckAssembly("LevelGeneration", "B63C966C4E617891",
            ("LevelGeneration.SpawnEnemiesNode", "Execute", 0),
            ("LevelGeneration.FinalizeAndMutateUnitsNode", "MutateEnemies", 4));
        return ok;

        bool CheckAssembly(string suffix, string expectedHash,
            params (string Type, string Method, int Arity)[] targets)
        {
            var file = $"PerfectRandom.Sulfur.{suffix}.dll";
            try
            {
                using var stream = File.OpenRead(Path.Combine(managedDir, file));
                using var sha = SHA256.Create();
                var fingerprint = BitConverter.ToString(sha.ComputeHash(stream), 0, 8).Replace("-", "");
                stream.Position = 0;
                using var assembly = AssemblyDefinition.ReadAssembly(stream);
                bool matches = fingerprint == expectedHash;
                if (!matches)
                    warn($"{file}: unreviewed build (expected SHA-256 prefix {expectedHash}).");

                int found = 0;
                foreach (var target in targets)
                {
                    var type = assembly.MainModule.GetType(target.Type);
                    if (type?.Methods.Count(m => m.Name == target.Method &&
                            m.Parameters.Count == target.Arity) == 1)
                        found++;
                    else
                        warn($"{target.Type}.{target.Method}/{target.Arity}: missing or ambiguous.");
                }
                report($"{file}: SHA-256 prefix {fingerprint}; entry points {found}/{targets.Length}");
                return matches && found == targets.Length;
            }
            catch (Exception ex)
            {
                warn($"{file}: cannot inspect assembly ({ex.GetType().Name}).");
                return false;
            }
        }
    }
}
