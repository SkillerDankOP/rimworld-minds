using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;
using WaylithMinds.Narrative;

namespace WaylithMinds.Colony;

internal sealed class MoodRemedy
{
    internal NeedDef Need;
    internal TimeAssignmentDef Assignment;
    internal float Relief;
    internal List<ThoughtDef> Causes;
    internal Job Job;
    internal JobTag Tag;

    internal string Key => Assignment == null ? Need.defName : Need.defName + MoodCauses.HourMark + Assignment.defName;
}

internal static class MoodCauses
{
    internal const string SatisfyNeed = "satisfy_need";
    internal const char HourMark = '@';
    private const int MaxNodes = 4096;
    private static readonly Dictionary<ThinkTreeDef, List<ThinkNode>> givers = new();
    private static readonly Dictionary<Type, bool> settable = new();
    private static readonly List<Thought> scratch = new();
    private static readonly Dictionary<NeedDef, HashSet<ThoughtDef>> sensitive = new();
    private static readonly HashSet<int> surveyed = new();
    private static List<ThoughtDef> situational;

    internal static List<MoodRemedy> Remedies(Pawn pawn)
    {
        var remedies = new List<MoodRemedy>();
        ThoughtHandler handler = pawn.needs?.mood?.thoughts;
        if (handler == null || pawn.thinker == null) return remedies;
        Survey(pawn);
        List<Thought> thoughts = Groups(handler);
        var offsets = thoughts.ToDictionary(t => t, handler.MoodOffsetOfGroup);
        foreach (Need need in Probeable(pawn))
        {
            Dictionary<ThoughtDef, float> changed = Changed(pawn, need, thoughts, offsets);
            float relief = changed.Values.Sum();
            if (!(relief > 0f)) continue;
            List<ThoughtDef> causes = changed.OrderBy(c => c.Value < 0f ? 1 : 0).ThenBy(c => Current(c.Key, thoughts, offsets)).Select(c => c.Key).ToList();
            (Job job, JobTag tag) = Giver(pawn, need);
            TimeAssignmentDef assignment = null;
            if (job == null) (job, tag, assignment) = Hour(pawn, need);
            if (job != null && !Serving(pawn, job)) remedies.Add(new MoodRemedy { Need = need.def, Assignment = assignment, Relief = relief, Job = job, Tag = tag, Causes = causes });
        }
        return remedies;
    }

    private static bool Serving(Pawn pawn, Job job) => pawn.CurJobDef == job.def || pawn.jobs?.jobQueue?.Any(q => q.job?.def == job.def) == true;

    internal static NeedDef NeedOf(string key) => DefDatabase<NeedDef>.GetNamedSilentFail(key?.Split(HourMark)[0]);

    internal static string Label(string key) => NeedOf(key)?.label ?? key;

    internal static bool Commit(Pawn pawn, MoodRemedy remedy)
    {
        if (remedy.Assignment == null) return true;
        PawnMind mind = NarrativeComponent.Instance?.MindOf(pawn, true);
        return mind != null && SchedulePlanner.Lend(pawn, mind, GenLocalDate.HourOfDay(pawn), remedy.Assignment);
    }

    private static float Current(ThoughtDef def, List<Thought> thoughts, Dictionary<Thought, float> offsets)
    {
        Thought thought = thoughts.FirstOrDefault(t => t.def == def);
        return thought == null ? 0f : offsets[thought];
    }

    private static List<Thought> Groups(ThoughtHandler handler)
    {
        scratch.Clear();
        handler.GetDistinctMoodThoughtGroups(scratch);
        var groups = scratch.ToList();
        scratch.Clear();
        return groups;
    }

    private static IEnumerable<Need> Settable(Pawn pawn)
    {
        foreach (Need need in pawn.needs?.AllNeeds ?? new List<Need>())
        {
            if (need is Need_Mood) continue;
            Type type = need.GetType();
            if (!settable.TryGetValue(type, out bool plain))
            {
                try { plain = type.GetProperty(nameof(Need.CurLevel))?.GetSetMethod()?.DeclaringType == typeof(Need); }
                catch (System.Reflection.AmbiguousMatchException) { plain = false; }
                settable[type] = plain;
            }
            if (plain) yield return need;
        }
    }

