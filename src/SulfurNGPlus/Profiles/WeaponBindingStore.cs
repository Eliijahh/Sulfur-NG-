using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;

namespace SulfurNGPlus.Profiles;

internal sealed class WeaponBindingEntry
{
    public string Path { get; set; } = "";
    public Guid Id { get; set; }
    public int Tier { get; set; }
    public string ItemId { get; set; } = "";
    public string Fingerprint { get; set; } = "";
}

internal sealed class WeaponSidecar
{
    public int Schema { get; set; } = 1;
    public int Slot { get; set; }
    public Guid ProfileGeneration { get; set; }
    public int GameTick { get; set; }
    public string NativeSha256 { get; set; } = "";
    public List<WeaponBindingEntry> Weapons { get; set; } = new();
}

// Native save files are paired with this JSON sidecar. The hash ties the
// sidecar to the actual primary or native-backup bytes; the profile generation
// prevents a reused slot from inheriting old bindings. The .bak file keeps the
// previous sidecar transaction, not the game's transient native .bak.
internal sealed class WeaponStore
{
    private readonly string directory;
    private readonly object gate = new();
    public WeaponStore(string directory) => this.directory = directory;

    public string PathFor(int slot, bool backup)
    {
        if (slot < 1 || slot > 5) throw new ArgumentOutOfRangeException(nameof(slot));
        return Path.Combine(directory, $"slot-{slot}{(backup ? ".backup" : "")}.json");
    }

    private static void Validate(WeaponSidecar doc, int slot)
    {
        if (doc == null || doc.Schema != 1 || doc.Slot != slot || doc.ProfileGeneration == Guid.Empty ||
            doc.NativeSha256.Length != 64 || doc.GameTick < 0 || doc.Weapons == null || doc.Weapons.Count > 10000)
            throw new InvalidDataException("Invalid weapon sidecar header.");
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var w in doc.Weapons)
        {
            if (w == null || string.IsNullOrEmpty(w.Path) || w.Path.Length > 512 || w.Id == Guid.Empty ||
                w.Tier < 1 || w.Tier > 4 || string.IsNullOrEmpty(w.ItemId) || string.IsNullOrEmpty(w.Fingerprint) ||
                !paths.Add(w.Path))
                throw new InvalidDataException("Invalid weapon sidecar entry.");
        }
    }

    public WeaponSidecar? Read(int slot, bool backup)
    {
        lock (gate)
        {
            var path = PathFor(slot, backup);
            if (!File.Exists(path)) return null;
            if (new FileInfo(path).Length > 4 * 1024 * 1024) throw new InvalidDataException("Oversized weapon sidecar.");
            var doc = JsonConvert.DeserializeObject<WeaponSidecar>(File.ReadAllText(path),
                new JsonSerializerSettings { MissingMemberHandling = MissingMemberHandling.Error, MaxDepth = 8 });
            if (doc == null) throw new InvalidDataException("Empty weapon sidecar.");
            Validate(doc, slot);
            return doc;
        }
    }

    public void Write(int slot, bool backup, WeaponSidecar doc)
    {
        lock (gate)
        {
            Validate(doc, slot);
            Directory.CreateDirectory(directory);
            var path = PathFor(slot, backup);
            var bytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(doc, Formatting.Indented));
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temp, path, path + ".bak");
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }

    public void Archive(int slot)
    {
        lock (gate)
        {
            var sources = new[] { PathFor(slot, false), PathFor(slot, false) + ".bak", PathFor(slot, true), PathFor(slot, true) + ".bak" };
            if (!sources.Any(File.Exists)) return;
            var archive = Path.Combine(directory, "archive", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(archive);
            foreach (var source in sources)
            {
                if (File.Exists(source)) File.Move(source, Path.Combine(archive, Path.GetFileName(source)));
            }
        }
    }
}
