using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using SulfurNGPlus.Rules;

namespace SulfurNGPlus.Profiles;

internal sealed class Profile
{
    public int Slot { get; }
    public long Revision { get; }
    public Progression Progress { get; }
    public bool TestModified { get; }
    public SavedAttempt? Resume { get; }

    public Profile(int slot, long revision, Progression progress, bool testModified, SavedAttempt? resume = null)
    {
        Slot = slot;
        Revision = revision;
        Progress = progress;
        TestModified = testModified;
        Resume = resume;
    }
}

// Only NG+ files live here. Slot numbers are the game's one-based indices.
internal sealed class ProfileStore
{
    private readonly string directory;
    private readonly object gate = new();
    public ProfileStore(string directory) => this.directory = directory;

    private sealed class Document
    {
        public int Schema { get; set; }
        public int Slot { get; set; }
        public Guid Generation { get; set; }
        public long Revision { get; set; }
        [JsonProperty(Required = Required.Always)] public int Tier { get; set; }
        [JsonProperty(Required = Required.Always)] public bool TestModified { get; set; }
        [JsonProperty(Required = Required.Always)] public Dictionary<string, int> Ranks { get; set; } = null!;
        [JsonProperty(Required = Required.Always)] public string[] Cleared { get; set; } = null!;
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public SavedAttempt? Resume { get; set; }
    }

    internal string PathFor(int slot)
    {
        if (slot < 1 || slot > 5) throw new ArgumentOutOfRangeException(nameof(slot));
        return Path.Combine(directory, $"slot-{slot}.json");
    }

    private Profile Read(int slot)
    {
        var path = PathFor(slot);
        if (new FileInfo(path).Length > 65536) throw new InvalidDataException("Oversized profile.");
        var doc = JsonConvert.DeserializeObject<Document>(File.ReadAllText(path),
            new JsonSerializerSettings { MaxDepth = 8, MissingMemberHandling = MissingMemberHandling.Error });
        if (doc == null || doc.Schema != 1 || doc.Slot != slot || doc.Revision < 1 ||
            doc.Generation == Guid.Empty || doc.Ranks.Count != SinSelection.Definitions.Count)
            throw new InvalidDataException("Invalid or incompatible profile.");
        var ranks = SinSelection.Definitions.Select(d =>
            doc.Ranks.TryGetValue(d.Id.ToString(), out int value) ? value :
                throw new InvalidDataException("Unknown modifier.")).ToArray();
        var areas = doc.Cleared.Select(name =>
            Enum.TryParse<Area>(name, out var area) && area.ToString() == name ? area :
                throw new InvalidDataException("Unknown area.")).ToArray();
        if (areas.Distinct().Count() != areas.Length) throw new InvalidDataException("Duplicate area.");
        return new Profile(slot, doc.Revision,
            new Progression(doc.Generation, new SinSelection(doc.Tier, ranks), areas), doc.TestModified, doc.Resume);
    }

    // Read without creating a profile; used to validate loaded weapon sidecars
    // before the normal slot binding happens.
    public Profile? TryReadExisting(int slot)
    {
        lock (gate)
        {
            return File.Exists(PathFor(slot)) ? Read(slot) : null;
        }
    }

    public Profile Open(int slot)
    {
        lock (gate)
        {
            var path = PathFor(slot);
            if (File.Exists(path)) return Read(slot);
            if (File.Exists(path + ".bak")) throw new InvalidDataException("Missing primary; check backup.");
            var initial = new Profile(slot, 1, new Progression(Guid.NewGuid(), SinSelection.Empty(0)), false);
            Write(initial, create: true);
            return initial;
        }
    }

    public Profile Commit(Profile expected, Progression candidate, bool testModified, SavedAttempt? resume = null)
    {
        lock (gate)
        {
            var disk = Read(expected.Slot);
            if (expected.Revision != disk.Revision || disk.Progress.SlotGeneration != expected.Progress.SlotGeneration ||
                candidate.SlotGeneration != expected.Progress.SlotGeneration || candidate.Active != null)
                throw new InvalidOperationException("Stale profile or unfinished operation.");
            var next = new Profile(expected.Slot, checked(expected.Revision + 1), candidate,
                disk.TestModified || testModified, resume);
            Write(next, create: false);
            return next;
        }
    }

    private void Write(Profile profile, bool create)
    {
        var p = profile.Progress;
        var doc = new Document
        {
            Schema = 1, Slot = profile.Slot, Generation = p.SlotGeneration,
            Revision = profile.Revision, Tier = p.Tier, TestModified = profile.TestModified,
            Ranks = SinSelection.Definitions.ToDictionary(d => d.Id.ToString(), d => p.Selection.Ranks[(int)d.Id]),
            Cleared = p.Cleared.Select(a => a.ToString()).ToArray(), Resume = profile.Resume
        };
        var bytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(doc, Formatting.Indented));
        Directory.CreateDirectory(directory);
        var path = PathFor(profile.Slot);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
            if (create) File.Move(temp, path);
            else File.Replace(temp, path, path + ".bak");
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public void Archive(int slot)
    {
        lock (gate)
        {
            var path = PathFor(slot);
            var archive = Path.Combine(directory, "archive", Guid.NewGuid().ToString("N"));
            foreach (var source in new[] { path, path + ".bak" })
            {
                if (!File.Exists(source)) continue;
                Directory.CreateDirectory(archive);
                File.Move(source, Path.Combine(archive, Path.GetFileName(source)));
            }
        }
    }
}
