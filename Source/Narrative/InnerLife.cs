using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using RimWorld;
using Verse;
using WaylithMinds.Colony;
using WaylithMinds.Minds;

namespace WaylithMinds.Narrative;

internal sealed class InnerRule
{
    internal float Base;
    internal float[] Values;
    internal string Target;
    internal float? MoodBelow;
    internal float Passion;
    internal float Opinion;
}

internal sealed class InnerConfig
{
    internal int EveryTicks;
    internal int GoalTicks;
    internal int ModelGraceTicks;
    internal float ActChance;
    internal float Noise;
    internal float MinScore;
    internal int Kept;
    internal float MoodWeight;
    internal float TargetWeight;
    internal float FriendOpinion;
    internal float RivalOpinion;
    internal float BeliefOpinion;
    internal Dictionary<string, InnerRule> Whims;
    internal int Held;
    internal float KeepScore;
    internal float AddScore;
    internal int GoalHoldTicks;
    internal float SocialFavour;
    internal float AvoidFavour;
    internal float WishWeight;
    internal int GrievanceTicks;
    internal float ResolveMood;
    internal int AnswersNeeded;
    internal float AnswerBonus;
    internal int GrievanceImportance;
    internal string GrievanceMemory;
    internal Dictionary<string, InnerRule> Goals;
    internal Dictionary<string, string> BuildTargets;
    internal float DriftCap;
    internal JsonArray DriftRules;
    internal string DriftKey;
    internal List<ValueRule> Drift;

    internal static InnerConfig Parse(JsonObject inner, string[] valueAxes, string path)
    {
        JsonNode Need(JsonNode group, string key) => group?[key] ?? throw new InvalidDataException($"{path}: inner needs {key}");
        float[] Weights(JsonNode node)
        {
            var weights = new float[valueAxes.Length];
            foreach ((string axis, JsonNode value) in node as JsonObject ?? new JsonObject())
            {
                int index = Array.IndexOf(valueAxes, axis);
                weights[index >= 0 ? index : throw new InvalidDataException($"{path}: inner names value {axis}, which values.json does not hold")] = (float)value;
            }
            return weights;
        }
        Dictionary<string, InnerRule> Rules(JsonNode group)
        {
            return (group as JsonObject ?? throw new InvalidDataException($"{path}: inner rules are not an object")).Where(p => p.Value is JsonObject && p.Value["base"] != null)
                .ToDictionary(p => p.Key, p => new InnerRule
                {
                    Base = (float)p.Value["base"],
                    Values = Weights(p.Value["values"]),
                    Target = (string)p.Value["target"],
                    MoodBelow = (float?)p.Value["mood_below"],
                    Passion = (float?)p.Value["passion"] ?? 0f,
                    Opinion = (float?)p.Value["opinion"] ?? 0f,
                });
        }
        JsonNode goals = Need(inner, "goals");
        JsonNode drift = Need(inner, "drift");
        var config = new InnerConfig
        {
            EveryTicks = (int)((float)Need(inner, "every_hours") * GenDate.TicksPerHour),
            GoalTicks = (int)((float)Need(inner, "goal_hours") * GenDate.TicksPerHour),
            ModelGraceTicks = (int)((float)Need(inner, "model_grace_days") * GenDate.TicksPerDay),
            ActChance = (float)Need(inner, "act_chance"),
            Noise = (float)Need(inner, "noise"),
            MinScore = (float)Need(inner, "min_score"),
            Kept = (int)Need(inner, "kept"),
            MoodWeight = (float)Need(inner, "mood_weight"),
            TargetWeight = (float)Need(inner, "target_weight"),
            FriendOpinion = (float)Need(inner, "friend_opinion"),
            RivalOpinion = (float)Need(inner, "rival_opinion"),
            BeliefOpinion = (float)Need(inner, "belief_opinion"),
            Whims = Rules(Need(inner, "whims")),
            Held = (int)Need(goals, "held"),
            KeepScore = (float)Need(goals, "keep_score"),
            AddScore = (float)Need(goals, "add_score"),
            GoalHoldTicks = (int)((float)Need(goals, "hours") * GenDate.TicksPerHour),
            SocialFavour = (float)Need(goals, "social_favour"),
            AvoidFavour = (float)Need(goals, "avoid_favour"),
            WishWeight = (float)Need(goals, "wish_weight"),
            GrievanceTicks = (int)((float)Need(Need(inner, "grievance"), "deadline_days") * GenDate.TicksPerDay),
            ResolveMood = (float)Need(Need(inner, "grievance"), "resolve_mood"),
            AnswersNeeded = (int)Need(Need(inner, "grievance"), "answers"),
            AnswerBonus = (float)Need(Need(inner, "grievance"), "answer_bonus"),
            GrievanceImportance = (int)Need(Need(inner, "grievance"), "importance"),
            GrievanceMemory = (string)Need(Need(inner, "grievance"), "memory"),
            Goals = Rules(goals),
            BuildTargets = (Need(inner, "build_targets") as JsonObject ?? new JsonObject()).ToDictionary(p => p.Key, p => (string)p.Value),
            DriftCap = (float)Need(drift, "cap"),
            DriftRules = Need(drift, "rules") as JsonArray ?? throw new InvalidDataException($"{path}: inner drift rules are not a list"),
        };
        string stray = config.BuildTargets.FirstOrDefault(p => !valueAxes.Contains(p.Key) || !BuildPlanner.WishTargets.Contains(p.Value)).Key;
        if (config.EveryTicks <= 0 || config.GoalTicks <= 0 || config.Kept < 1 || config.Held < 1 || config.DriftCap <= 0f || stray != null
            || !new[] { InnerLife.Work, InnerLife.Build, InnerLife.Social, InnerLife.Avoid }.All(config.Goals.ContainsKey))
        {
            throw new InvalidDataException($"{path}: inner needs hours, kept, held and a drift cap above 0, goal rules for work, build, social and avoid, and build targets keyed by value to wish targets{(stray == null ? "" : $" ({stray})")}");
        }
        return config;
    }

