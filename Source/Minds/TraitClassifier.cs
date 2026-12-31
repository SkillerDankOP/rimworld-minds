using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using RimWorld;
using Verse;
using WaylithMinds.Narrative;

namespace WaylithMinds.Minds;

internal static class TraitClassifier
{
    internal const string Format = "minds-trait-axes-cache-v1";
    internal const string CacheFileName = "trait_axes_cache.json";
    internal const string OverrideFileName = "trait_axes_override.json";
    internal const string SourceStat = "stat";
    internal const string SourceCurated = "curated";
    internal const string SourceCache = "cache";
    internal const string SourceOverride = "override";
    internal const string SourceModel = "model";
    internal const int PerDay = 20;
    internal const int MaxAttempts = 2;
    internal const int MaxTokens = 200;

    private sealed class Entry
    {
        internal string Package;
        internal string Def;
        internal int Degree;
        internal string Model;
        internal string Date;
        internal float[] Axes;
    }

    private static readonly ConcurrentQueue<Entry> completed = new();
    private static readonly ConcurrentQueue<(bool error, string text)> messages = new();
    private static readonly ConcurrentDictionary<string, byte> asked = new();
    private static readonly object cacheLock = new();
    private static readonly Dictionary<string, Entry> cache = new();
    private static readonly Dictionary<string, Entry> overrides = new();
    private static readonly HashSet<string> fromModel = new();
    private static readonly Dictionary<string, int> attempts = new();
    private static volatile List<(TraitDef def, int degree, string key)> pending;
    private static string prompt;
    private static string cachePath;
    private static string overridePath;
    private static Thread thread;
    private static int day = -1;
    private static int callsToday;
    private static volatile int gameDay = -1;
    private static volatile bool playing;
    private static volatile bool cacheDirty;

    internal static void Start()
    {
        try
        {
            cachePath = Path.Combine(GenFilePaths.ConfigFolderPath, CacheFileName);
            overridePath = Path.Combine(GenFilePaths.ConfigFolderPath, OverrideFileName);
            prompt = ReviewPrompt();
            LoadFile(cachePath, cache);
            LoadFile(overridePath, overrides);
            Temperament.ClearMappings();
            if (prompt == null)
            {
                Log.Warning($"{MindsMod.Tag} the contract has no temperament review prompt, trait classification stays off");
                return;
            }
            thread = new Thread(Run) { IsBackground = true, Name = "MindsTraitAxes" };
            thread.Start();
        }
        catch (Exception e)
        {
            Log.Error($"{MindsMod.Tag} trait classification failed to start, traits keep the stat mapping: {e}");
        }
    }

    internal static void Pump()
    {
        Game game = Current.Game;
        playing = Current.ProgramState == ProgramState.Playing && game != null;
        if (playing)
        {
            gameDay = game.tickManager.TicksGame / GenDate.TicksPerDay;
        }
        if (!PostureContract.Loaded)
        {
            return;
        }
        bool applied = false;
        while (completed.TryDequeue(out Entry entry))
        {
            string key = KeyOf(entry);
            lock (cacheLock)
            {
                cache[key] = entry;
                fromModel.Add(key);
            }
            applied = true;
        }
        if (applied)
        {
            cacheDirty = true;
            Temperament.ClearMappings();
        }
        while (messages.TryDequeue(out (bool error, string text) message))
        {
            if (message.error)
            {
                Log.Error(message.text);
            }
            else
            {
                Log.Warning(message.text);
            }
        }
    }

    internal static float[] Axes(TraitDef def, int degree)
    {
        string key = Key(def, degree);
        if (overrides.TryGetValue(key, out Entry over))
        {
            return over.Axes;
        }
        lock (cacheLock)
        {
            return cache.TryGetValue(key, out Entry entry) && entry.Model == Model ? entry.Axes : null;
        }
    }

    internal static Dictionary<string, object> Report(string filter)
    {
        Pump();
        int mapped = 0;
        int unmapped = 0;
        int classified = 0;
        int waiting = 0;
        var entries = new List<Dictionary<string, object>>();
        foreach (TraitDef def in DefDatabase<TraitDef>.AllDefsListForReading)
        {
            if (def.modContentPack?.IsOfficialMod != false || (filter != null && def.defName != filter))
            {
                continue;
            }
            foreach (TraitDegreeData data in def.degreeDatas)
            {
                string source = Source(def, data.degree, out float[] axes);
                if (source is SourceStat or SourceCurated)
                {
                    mapped++;
                }
                else
                {
                    unmapped++;
                    if (source == null)
                    {
                        waiting++;
                    }
                    else
                    {
                        classified++;
                    }
                }
                if (source != null)
                {
                    entries.Add(new Dictionary<string, object>
                    {
                        ["def"] = def.defName,
                        ["degree"] = data.degree,
                        ["source"] = source,
                        ["axes"] = Gym.GymOps.AxisMap(axes),
                    });
                }
            }
        }
        return new Dictionary<string, object>
        {
            ["mapped"] = mapped,
            ["unmapped"] = unmapped,
            ["classified"] = classified,
            ["pending"] = waiting,
            ["entries"] = entries,
        };
    }

