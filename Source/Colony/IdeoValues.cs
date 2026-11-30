using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using HarmonyLib;
using RimWorld;
using Verse;
using WaylithMinds.Compat;

namespace WaylithMinds.Colony;

internal sealed class IdeologyConfig
{
    internal const string Format = "minds-ideology-v1";
    internal const string ExtensionFormat = "minds-ideology-extension-v1";
    internal readonly Dictionary<string, List<(string ev, bool colony)>> WorkEvents = new();
    internal int StackCap = 3;
    internal float OpinionMood = 0.25f;
    internal float FitPerMood = 0.6f;
    internal float WitnessWeight = 0.35f;
    internal float ColonyWeight = 0.4f;
    internal float FitCap = 8f;
    internal float UnwillingFit = -30f;
    internal float ConcernPerMood = 0.02f;
    internal float ConcernCap = 0.3f;
    internal float DutyLevels = 4f;
    internal int LearnCap = 400;
    internal int SeenMin = 5;
    internal float SeenShare = 0.6f;
    internal float RitualObligation = 0.75f;
    internal float RitualMoodTarget = 0.6f;
    internal float RitualMoodScale = 4f;
    internal float RitualBestMoodScale = 10f;
    internal float RitualFoodDays = 3f;
    internal int RitualCooldownHours = 48;
    internal int RitualAssessTicks = GenDate.TicksPerHour;

    internal void AddWork(JsonNode node, string owner)
    {
        if (node is not JsonObject table)
        {
            return;
        }
        foreach ((string work, JsonNode list) in table)
        {
            foreach (JsonNode item in list as JsonArray ?? new JsonArray())
            {
                string ev = (string)item?["event"];
                string who = (string)item?["who"] ?? "doer";
                if (ev.NullOrEmpty() || who is not ("doer" or "colony"))
                {
                    Log.Error($"{MindsMod.Tag} {owner} ideology work event for {work} needs an event and who doer or colony");
                    continue;
                }
                List<(string, bool)> events = WorkEvents.TryGetValue(work, out var known) ? known : WorkEvents[work] = new List<(string, bool)>();
                if (!events.Contains((ev, who == "colony")))
                {
                    events.Add((ev, who == "colony"));
                }
            }
        }
    }
}

internal readonly record struct IdeoForecast(float Self, float Witness, bool Unwilling, Precept Precept);

internal static class IdeoValues
{
    internal const string FileName = "ideology.json";
    private static IdeologyConfig config;
    private static string failure;
    private static readonly Dictionary<int, Dictionary<HistoryEventDef, List<(Precept precept, PreceptComp comp)>>> byIdeo = new();
    private static readonly Dictionary<(PreceptDef, HistoryEventDef, bool self), float> learned = new();
    private static readonly Dictionary<WorkTypeDef, HashSet<(HistoryEventDef ev, bool colony)>> seen = new();
    private static readonly Dictionary<(int pawn, WorkTypeDef work), (int tick, float fit, string why)> fitCache = new();
    private static Dictionary<WorkTypeDef, List<(HistoryEventDef ev, bool colony)>> workEvents;
    private static Dictionary<StatDef, HashSet<SkillDef>> statSkills;
    [ThreadStatic] private static HistoryEventDef recording;
    [ThreadStatic] private static Pawn recordingDoer;

    internal static IdeologyConfig Config
    {
        get
        {
            if (config == null && failure == null)
            {
                Load();
            }
            return config ?? new IdeologyConfig();
        }
    }

    internal static string Failure => failure;

    internal static bool Active => ModsConfig.IdeologyActive && Current.Game != null;