    internal List<ValueRule> DriftFor(string[] axes, string path)
    {
        string key = string.Join(",", axes);
        if (DriftKey == key)
        {
            return Drift;
        }
        var rules = new List<ValueRule>();
        foreach (JsonNode node in DriftRules)
        {
            var shift = new float[axes.Length];
            foreach ((string axis, JsonNode value) in node?["shift"] as JsonObject ?? new JsonObject())
            {
                int index = Array.IndexOf(axes, axis);
                shift[index >= 0 ? index : throw new InvalidDataException($"{path}: drift names axis {axis}, which the posture contract does not hold")] = (float)value;
            }
            rules.Add(new ValueRule { Id = (string)node["id"], Kind = (string)node["kind"], Related = (bool?)node["related"], MinImportance = (int?)node["min_importance"] ?? 0, Shift = shift });
        }
        Drift = rules;
        DriftKey = key;
        return rules;
    }
}

internal static class InnerLife
{
    internal const string Work = "work";
    internal const string Build = "build";
    internal const string Social = "social";
    internal const string Avoid = "avoid";
    internal const string Origin = "inner";
    internal const string WhimDecision = "whim";
    internal const string GoalDecision = "goal";
    internal const string GrievanceDecision = "grievance";
    internal const string GrievanceKind = "grievance";
    internal const string Friend = "friend";
    internal const string Rival = "rival";
    internal const string Crush = "crush";
    internal const string Lover = "lover";
    private const string WhimClock = "inner_whim";
    private const string GoalClock = "inner_goal";

    private static readonly object loadLock = new();
    private static InnerConfig config;

    internal static InnerConfig Config => Volatile.Read(ref config) ?? LoadOnce();