    private static string Model
    {
        get
        {
            MindsSettings settings = MindsMod.Settings;
            if (settings == null || Gym.GymBoot.LlmOff)
            {
                return "";
            }
            return !string.IsNullOrWhiteSpace(settings.llmModel) ? settings.llmModel.Trim() : Narrative.ModelCatalog.Served(settings.llmEndpoint, ApiKey(settings)) ?? "";
        }
    }

    private static string Key(TraitDef def, int degree)
    {
        return $"{def.modContentPack?.PackageId ?? "unknown"}|{def.defName}|{degree}";
    }

    private static string KeyOf(Entry entry)
    {
        return $"{entry.Package}|{entry.Def}|{entry.Degree}";
    }

    private static bool Usable(Entry entry)
    {
        return entry != null && entry.Model == Model;
    }

    private static string Source(TraitDef def, int degree, out float[] axes)
    {
        axes = Temperament.Curated(def, degree);
        if (axes != null)
        {
            return SourceCurated;
        }
        axes = Temperament.Generic(def.DataAtDegree(degree));
        if (!Zero(axes))
        {
            return SourceStat;
        }
        string key = Key(def, degree);
        if (overrides.TryGetValue(key, out Entry over))
        {
            axes = over.Axes;
            return SourceOverride;
        }
        axes = null;
        lock (cacheLock)
        {
            if (cache.TryGetValue(key, out Entry entry) && Usable(entry))
            {
                axes = entry.Axes;
                return fromModel.Contains(key) ? SourceModel : SourceCache;
            }
        }
        return null;
    }

    private static bool Zero(float[] axes)
    {
        foreach (float value in axes)
        {
            if (value != 0f)
            {
                return false;
            }
        }
        return true;
    }

    private static List<(TraitDef def, int degree, string key)> Unmapped()
    {
        var rows = new List<(TraitDef, int, string)>();
        if (!PostureContract.Loaded)
        {
            return rows;
        }
        foreach (TraitDef def in DefDatabase<TraitDef>.AllDefsListForReading)
        {
            if (def.modContentPack?.IsOfficialMod != false)
            {
                continue;
            }
            foreach (TraitDegreeData data in def.degreeDatas)
            {
                if (Source(def, data.degree, out float[] axes) == null)
                {
                    rows.Add((def, data.degree, Key(def, data.degree)));
                }
            }
        }
        return rows;
    }

    private static void Run()
    {
        while (true)
        {
            try
            {
                if (cacheDirty)
                {
                    Save();
                    cacheDirty = false;
                    pending = Unmapped();
                }
                pending ??= Unmapped();
                Ask();
            }
            catch (Exception e)
            {
                messages.Enqueue((true, $"{MindsMod.Tag} trait classification call failed: {e}"));
            }
            Thread.Sleep(1000);
        }
    }

    private static void Ask()
    {
        MindsSettings settings = MindsMod.Settings;
        if (settings == null || !settings.traitClassification || Compat.Refusal.Blocked)
        {
            return;
        }
        if (!playing)
        {
            return;
        }
        if (!LlmClient.Ready(settings.llmEndpoint, false))
        {
            return;
        }
        List<(TraitDef def, int degree, string key)> rows = pending;
        if (rows == null || rows.Count == 0)
        {
            return;
        }
        (TraitDef def, int degree, string key) row = default;
        bool found = false;
        foreach ((TraitDef def, int degree, string key) candidate in rows)
        {
            if (asked.ContainsKey(candidate.key) || (attempts.TryGetValue(candidate.key, out int count) && count >= MaxAttempts))
            {
                continue;
            }
            row = candidate;
            found = true;
            break;
        }
        string model = Model;
        if (!found || model.Length == 0 || !Budget())
        {
            return;
        }
        asked.TryAdd(row.key, 0);
        string content;
        try
        {
            content = LlmClient.Complete(settings.llmEndpoint, model, ApiKey(settings), prompt, UserText(row.def, row.degree), MaxTokens, 0f);
        }
        catch (Exception e)
        {
            attempts[row.key] = attempts.TryGetValue(row.key, out int count) ? count + 1 : 1;
            asked.TryRemove(row.key, out _);
            if (!LlmClient.IsDown)
            {
                messages.Enqueue((false, $"{MindsMod.Tag} no trait axes for {row.def.defName} {row.degree}: {e.GetBaseException().Message}"));
            }
            Thread.Sleep(5000);
            return;
        }
        float[] axes = ParseAxes(content);
        if (axes == null)
        {
            attempts[row.key] = attempts.TryGetValue(row.key, out int count) ? count + 1 : 1;
            asked.TryRemove(row.key, out _);
            messages.Enqueue((false, $"{MindsMod.Tag} trait axes for {row.def.defName} {row.degree} were not JSON: {LlmClient.Clip(content, 160)}"));
            return;
        }
        completed.Enqueue(new Entry
        {
            Package = row.def.modContentPack?.PackageId ?? "unknown",
            Def = row.def.defName,
            Degree = row.degree,
            Model = model,
            Date = DateTime.UtcNow.ToString("yyyy-MM-dd"),
            Axes = axes,
        });
    }

