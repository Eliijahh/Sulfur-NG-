using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace SulfurNGPlus.Combat;

// Pure IL transformer for the single density product. Kept free of game types
// so its exact instruction matching can be verified with synthetic Harmony
// instructions as well as against the installed game assembly.
internal static class DensityPatch
{
    internal static Func<float, float> Scale { get; set; } = value => value;
    internal static float ScaleValue(float value) => Scale(value);

    public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        int matches = 0;
        for (int i = 5; i + 1 < code.Count; i++)
        {
            if (code[i].opcode != OpCodes.Mul || code[i + 1].opcode != OpCodes.Call) continue;
            if (!(code[i - 5].opcode == OpCodes.Ldarg_0 &&
                  IsField(code[i - 4], "<validRooms>5__2") &&
                  code[i - 3].opcode == OpCodes.Conv_R4 &&
                  IsLocal1(code[i - 2]) &&
                  IsField(code[i - 1], "packDensity", "SpawnEnemiesNode") &&
                  code[i + 1].operand is MethodBase call && call.Name == "CeilToInt" &&
                  call.DeclaringType?.FullName == "UnityEngine.Mathf")) continue;
            code.Insert(i + 1, new CodeInstruction(OpCodes.Call,
                AccessTools.Method(typeof(DensityPatch), nameof(ScaleValue), new[] { typeof(float) })));
            matches++;
            i++;
        }
        if (matches != 1) throw new InvalidOperationException($"Density transpiler expected 1 product, found {matches}.");
        return code;
    }

    private static bool IsField(CodeInstruction instruction, string name, string? declaring = null) =>
        instruction.opcode == OpCodes.Ldfld && instruction.operand is FieldInfo field &&
        field.Name == name && (declaring == null || field.DeclaringType?.Name == declaring);

    private static bool IsLocal1(CodeInstruction instruction) =>
        instruction.opcode == OpCodes.Ldloc_1 ||
        ((instruction.opcode == OpCodes.Ldloc_S || instruction.opcode == OpCodes.Ldloc) &&
         instruction.operand is LocalBuilder local && local.LocalIndex == 1);
}