    private static InnerConfig LoadOnce()
    {
        lock (loadLock)
        {
            if (config == null && ValuesConfig.Current != null)
            {
                string path = Path.Combine(MindsMod.RootDir, "Minds", NarrativeConfig.FileName);
                JsonObject inner = (JsonNode.Parse(File.ReadAllText(path)) as JsonObject)?["inner"] as JsonObject ?? throw new InvalidDataException($"{path} has no inner block");
                Volatile.Write(ref config, InnerConfig.Parse(inner, ValuesConfig.Current.Axes, path));
            }
            return config;
        }
    }

    internal static bool ModelVoice(PawnMind mind, int now)
    {
        InnerConfig c = Config;
        return NarrativeComponent.ReflectionsOn && c != null && mind.reflectionTick >= 0 && now - mind.reflectionTick < c.ModelGraceTicks;
    }

    internal static void Maintain(Pawn pawn, PawnMind mind, int now, bool colonist)
    {
        InnerConfig c = Config;
        if (c == null)
        {
            return;
        }
        Drift(pawn, mind, c, now);
        if (colonist)
        {
            Watch(pawn, mind, c, now);
            Think(pawn, mind, c, now);
        }
        if (!ModelVoice(mind, now))
        {
            NarrativeComponent.FoldAtCap(mind);
        }
    }

    private static void Drift(Pawn pawn, PawnMind mind, InnerConfig c, int now)
    {
        string[] axes = PostureContract.Axes;
        if (axes == null)
        {
            return;
        }
        List<ValueRule> rules = c.DriftFor(axes, NarrativeConfig.FileName);
        string key = string.Join(",", axes);
        if (mind.driftAxes != key)
        {
            mind.driftAxes = key;
            mind.drift = new float[axes.Length].ToList();
            mind.driftSeq = 0;
        }
        if (mind.LastSeq <= mind.driftSeq)
        {
            return;
        }
        float[] drift = mind.drift.ToArray();
        var log = new List<(ValueRule rule, MindMemory memory, float[] applied)>();
        mind.driftSeq = ValueMath.Experience(drift, mind.memories, mind.driftSeq, rules, c.DriftCap, memory => Values.Related(pawn, memory), log);
        mind.drift = drift.ToList();
        foreach ((ValueRule rule, MindMemory memory, float[] applied) in log)
        {
            for (int a = 0; a < applied.Length; a++)
            {
                if (applied[a] != 0f)
                {
                    Values.AddShift(mind, new MindShift { tick = now, what = MindShift.Temperament, axis = axes[a], delta = applied[a], rule = rule.Id, memory = memory.text });
                }
            }
            string moved = Values.Moved(axes, applied);
            if (moved != null)
            {
                Chronicle.Add(Chronicle.Values, pawn, "Minds_TemperamentShifted".Translate(pawn.LabelShort, moved).Resolve(), memory.text);
                NarrativeComponent.Count("temperament_shift:" + rule.Id);
            }
        }
    }

    private static void Think(Pawn pawn, PawnMind mind, InnerConfig c, int now)
    {
        Cooldowns clock = ColonyMindComponent.For(pawn.MapHeld)?.cooldowns;
        int id = pawn.thingIDNumber;
        if (clock == null || !pawn.Spawned)
        {
            return;
        }
        bool whimTime = clock.Ready(WhimClock, now, c.EveryTicks, id);
        bool goalTime = clock.Ready(GoalClock, now, c.GoalTicks, id);
        float[] values = whimTime || goalTime ? Values.Of(pawn, mind) : null;
        if (values == null)
        {
            return;
        }
        bool voice = ModelVoice(mind, now);
        Rand.PushState(Gen.HashCombineInt(id, now));
        try
        {
            if (whimTime)
            {
                clock.Mark(WhimClock, now, id);
                List<MindProposal> whims = WhimCandidates(pawn, mind, c, values, now);
                Keep(mind, MindProposal.Whim, whims, c.Kept);
                if (!voice)
                {
                    Act(pawn, mind, c, whims, now);
                }
            }
            if (goalTime)
            {
                clock.Mark(GoalClock, now, id);
                List<MindProposal> goals = GoalCandidates(pawn, mind, c, values);
                Keep(mind, MindProposal.Goal, goals, c.Kept);
                if (!voice)
                {
                    Settle(pawn, mind, c, goals, now);
                }
            }
        }
        finally
        {
            Rand.PopState();
        }
    }

