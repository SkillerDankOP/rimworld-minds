using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using RimWorld;
using Verse;
using Verse.AI;
using WaylithMinds.Minds;

namespace WaylithMinds.Colony;

internal sealed class CalmOption
{
    internal Pawn Calmer;
    internal Pawn Target;
    internal WorkGiverDef Giver;
    internal Job Job;
    internal double[] Features;
}

internal sealed class CalmAttempt
{
    internal Map Map;
    internal Pawn Calmer;
    internal Pawn Target;
    internal string Job;
    internal string Giver;
    internal string Basis;
    internal double[] Features;
    internal int Issued;
    internal int Ended = -1;
    internal bool Started;
    internal float Taken;
    internal bool Attacked;
    internal string State;
    internal int Since;
}

internal sealed class CalmHead
{
    public double[] Weights { get; set; }
    public double Bias { get; set; }
}

internal sealed class CalmEstimate
{
    public int Samples { get; set; }
    public double[] Mean { get; set; }
    public double[] Std { get; set; }
    public Dictionary<string, CalmHead> Heads { get; set; }
}

internal sealed class CrisisCurve
{
    public Dictionary<string, Dictionary<string, double[]>> Actions { get; set; }
    public Dictionary<string, float> Margins { get; set; }
}

internal sealed class CrisisOutcomes
{
    public string Format { get; set; }
    public int MinimumSamples { get; set; }
    public Dictionary<string, CrisisCurve> Contexts { get; set; }
    public Dictionary<string, CalmEstimate> Calm { get; set; }
    public double[][] Revenge { get; set; }
    public StarvationOutcome Starvation { get; set; }
}

internal sealed class StarvationOutcome
{
    public int ColonistDays { get; set; }
    public int Deaths { get; set; }
    public double Rate { get; set; }
}

internal static class Calming
{
    internal const string Calm = "calm";
    internal const string Wait = "wait";
    internal static readonly string[] FeatureNames = { "negotiation", "social_impact", "opinion", "social_skill", "aggro" };
    internal static readonly string[] HeadNames = { "success", "downed", "attacked" };
    private const int ResolveTicks = 2500;
    private const int StartTicks = 2500;
    private static List<WorkGiverDef> givers;
    private static readonly HashSet<WorkGiverDef> failed = new();
    private static readonly Dictionary<int, (int tick, List<CalmOption> options)> offered = new();
    private static readonly List<CalmAttempt> pending = new();
    private static readonly List<Dictionary<string, object>> closed = new();
    private static CrisisOutcomes outcomes;
    private static bool loaded;

    static Calming()
    {
        GameReset.Register(() =>
        {
            offered.Clear();
            pending.Clear();
            closed.Clear();
            choices.Clear();
        });
    }

    internal static CrisisOutcomes Outcomes
    {
        get
        {
            if (loaded) return outcomes;
            loaded = true;
            string path = Path.Combine(MindsMod.RootDir, "Minds", "crisis_outcomes.json");
            try
            {
                if (File.Exists(path)) outcomes = Validated(JsonSerializer.Deserialize<CrisisOutcomes>(File.ReadAllText(path), ColonyDecisionContract.Json));
            }
            catch (Exception error) when (error is IOException or JsonException or InvalidDataException)
            {
                outcomes = null;
                Log.Warning($"{MindsMod.Tag} crisis outcomes rejected; breaks use the margins: {error.Message}");
            }
            return outcomes;
        }
    }

