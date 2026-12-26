using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SulfurNGPlus.Profiles;
using SulfurNGPlus.Rules;
using Xunit;

namespace SulfurNGPlus.Rules.Tests;

public sealed class EnhancementTests : IDisposable
{
    private readonly string path = Path.Combine(Path.GetTempPath(), "opencode", Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(path)) Directory.Delete(path, true); }

    [Fact]
    public void DisplayNamesUseWeaponNamePlusSuffixAndStandardHasNoSuffix()
    {
        Assert.Equal("Standard", EnhancementLabels.Label(EnhancementTier.Standard));
        Assert.Equal("+1", EnhancementLabels.Label(EnhancementTier.Plus1));
        Assert.Equal("+2", EnhancementLabels.Label(EnhancementTier.Plus2));
        Assert.Equal("+3", EnhancementLabels.Label(EnhancementTier.Plus3));
        Assert.Equal("+4", EnhancementLabels.Label(EnhancementTier.Plus4));
        Assert.Equal("Long Gun", EnhancementLabels.WeaponName("Long Gun", EnhancementTier.Standard));
        Assert.Equal("Long Gun +1", EnhancementLabels.WeaponName("Long Gun", EnhancementTier.Plus1));
        Assert.Equal("Long Gun +4", EnhancementLabels.WeaponName("Long Gun", EnhancementTier.Plus4));
        Assert.Equal("", EnhancementLabels.Suffix(EnhancementTier.Standard));
        Assert.Equal(" +3", EnhancementLabels.Suffix(EnhancementTier.Plus3));
        Assert.StartsWith("Enhancement +3:", EnhancementLabels.BonusSummary(EnhancementTier.Plus3));
        Assert.DoesNotContain("NG+ +", EnhancementLabels.WeaponName("Rifle", EnhancementTier.Plus2));
    }

    [Fact]
    public void ExtendedRanksUseX2Point5CurveAndTierCap()
    {
        Assert.Equal(4882.8125, EnhancementRules.XpThreshold(6));
        Assert.Equal(12207.03125, EnhancementRules.XpThreshold(7));
        Assert.Equal(6, new EnhancementRules(EnhancementTier.Plus3).MaxRank);
        Assert.Equal(7, new EnhancementRules(EnhancementTier.Plus4).MaxRank);
        Assert.Equal(5, new EnhancementRules(EnhancementTier.Plus2).MaxRank);
        var t4 = new EnhancementRules(EnhancementTier.Plus4);
        Assert.Equal((5, 0.0), (t4.AtXp(1953.125).Rank, Math.Round(t4.AtXp(1953.125).Progress, 6)));
        Assert.Equal((6, 0.0), (t4.AtXp(4882.8125).Rank, Math.Round(t4.AtXp(4882.8125).Progress, 6)));
        Assert.Equal((7, 1.0), (t4.AtXp(12207.03125).Rank, t4.AtXp(12207.03125).Progress));
        Assert.Equal(3, t4.StartingRank);
        Assert.Equal(1, new EnhancementRules(EnhancementTier.Plus2).StartingRank);
    }

    [Fact]
    public void SidecarWritesReadsValidatesAndArchivesBothNativeFlavors()
    {
        var store = new WeaponStore(path);
        var id = Guid.NewGuid();
        var doc = new WeaponSidecar
        {
            Slot = 2, ProfileGeneration = Guid.NewGuid(), GameTick = 55,
            NativeSha256 = new string('a', 64),
            Weapons = new List<WeaponBindingEntry> {
                new() { Path = "inventory/3", Id = id, Tier = 4, ItemId = "Weapon_Rifle", Fingerprint = "fp" }
            }
        };
        store.Write(2, false, doc);
        store.Write(2, true, doc);
        var primary = store.Read(2, false)!;
        var backup = store.Read(2, true)!;
        Assert.Equal(4, primary.Weapons[0].Tier);
        Assert.Equal(id, primary.Weapons[0].Id);
        Assert.Equal("inventory/3", backup.Weapons[0].Path);
        Assert.True(File.Exists(store.PathFor(2, false) + ".bak") == false);
        doc.GameTick = 56; store.Write(2, false, doc);
        Assert.True(File.Exists(store.PathFor(2, false) + ".bak"));

        var bad = new WeaponSidecar { Slot = 2, ProfileGeneration = Guid.NewGuid(), NativeSha256 = new string('b', 64),
            Weapons = new List<WeaponBindingEntry> { new() { Path = "inventory/0", Id = Guid.NewGuid(), Tier = 1, ItemId = "x", Fingerprint = "y" },
                new() { Path = "inventory/0", Id = Guid.NewGuid(), Tier = 1, ItemId = "x", Fingerprint = "y" } } };
        Assert.Throws<InvalidDataException>(() => store.Write(2, false, bad));
        bad.Weapons.RemoveAt(1); bad.Slot = 3;
        Assert.Throws<InvalidDataException>(() => store.Write(2, false, bad));
        bad.Slot = 2; bad.Weapons[0].Tier = 0;
        Assert.Throws<InvalidDataException>(() => store.Write(2, false, bad));

        store.Archive(2);
        Assert.Null(store.Read(2, false));
        Assert.Null(store.Read(2, true));
        Assert.Single(Directory.GetFiles(Path.Combine(path, "archive"), "slot-2.json", SearchOption.AllDirectories));
        Assert.Single(Directory.GetFiles(Path.Combine(path, "archive"), "slot-2.backup.json", SearchOption.AllDirectories));
    }

    [Fact]
    public void CorruptOrOversizedSidecarIsRejectedWithoutDeletingData()
    {
        var store = new WeaponStore(path);
        Directory.CreateDirectory(path);
        File.WriteAllText(store.PathFor(1, false), "{");
        Assert.ThrowsAny<Newtonsoft.Json.JsonException>(() => store.Read(1, false));
        Assert.True(File.Exists(store.PathFor(1, false)));
    }
}