    private static void Keep(PawnMind mind, string what, List<MindProposal> found, int kept)
    {
        mind.proposals.RemoveAll(p => p.what == what);
        mind.proposals.AddRange(found.OrderByDescending(p => p.score).Take(kept));
    }

    internal static List<MindProposal> WhimCandidates(Pawn pawn, PawnMind mind, InnerConfig c, float[] values, int now)
    {
        Whims.Resolve();
        var found = new List<MindProposal>();
        float mood = pawn.needs?.mood?.CurLevelPercentage ?? 0.5f;
        foreach ((string kind, InnerRule rule) in c.Whims)
        {
            WhimDef def = Whims.Get(kind);
            if (def == null || def.Missing != null || mind.whims.OnCooldown(kind, now) || (rule.MoodBelow.HasValue && mood >= rule.MoodBelow.Value))
            {
                continue;
            }
            float valued = ValueMath.Bonus(values, rule.Values, float.MaxValue, out int axis);
            float score = rule.Base + valued + (rule.MoodBelow.HasValue ? (rule.MoodBelow.Value - mood) * c.MoodWeight : 0f);
            var parts = new List<string>();
            ValuePart(parts, values, axis, valued);
            if (rule.MoodBelow.HasValue)
            {
                parts.Add("Minds_InnerMood".Translate(mood.ToStringPercent()).Resolve());
            }
            var proposal = new MindProposal { what = MindProposal.Whim, kind = kind };
            if (rule.Target == Build)
            {
                proposal.target = BuildTarget(c, values);
            }
            else if (rule.Target != null)
            {
                Pawn aggrieved = rule.Target == Friend ? Aggrieved(pawn, now) : null;
                Pawn target = aggrieved ?? Target(pawn, mind, c, rule.Target, out _, kind);
                if (target == null)
                {
                    continue;
                }
                float opinion = Liking(pawn, mind, target);
                if (aggrieved != null)
                {
                    score += c.AnswerBonus * (pawn.relations.DirectRelations.Any(r => r.otherPawn == aggrieved) ? 2f : 1f);
                    parts.Add("Minds_InnerAnswer".Translate(aggrieved.LabelShort).Resolve());
                }
                proposal.target = target.LabelShort;
                proposal.targetId = target.thingIDNumber;
                score += c.TargetWeight * Math.Abs(opinion);
                parts.Add(TargetPart(pawn, mind, target));
                MindGoal goal = GoalOn(mind, rule.Target == Friend ? Social : kind == Avoid ? Avoid : null, target.thingIDNumber, now);
                if (goal != null)
                {
                    score += goal.weight;
                    parts.Add("Minds_InnerGoal".Translate(goal.KindLabel, goal.TargetLabel).Resolve());
                }
            }
            proposal.score = score + Rand.Range(0f, c.Noise);
            proposal.reason = string.Join("; ", parts.Where(p => !p.NullOrEmpty()));
            found.Add(proposal);
        }
        return found;
    }

