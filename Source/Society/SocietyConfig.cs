using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using RimWorld;
using Verse;

namespace WaylithMinds.Society;

internal sealed class RegardRule
{
    internal const string DoerOther = "other";
    internal const string DoerBy = "by";
    internal const string DoerHost = "host";

    internal string Word;
    internal float Delta;
    internal string Doer;
    internal bool Held;
}

internal sealed class FeltMemory
{
    internal string Text;
    internal int Importance;
    internal int MergeTicks;
}

internal sealed class CaptiveWeights
{
    internal float AlignmentWeight;
    internal float TreatmentWeight;
    internal Dictionary<string, float> Treatment;
    internal float[] Axes;
    internal float[] EscapeAxes;
    internal int FaithAxis;
    internal float FaithWeight;
    internal float Scale;
    internal float Min;
    internal float Max;
    internal float Willing;
    internal float Defiant;
    internal float Step;
    internal float RecruitAbove;
    internal float ReleaseBelow;
    internal float[] Lean;
}

internal sealed class VisitSense
{
    internal string Memory;
    internal int Importance;
    internal float Threshold;
    internal float Radius;
}

internal sealed class VisitorWeights
{
    internal const string Hungry = "hungry";
    internal const string Welcome = "welcome";
    internal const string Squalor = "squalor";
    internal const string Pleasant = "pleasant";
    internal const string Cruelty = "cruelty";
    internal const string KindPrefix = "visit_";

    internal Dictionary<string, float> Verdict;
    internal int CheckTicks;
    internal float StayScale;
    internal float StayMin;
    internal float StayMax;
    internal float GiftScale;
    internal float GiftMin;
    internal float GiftMax;
    internal float GoodwillPerPoint;
    internal int GoodwillMin;
    internal int GoodwillMax;
    internal float PricePerPoint;
    internal float PriceMin;
    internal float PriceMax;
    internal Dictionary<string, VisitSense> Senses;
}

internal sealed class SocietyConfig
{
    internal const string FileName = "society.json";
    internal const string Format = "minds-society-v1";

    internal static SocietyConfig Current { get; private set; }

    internal int ThinkTicks;
    internal int NewVisitTicks;
    internal int ArrivalImportance;
    internal Dictionary<string, string> ArrivalMemories;
    internal readonly Dictionary<string, string> Opposites = new();
    internal Dictionary<string, RegardRule> RegardMemories;
    internal Dictionary<string, RegardRule> RegardInteractions;
    internal int RegardKept;
    internal FeltMemory Tended;
    internal FeltMemory Wounded;
    internal CaptiveWeights Captives;
    internal VisitorWeights Visitors;
    internal AgendaWeights Agenda;
    internal int VeteranCap;
    internal int VeteransPerGroup;
    internal int VeteranMinMemories;
    internal string DepartureState;
    internal int DeparturesKept;
    internal string DepartureMemory;
    internal int DepartureImportance;

    internal static SocietyConfig Load(string root, string[] axes)
    {
        string path = Path.Combine(root, "Minds", FileName);
        Current = Parse(File.ReadAllText(path), path, axes);
        return Current;
    }

    internal static SocietyConfig Parse(string text, string path, string[] axes)
    {
        var reader = new Reader(JsonNode.Parse(text) as JsonObject ?? throw new InvalidDataException($"{path} is not a JSON object"), path, axes);
        if ((string)reader.Root["format"] != Format)
        {
            throw new InvalidDataException($"{path} is not a {Format} file");
        }
        JsonObject outsiders = reader.Group(reader.Root, "outsiders");
        var config = new SocietyConfig
        {
            ThinkTicks = reader.Hours(outsiders, "think_hours"),
            NewVisitTicks = reader.Hours(outsiders, "new_visit_hours"),
            ArrivalImportance = reader.Int(outsiders, "arrival_importance"),
            ArrivalMemories = reader.Strings(outsiders, "arrival_memories"),
        };
        if (config.ThinkTicks <= 0 || config.NewVisitTicks <= 0 || config.ArrivalImportance is < 1 or > 10)
        {
            throw new InvalidDataException($"{path}: outsiders needs think_hours and new_visit_hours above 0 and an arrival_importance from 1 to 10");
        }
        ParseRegard(reader, config);
        config.Captives = ParseCaptives(reader, reader.Group(reader.Root, "captives"), axes, config);
        config.Visitors = ParseVisitors(reader, reader.Group(reader.Root, "visitors"), config);
        config.Agenda = ParseAgenda(reader, reader.Group(reader.Root, "agenda"));
        JsonObject veterans = reader.Group(reader.Root, "veterans");
        config.VeteranCap = reader.Int(veterans, "cap");
        config.VeteransPerGroup = reader.Int(veterans, "per_group");
        config.VeteranMinMemories = reader.Int(veterans, "min_memories");
        if (config.VeteranCap < 0 || config.VeteransPerGroup < 0 || config.VeteranMinMemories < 0)
        {
            throw reader.Fail("veterans needs cap, per_group and min_memories of 0 or more");
        }
        JsonObject departure = reader.Group(reader.Root, "departure");
        config.DepartureState = (string)reader.Need(departure, "mental_state");
        config.DeparturesKept = reader.Int(departure, "kept");
        config.DepartureMemory = (string)reader.Need(departure, "memory");
        config.DepartureImportance = reader.Int(departure, "importance");
        if (config.DepartureState.NullOrEmpty() || config.DeparturesKept < 1 || config.DepartureMemory.NullOrEmpty() || config.DepartureImportance is < 1 or > 10)
        {
            throw reader.Fail("departure needs a mental_state, kept of 1 or more and a memory with an importance from 1 to 10");
        }
        return config;
    }