    private static void Load()
    {
        string path = Path.Combine(MindsMod.RootDir, "Minds", FileName);
        try
        {
            JsonObject root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
            if ((string)root?["format"] != IdeologyConfig.Format)
            {
                throw new InvalidDataException($"not a {IdeologyConfig.Format} file");
            }
            var parsed = new IdeologyConfig
            {
                StackCap = (int?)root["stack_cap"] ?? 3,
                OpinionMood = (float?)root["opinion_mood"] ?? 0.25f,
                FitPerMood = (float?)root["fit_per_mood"] ?? 0.6f,
                WitnessWeight = (float?)root["witness_weight"] ?? 0.35f,
                ColonyWeight = (float?)root["colony_weight"] ?? 0.4f,
                FitCap = (float?)root["fit_cap"] ?? 8f,
                UnwillingFit = (float?)root["unwilling_fit"] ?? -30f,
                ConcernPerMood = (float?)root["concern_per_mood"] ?? 0.02f,
                ConcernCap = (float?)root["concern_cap"] ?? 0.3f,
                DutyLevels = (float?)root["duty_levels"] ?? 4f,
                LearnCap = (int?)root["learn_cap"] ?? 400,
                SeenMin = (int?)root["seen_min"] ?? 5,
                SeenShare = (float?)root["seen_share"] ?? 0.6f,
            };
            if (root["ritual"] is JsonObject ritual)
            {
                parsed.RitualObligation = (float?)ritual["obligation"] ?? parsed.RitualObligation;
                parsed.RitualMoodTarget = (float?)ritual["mood_target"] ?? parsed.RitualMoodTarget;
                parsed.RitualMoodScale = (float?)ritual["mood_scale"] ?? parsed.RitualMoodScale;
                parsed.RitualBestMoodScale = (float?)ritual["best_mood_scale"] ?? parsed.RitualBestMoodScale;
                parsed.RitualFoodDays = (float?)ritual["food_days"] ?? parsed.RitualFoodDays;
                parsed.RitualCooldownHours = (int?)ritual["cooldown_hours"] ?? parsed.RitualCooldownHours;
                parsed.RitualAssessTicks = (int?)ritual["assess_ticks"] ?? parsed.RitualAssessTicks;
            }
            parsed.AddWork(root["work_events"], FileName);
            foreach ((string extra, string owner) in Extensions.Files(FileName))
            {
                try
                {
                    JsonObject ext = JsonNode.Parse(File.ReadAllText(extra)) as JsonObject;
                    if ((string)ext?["format"] != IdeologyConfig.ExtensionFormat)
                    {
                        Log.Error($"{MindsMod.Tag} {owner} {extra} has no {IdeologyConfig.ExtensionFormat} format, its entries are skipped");
                        continue;
                    }
                    parsed.AddWork(ext["work_events"], owner);
                }
                catch (Exception e)
                {
                    Log.Error($"{MindsMod.Tag} {owner} ideology extension {extra} did not load: {e.Message}");
                }
            }
            config = parsed;
        }
        catch (Exception e)
        {
            failure = $"{FileName} did not load, precepts do not weigh decisions: {e.Message}";
            Log.Error($"{MindsMod.Tag} {failure}");
        }
    }

    internal static void Invalidate()
    {
        byIdeo.Clear();
        fitCache.Clear();
    }

    private static Dictionary<WorkTypeDef, List<(HistoryEventDef ev, bool colony)>> WorkEvents()
    {
        if (workEvents != null)
        {
            return workEvents;
        }
        workEvents = new Dictionary<WorkTypeDef, List<(HistoryEventDef, bool)>>();
        foreach ((string work, List<(string ev, bool colony)> events) in Config.WorkEvents)
        {
            WorkTypeDef def = DefDatabase<WorkTypeDef>.GetNamedSilentFail(work);
            if (def == null)
            {
                continue;
            }
            foreach ((string ev, bool colony) in events)
            {
                HistoryEventDef evDef = DefDatabase<HistoryEventDef>.GetNamedSilentFail(ev);
                if (evDef != null)
                {
                    (workEvents.TryGetValue(def, out var list) ? list : workEvents[def] = new List<(HistoryEventDef, bool)>()).Add((evDef, colony));
                }
            }
        }
        return workEvents;
    }

    internal static IEnumerable<(HistoryEventDef ev, bool colony)> EventsOf(WorkTypeDef work)
    {
        var all = new HashSet<(HistoryEventDef, bool)>();
        if (WorkEvents().TryGetValue(work, out var listed))
        {
            all.UnionWith(listed);
        }
        if (seen.TryGetValue(work, out var observed))
        {
            all.UnionWith(observed.Where(e => sightings.TryGetValue(e.ev, out var counts)
                && counts.GetValueOrDefault(work.defName) >= Config.SeenShare * counts.Values.Sum()));
        }
        return all;
    }