    private static void Act(Pawn pawn, PawnMind mind, InnerConfig c, List<MindProposal> whims, int now)
    {
        MindProposal best = whims.OrderByDescending(p => p.score).ThenBy(p => p.kind, StringComparer.Ordinal).FirstOrDefault();
        if (best == null || best.score < c.MinScore || mind.whims.pending != null || !Rand.Chance(c.ActChance))
        {
            return;
        }
        WhimDef def = Whims.Get(best.kind);
        bool build = def.Target == Whims.TargetBuild;
        string held = Whims.Schedule(pawn, mind, def, build ? -1 : best.targetId, best.target, build ? best.target : null, best.reason, now);
        if (held != null)
        {
            return;
        }
        NarrativeComponent.Count("inner_whim:" + best.kind);
        DecisionRecord.Write(pawn, WhimDecision, "Minds_DoWhimRule".Translate(Whims.KindLabel(best.kind), best.target ?? "").Resolve().Trim(), best.reason);
    }

    internal static List<MindProposal> GoalCandidates(Pawn pawn, PawnMind mind, InnerConfig c, float[] values)
    {
        var found = new List<MindProposal>();
        MindProposal Goal(string kind, string target, int targetId, float extra, string extraWhy)
        {
            InnerRule rule = c.Goals[kind];
            float valued = ValueMath.Bonus(values, rule.Values, float.MaxValue, out int axis);
            var parts = new List<string>();
            ValuePart(parts, values, axis, valued);
            if (extraWhy != null)
            {
                parts.Add(extraWhy);
            }
            var goal = new MindProposal
            {
                what = MindProposal.Goal, kind = kind, target = target, targetId = targetId, score = rule.Base + valued + extra + Rand.Range(0f, c.Noise),
                reason = string.Join("; ", parts.Where(p => !p.NullOrEmpty())),
            };
            found.Add(goal);
            return goal;
        }
        SkillRecord skill = pawn.skills?.skills.Where(s => !s.TotallyDisabled).OrderByDescending(s => (int)s.passion).ThenByDescending(s => s.Level).ThenBy(s => s.def.defName, StringComparer.Ordinal).FirstOrDefault();
        WorkTypeDef work = skill == null ? null : DefDatabase<WorkTypeDef>.AllDefsListForReading
            .Where(w => w.visible && w.relevantSkills.Contains(skill.def) && !pawn.WorkTypeIsDisabled(w)).OrderBy(w => w.relevantSkills.Count).ThenByDescending(w => w.naturalPriority).FirstOrDefault();
        if (work != null)
        {
            Goal(Work, work.defName, -1, c.Goals[Work].Passion * (int)skill.passion,
                skill.passion == Passion.None ? null : "Minds_InnerPassion".Translate(skill.def.label).Resolve());
        }
        Goal(Build, BuildTarget(c, values), -1, 0f, null);
        Pawn friend = Target(pawn, mind, c, Friend, out float liked);
        if (friend != null)
        {
            Goal(Social, friend.LabelShort, friend.thingIDNumber, c.Goals[Social].Opinion * Math.Abs(liked), TargetPart(pawn, mind, friend));
        }
        Pawn rival = Target(pawn, mind, c, Rival, out float disliked);
        if (rival != null)
        {
            Goal(Avoid, rival.LabelShort, rival.thingIDNumber, c.Goals[Avoid].Opinion * Math.Abs(disliked), TargetPart(pawn, mind, rival));
        }
        return found;
    }

    private static void Settle(Pawn pawn, PawnMind mind, InnerConfig c, List<MindProposal> goals, int now)
    {
        mind.goals.RemoveAll(g => !g.Active(now));
        foreach (MindGoal goal in mind.goals.Where(g => g.origin == Origin).ToList())
        {
            MindProposal match = goals.FirstOrDefault(p => p.kind == goal.kind && p.target == goal.target);
            if (match != null && match.score >= c.KeepScore)
            {
                goal.weight = Math.Clamp(match.score, 0f, 1f);
                goal.expires = now + c.GoalHoldTicks;
                continue;
            }
            mind.goals.Remove(goal);
            NarrativeComponent.Count("inner_goal_dropped:" + goal.kind);
            DecisionRecord.Write(pawn, GoalDecision, "Minds_DoGoalDrop".Translate(goal.KindLabel, goal.TargetLabel).Resolve(), match?.reason ?? "Minds_InnerGoalGone".Translate().Resolve());
        }
        foreach (MindProposal proposal in goals.OrderByDescending(p => p.score).ThenBy(p => p.kind, StringComparer.Ordinal))
        {
            bool none = !mind.goals.Any(g => g.Active(now));
            if (mind.goals.Count(g => g.Active(now) && Capped(g)) >= c.Held && !none)
            {
                break;
            }
            if (mind.goals.Any(g => g.kind == proposal.kind && g.target == proposal.target) || (proposal.score < c.AddScore && !none))
            {
                continue;
            }
            Adopt(pawn, mind, proposal, c.GoalHoldTicks, now, Origin);
        }
    }