    internal static CrisisOutcomes Validated(CrisisOutcomes file)
    {
        if (file?.Format != "minds-crisis-outcomes-v1" || file.MinimumSamples <= 0) throw new InvalidDataException("crisis outcomes format");
        foreach (CrisisCurve curve in file.Contexts?.Values ?? Enumerable.Empty<CrisisCurve>())
            if (curve?.Actions == null || curve.Actions.Values.Any(heads => heads == null || heads.Values.Any(c => c?.Length != 3 || c.Any(v => !double.IsFinite(v))))
                || curve.Margins != null && curve.Margins.Any(m => m.Key is not ("free" or "caught") || !(m.Value > 0)))
                throw new InvalidDataException("crisis outcome curves");
        foreach (CalmEstimate e in file.Calm?.Values ?? Enumerable.Empty<CalmEstimate>())
            if (e == null || e.Mean?.Length != FeatureNames.Length || e.Std?.Length != FeatureNames.Length || e.Std.Any(s => !(s > 0)) || e.Heads == null
                || !HeadNames.All(e.Heads.ContainsKey) || e.Heads.Values.Any(h => h?.Weights?.Length != FeatureNames.Length || !h.Weights.All(double.IsFinite) || !double.IsFinite(h.Bias)))
                throw new InvalidDataException("calm estimates");
        if (file.Revenge != null && file.Revenge.Any(row => row?.Length != 3 || !row.All(double.IsFinite) || row.Skip(1).Any(v => v < 0 || v > 1))) throw new InvalidDataException("revenge loss table");
        if (file.Starvation is { } s && (s.ColonistDays < file.MinimumSamples || s.Deaths < 0 || !(s.Rate >= 0 && s.Rate <= 1))) throw new InvalidDataException("starvation outcome");
        return file;
    }

    private static List<WorkGiverDef> Givers => givers ??= DefDatabase<WorkGiverDef>.AllDefsListForReading
        .Where(d => d.workType != null && d.Worker is WorkGiver_Scanner scanner && scanner.PotentialWorkThingRequest.group == ThingRequestGroup.Pawn)
        .OrderBy(d => d.defName, StringComparer.Ordinal).ToList();

    internal static List<CalmOption> Options(Pawn target)
    {
        int now = Find.TickManager.TicksGame;
        if (offered.TryGetValue(target.thingIDNumber, out (int tick, List<CalmOption> options) known) && now >= known.tick && now - known.tick < PlannerWeights.Crisis.SubdueRecheckTicks)
            return known.options;
        var options = new List<CalmOption>();
        foreach (Pawn calmer in target.Map.mapPawns.FreeColonistsSpawned.Where(p => p != target && Able(p, target)).ToList())
        {
            foreach (WorkGiverDef def in Givers)
            {
                if (failed.Contains(def) || calmer.WorkTypeIsDisabled(def.workType) || def.Worker.MissingRequiredCapacity(calmer) != null) continue;
                Job job;
                try
                {
                    var scanner = (WorkGiver_Scanner)def.Worker;
                    job = scanner.HasJobOnThing(calmer, target, false) ? scanner.JobOnThing(calmer, target, false) : null;
                }
                catch (Exception error)
                {
                    failed.Add(def);
                    Log.Warning($"{MindsMod.Tag} work giver {def.defName} threw on a pawn in a mental state and is no longer offered: {error.Message}");
                    continue;
                }
                if (job == null || job.targetA.Thing != target || job.def == JobDefOf.AttackMelee || job.def == JobDefOf.AttackStatic) continue;
                options.Add(new CalmOption { Calmer = calmer, Target = target, Giver = def, Job = job, Features = Features(calmer, target) });
            }
        }
        offered[target.thingIDNumber] = (now, options);
        return options;
    }

    private static readonly Dictionary<(int, string, int), (CalmOption option, string basis, float propensity)> choices = new();

    internal static List<Pawn> Quiet(Map map) => map.mapPawns.FreeColonistsSpawned.Where(p => p.InMentalState && !p.InAggroMentalState && !p.Downed).ToList();