    private static AgendaWeights ParseAgenda(Reader reader, JsonObject agenda)
    {
        JsonObject price = reader.Group(agenda, "price");
        JsonArray range = reader.Need(price, "range") as JsonArray;
        var weights = new AgendaWeights
        {
            DecideTicks = reader.Hours(agenda, "decide_hours"),
            Kinds = reader.Group(agenda, "kinds").ToDictionary(p => p.Key, p =>
            {
                JsonObject kind = p.Value as JsonObject ?? throw reader.Fail($"agenda kind {p.Key} is not an object");
                return new AgendaKind
                {
                    Base = reader.Float(kind, "base"),
                    Axes = reader.Weights(kind, "axes"),
                    PerDead = (float?)kind["per_dead"] ?? 0f,
                    PerOwnDead = (float?)kind["per_own_dead"] ?? 0f,
                    PerRaid = (float?)kind["per_raid"] ?? 0f,
                };
            }),
            PriceBase = reader.Float(price, "base"),
            PriceAxes = reader.Weights(price, "axes"),
            PriceExtra = reader.Floats(price, "extra"),
            PriceMin = range?.Count == 2 ? (float)range[0] : throw reader.Fail("agenda price range is not [min, max]"),
            PriceMax = (float)range[1],
            RegroupAt = reader.Float(agenda, "regroup_at"),
            PressOdds = reader.Float(agenda, "press_odds"),
            RegroupMax = reader.Int(agenda, "regroup_max"),
            Takes = reader.Group(agenda, "takes").ToDictionary(p => p.Key, p => (p.Value as JsonArray ?? throw reader.Fail($"agenda takes {p.Key} is not a list"))
                .Select(t => (string)t).ToHashSet()),
            Kept = reader.Int(agenda, "kept"),
            FallenKept = reader.Int(agenda, "fallen_kept"),
            GameToils = reader.Strings(agenda, "game_toils"),
        };
        string strayExtra = weights.PriceExtra.Keys.FirstOrDefault(k => !weights.Kinds.ContainsKey(k));
        string strayToil = weights.GameToils.Values.FirstOrDefault(c => c is not (AgendaWeights.Press or AgendaWeights.Regroup or AgendaWeights.CallOff));
        string strayTake = weights.Takes.Where(p => !weights.Kinds.ContainsKey(p.Key) || p.Value.Any(t => t is not (AgendaWeights.Steal or AgendaWeights.Kidnap))).Select(p => p.Key).FirstOrDefault();
        if (weights.DecideTicks <= 0 || weights.Kinds.Count == 0 || strayExtra != null || strayToil != null || weights.PriceMin <= 0f || weights.PriceMax > 1f || weights.PriceMin >= weights.PriceMax
            || weights.RegroupAt <= 0f || weights.RegroupAt >= 1f || weights.Kept < 1 || weights.FallenKept < 1 || weights.PressOdds <= 1f || weights.RegroupMax < 1 || strayTake != null)
        {
            throw reader.Fail($"agenda needs decide_hours above 0, kinds, price extras for known kinds{(strayExtra == null ? "" : $" ({strayExtra} is none)")}, game toils mapped to press, regroup or call_off{(strayToil == null ? "" : $" ({strayToil} is none)")}, a price range within 0..1, regroup_at between 0 and 1, press_odds above 1, regroup_max of 1 or more, takes of known kinds listing steal or kidnap{(strayTake == null ? "" : $" ({strayTake} is not)")} and kept and fallen_kept of 1 or more");
        }
        return weights;
    }