    internal static MindGoal Adopt(Pawn pawn, PawnMind mind, MindProposal proposal, int hold, int now, string origin)
    {
        MindMemory cause = proposal.targetId >= 0 ? mind.memories.LastOrDefault(m => m.other == proposal.targetId) : null;
        var goal = new MindGoal
        {
            kind = proposal.kind, target = proposal.target, targetId = proposal.targetId, weight = Math.Clamp(proposal.score, 0.05f, 1f), expires = now + hold,
            source = cause?.text ?? proposal.reason, origin = origin,
        };
        mind.goals.Add(goal);
        NarrativeComponent.Count("inner_goal:" + goal.kind);
        Chronicle.Add(Chronicle.Goal, pawn, "Minds_ChronicleGoal".Translate(goal.KindLabel, goal.TargetLabel, goal.weight.ToString("0.00", CultureInfo.InvariantCulture)).Resolve(), goal.source);
        DecisionRecord.Write(pawn, GoalDecision, "Minds_DoGoalAdopt".Translate(goal.KindLabel, goal.TargetLabel).Resolve(), proposal.reason);
        return goal;
    }

    private static void ValuePart(List<string> parts, float[] values, int axis, float valued)
    {
        if (axis < 0 || Math.Abs(valued) < 0.01f)
        {
            return;
        }
        string label = Values.Label(ValuesConfig.Current.Axes[axis]);
        parts.Add((valued > 0f ? "Minds_InnerValue" : "Minds_InnerValueLow").Translate(label, Values.Signed(values[axis])).Resolve());
    }

    private static string TargetPart(Pawn pawn, PawnMind mind, Pawn target)
    {
        Beliefs.Regard(mind, target.thingIDNumber, Beliefs.Social, out MindBelief belief);
        string opinion = "Minds_InnerOpinion".Translate(target.LabelShort, (pawn.relations?.OpinionOf(target) ?? 0).ToStringWithSign()).Resolve();
        return belief == null ? opinion : opinion + ", " + Beliefs.Why(pawn, belief);
    }

    internal static string BuildTarget(InnerConfig c, float[] values)
    {
        string[] axes = ValuesConfig.Current.Axes;
        return c.BuildTargets.OrderByDescending(p => values[Array.IndexOf(axes, p.Key)]).ThenBy(p => p.Key, StringComparer.Ordinal).First().Value;
    }