    internal static (CalmOption option, string basis) Choice(Pawn target)
    {
        int now = Find.TickManager.TicksGame;
        var key = (target.thingIDNumber, target.MentalStateDef.defName, now - target.MentalState.Age);
        if (choices.TryGetValue(key, out (CalmOption option, string basis, float propensity) known))
            return known.option != null && known.option.Calmer.Spawned && !known.option.Calmer.Downed ? (known.option, known.basis) : (null, known.basis);
        if (choices.Count > 512) choices.Clear();
        List<CalmOption> options = Options(target);
        if (options.Count == 0) return (null, null);
        CalmOption best = null;
        double utility = WaitUtility(target);
        foreach (CalmOption option in options)
        {
            Dictionary<string, double> p = Estimate(option);
            double u = p == null ? double.NegativeInfinity : Utility(p);
            if (u > utility) (best, utility) = (option, u);
        }
        string basis = Engagement.Margins;
        if (Engagement.Ready && Engagement.Mode == Engagement.Explore)
        {
            var roll = new Random(Gen.HashCombineInt(target.thingIDNumber, key.Item3));
            basis = Engagement.Explore;
            best = roll.NextDouble() < 0.5 ? options.OrderBy(o => o.Calmer.thingIDNumber).ThenBy(o => o.Giver.defName, StringComparer.Ordinal).ElementAt(roll.Next(options.Count)) : null;
        }
        if (best == null && basis == Engagement.Explore) Waited(target, basis);
        choices[key] = (best, basis, 0.5f);
        return (best, basis);
    }

    internal static Job Fresh(CalmOption option)
    {
        try
        {
            var scanner = (WorkGiver_Scanner)option.Giver.Worker;
            return scanner.HasJobOnThing(option.Calmer, option.Target, false) ? scanner.JobOnThing(option.Calmer, option.Target, false) : null;
        }
        catch (Exception error)
        {
            failed.Add(option.Giver);
            Log.Warning($"{MindsMod.Tag} work giver {option.Giver.defName} threw on a pawn in a mental state and is no longer offered: {error.Message}");
            return null;
        }
    }

    private static bool Able(Pawn pawn, Pawn target) => !pawn.Downed && !pawn.Drafted && !pawn.InMentalState && pawn.jobs != null
        && !PawnUtility.PlayerForcedJobNowOrSoon(pawn) && pawn.CanReach(target, PathEndMode.Touch, Danger.Deadly);

    private static double[] Features(Pawn calmer, Pawn target) => new double[]
    {
        calmer.GetStatValue(StatDefOf.NegotiationAbility),
        calmer.GetStatValue(StatDefOf.SocialImpact),
        target.relations?.OpinionOf(calmer) ?? 0,
        calmer.skills?.GetSkill(SkillDefOf.Social)?.Level ?? 0,
        target.InAggroMentalState ? 1 : 0,
    };

    internal static Dictionary<string, double> Estimate(CalmOption option) => Estimate(option.Job.def.defName, option.Features);

    internal static double WaitUtility(Pawn target)
    {
        Dictionary<string, double> wait = Estimate(Wait, new double[FeatureNames.Length]);
        return wait == null ? 0 : Utility(wait);
    }

    private static Dictionary<string, double> Estimate(string job, double[] features)
    {
        CrisisOutcomes file = Outcomes;
        if (file?.Calm == null || !file.Calm.TryGetValue(job, out CalmEstimate e) || e.Samples < file.MinimumSamples) return null;
        return HeadNames.ToDictionary(h => h, h =>
        {
            double z = e.Heads[h].Bias;
            for (int i = 0; i < FeatureNames.Length; i++) z += e.Heads[h].Weights[i] * (features[i] - e.Mean[i]) / e.Std[i];
            return 1 / (1 + Math.Exp(-z));
        });
    }

    internal static double Utility(Dictionary<string, double> p)
    {
        Dictionary<string, float> u = Engagement.Contract?.Utility;
        if (u == null) return double.NegativeInfinity;
        return u.GetValueOrDefault("success") * p["success"] + u.GetValueOrDefault("downed") * p["downed"];
    }

    internal static void Issued(CalmOption option, string basis)
    {
        if (pending.Any(a => a.Calmer == option.Calmer && a.Target == option.Target && a.Ended < 0)) return;
        int now = Find.TickManager.TicksGame;
        pending.Add(new CalmAttempt
        {
            Map = option.Target.Map, Calmer = option.Calmer, Target = option.Target, Job = option.Job.def.defName, Giver = option.Giver.defName, Basis = basis,
            Features = option.Features, Issued = now, Taken = CombatState.For(option.Target.Map)?.Track(option.Calmer).Taken ?? 0f,
            State = option.Target.MentalStateDef?.defName, Since = now - (option.Target.MentalState?.Age ?? 0),
        });
    }

