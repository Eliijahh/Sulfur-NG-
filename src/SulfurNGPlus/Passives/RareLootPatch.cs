using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace SulfurNGPlus.Passives;

// Replaces only the initial weighted ticket in SelectItemsFromTable. The
// native duplicate/luck/upgrade logic and onLootTableRoll event remain.
internal static class RareLootPatch
{
    internal static Func<int, IList, int, int> Adjust { get; set; } = (ticket, expanded, totalWeight) => ticket;
    public static int AdjustTicket(int ticket, IList expanded, int totalWeight) => Adjust(ticket, expanded, totalWeight);

    public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var expandedLocal = code.Select(c => c.operand).OfType<LocalBuilder>().FirstOrDefault(l => l.LocalIndex == 4);
        if (expandedLocal == null) throw new InvalidOperationException("Rare-loot transpiler could not find expanded-ticket local V_4.");
        int matches = 0;
        for (int i = 2; i + 1 < code.Count; i++)
        {
            if (code[i - 2].opcode != OpCodes.Ldc_I4_0 || code[i - 1].opcode != OpCodes.Ldloc_3) continue;
            if (code[i].opcode != OpCodes.Call || !(code[i].operand is MethodInfo range) ||
                range.Name != "Range" || range.DeclaringType?.FullName != "UnityEngine.Random" ||
                range.ReturnType != typeof(int)) continue;
            if (code[i + 1].opcode != OpCodes.Stloc_S || !(code[i + 1].operand is LocalBuilder chosen) ||
                chosen.LocalIndex != 5) continue;

            code.Insert(i + 1, new CodeInstruction(OpCodes.Call,
                AccessTools.Method(typeof(RareLootPatch), nameof(AdjustTicket), new[] { typeof(int), typeof(IList), typeof(int) })));
            code.Insert(i + 1, new CodeInstruction(OpCodes.Ldloc_3));
            code.Insert(i + 1, new CodeInstruction(OpCodes.Ldloc_S, expandedLocal));
            matches++;
            i += 3;
        }
        if (matches != 1) throw new InvalidOperationException($"Rare-loot transpiler expected 1 weighted selection, found {matches}.");
        return code;
    }
}