    private static IEnumerable<Need> Probeable(Pawn pawn) => Settable(pawn).Where(need => need.CurLevel < need.MaxLevel);

    private static void Survey(Pawn pawn)
    {
        if (!surveyed.Add(pawn.thingIDNumber)) return;
        situational ??= DefDatabase<ThoughtDef>.AllDefsListForReading
            .Where(d => d.IsSituational && !d.IsSocial && !d.stages.NullOrEmpty()).ToList();
        foreach (Need need in Settable(pawn).ToList())
        {
            if (!sensitive.TryGetValue(need.def, out HashSet<ThoughtDef> found)) sensitive[need.def] = found = new HashSet<ThoughtDef>();
            List<ThoughtDef> open = situational.Where(d => !found.Contains(d)).ToList();
            List<ThoughtState> low = Probe(need, 0f, () => open.Select(d => State(d, pawn)).ToList());
            List<ThoughtState> high = Probe(need, need.MaxLevel, () => open.Select(d => State(d, pawn)).ToList());
            if (low == null || high == null) continue;
            for (int i = 0; i < open.Count; i++)
            {
                if (low[i].Active != high[i].Active || low[i].Active && low[i].StageIndex != high[i].StageIndex) found.Add(open[i]);
            }
        }
    }

    private static ThoughtState State(ThoughtDef def, Pawn pawn)
    {
        try { return def.Worker.CurrentState(pawn); }
        catch (Exception) { return ThoughtState.Inactive; }
    }

    private static Dictionary<ThoughtDef, float> Changed(Pawn pawn, Need need, List<Thought> thoughts, Dictionary<Thought, float> offsets)
    {
        var changed = new Dictionary<ThoughtDef, float>();
        var probed = thoughts.Where(t => t is Thought_Situational && t is not ISocialThought && t.def.workerClass != null).ToList();
        var present = thoughts.Select(t => t.def).ToHashSet();
        List<ThoughtDef> gained = sensitive.TryGetValue(need.def, out HashSet<ThoughtDef> found) ? found.Where(d => !present.Contains(d)).ToList() : new List<ThoughtDef>();
        if (probed.Count == 0 && gained.Count == 0) return changed;
        var states = Probe(need, need.MaxLevel, () => probed.Select(t => State(t.def, pawn)).Concat(gained.Select(d => State(d, pawn))).ToList());
        if (states == null) return changed;
        for (int i = 0; i < probed.Count; i++)
        {
            Thought thought = probed[i];
            if (states[i].Active && states[i].StageIndex == thought.CurStageIndex) continue;
            float after = Offset(thought, states[i], offsets[thought]);
            if (float.IsFinite(after) && after != offsets[thought]) changed[thought.def] = after - offsets[thought];
        }
        for (int i = 0; i < gained.Count; i++)
        {
            ThoughtState state = states[probed.Count + i];
            if (!state.Active) continue;
            ThoughtDef def = gained[i];
            float after = (def.stages[Math.Clamp(state.StageIndex, 0, def.stages.Count - 1)]?.baseMoodEffect ?? 0f) * Multiplier(def, pawn);
            if (float.IsFinite(after) && after != 0f) changed[def] = after;
        }
        return changed;
    }

    private static float Multiplier(ThoughtDef def, Pawn pawn)
    {
        try { return def.Worker.MoodMultiplier(pawn); }
        catch (Exception) { return 1f; }
    }