    private static Dictionary<HistoryEventDef, List<(Precept, PreceptComp)>> Index(Ideo ideo)
    {
        if (byIdeo.TryGetValue(ideo.id, out var index))
        {
            return index;
        }
        index = new Dictionary<HistoryEventDef, List<(Precept, PreceptComp)>>();
        foreach (Precept precept in ideo.PreceptsListForReading)
        {
            foreach (PreceptComp comp in precept.def.comps ?? new List<PreceptComp>())
            {
                HistoryEventDef ev = comp switch
                {
                    PreceptComp_SelfTookMemoryThought self => self.eventDef,
                    PreceptComp_KnowsMemoryThought knows => knows.eventDef,
                    _ => null,
                };
                if (ev != null)
                {
                    (index.TryGetValue(ev, out var list) ? list : index[ev] = new List<(Precept, PreceptComp)>()).Add((precept, comp));
                }
            }
        }
        byIdeo[ideo.id] = index;
        return index;
    }

    internal static float Sustained(ThoughtDef thought)
    {
        if (thought?.stages == null)
        {
            return 0f;
        }
        ThoughtStage stage = thought.stages.FirstOrDefault(s => s != null && (s.baseMoodEffect != 0f || s.baseOpinionOffset != 0f));
        if (stage == null)
        {
            return 0f;
        }
        int cap = Math.Max(1, Config.StackCap);
        float stacks = thought.stackLimit > 1 ? 1f + thought.stackedEffectMultiplier * (Math.Min(thought.stackLimit, cap) - 1) : 1f;
        float mood = stage.baseMoodEffect != 0f ? stage.baseMoodEffect : stage.baseOpinionOffset * Config.OpinionMood;
        return mood * stacks;
    }

    private static bool Gets(Pawn pawn, ThoughtDef thought, bool onlyNonSlaves)
    {
        return pawn?.needs?.mood != null && thought != null && (!onlyNonSlaves || !pawn.IsSlave) && ThoughtUtility.CanGetThought(pawn, thought, checkIfNullified: true);
    }

    internal static IdeoForecast Forecast(Pawn doer, HistoryEventDef ev, IReadOnlyList<Pawn> colonists)
    {
        if (!Active || doer == null || ev == null)
        {
            return default;
        }
        float self = 0f;
        float witness = 0f;
        Precept worst = null;
        float worstValue = 0f;
        Ideo ideo = doer.Ideo;
        bool unwilling = ideo != null && !ideo.MemberWillingToDo(new HistoryEvent(ev, doer.Named(HistoryEventArgsNames.Doer)));
        if (ideo != null)
        {
            if (Index(ideo).TryGetValue(ev, out var comps))
            {
                foreach ((Precept precept, PreceptComp comp) in comps)
                {
                    if (comp is PreceptComp_SelfTookMemoryThought took && Gets(doer, took.thought, took.onlyForNonSlaves))
                    {
                        float value = Sustained(took.thought);
                        self += value;
                        Note(precept, value);
                    }
                }
            }
            foreach (Precept precept in ideo.PreceptsListForReading)
            {
                if (learned.TryGetValue((precept.def, ev, true), out float value))
                {
                    self += value;
                    Note(precept, value);
                }
            }
        }
        foreach (Pawn other in colonists)
        {
            if (other == doer || other.Ideo == null)
            {
                continue;
            }
            if (Index(other.Ideo).TryGetValue(ev, out var comps))
            {
                foreach ((Precept precept, PreceptComp comp) in comps)
                {
                    if (comp is PreceptComp_KnowsMemoryThought knows && (!knows.doerMustBeMyIdeo || other.Ideo == ideo) && Gets(other, knows.thought, knows.onlyForNonSlaves))
                    {
                        float value = Sustained(knows.thought);
                        witness += value;
                        Note(precept, value);
                    }
                }
            }
            foreach (Precept precept in other.Ideo.PreceptsListForReading)
            {
                if (learned.TryGetValue((precept.def, ev, false), out float value))
                {
                    witness += value;
                    Note(precept, value);
                }
            }
        }
        return new IdeoForecast(self, witness, unwilling, worst);

        void Note(Precept precept, float value)
        {
            if (Math.Abs(value) > Math.Abs(worstValue))
            {
                worstValue = value;
                worst = precept;
            }
        }
    }

