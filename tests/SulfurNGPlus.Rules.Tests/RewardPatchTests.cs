using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using SulfurNGPlus.Passives;
using Xunit;

namespace UnityEngine
{
    internal static class Random
    {
        public static float Range(float min, float max) => min;
        public static int Range(int min, int max) => min;
    }
}

namespace SulfurNGPlus.Rules.Tests
{
    public sealed class RewardPatchTests
    {
        private static LocalBuilder[] Locals(params Type[] types)
        {
            var generator = new DynamicMethod("locals", typeof(void), Type.EmptyTypes).GetILGenerator();
            return types.Select(t => generator.DeclareLocal(t)).ToArray();
        }

        private static MethodInfo RandomRange(Type first)
        {
            var second = first == typeof(float) ? typeof(float) : typeof(int);
            return typeof(UnityEngine.Random).GetMethod("Range", new[] { first, second })!;
        }

        private static List<CodeInstruction> DropPattern(LocalBuilder local4, LocalBuilder local5) => new()
        {
            new CodeInstruction(OpCodes.Stloc_3),
            new CodeInstruction(OpCodes.Ldc_R4, 0f),
            new CodeInstruction(OpCodes.Ldc_R4, 1f),
            new CodeInstruction(OpCodes.Call, RandomRange(typeof(float))),
            new CodeInstruction(OpCodes.Stloc_S, local4),
            new CodeInstruction(OpCodes.Ldloc_S, local4),
            new CodeInstruction(OpCodes.Ldloc_3),
            new CodeInstruction(OpCodes.Clt),
            new CodeInstruction(OpCodes.Stloc_S, local5)
        };

        [Fact]
        public void ItemDropScalesChanceLocalOnceBeforeNativeRoll()
        {
            ItemDropPatch.ScaleChance = value => value * 2f;
            try
            {
                var locals = Locals(typeof(int), typeof(int), typeof(int), typeof(int), typeof(float), typeof(int));
                var result = ItemDropPatch.Transpiler(DropPattern(locals[4], locals[5])).ToList();
                Assert.Equal(12, result.Count);
                Assert.Equal(OpCodes.Stloc_3, result[0].opcode);
                Assert.Equal(OpCodes.Ldloc_3, result[1].opcode);
                Assert.Equal(OpCodes.Call, result[2].opcode);
                Assert.Equal("ScaleChanceValue", ((MethodInfo)result[2].operand).Name);
                Assert.Equal(OpCodes.Stloc_3, result[3].opcode);
                Assert.Equal(OpCodes.Ldc_R4, result[4].opcode);
                Assert.Equal(0f, result[4].operand);
                Assert.Equal(4f, ItemDropPatch.ScaleChanceValue(2f));
                Assert.Throws<InvalidOperationException>(() => ItemDropPatch.Transpiler(DropPattern(locals[4], locals[5]).Concat(DropPattern(locals[4], locals[5]))));
                Assert.Throws<InvalidOperationException>(() => ItemDropPatch.Transpiler(new List<CodeInstruction>()));
            }
            finally { ItemDropPatch.ScaleChance = value => value; }
        }

        private static List<CodeInstruction> RarePattern(LocalBuilder local4, LocalBuilder local5) => new()
        {
            new CodeInstruction(OpCodes.Ldloc_S, local4),
            new CodeInstruction(OpCodes.Ldc_I4_0),
            new CodeInstruction(OpCodes.Ldloc_3),
            new CodeInstruction(OpCodes.Call, RandomRange(typeof(int))),
            new CodeInstruction(OpCodes.Stloc_S, local5)
        };

        [Fact]
        public void RareLootPassesTicketListAndTotalToHelperOnce()
        {
            int calls = 0;
            RareLootPatch.Adjust = (ticket, list, total) => { calls++; return ticket + total; };
            try
            {
                var locals = Locals(typeof(int), typeof(int), typeof(int), typeof(int), typeof(List<int>), typeof(int));
                var result = RareLootPatch.Transpiler(RarePattern(locals[4], locals[5])).ToList();
                Assert.Equal(8, result.Count);
                Assert.Equal(OpCodes.Call, result[3].opcode);
                Assert.Equal(OpCodes.Ldloc_S, result[4].opcode);
                Assert.Same(locals[4], result[4].operand);
                Assert.Equal(OpCodes.Ldloc_3, result[5].opcode);
                Assert.Equal(OpCodes.Call, result[6].opcode);
                Assert.Equal("AdjustTicket", ((MethodInfo)result[6].operand).Name);
                Assert.Equal(OpCodes.Stloc_S, result[7].opcode);
                Assert.Equal(13, RareLootPatch.AdjustTicket(3, new List<int>(), 10));
                Assert.Equal(1, calls);
                Assert.Throws<InvalidOperationException>(() => RareLootPatch.Transpiler(RarePattern(locals[4], locals[5]).Concat(RarePattern(locals[4], locals[5]))));
                var noListLocal = new List<CodeInstruction>
                {
                    new(OpCodes.Ldc_I4_0), new(OpCodes.Ldloc_3), new(OpCodes.Call, RandomRange(typeof(int))), new(OpCodes.Stloc_S, locals[5])
                };
                Assert.Throws<InvalidOperationException>(() => RareLootPatch.Transpiler(noListLocal));
            }
            finally { RareLootPatch.Adjust = (ticket, expanded, total) => ticket; }
        }
    }
}