    private static void Waited(Pawn target, string basis)
    {
        int now = Find.TickManager.TicksGame;
        pending.Add(new CalmAttempt
        {
            Map = target.Map, Target = target, Job = Wait, Giver = Wait, Basis = basis, Features = new double[FeatureNames.Length], Issued = now,
            State = target.MentalStateDef?.defName, Since = now - (target.MentalState?.Age ?? 0),
        });
    }

    internal static void Track(Map map, int now)
    {
        foreach (CalmAttempt attempt in pending.Where(a => a.Map == map).ToList())
        {
            bool doing = attempt.Calmer != null && attempt.Calmer.Spawned && attempt.Calmer.CurJobDef?.defName == attempt.Job && attempt.Calmer.CurJob.targetA.Thing == attempt.Target;
            attempt.Started |= doing || attempt.Calmer == null;
            attempt.Attacked |= attempt.Calmer != null && attempt.Target.Spawned && attempt.Target.CurJob?.targetA.Thing == attempt.Calmer
                && attempt.Target.CurJobDef is { } def && (def == JobDefOf.AttackMelee || def == JobDefOf.AttackStatic);
            if (attempt.Ended < 0 && !doing && (attempt.Started && attempt.Calmer != null || now - attempt.Issued >= StartTicks)) attempt.Ended = now;
            if (attempt.Ended >= 0 && now - attempt.Ended >= ResolveTicks || attempt.Target.Dead || !attempt.Target.Spawned) Close(attempt, now);
        }
    }

    private static void Close(CalmAttempt attempt, int now)
    {
        pending.Remove(attempt);
        float taken = attempt.Calmer == null ? 0f : (CombatState.For(attempt.Map)?.Track(attempt.Calmer).Taken ?? 0f) - attempt.Taken;
        MentalState state = attempt.Target.MentalState;
        bool same = state != null && state.def.defName == attempt.State && Math.Abs(now - state.Age - attempt.Since) <= 120;
        bool calmed = !attempt.Target.Dead && !attempt.Target.Downed && !attempt.Target.InAggroMentalState && !same;
        var record = new Dictionary<string, object>
        {
            ["context"] = Calm,
            ["map"] = attempt.Map.uniqueID,
            ["tick"] = attempt.Issued,
            ["ticks"] = now - attempt.Issued,
            ["job"] = attempt.Job,
            ["giver"] = attempt.Giver,
            ["basis"] = attempt.Basis,
            ["started"] = attempt.Started,
            ["target_kind"] = attempt.Target.kindDef.defName,
            ["state"] = attempt.State,
            ["features"] = Enumerable.Range(0, FeatureNames.Length).ToDictionary(i => FeatureNames[i], i => attempt.Features[i]),
            ["labels"] = new Dictionary<string, object>
            {
                ["success"] = attempt.Started && calmed, ["downed"] = attempt.Calmer != null && (attempt.Calmer.Dead || attempt.Calmer.Downed),
                ["attacked"] = attempt.Attacked || taken > 0f, ["target_harmed"] = attempt.Target.Dead || attempt.Target.Downed,
            },
            ["damage_taken"] = Math.Round(Math.Max(0f, taken), 4),
        };
        if (closed.Count >= (Engagement.Contract?.LogLimit ?? 4096)) closed.RemoveAt(0);
        closed.Add(record);
        Telemetry.RecordEngagement(attempt.Map.uniqueID, record);
    }

    internal static void Finish(Map map, int now)
    {
        foreach (CalmAttempt attempt in pending.Where(a => a.Map == map).ToList()) Close(attempt, now);
    }

    internal static List<Dictionary<string, object>> Drain()
    {
        List<Dictionary<string, object>> result = closed.ToList();
        closed.Clear();
        return result;
    }
}