    internal static float ColonyMood(HistoryEventDef ev, IReadOnlyList<Pawn> colonists, out Precept precept)
    {
        precept = null;
        if (colonists.Count == 0)
        {
            return 0f;
        }
        float total = 0f;
        float worst = 0f;
        foreach (Pawn eater in colonists)
        {
            IdeoForecast forecast = Forecast(eater, ev, colonists);
            total += forecast.Self;
            if (Math.Abs(forecast.Self) > Math.Abs(worst))
            {
                worst = forecast.Self;
                precept = forecast.Precept;
            }
        }
        return total / colonists.Count;
    }

    internal static float WorkFit(Pawn pawn, WorkTypeDef work, bool crisis)
    {
        return WorkFit(pawn, work, crisis, out _);
    }

    internal static float WorkFit(Pawn pawn, WorkTypeDef work, bool crisis, out string why)
    {
        why = null;
        if (!Active || pawn?.Map == null || work == null)
        {
            return 0f;
        }
        int now = Find.TickManager.TicksGame;
        if (fitCache.TryGetValue((pawn.thingIDNumber, work), out var cached) && now - cached.tick < GenDate.TicksPerHour)
        {
            why = cached.why;
            return crisis && WorkPlanner.Survival(work) && cached.why != "unwilling" ? Math.Max(0f, cached.fit) : cached.fit;
        }
        IdeologyConfig c = Config;
        List<Pawn> colonists = ColonyNeeds.ColonistsOf(pawn.Map);
        float mood = 0f;
        bool unwilling = false;
        Precept cause = null;
        float causeValue = 0f;
        foreach ((HistoryEventDef ev, bool colony) in EventsOf(work))
        {
            if (colony)
            {
                float value = ColonyMood(ev, colonists, out Precept precept) * c.ColonyWeight;
                mood += value;
                Cause(precept, value);
                continue;
            }
            IdeoForecast forecast = Forecast(pawn, ev, colonists);
            unwilling |= forecast.Unwilling;
            float own = forecast.Self + forecast.Witness * c.WitnessWeight;
            mood += own;
            Cause(forecast.Precept, own);
        }
        float fit = unwilling ? c.UnwillingFit : Math.Clamp(mood * c.FitPerMood, -c.FitCap, c.FitCap);
        float duty = Duty(pawn, work);
        fit += duty;
        why = unwilling ? "unwilling" : cause == null ? duty > 0f ? "duty" : null : cause.def.defName;
        fitCache[(pawn.thingIDNumber, work)] = (now, fit, why);
        NoteChange(pawn, work, fit - duty, mood, unwilling, cause, duty, now);
        return crisis && WorkPlanner.Survival(work) && !unwilling ? Math.Max(0f, fit) : fit;

        void Cause(Precept precept, float value)
        {
            if (precept != null && Math.Abs(value) > Math.Abs(causeValue))
            {
                causeValue = value;
                cause = precept;
            }
        }
    }

    private static void NoteChange(Pawn pawn, WorkTypeDef work, float fit, float mood, bool unwilling, Precept cause, float duty, int now)
    {
        string what = unwilling ? "unwilling" : Math.Abs(fit) >= 1f && cause != null ? cause.def.defName : duty > 0f ? "duty" : null;
        if (what == null || pawn.workSettings?.EverWork != true)
        {
            return;
        }
        int day = now / GenDate.TicksPerDay;
        if (noted.TryGetValue((pawn.thingIDNumber, work, what), out int last) && day - last < NoteDays)
        {
            return;
        }
        noted[(pawn.thingIDNumber, work, what)] = day;
        string label = work.gerundLabel.NullOrEmpty() ? work.labelShort : work.gerundLabel;
        Precept_Role role = pawn.Ideo?.GetRole(pawn);
        string text = what switch
        {
            "unwilling" => "Minds_PreceptUnwilling".Translate(label, Describe(cause) ?? pawn.Ideo?.name ?? "-").Resolve(),
            "duty" => "Minds_PreceptDuty".Translate(label, role?.LabelCap ?? "-").Resolve(),
            _ => (mood < 0f ? "Minds_PreceptSteer" : "Minds_PreceptSeek").Translate(label, Describe(cause), Math.Abs(mood).ToString("0.#")).Resolve(),
        };
        Narrative.Chronicle.Add(Values, pawn, text, "Minds_PreceptReason".Translate(label, (fit + duty).ToString("+0.#;-0.#")).Resolve());
    }

