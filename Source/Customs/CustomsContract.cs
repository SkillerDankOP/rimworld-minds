using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Verse;

namespace WaylithMinds.Customs;

internal sealed class ParamRange
{
    internal float Min;
    internal float Max;
    internal bool LenientHigh;
    internal float Step;

    internal float Clamp(float value) => Math.Clamp(MathF.Round(value), Min, Max);

    internal float Loosen(float value) => Clamp(LenientHigh ? value + Step : value - Step);

    internal float Tighten(float value) => Clamp(LenientHigh ? value - Step : value + Step);

    internal bool Lenient(float value) => LenientHigh ? value >= Max : value <= Min;

    internal float Stricter(float a, float b) => LenientHigh ? Math.Min(a, b) : Math.Max(a, b);
}

internal sealed class CustomTemplate
{
    internal string Id;
    internal string Point;
    internal Dictionary<string, float> Values;
    internal Dictionary<string, ParamRange> Params;
    internal HashSet<string> Favour = new();
    internal HashSet<string> Defer = new();
    internal float FavourBonus;
    internal float ColdBelow;
    internal float ClearHours;
    internal float BreachHours;
    internal int DaySleepStart;

    internal Dictionary<string, float> Clamp(IReadOnlyDictionary<string, float> given)
    {
        return Params.ToDictionary(p => p.Key, p => p.Value.Clamp(given != null && given.TryGetValue(p.Key, out float v) ? v : p.Value.LenientHigh ? p.Value.Max : p.Value.Min));
    }

    internal List<string> Binds = new();

    internal bool Void(IReadOnlyDictionary<string, float> given)
    {
        return Binds.Count > 0 && Binds.All(n => Params[n].Lenient(given != null && given.TryGetValue(n, out float v) ? v : Params[n].LenientHigh ? Params[n].Max : Params[n].Min));
    }

    internal bool Same(IReadOnlyDictionary<string, float> a, IReadOnlyDictionary<string, float> b)
    {
        return Params.Keys.All(n => CustomRules.P(a, n) == CustomRules.P(b, n));
    }
}

internal sealed class PreceptCustom
{
    internal string Precept;
    internal string Template;
    internal float Strength;
    internal Dictionary<string, float> Params;
}

internal sealed class CustomsContract
{
    internal const string FileName = "customs.json";
    internal const string Format = "minds-customs-v1";
    internal const string PointHunt = "hunt";
    internal const string PointDeliberation = "deliberation";
    internal const string PointArea = "area";
    internal const string PointSchedule = "schedule";
    internal const string PointFelling = "felling";

    internal static readonly Dictionary<string, string> Bound = new()
    {
        ["hunt"] = PointHunt,
        ["stores"] = PointDeliberation,
        ["wounded_first"] = PointDeliberation,
        ["curfew"] = PointArea,
        ["watch"] = PointSchedule,
        ["trees"] = PointFelling,
    };

    private static CustomsContract current;
    private static bool failed;

    private static readonly Dictionary<string, string[]> Groups = new()
    {
        ["experience"] = new[] { "hunt_window_hours", "danger_share", "ranged_reach", "radius_margin", "food_days_base", "food_days_per_hungry_day", "wood_base",
            "wood_freezing", "hunger_hours", "fire_cells", "night_from", "night_to", "cost_window_hours", "cost_food_days", "cooldown_days", "propose_above", "touch_kin", "touch_known_death",
            "touch_participant", "touch_scale", "upbringing_days", "rescue_bleed_hours", "rescue_tend_hours", "rescue_tended_bleed_share" },
        ["moot"] = new[] { "hear_hours", "meeting_hours", "min_voters", "value_weight", "memory_weight", "opinion_weight", "belief_weight", "belief_scale", "noise",
            "loosen_cost_weight", "leader_follow", "amend_bonus" },
        ["decide"] = new[] { "leader_above", "consensus_below", "majority", "consensus", "adopt_strength", "support_strength" },
        ["strength"] = new[] { "keep_gain", "prove_gain", "breach_loss", "breach_proof", "cost_loss", "lapse_below", "breach_window_hours" },
        ["breach"] = new[] { "base", "pull_above", "overruled_pull", "witness_radius", "word_delta", "memory_importance", "hard_above", "answer_hours", "bar_days",
            "cooldown_hours" },
        ["teaching"] = new[] { "bind_hold", "adopt_for", "adopt_against", "adopt_absent", "rate", "radius", "opinion_weight", "child_factor", "proposer_hold" },
    };