    internal static string Grieve(Pawn pawn, PawnMind mind, MindWhim whim, int now)
    {
        InnerConfig c = Config;
        if (c == null || pawn.MapHeld == null)
        {
            return "no inner life";
        }
        if (mind.grievance?.state == MindGrievance.Open)
        {
            return "a grievance is already open";
        }
        var thoughts = new List<Thought>();
        pawn.needs?.mood?.thoughts?.GetAllMoodThoughts(thoughts);
        Thought worst = thoughts.Where(t => t.MoodOffset() < 0f).OrderBy(t => t.MoodOffset()).ThenBy(t => t.def.defName, StringComparer.Ordinal).FirstOrDefault();
        float mood = pawn.needs?.mood?.CurLevelPercentage ?? 0.5f;
        string cause = worst == null ? "Minds_GrievanceMood".Translate(mood.ToStringPercent()).Resolve() : "Minds_GrievanceThought".Translate(worst.LabelCap, worst.MoodOffset().ToString("0")).Resolve();
        int days = Math.Max(1, c.GrievanceTicks / GenDate.TicksPerDay);
        mind.grievance = new MindGrievance { raised = now, deadline = now + c.GrievanceTicks, cause = cause, reason = whim.reason };
        string phrase = "Minds_DoGrievance".Translate(days, cause).Resolve();
        DecisionRecord.Write(pawn, GrievanceDecision, phrase, whim.reason.NullOrEmpty() ? cause : whim.reason);
        Speech.Speak(pawn, "Minds_GrievanceSay".Translate(days, cause).Resolve());
        string heard = c.GrievanceMemory.Replace("{subject}", pawn.LabelShort).Replace("{days}", days.ToString(CultureInfo.InvariantCulture)).Replace("{cause}", cause);
        foreach (Pawn other in ColonyNeeds.ColonistsOf(pawn.MapHeld).Where(o => o != pawn).OrderBy(o => o.thingIDNumber))
        {
            NarrativeComponent.Remember(other, GrievanceKind, heard, c.GrievanceImportance, pawn);
        }
        NarrativeComponent.Count("grievance_raised");
        return null;
    }

    private static void Watch(Pawn pawn, PawnMind mind, InnerConfig c, int now)
    {
        MindGrievance grievance = mind.grievance;
        if (grievance?.state != MindGrievance.Open)
        {
            return;
        }
        float mood = pawn.needs?.mood?.CurLevelPercentage ?? 0f;
        if (mood >= c.ResolveMood || grievance.answers >= c.AnswersNeeded)
        {
            grievance.state = MindGrievance.Settled;
            grievance.closed = now;
            string why = grievance.answers >= c.AnswersNeeded
                ? "Minds_GrievanceAnswered".Translate(string.Join(", ", grievance.answeredBy)).Resolve()
                : "Minds_GrievanceMood".Translate(mood.ToStringPercent()).Resolve();
            DecisionRecord.Write(pawn, GrievanceDecision, "Minds_DoGrievanceSettle".Translate(grievance.cause).Resolve(), why);
            NarrativeComponent.Remember(pawn, GrievanceKind, "Minds_GrievanceSettledMemory".Translate(why).Resolve(), c.GrievanceImportance, null);
            NarrativeComponent.Count("grievance_settled");
        }
        else if (now >= grievance.deadline)
        {
            grievance.state = MindGrievance.Lapsed;
            grievance.closed = now;
            Chronicle.Add(Chronicle.Decision, pawn, "Minds_GrievanceLapsed".Translate(pawn.LabelShort, grievance.cause).Resolve(), grievance.reason);
            NarrativeComponent.Count("grievance_lapsed");
            Society.Departures.Lapsed(pawn, grievance);
        }
    }

    internal static Pawn Aggrieved(Pawn pawn, int now)
    {
        NarrativeComponent component = NarrativeComponent.Instance;
        if (component == null || pawn.MapHeld == null || pawn.relations == null)
        {
            return null;
        }
        PawnMind mine = component.MindOf(pawn.thingIDNumber);
        return ColonyNeeds.ColonistsOf(pawn.MapHeld).Where(o => o != pawn && pawn.relations.OpinionOf(o) >= 0 && (mine == null || GoalOn(mine, Avoid, o.thingIDNumber, now) == null)
            && component.MindOf(o.thingIDNumber)?.grievance is { state: MindGrievance.Open } g
            && now < g.deadline && !g.answeredBy.Contains(pawn.LabelShort)).OrderBy(o => o.thingIDNumber).FirstOrDefault();
    }

