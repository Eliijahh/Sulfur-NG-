using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx.Logging;
using HarmonyLib;
using Newtonsoft.Json;
using SulfurNGPlus.Profiles;
using SulfurNGPlus.Rules;

namespace SulfurNGPlus;

internal sealed class Diagnostics
{
    private readonly string directory;
    private readonly ManualLogSource logger;
    private readonly Func<bool> verbose;
    private readonly Queue<string> history = new();
    private readonly List<string> assemblies = new();
    private readonly Dictionary<string, int> counters = new();
    private Profile? profile;
    public Expedition? Attempt { get; set; }
    public Action? ResetExtra { get; set; }
    public Func<object?>? ExtraExport { get; set; }
    public Func<object?>? RewardsExport { get; set; }
    public Func<object?>? WeaponsExport { get; set; }
    private long sequence;

    public Diagnostics(string root, ManualLogSource logger, Func<bool> verbose)
    {
        this.logger = logger;
        this.verbose = verbose;
        directory = Path.Combine(root, "diagnostics");
    }

    public void Assembly(string message)
    {
        assemblies.Add(message);
        logger.LogInfo("[NG+] " + message);
    }

    public void Bind(Profile current)
    {
        history.Clear();
        counters.Clear();
        ResetExtra?.Invoke();
        profile = current;
        Record("event=bind source=native");
    }

    public void Unbind()
    {
        Record("event=unbind source=native");
        profile = null;
        Attempt = null;
    }

    public void UpdateProfile(Profile current) => profile = current;
    public void Reset()
    {
        counters.Clear();
        ResetExtra?.Invoke();
    }

    public void Record(string message)
    {
        var p = profile;
        string context = p == null ? "" :
            $" slot={p.Slot} gen={p.Progress.SlotGeneration:N} rev={p.Revision} test={p.TestModified}" +
            $" ng={p.Progress.Tier} activeSin={p.Progress.Selection.Sin}/{p.Progress.Selection.Cap}";
        string line = $"[NG+] seq={++sequence}{context} {message}";
        if (history.Count == 100) history.Dequeue();
        history.Enqueue(line);
        string key = message.Split(' ')[0].Replace("event=", "");
        counters.TryGetValue(key, out int count);
        counters[key] = count + 1;
        if (verbose()) logger.LogInfo(line);
    }

    public void Error(string operation, Exception error)
    {
        string message = $"event=error operation={operation} reason={error.GetType().Name}";
        Record(message);
        logger.LogError("[NG+] " + message);
    }

    public string Export(string environment, EnhancementSample? sample)
    {
        var p = profile ?? throw new InvalidOperationException("No active profile.");
        var payload = new
        {
            version = typeof(Plugin).Assembly.GetName().Version.ToString(),
            utc = DateTime.UtcNow, environment, p.Slot, p.Revision, p.TestModified,
            attempt = Attempt?.AttemptId, snapshotSin = Attempt?.Selection.Sin,
            p.Progress.SlotGeneration, p.Progress.Tier, p.Progress.Selection.Sin, p.Progress.Selection.Cap,
            ranks = SinSelection.Definitions.ToDictionary(d => d.Id.ToString(), d => p.Progress.Selection.Ranks[(int)d.Id]),
            cleared = p.Progress.Cleared.Select(a => a.ToString()).ToArray(),
            routes = Progression.RequiredAreas.ToDictionary(a => a.ToString(), Campaign.EnvironmentId),
            assemblies, counters, history,
            owners = Harmony.GetAllPatchedMethods().SelectMany(m => Harmony.GetPatchInfo(m).Owners)
                .Distinct().OrderBy(name => name).ToArray(),
            combat = ExtraExport?.Invoke(),
            rewards = RewardsExport?.Invoke(),
            weapons = WeaponsExport?.Invoke(),
            sample = sample == null ? null : new
            {
                sample.Seed, sample.Total, sample.Done, sample.Rewards.Sin,
                expectedPercent = sample.Rewards.EnhancementPercent, sample.Counts
            }
        };
        Directory.CreateDirectory(directory);
        var name = $"ngplus-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}.json";
        File.WriteAllText(Path.Combine(directory, name), JsonConvert.SerializeObject(payload, Formatting.Indented));
        return name;
    }
}
