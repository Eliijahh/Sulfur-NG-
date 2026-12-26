using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace SulfurNGPlus.Passives;

// Pure IL transformer for the single main loot chance local (V_3). It scales
// the value after vanilla luck is applied and immediately before the native
// roll. Kept free of game types for offline fixture testing.
internal static class ItemDropPatch
{
    internal static Func<float, float> ScaleChance { get; set; } = value => value;
    public static float ScaleChanceValue(float value) => ScaleChance(value);

    public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        int matches = 0;
        for (int i = 0; i + 8 < code.Count; i++)
        {
            if (code[i].opcode != OpCodes.Stloc_3) continue;
            if (!IsFloat(code[i + 1], 0f) || !IsFloat(code[i + 2], 1f)) continue;
            if (code[i + 3].opcode != OpCodes.Call || !(code[i + 3].operand is MethodInfo range) ||
                range.Name != "Range" || range.DeclaringType?.FullName != "UnityEngine.Random" ||
                range.ReturnType != typeof(float)) continue;
            if (!IsLocal(code[i + 4], OpCodes.Stloc_S, 4) ||
                !IsLocal(code[i + 5], OpCodes.Ldloc_S, 4) ||
                code[i + 6].opcode != OpCodes.Ldloc_3 ||
                code[i + 7].opcode != OpCodes.Clt ||
                !IsLocal(code[i + 8], OpCodes.Stloc_S, 5)) continue;

            code.InsertRange(i + 1, new[]
            {
                new CodeInstruction(OpCodes.Ldloc_3),
                new CodeInstruction(OpCodes.Call,
                    AccessTools.Method(typeof(ItemDropPatch), nameof(ScaleChanceValue), new[] { typeof(float) })),
                new CodeInstruction(OpCodes.Stloc_3)
            });
            matches++;
            i += 3;
        }
        if (matches != 1) throw new InvalidOperationException($"Item-drop transpiler expected 1 main roll, found {matches}.");
        return code;
    }

    private static bool IsFloat(CodeInstruction instruction, float value) =>
        instruction.opcode == OpCodes.Ldc_R4 && instruction.operand is float actual && actual == value;

    private static bool IsLocal(CodeInstruction instruction, OpCode opcode, int index) =>
        instruction.opcode == opcode && instruction.operand is LocalBuilder local && local.LocalIndex == index;
}