    internal Dictionary<string, CustomTemplate> Templates;
    internal Dictionary<string, PreceptCustom> Precepts;
    internal Dictionary<string, Dictionary<string, float>> Settings = new();
    internal Dictionary<string, float> TouchKinds = new();
    internal Dictionary<string, (string Template, float Weight)> Events = new();
    internal string DisapproveWord;
    internal string ApproveWord;
    internal string Rebuke;
    internal string RebukeHard;

    internal Dictionary<string, float> Experience => Settings["experience"];
    internal Dictionary<string, float> Moot => Settings["moot"];
    internal Dictionary<string, float> Decide => Settings["decide"];
    internal Dictionary<string, float> Strength => Settings["strength"];
    internal Dictionary<string, float> Breach => Settings["breach"];
    internal Dictionary<string, float> Teaching => Settings["teaching"];
    internal int ScanTicks;
    internal int EscortTicks;
    internal int ThinkTicks;
    internal int KeptBindings;
    internal int KeptHunts;
    internal int KeptProposals;
    internal int KeptEvents;

    internal static CustomsContract Current
    {
        get
        {
            if (current != null || failed || MindsMod.RootDir == null)
            {
                return current;
            }
            try
            {
                string path = Path.Combine(MindsMod.RootDir, "Minds", FileName);
                current = Parse(File.ReadAllText(path), path, Narrative.ValuesConfig.Current?.Axes);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or FormatException or ArgumentException or System.Text.Json.JsonException)
            {
                failed = true;
                Log.Error($"{MindsMod.Tag} customs contract failed to load; no society holds customs: {e.Message}");
            }
            return current;
        }
    }

