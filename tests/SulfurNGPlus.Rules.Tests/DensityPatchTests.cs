using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using SulfurNGPlus.Combat;
using Xunit;

// Test-only stand-ins preserve the declaring type names used by the native
// IL pattern without loading Unity or game assemblies into the test host.
namespace UnityEngine
{
    internal static class Mathf
    {
        public static int CeilToInt(float value) => (int)Math.Ceiling(value);
    }
}

namespace LevelGeneration
{
    internal sealed class SpawnEnemiesNode
    {
        public float packDensity;
        public SpawnEnemiesNode(float density = 0f) => packDensity = density;
    }
}

namespace SulfurNGPlus.Rules.Tests
{
    public sealed class DensityPatchTests
    {
        private static readonly FieldInfo Density = typeof(LevelGeneration.SpawnEnemiesNode).GetField("packDensity")!;
        private static readonly MethodInfo Ceil = typeof(UnityEngine.Mathf).GetMethod("CeilToInt")!;
        private static readonly FieldInfo ValidRooms = BuildValidRoomsField();

        private static FieldInfo BuildValidRoomsField()
        {
            var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("FakeIter"), AssemblyBuilderAccess.Run);
            var type = assembly.DefineDynamicModule("FakeIter").DefineType("FakeIter", TypeAttributes.Public);
            return type.DefineField("<validRooms>5__2", typeof(int), FieldAttributes.Public);
        }

        private static List<CodeInstruction> Pattern() => new()
        {
            new CodeInstruction(OpCodes.Ldarg_0),
            new CodeInstruction(OpCodes.Ldfld, ValidRooms),
            new CodeInstruction(OpCodes.Conv_R4),
            new CodeInstruction(OpCodes.Ldloc_1),
            new CodeInstruction(OpCodes.Ldfld, Density),
            new CodeInstruction(OpCodes.Mul),
            new CodeInstruction(OpCodes.Call, Ceil)
        };

        [Fact]
        public void InsertsOneScalerBetweenProductAndCeiling()
        {
            DensityPatch.Scale = value => value * 2f;
            try
            {
                var result = DensityPatch.Transpiler(Pattern()).ToList();
                Assert.Equal(8, result.Count);
                Assert.Equal(OpCodes.Mul, result[5].opcode);
                Assert.Equal(OpCodes.Call, result[6].opcode);
                Assert.Equal("ScaleValue", ((MethodInfo)result[6].operand).Name);
                Assert.Same(Ceil, result[7].operand);
                Assert.Equal(42f, DensityPatch.ScaleValue(21f));
            }
            finally { DensityPatch.Scale = value => value; }
        }

        [Fact]
        public void RoomLimitAloneAndDuplicateProductsFailClosed()
        {
            var roomOnly = new List<CodeInstruction>
            {
                new(OpCodes.Ldarg_0), new(OpCodes.Ldloc_1), new(OpCodes.Ldfld, Density), new(OpCodes.Call, Ceil)
            };
            Assert.Throws<InvalidOperationException>(() => DensityPatch.Transpiler(roomOnly));
            Assert.Throws<InvalidOperationException>(() => DensityPatch.Transpiler(Pattern().Concat(Pattern())));
        }
    }
}