    private static VisitorWeights ParseVisitors(Reader reader, JsonObject visitors, SocietyConfig config)
    {
        (float min, float max) Range(string key) => reader.Need(visitors, key) is JsonArray { Count: 2 } pair ? ((float)pair[0], (float)pair[1]) : throw reader.Fail($"visitors {key} is not [min, max]");
        (float stayMin, float stayMax) = Range("stay_range");
        (float giftMin, float giftMax) = Range("gift_range");
        (float goodMin, float goodMax) = Range("goodwill_range");
        (float priceMin, float priceMax) = Range("price_range");
        JsonObject senses = reader.Group(visitors, "senses");
        VisitSense Sense(string name, string threshold)
        {
            JsonObject group = reader.Group(senses, name);
            return new VisitSense
            {
                Memory = (string)reader.Need(group, "memory"),
                Importance = reader.Int(group, "importance"),
                Threshold = threshold == null ? 0f : reader.Float(group, threshold),
                Radius = name == VisitorWeights.Cruelty ? reader.Float(group, "radius") : 0f,
            };
        }
        var weights = new VisitorWeights
        {
            Verdict = reader.Floats(visitors, "verdict"),
            CheckTicks = reader.Hours(visitors, "check_hours"),
            StayScale = reader.Float(visitors, "stay_scale"),
            StayMin = stayMin,
            StayMax = stayMax,
            GiftScale = reader.Float(visitors, "gift_scale"),
            GiftMin = giftMin,
            GiftMax = giftMax,
            GoodwillPerPoint = reader.Float(visitors, "goodwill_per_point"),
            GoodwillMin = (int)goodMin,
            GoodwillMax = (int)goodMax,
            PricePerPoint = reader.Float(visitors, "price_per_point"),
            PriceMin = priceMin,
            PriceMax = priceMax,
            Senses = new Dictionary<string, VisitSense>
            {
                [VisitorWeights.Hungry] = Sense(VisitorWeights.Hungry, null),
                [VisitorWeights.Welcome] = Sense(VisitorWeights.Welcome, "mood_above"),
                [VisitorWeights.Squalor] = Sense(VisitorWeights.Squalor, "below"),
                [VisitorWeights.Pleasant] = Sense(VisitorWeights.Pleasant, "above"),
                [VisitorWeights.Cruelty] = Sense(VisitorWeights.Cruelty, "health_below"),
            },
        };
        string stray = weights.Verdict.Keys.FirstOrDefault(word => !config.Opposites.ContainsKey(word));
        string unruled = weights.Senses.Keys.FirstOrDefault(sense => !config.RegardMemories.ContainsKey(VisitorWeights.KindPrefix + sense));
        if (stray != null || unruled != null || weights.CheckTicks <= 0 || stayMin <= 0f || stayMin >= 1f || stayMax <= 1f || giftMin < 0f || giftMax <= 1f
            || goodMin > 0f || goodMax < 0f || priceMin > 0f || priceMax < 0f || weights.Senses.Values.Any(s => s.Memory.NullOrEmpty() || s.Importance is < 1 or > 10))
        {
            throw reader.Fail($"visitors needs verdict words that are regard words{(stray == null ? "" : $" ({stray} is none)")}, a regard memory rule for each sense{(unruled == null ? "" : $" (visit_{unruled} has none)")}, check_hours above 0, ranges around 1 for stay and gift and around 0 for goodwill and price, and each sense a memory with an importance from 1 to 10");
        }
        return weights;
    }

    private static void ParseRegard(Reader reader, SocietyConfig config)
    {
        JsonObject regard = reader.Group(reader.Root, "regard");
        foreach ((string word, JsonNode node) in reader.Group(regard, "words"))
        {
            if (!config.Opposites.TryAdd(word, (string)node) || !config.Opposites.TryAdd((string)node, word))
            {
                throw reader.Fail($"regard word {word} or {(string)node} appears twice");
            }
        }
        Dictionary<string, RegardRule> Rules(string key, bool memory) => reader.Group(regard, key).ToDictionary(p => p.Key, p =>
        {
            JsonObject rule = p.Value as JsonObject ?? throw reader.Fail($"regard {key}.{p.Key} is not an object");
            var made = new RegardRule
            {
                Word = (string)reader.Need(rule, "word"),
                Delta = reader.Float(rule, "delta"),
                Doer = memory ? (string)reader.Need(rule, "doer") : RegardRule.DoerOther,
                Held = (bool?)rule["held"] ?? false,
            };
            if (!config.Opposites.ContainsKey(made.Word) || made.Delta <= 0f || made.Doer is not (RegardRule.DoerOther or RegardRule.DoerBy or RegardRule.DoerHost))
            {
                throw reader.Fail($"regard {key}.{p.Key} needs a known word, a delta above 0 and a doer of other, by or host");
            }
            return made;
        });
        config.RegardMemories = Rules("memories", true);
        config.RegardInteractions = Rules("interactions", false);
        config.RegardKept = reader.Int(regard, "kept");
        config.Tended = Felt(reader, regard, "tended");
        config.Wounded = Felt(reader, regard, "wounded");
        if (config.RegardKept < 1)
        {
            throw reader.Fail("regard needs kept of 1 or more");
        }
    }