    internal const string Values = "values";
    private const int NoteDays = 5;
    private static readonly Dictionary<(int, WorkTypeDef, string), int> noted = new();

    internal static float ConcernBonus(Pawn pawn, IEnumerable<string> works)
    {
        if (!Active || works == null)
        {
            return 0f;
        }
        IdeologyConfig c = Config;
        float best = 0f;
        foreach (string name in works)
        {
            WorkTypeDef work = DefDatabase<WorkTypeDef>.GetNamedSilentFail(name);
            if (work == null || pawn.WorkTypeIsDisabled(work))
            {
                continue;
            }
            float fit = WorkFit(pawn, work, crisis: false) - Duty(pawn, work);
            float bonus = fit <= c.UnwillingFit ? -c.ConcernCap : Math.Clamp(fit / Math.Max(0.01f, c.FitPerMood) * c.ConcernPerMood, -c.ConcernCap, c.ConcernCap);
            if (Math.Abs(bonus) > Math.Abs(best))
            {
                best = bonus;
            }
        }
        return best;
    }

    internal static float Duty(Pawn pawn, WorkTypeDef work)
    {
        Precept_Role role = pawn.Ideo?.GetRole(pawn);
        if (role?.def.roleEffects == null || work.relevantSkills.NullOrEmpty())
        {
            return 0f;
        }
        foreach (RoleEffect effect in role.def.roleEffects)
        {
            StatDef stat = effect switch
            {
                RoleEffect_PawnStatOffset offset when offset.modifier > 0f => offset.statDef,
                RoleEffect_PawnStatFactor factor when factor.modifier > 1f => factor.statDef,
                _ => null,
            };
            if (stat != null && SkillsOf(stat).Overlaps(work.relevantSkills))
            {
                return Config.DutyLevels;
            }
        }
        return 0f;
    }

    private static HashSet<SkillDef> SkillsOf(StatDef stat)
    {
        statSkills ??= new Dictionary<StatDef, HashSet<SkillDef>>();
        if (!statSkills.TryGetValue(stat, out var skills))
        {
            skills = new HashSet<SkillDef>();
            foreach (SkillNeed need in (stat.skillNeedOffsets ?? new List<SkillNeed>()).Concat(stat.skillNeedFactors ?? new List<SkillNeed>()))
            {
                if (need?.skill != null)
                {
                    skills.Add(need.skill);
                }
            }
            statSkills[stat] = skills;
        }
        return skills;
    }

    internal static WorkTypeDef DutyWork(Pawn pawn)
    {
        return DefDatabase<WorkTypeDef>.AllDefsListForReading.FirstOrDefault(work => !pawn.WorkTypeIsDisabled(work) && Duty(pawn, work) > 0f);
    }

    internal static string Describe(Precept precept)
    {
        return precept == null ? null : $"{precept.def.issue?.LabelCap.Resolve() ?? precept.LabelCap}: {precept.def.LabelCap.Resolve()}";
    }

    internal static string Describe(string why)
    {
        if (why.NullOrEmpty())
        {
            return null;
        }
        PreceptDef def = DefDatabase<PreceptDef>.GetNamedSilentFail(why);
        return def == null ? why : $"{def.issue?.LabelCap.Resolve() ?? def.LabelCap.Resolve()}: {def.LabelCap.Resolve()}";
    }

    [ThreadStatic] internal static bool Observing;