    internal static void Answered(Pawn pawn, Pawn target, int now)
    {
        PawnMind theirs = target == null ? null : NarrativeComponent.Instance?.MindOf(target.thingIDNumber);
        MindGrievance grievance = theirs?.grievance;
        if (grievance?.state != MindGrievance.Open || grievance.answeredBy.Contains(pawn.LabelShort))
        {
            return;
        }
        grievance.answers++;
        grievance.answeredBy.Add(pawn.LabelShort);
        NarrativeComponent.Remember(target, GrievanceKind, "Minds_GrievanceHeardMemory".Translate(pawn.LabelShort).Resolve(), Config?.GrievanceImportance ?? 5, pawn);
        DecisionRecord.Write(pawn, GrievanceDecision, "Minds_DoGrievanceAnswer".Translate(target.LabelShort).Resolve(), grievance.cause);
        NarrativeComponent.Count("grievance_answered");
    }

    internal static bool Capped(MindGoal goal) => goal.origin is Origin or IntentApplier.OriginWish;

    internal static MindGoal GoalOn(PawnMind mind, string kind, int other, int now)
    {
        return mind.goals.FirstOrDefault(g => g.kind == kind && g.targetId == other && g.Active(now));
    }

    internal static float Favour(PawnMind mind, int other, int now)
    {
        InnerConfig c = Config;
        if (c == null)
        {
            return 0f;
        }
        return (GoalOn(mind, Social, other, now)?.weight ?? 0f) * c.SocialFavour - (GoalOn(mind, Avoid, other, now)?.weight ?? 0f) * c.AvoidFavour;
    }

    internal static float Liking(Pawn pawn, PawnMind mind, Pawn other)
    {
        return (pawn.relations?.OpinionOf(other) ?? 0) + Config.BeliefOpinion * Beliefs.Regard(mind, other.thingIDNumber, Beliefs.Social, out _);
    }

    internal static Pawn Target(Pawn pawn, PawnMind mind, InnerConfig c, string kind, out float opinion, string whim = null)
    {
        opinion = 0f;
        Map map = pawn.MapHeld;
        if (map == null || pawn.relations == null || pawn.Faction == null)
        {
            return null;
        }
        List<Pawn> others = map.mapPawns.SpawnedPawnsInFaction(pawn.Faction).Where(o => o != pawn && !o.Dead && o.RaceProps.Humanlike).OrderBy(o => o.thingIDNumber).ToList();
        int now = Find.TickManager.TicksGame;
        bool approach = whim != null && whim != Avoid;
        if (approach)
        {
            others.RemoveAll(o => GoalOn(mind, Avoid, o.thingIDNumber, now) != null);
        }
        string goalKind = kind == Friend ? Social : kind == Rival && !approach ? Avoid : null;
        Pawn found = goalKind == null ? null : others.Where(o => GoalOn(mind, goalKind, o.thingIDNumber, now) != null).OrderByDescending(o => GoalOn(mind, goalKind, o.thingIDNumber, now).weight).FirstOrDefault();
        found ??= kind switch
        {
            Friend => others.Where(o => Liking(pawn, mind, o) >= c.FriendOpinion).OrderByDescending(o => Liking(pawn, mind, o)).FirstOrDefault(),
            Rival => others.Where(o => Liking(pawn, mind, o) <= c.RivalOpinion).OrderBy(o => Liking(pawn, mind, o)).FirstOrDefault(),
            Crush => others.Where(o => Liking(pawn, mind, o) >= c.FriendOpinion && !pawn.relations.DirectRelationExists(PawnRelationDefOf.Lover, o)
                && RelationsUtility.RomanceEligiblePair(pawn, o, false).Accepted).OrderByDescending(o => Liking(pawn, mind, o)).FirstOrDefault(),
            Lover => others.FirstOrDefault(o => pawn.relations.DirectRelationExists(PawnRelationDefOf.Lover, o)),
            _ => null,
        };
        opinion = found == null ? 0f : Liking(pawn, mind, found);
        return found;
    }
}