    private static float Offset(Thought thought, ThoughtState state, float current)
    {
        if (!state.Active || thought.def.stages.NullOrEmpty()) return 0f;
        ThoughtStage then = thought.def.stages[Math.Clamp(state.StageIndex, 0, thought.def.stages.Count - 1)];
        ThoughtStage now = thought.CurStageIndex >= 0 && thought.CurStageIndex < thought.def.stages.Count ? thought.def.stages[thought.CurStageIndex] : null;
        float target = then?.baseMoodEffect ?? 0f;
        return now != null && now.baseMoodEffect != 0f ? current * target / now.baseMoodEffect : target;
    }

    private static (Job job, JobTag tag) Giver(Pawn pawn, Need need)
    {
        foreach (ThinkNode node in Givers(pawn))
        {
            float before = Priority(node, pawn);
            if (!(before > 0f) || !(Probe(need, need.MaxLevel, () => Priority(node, pawn)) < before)) continue;
            (Job job, float priority, JobTag? tag) now = Issue(node, pawn);
            if (now.job != null) return (now.job, now.tag ?? JobTag.SatisfyingNeeds);
        }
        return (null, JobTag.SatisfyingNeeds);
    }

    private static (Job job, JobTag tag, TimeAssignmentDef assignment) Hour(Pawn pawn, Need need)
    {
        List<TimeAssignmentDef> times = pawn.timetable?.times;
        PawnMind mind = NarrativeComponent.Instance?.MindOf(pawn, false);
        if (times == null || times.Count < GenDate.HoursPerDay || mind == null) return (null, JobTag.SatisfyingNeeds, null);
        int hour = GenLocalDate.HourOfDay(pawn);
        TimeAssignmentDef current = times[hour];
        if (current == TimeAssignmentDefOf.Sleep || !SchedulePlanner.Mine(pawn, mind, hour)) return (null, JobTag.SatisfyingNeeds, null);
        foreach (TimeAssignmentDef other in DefDatabase<TimeAssignmentDef>.AllDefsListForReading.Where(d => d != current && d != TimeAssignmentDefOf.Sleep && !times.Contains(d)))
        {
            times[hour] = other;
            try
            {
                (Job job, JobTag tag) = Giver(pawn, need);
                if (job != null) return (job, tag, other);
            }
            finally
            {
                times[hour] = current;
            }
        }
        return (null, JobTag.SatisfyingNeeds, null);
    }

    private static float Priority(ThinkNode node, Pawn pawn)
    {
        Rand.PushState();
        try { return node.GetPriority(pawn); }
        catch (Exception) { return 0f; }
        finally { Rand.PopState(); }
    }

    private static (Job job, float priority, JobTag? tag) Issue(ThinkNode node, Pawn pawn)
    {
        Rand.PushState();
        try
        {
            float priority = node.GetPriority(pawn);
            if (!(priority > 0f))
            {
                return (null, priority, null);
            }
            ThinkResult result = node.TryIssueJobPackage(pawn, default);
            return (result.Job, priority, result.Tag);
        }
        catch (Exception)
        {
            return (null, 0f, null);
        }
        finally
        {
            Rand.PopState();
        }
    }

    private static T Probe<T>(Need need, float level, Func<T> read)
    {
        float was = need.CurLevel;
        try
        {
            need.CurLevel = level;
            return read();
        }
        catch (Exception)
        {
            return default;
        }
        finally
        {
            need.CurLevel = was;
        }
    }

    private static List<ThinkNode> Givers(Pawn pawn)
    {
        ThinkTreeDef tree = pawn.thinker.MainThinkTree;
        if (tree?.thinkRoot == null) return new List<ThinkNode>();
        if (givers.TryGetValue(tree, out List<ThinkNode> found)) return found;
        found = new List<ThinkNode>();
        var stack = new Stack<ThinkNode>();
        stack.Push(tree.thinkRoot);
        int visited = 0;
        while (stack.Count > 0 && ++visited < MaxNodes)
        {
            ThinkNode node = stack.Pop();
            if (node is ThinkNode_PrioritySorter) found.AddRange(node.subNodes);
            foreach (ThinkNode child in node.subNodes) stack.Push(child);
        }
        givers[tree] = found;
        return found;
    }
}