    internal static void Recording(HistoryEvent ev)
    {
        if (Observing)
        {
            recording = null;
            recordingDoer = null;
            return;
        }
        recording = ev.def;
        recordingDoer = ev.args.TryGetArg(HistoryEventArgsNames.Doer, out Pawn doer) ? doer : null;
        if (recordingDoer == null || !recordingDoer.IsColonist)
        {
            return;
        }
        WorkTypeDef work = recordingDoer.CurJob?.workGiverDef?.workType;
        Dictionary<string, int> counts = sightings.TryGetValue(ev.def, out var known) ? known : sightings[ev.def] = new Dictionary<string, int>();
        string key = work?.defName ?? string.Empty;
        counts[key] = counts.GetValueOrDefault(key) + 1;
        if (work == null || counts[key] < Config.SeenMin || counts[key] < Config.SeenShare * counts.Values.Sum())
        {
            return;
        }
        HashSet<(HistoryEventDef, bool)> events = seen.TryGetValue(work, out var listed) ? listed : seen[work] = new HashSet<(HistoryEventDef, bool)>();
        if (events.Count < 16 && events.Add((ev.def, false)))
        {
            fitCache.Clear();
        }
    }

    private static readonly Dictionary<HistoryEventDef, Dictionary<string, int>> sightings = new();

    internal static void Recorded()
    {
        recording = null;
        recordingDoer = null;
    }

    internal static void Gained(Pawn pawn, Thought_Memory thought)
    {
        HistoryEventDef ev = recording;
        Precept precept = thought?.sourcePrecept;
        if (ev == null || precept == null || pawn == null || learned.Count >= Config.LearnCap)
        {
            return;
        }
        if (precept.def.comps?.Any(comp => comp is PreceptComp_SelfTookMemoryThought took && took.eventDef == ev
            || comp is PreceptComp_KnowsMemoryThought knows && knows.eventDef == ev) == true)
        {
            return;
        }
        bool self = pawn == recordingDoer;
        if (!learned.ContainsKey((precept.def, ev, self)))
        {
            learned[(precept.def, ev, self)] = Sustained(thought.def);
            fitCache.Clear();
        }
    }

    internal static Dictionary<string, object> Report(Map map)
    {
        var rows = new List<Dictionary<string, object>>();
        if (map != null && Active)
        {
            foreach (Pawn pawn in ColonyNeeds.ColonistsOf(map))
            {
                foreach (WorkTypeDef work in DefDatabase<WorkTypeDef>.AllDefsListForReading.Where(w => !pawn.WorkTypeIsDisabled(w)))
                {
                    float fit = WorkFit(pawn, work, false, out string why);
                    if (fit != 0f)
                    {
                        rows.Add(new Dictionary<string, object> { ["pawn"] = pawn.LabelShort, ["work"] = work.defName, ["fit"] = Math.Round(fit, 2), ["why"] = why });
                    }
                }
            }
        }
        return new Dictionary<string, object>
        {
            ["active"] = Active,
            ["learned"] = learned.Select(pair => $"{pair.Key.Item1.defName}/{pair.Key.Item2.defName}/{(pair.Key.self ? "self" : "witness")}={pair.Value:0.##}").ToList(),
            ["seen"] = seen.SelectMany(pair => pair.Value.Select(e => $"{pair.Key.defName}:{e.ev.defName}")).ToList(),
            ["fits"] = rows,
        };
    }
}

[HarmonyPatch(typeof(HistoryEventsManager), nameof(HistoryEventsManager.RecordEvent))]
internal static class IdeoValuesRecordHook
{
    private static void Prefix(HistoryEvent historyEvent)
    {
        IdeoValues.Recording(historyEvent);
    }

    private static void Finalizer()
    {
        IdeoValues.Recorded();
    }
}

[HarmonyPatch(typeof(PawnObserver), nameof(PawnObserver.ObserverInterval))]
internal static class IdeoValuesObserverHook
{
    private static void Prefix()
    {
        IdeoValues.Observing = true;
    }

    private static void Finalizer()
    {
        IdeoValues.Observing = false;
    }
}

[HarmonyPatch(typeof(MemoryThoughtHandler), nameof(MemoryThoughtHandler.TryGainMemory), new[] { typeof(Thought_Memory), typeof(Pawn) })]
internal static class IdeoValuesMemoryHook
{
    private static void Postfix(MemoryThoughtHandler __instance, Thought_Memory newThought)
    {
        IdeoValues.Gained(__instance.pawn, newThought);
    }
}