    internal static CustomsContract Parse(string text, string path, string[] axes)
    {
        JsonObject root = JsonNode.Parse(text) as JsonObject ?? throw new InvalidDataException($"{path} is not a JSON object");
        if ((string)root["format"] != Format)
        {
            throw new InvalidDataException($"{path} is not a {Format} file");
        }
        JsonNode Need(JsonNode group, string key) => group?[key] ?? throw new InvalidDataException($"{path}: missing {key}");
        float Num(JsonNode group, string key) => (float)Need(group, key);
        JsonNode cadence = Need(root, "cadence");
        JsonNode kept = Need(root, "kept");
        var contract = new CustomsContract
        {
            Templates = new Dictionary<string, CustomTemplate>(),
            Precepts = new Dictionary<string, PreceptCustom>(),
            ScanTicks = (int)Num(cadence, "scan_ticks"),
            EscortTicks = (int)Num(cadence, "escort_ticks"),
            ThinkTicks = (int)(Num(cadence, "think_hours") * RimWorld.GenDate.TicksPerHour),
            KeptBindings = (int)Num(kept, "bindings"),
            KeptHunts = (int)Num(kept, "hunts"),
            KeptProposals = (int)Num(kept, "proposals"),
            KeptEvents = (int)Num(kept, "events"),
        };
        if (contract.ScanTicks <= 0 || contract.EscortTicks <= 0 || contract.ThinkTicks <= 0 || contract.KeptBindings <= 0 || contract.KeptHunts <= 0
            || contract.KeptProposals <= 0 || contract.KeptEvents <= 0)
        {
            throw new InvalidDataException($"{path}: cadence and kept counts must be above 0");
        }
        foreach ((string id, JsonNode node) in Need(root, "templates") as JsonObject ?? throw new InvalidDataException($"{path}: templates is not an object"))
        {
            string point = (string)Need(node, "point");
            if (!Bound.TryGetValue(id, out string coded) || coded != point)
            {
                throw new InvalidDataException($"{path}: template {id} at point {point} has no binding in code");
            }
            var template = new CustomTemplate
            {
                Id = id,
                Point = point,
                Values = (Need(node, "values") as JsonObject ?? throw new InvalidDataException($"{path}: {id}.values is not an object")).ToDictionary(p => p.Key, p => (float)p.Value),
                Params = new Dictionary<string, ParamRange>(),
                Favour = Names(node["favour"]),
                Defer = Names(node["defer"]),
                FavourBonus = (float?)node["favour_bonus"] ?? 0f,
                ColdBelow = (float?)node["cold_below_c"] ?? 0f,
                ClearHours = (float?)node["clear_hours"] ?? 0f,
                BreachHours = (float?)node["breach_hours"] ?? 0f,
                DaySleepStart = (int?)node["day_sleep_start"] ?? 0,
            };
            string stray = axes == null ? null : template.Values.Keys.FirstOrDefault(axis => !axes.Contains(axis));
            if (stray != null)
            {
                throw new InvalidDataException($"{path}: {id} speaks to value {stray}, which values.json does not hold");
            }
            foreach ((string name, JsonNode range) in Need(node, "params") as JsonObject ?? throw new InvalidDataException($"{path}: {id}.params is not an object"))
            {
                string lenient = (string)Need(range, "lenient");
                var param = new ParamRange { Min = Num(range, "min"), Max = Num(range, "max"), Step = Num(range, "step"), LenientHigh = lenient == "max" };
                if (param.Min > param.Max || param.Step <= 0f || lenient is not ("max" or "min"))
                {
                    throw new InvalidDataException($"{path}: {id}.{name} needs min at most max, a step above 0 and lenient max or min");
                }
                template.Params[name] = param;
            }
            if (template.Params.Count == 0 || template.Values.Count == 0)
            {
                throw new InvalidDataException($"{path}: {id} needs params and values");
            }
            template.Binds = Names(node["binds"]).OrderBy(n => n, StringComparer.Ordinal).ToList();
            string unknown = template.Binds.FirstOrDefault(n => !template.Params.ContainsKey(n));
            if (unknown != null)
            {
                throw new InvalidDataException($"{path}: {id}.binds names {unknown}, which is no param");
            }
            if (point == PointArea && (template.ClearHours <= 0f || template.BreachHours <= 0f))
            {
                throw new InvalidDataException($"{path}: {id} needs clear_hours and breach_hours above 0");
            }
            contract.Templates[id] = template;
        }
        foreach ((string precept, JsonNode node) in Need(root, "precepts") as JsonObject ?? throw new InvalidDataException($"{path}: precepts is not an object"))
        {
            string template = (string)Need(node, "template");
            if (!contract.Templates.TryGetValue(template, out CustomTemplate known))
            {
                throw new InvalidDataException($"{path}: precept {precept} names template {template}, which is not shipped");
            }
            var given = (Need(node, "params") as JsonObject ?? new JsonObject()).ToDictionary(p => p.Key, p => (float)p.Value);
            contract.Precepts[precept] = new PreceptCustom { Precept = precept, Template = template, Strength = Math.Clamp(Num(node, "strength"), 0f, 1f), Params = known.Clamp(given) };
        }
        foreach ((string group, string[] keys) in Groups)
        {
            JsonNode node = Need(root, group);
            contract.Settings[group] = keys.ToDictionary(k => k, k => Num(node, k));
        }
        if (contract.Experience["rescue_bleed_hours"] <= 0f || contract.Experience["rescue_tend_hours"] <= 0f
            || contract.Experience["rescue_tended_bleed_share"] is <= 0f or > 1f)
        {
            throw new InvalidDataException($"{path}: rescue requires positive hour limits and a tended bleed share above 0 and at most 1");
        }
        foreach ((string kind, JsonNode weight) in Need(Need(root, "experience"), "touch_kinds") as JsonObject ?? throw new InvalidDataException($"{path}: experience.touch_kinds is not an object"))
        {
            contract.TouchKinds[kind] = (float)weight;
        }
        foreach ((string kind, JsonNode node) in Need(root, "events") as JsonObject ?? throw new InvalidDataException($"{path}: events is not an object"))
        {
            string template = (string)Need(node, "template");
            if (!contract.Templates.ContainsKey(template))
            {
                throw new InvalidDataException($"{path}: event {kind} names template {template}, which is not shipped");
            }
            contract.Events[kind] = (template, Num(node, "weight"));
        }
        JsonNode breach = Need(root, "breach");
        contract.DisapproveWord = (string)Need(breach, "disapprove_word");
        contract.ApproveWord = (string)Need(breach, "approve_word");
        contract.Rebuke = (string)Need(breach, "rebuke");
        contract.RebukeHard = (string)Need(breach, "rebuke_hard");
        return contract;
    }

    private static HashSet<string> Names(JsonNode node)
    {
        return node is JsonArray list ? list.Select(n => (string)n).Where(n => !n.NullOrEmpty()).ToHashSet() : new HashSet<string>();
    }

    internal float Alignment(CustomTemplate template, float[] values)
    {
        string[] axes = Narrative.ValuesConfig.Current?.Axes;
        if (values == null || axes == null)
        {
            return 0f;
        }
        float sum = 0f;
        foreach ((string axis, float weight) in template.Values)
        {
            int a = Array.IndexOf(axes, axis);
            if (a >= 0 && a < values.Length)
            {
                sum += values[a] * weight;
            }
        }
        return sum;
    }
}