    private static FeltMemory Felt(Reader reader, JsonObject regard, string key)
    {
        JsonObject group = reader.Group(regard, key);
        var felt = new FeltMemory { Text = (string)reader.Need(group, "memory"), Importance = reader.Int(group, "importance"), MergeTicks = reader.Hours(group, "merge_hours") };
        if (felt.Text.NullOrEmpty() || !felt.Text.Contains("{doer}") || felt.Importance is < 1 or > 10 || felt.MergeTicks <= 0)
        {
            throw reader.Fail($"regard {key} needs a memory naming {{doer}}, an importance from 1 to 10 and merge_hours above 0");
        }
        return felt;
    }

    private static CaptiveWeights ParseCaptives(Reader reader, JsonObject captives, string[] axes, SocietyConfig config)
    {
        JsonArray range = reader.Need(captives, "range") as JsonArray;
        JsonObject stances = reader.Group(captives, "stances");
        JsonObject warden = reader.Group(captives, "warden");
        var weights = new CaptiveWeights
        {
            AlignmentWeight = reader.Float(captives, "alignment_weight"),
            TreatmentWeight = reader.Float(captives, "treatment_weight"),
            Treatment = reader.Floats(captives, "treatment"),
            Axes = reader.Weights(captives, "axes"),
            EscapeAxes = reader.Weights(captives, "escape_axes"),
            FaithAxis = Array.IndexOf(axes, (string)reader.Need(captives, "faith_axis")),
            FaithWeight = reader.Float(captives, "faith_weight"),
            Scale = reader.Float(captives, "scale"),
            Min = range?.Count == 2 ? (float)range[0] : throw reader.Fail("captives range is not [min, max]"),
            Max = (float)range[1],
            Willing = reader.Float(stances, "willing"),
            Defiant = reader.Float(stances, "defiant"),
            Step = reader.Float(captives, "acculturation_step"),
            RecruitAbove = reader.Float(warden, "recruit_above"),
            ReleaseBelow = reader.Float(warden, "release_below"),
            Lean = reader.Weights(warden, "lean"),
        };
        string stray = weights.Treatment.Keys.FirstOrDefault(word => !config.Opposites.ContainsKey(word));
        if (stray != null || weights.FaithAxis < 0 || weights.Scale <= 0f || weights.Min <= 0f || weights.Min >= 1f || weights.Max <= 1f || weights.Willing >= weights.Defiant
            || weights.Step < 0f || weights.ReleaseBelow >= weights.RecruitAbove)
        {
            throw reader.Fail($"captives needs treatment words that are regard words{(stray == null ? "" : $" ({stray} is none)")}, a faith_axis among the values, a scale above 0, a range around 1, willing below defiant, a step of 0 or more and release_below under recruit_above");
        }
        return weights;
    }

    internal sealed class Reader
    {
        internal readonly JsonObject Root;
        private readonly string path;
        private readonly string[] axes;

        internal Reader(JsonObject root, string path, string[] axes)
        {
            Root = root;
            this.path = path;
            this.axes = axes;
        }

        internal JsonNode Need(JsonObject group, string key) => group?[key] ?? throw new InvalidDataException($"{path}: missing {key}");

        internal JsonObject Group(JsonObject group, string key) => Need(group, key) as JsonObject ?? throw new InvalidDataException($"{path}: {key} is not an object");

        internal float Float(JsonObject group, string key) => (float)Need(group, key);

        internal int Int(JsonObject group, string key) => (int)Need(group, key);

        internal int Hours(JsonObject group, string key) => (int)(Float(group, key) * GenDate.TicksPerHour);

        internal Dictionary<string, string> Strings(JsonObject group, string key) => Group(group, key).ToDictionary(p => p.Key, p => (string)p.Value);

        internal Dictionary<string, float> Floats(JsonObject group, string key) => Group(group, key).ToDictionary(p => p.Key, p => (float)p.Value);

        internal float[] Weights(JsonObject group, string key)
        {
            var weights = new float[axes.Length];
            foreach ((string axis, JsonNode value) in Group(group, key))
            {
                int index = Array.IndexOf(axes, axis);
                weights[index >= 0 ? index : throw new InvalidDataException($"{path}: {key} names value {axis}, which values.json does not hold")] = (float)value;
            }
            return weights;
        }

        internal InvalidDataException Fail(string message) => new($"{path}: {message}");
    }
}