    private static bool Budget()
    {
        int today = gameDay;
        if (today != day)
        {
            day = today;
            callsToday = 0;
        }
        if (callsToday >= PerDay)
        {
            return false;
        }
        callsToday++;
        return true;
    }

    private static string ApiKey(MindsSettings settings)
    {
        return Narrative.ApiKeys.Resolve(settings.llmApiKeyEnv);
    }

    private static string UserText(TraitDef def, int degree)
    {
        TraitDegreeData data = def.DataAtDegree(degree);
        string label = data.label ?? def.label ?? def.defName;
        string description = (data.description ?? def.description ?? "").Trim();
        return description.Length == 0 ? $"trait: {label}" : $"trait: {label}\ndescription: {description}";
    }

    private static float[] ParseAxes(string content)
    {
        if (content == null)
        {
            return null;
        }
        int open = content.IndexOf('{');
        int close = content.LastIndexOf('}');
        if (open < 0 || close <= open)
        {
            return null;
        }
        JsonNode answer;
        try
        {
            answer = JsonNode.Parse(content.Substring(open, close - open + 1));
        }
        catch (JsonException)
        {
            return null;
        }
        return AxesOf(answer?["axes"]);
    }

    private static float[] AxesOf(JsonNode node)
    {
        if (node is not JsonObject)
        {
            return null;
        }
        var axes = new float[PostureContract.Axes.Length];
        for (int a = 0; a < axes.Length; a++)
        {
            JsonNode value = node[PostureContract.Axes[a]];
            if (value == null)
            {
                return null;
            }
            try
            {
                axes[a] = Math.Clamp((float)value.GetValue<double>(), PostureContract.AxisMin, PostureContract.AxisMax);
            }
            catch (Exception e) when (e is InvalidOperationException or FormatException)
            {
                return null;
            }
        }
        return axes;
    }

    private static string ReviewPrompt()
    {
        string path = Path.Combine(MindsMod.RootDir, "Minds", "posture_contract.json");
        if (!File.Exists(path))
        {
            return null;
        }
        return JsonNode.Parse(File.ReadAllText(path))?["temperament_review"]?["prompt"]?.GetValue<string>();
    }

    private static void LoadFile(string path, Dictionary<string, Entry> target)
    {
        if (!File.Exists(path))
        {
            return;
        }
        JsonNode root = JsonNode.Parse(File.ReadAllText(path));
        if (root?["entries"] is not JsonArray entries)
        {
            Log.Warning($"{MindsMod.Tag} {path} has no entries list, it is ignored");
            return;
        }
        foreach (JsonNode node in entries)
        {
            Entry entry = ParseEntry(node);
            if (entry == null)
            {
                Log.Warning($"{MindsMod.Tag} {path} holds an entry without package, def, degree or all axes, it is skipped");
                continue;
            }
            target[KeyOf(entry)] = entry;
        }
    }

    private static Entry ParseEntry(JsonNode node)
    {
        string package = node?["package"]?.GetValue<string>();
        string def = node?["def"]?.GetValue<string>();
        JsonNode degree = node?["degree"];
        float[] axes = AxesOf(node?["axes"]);
        if (package.NullOrEmpty() || def.NullOrEmpty() || degree == null || axes == null)
        {
            return null;
        }
        return new Entry
        {
            Package = package,
            Def = def,
            Degree = (int)degree.GetValue<double>(),
            Model = node["model"]?.GetValue<string>(),
            Date = node["date"]?.GetValue<string>(),
            Axes = axes,
        };
    }

    private static void Save()
    {
        if (cachePath == null || !PostureContract.Loaded)
        {
            return;
        }
        List<Entry> rows;
        lock (cacheLock)
        {
            rows = cache.Values.ToList();
        }
        var entries = new JsonArray();
        foreach (Entry entry in rows.OrderBy(e => e.Package).ThenBy(e => e.Def).ThenBy(e => e.Degree))
        {
            var axes = new JsonObject();
            for (int a = 0; a < PostureContract.Axes.Length; a++)
            {
                axes[PostureContract.Axes[a]] = Math.Round(entry.Axes[a], 3);
            }
            entries.Add(new JsonObject
            {
                ["package"] = entry.Package,
                ["def"] = entry.Def,
                ["degree"] = entry.Degree,
                ["model"] = entry.Model,
                ["date"] = entry.Date,
                ["axes"] = axes,
            });
        }
        var doc = new JsonObject { ["format"] = Format, ["model"] = Model, ["entries"] = entries };
        try
        {
            File.WriteAllText(cachePath, doc.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e)
        {
            Log.Error($"{MindsMod.Tag} could not write {cachePath}: {e.Message}");
        }
    }
}
