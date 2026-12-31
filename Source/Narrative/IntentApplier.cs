using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
using WaylithMinds.Colony;
using WaylithMinds.Minds;

namespace WaylithMinds.Narrative;

internal static class IntentApplier
{
    internal const string OpinionThought = "Minds_NarrativeOpinion";
    internal const float BiasDecay = 0.1f;
    internal const int GoalDays = 5;
    internal const int StemLength = 4;
    internal const int MinWordLength = 3;
    internal const string SourceModel = "model";
    internal const string NotProposed = "not proposed";
    internal const string OriginWish = "wish";

    private static readonly HashSet<string> StopWords = new()
    {
        "about", "after", "again", "all", "also", "and", "any", "are", "been", "before", "but", "can", "could", "did", "even", "for", "from", "get", "got", "had",
        "has", "have", "her", "here", "him", "his", "how", "into", "its", "just", "let", "make", "may", "more", "much", "need", "not", "now", "one", "only", "our",
        "out", "over", "own", "she", "should", "some", "still", "than", "that", "the", "their", "them", "then", "there", "these", "they", "this", "those", "today",
        "too", "very", "want", "was", "way", "were", "what", "when", "where", "which", "while", "who", "why", "will", "with", "would", "yet", "you", "your",
        "aren", "couldn", "didn", "doesn", "don", "hadn", "hasn", "haven", "isn", "shouldn", "wasn", "weren", "won", "wouldn",
    };

    private static ThoughtDef opinionDef;

    internal static ReflectionOutcome Apply(NarrativeComponent component, LlmResponse response)
    {
        LlmRequest request = response.Request;
        var outcome = new ReflectionOutcome { PawnId = request.PawnId, ElapsedMs = response.ElapsedMs };
        ParsedReflection parsed = response.Parsed;
        if (parsed == null)
        {
            outcome.Error = response.Error ?? "no parsed reflection";
            return outcome;
        }
        Pawn pawn = request.Pawn;
        if (pawn == null || pawn.Discarded)
        {
            outcome.Error = "the pawn no longer exists";
            return outcome;
        }
        PawnMind mind = component.MindOf(pawn, true);
        int now = Find.TickManager.TicksGame;
        string source = request.Prompt == null ? "injected" : SourceModel;
        List<MindMemory> reflected = mind.memories.Where(m => m.seq > mind.reflectedSeq && m.seq <= request.MaxSeq).ToList();
        mind.reflectionTick = now;
        mind.reflectionText = parsed.Text;
        mind.moodNote = ReflectionPrompt.MoodNote(pawn);
        mind.reflectedSeq = Math.Max(mind.reflectedSeq, request.MaxSeq);
        outcome.Reflection = parsed.Text;
        foreach ((string field, string reason, string detail) in parsed.Rejected)
        {
            Reject(pawn, outcome, field, reason, detail);
        }
        foreach (string field in parsed.Clamped)
        {
            outcome.Clamped.Add(field);
            NarrativeComponent.Count("clamped:" + field);
        }
        ApplyRelationships(pawn, mind, parsed, outcome, now);
        ApplyTemperament(mind, parsed, outcome);
        ApplyGoals(pawn, mind, parsed, outcome, now, reflected, source);
        ApplyWish(pawn, mind, parsed, reflected, source);
        outcome.Wish = mind.wish;
        ApplyWhim(pawn, mind, parsed, outcome, now, source);
        ApplyBeliefs(pawn, mind, parsed, outcome, now, reflected, source);
        outcome.Ok = true;
        return outcome;
    }

    internal static bool Proposed(PawnMind mind, string what, string kind, string target, int targetId)
    {
        return mind.proposals.Any(p => p.what == what && p.kind == kind && (targetId >= 0 ? p.targetId == targetId
            : p.targetId < 0 && (target.NullOrEmpty() ? p.target.NullOrEmpty() : string.Equals(p.target, target, StringComparison.OrdinalIgnoreCase))));
    }

    private static List<Pawn> Nearby(Pawn pawn)
    {
        return KnownPawns(pawn).Where(p => !p.Dead && p.MapHeld != null && p.MapHeld == pawn.MapHeld).ToList();
    }

    internal static void Reject(Pawn pawn, ReflectionOutcome outcome, string field, string reason, string detail)
    {
        outcome.Rejected.Add((field, reason, detail));
        NarrativeComponent.Count($"rejected:{field}:{reason}");
        NarrativeComponent.LogOnce($"rejected:{field}:{reason}",
            $"rejected a {field} in the reflection of {pawn.LabelShort} ({reason}): {LlmClient.Clip(detail, ReflectionParser.MaxDetailChars)}; further rejections of this kind today are only counted");
    }

    private static void ApplyBeliefs(Pawn pawn, PawnMind mind, ParsedReflection parsed, ReflectionOutcome outcome, int now, List<MindMemory> reflected, string source)
    {
        if (parsed.Beliefs.Count == 0)
        {
            return;
        }
        List<Pawn> known = KnownPawns(pawn);
        foreach ((string name, string word, float delta, string memory) in parsed.Beliefs)
        {
            Pawn other = Resolve(known, name);
            if (other == null)
            {
                Reject(pawn, outcome, "belief", "unknown pawn", name);
                continue;
            }
            if (delta == 0f)
            {
                continue;
            }
            MindBelief belief = Beliefs.Shift(mind, other, word, delta, SourceMemory(reflected, memory) ?? memory, now, false);
            outcome.Beliefs.Add((other.LabelShort, word, delta, belief?.confidence ?? 0f));
            NarrativeComponent.Count("belief_reflection:" + source);
        }
    }

    private static void ApplyWhim(Pawn pawn, PawnMind mind, ParsedReflection parsed, ReflectionOutcome outcome, int now, string source)
    {
        WhimDef def = Whims.Get(parsed.WhimKind);
        if (def == null)
        {
            return;
        }
        outcome.WhimKind = def.Kind;
        outcome.WhimTarget = parsed.WhimTarget;
        NarrativeComponent.Count("whim_parsed:" + source);
        int target = -1;
        string targetName = null;
        string targetDef = null;
        string rejected = null;
        string raw = parsed.WhimTarget ?? "";
        if (!pawn.IsFreeColonist)
        {
            rejected = "not a colonist";
        }
        else if (mind.whims.OnCooldown(def.Kind, now))
        {
            rejected = "on cooldown";
        }
        else if (def.Target == Whims.TargetPawn && raw.Length > 0)
        {
            Pawn other = Resolve(Nearby(pawn), raw);
            target = other?.thingIDNumber ?? -1;
            targetName = other?.LabelShort;
            rejected = other == null && def.NeedsTarget ? "unknown pawn" : null;
        }
        else if (def.Target == Whims.TargetWork && raw.Length > 0)
        {
            targetDef = DefDatabase<WorkTypeDef>.GetNamedSilentFail(WorkTarget(raw))?.defName;
            targetName = targetDef;
            rejected = targetDef == null && def.NeedsTarget ? "unknown work type" : null;
        }
        else if (def.Target == Whims.TargetBuild)
        {
            string build = BuildTarget(raw);
            targetDef = BuildPlanner.WishTargets.Contains(build) ? build : null;
            targetName = targetDef;
            rejected = targetDef == null ? "unknown build target" : null;
        }
        if (rejected == null && def.NeedsTarget && target < 0 && targetDef == null)
        {
            rejected = "no target";
        }
        if (rejected == null && source == SourceModel && !Proposed(mind, MindProposal.Whim, def.Kind, target >= 0 ? null : targetDef, target))
        {
            rejected = NotProposed;
        }
        if (rejected != null)
        {
            outcome.WhimStatus = "rejected: " + rejected;
            NarrativeComponent.Count("whim_rejected:" + rejected);
            Reject(pawn, outcome, "whim", rejected, $"{def.Kind} {raw}".Trim());
            return;
        }
        string held = Whims.Schedule(pawn, mind, def, target, targetName, targetDef, parsed.WhimReason, now);
        outcome.WhimStatus = held == null ? "scheduled" : $"held: {held} crisis";
    }

    private static void ApplyRelationships(Pawn pawn, PawnMind mind, ParsedReflection parsed, ReflectionOutcome outcome, int now)
    {
        MemoryThoughtHandler memories = pawn.needs?.mood?.thoughts?.memories;
        opinionDef ??= DefDatabase<ThoughtDef>.GetNamedSilentFail(OpinionThought);
        if (memories == null || opinionDef == null || pawn.Dead)
        {
            return;
        }
        List<Pawn> known = KnownPawns(pawn);
        foreach ((string name, int delta, string reason) in parsed.Relationships)
        {
            Pawn other = Resolve(known, name);
            if (other == null)
            {
                Reject(pawn, outcome, "relationship", "unknown pawn", name);
                continue;
            }
            if (delta == 0)
            {
                continue;
            }
            var thought = (Thought_MemorySocial)ThoughtMaker.MakeThought(opinionDef);
            thought.opinionOffset = delta;
            memories.TryGainMemory(thought, other);
            if (!memories.Memories.Contains(thought))
            {
                continue;
            }
            mind.AddOpinion(new MindOpinion { tick = now, other = other.thingIDNumber, name = other.LabelShort, delta = delta, reason = reason });
            outcome.Relationships.Add((other.LabelShort, delta, reason));
            Chronicle.Add(Chronicle.Opinion, pawn, "Minds_ChronicleOpinion".Translate(other.LabelShort, delta.ToStringWithSign()).Resolve(), reason);
        }
    }

    private static void ApplyTemperament(PawnMind mind, ParsedReflection parsed, ReflectionOutcome outcome)
    {
        string[] axes = PostureContract.Axes;
        if (axes == null)
        {
            return;
        }
        float[] bias = mind.Bias(axes.Length);
        for (int a = 0; a < bias.Length; a++)
        {
            bias[a] *= 1f - BiasDecay;
        }
        foreach ((string axis, float delta) in parsed.Temperament)
        {
            int index = Array.IndexOf(axes, axis);
            if (index >= 0)
            {
                bias[index] = Mathf.Clamp(bias[index] + delta, PostureContract.AxisMin, PostureContract.AxisMax);
                outcome.Temperament.Add((axis, delta));
            }
        }
        mind.bias = bias.ToList();
    }

    private static void ApplyGoals(Pawn pawn, PawnMind mind, ParsedReflection parsed, ReflectionOutcome outcome, int now, List<MindMemory> reflected, string source)
    {
        mind.goals.RemoveAll(goal => !goal.Active(now));
        int expires = now + GoalDays * GenDate.TicksPerDay;
        foreach ((string kind, string rawTarget, float weight) in parsed.Goals)
        {
            string target = kind switch
            {
                "work" => WorkTarget(rawTarget),
                "build" => BuildTarget(rawTarget),
                _ => rawTarget,
            };
            Pawn person = null;
            if (kind is InnerLife.Social or InnerLife.Avoid)
            {
                person = Resolve(Nearby(pawn), rawTarget);
                if (person == null)
                {
                    Reject(pawn, outcome, "goal", "unknown pawn", $"{kind} {rawTarget}");
                    continue;
                }
                target = person.LabelShort;
            }
            if (source == SourceModel && !Proposed(mind, MindProposal.Goal, kind, person == null ? target : null, person?.thingIDNumber ?? -1))
            {
                Reject(pawn, outcome, "goal", NotProposed, $"{kind} {rawTarget}");
                continue;
            }
            MindGoal goal = mind.goals.FirstOrDefault(g => g.kind == kind && string.Equals(g.target, target, StringComparison.OrdinalIgnoreCase));
            string shown = weight.ToString("0.00", CultureInfo.InvariantCulture);
            bool changed = goal == null || goal.weight.ToString("0.00", CultureInfo.InvariantCulture) != shown;
            if (goal == null)
            {
                goal = new MindGoal { kind = kind, target = target, origin = source };
                mind.goals.Add(goal);
            }
            goal.targetId = person?.thingIDNumber ?? -1;
            goal.source ??= SourceMemory(reflected, GoalWords(kind, target, rawTarget));
            goal.weight = weight;
            goal.expires = expires;
            outcome.Goals.Add((kind, target, weight));
            if (changed)
            {
                Chronicle.Add(Chronicle.Goal, pawn, "Minds_ChronicleGoal".Translate(goal.KindLabel, goal.TargetLabel, shown).Resolve(), goal.source);
            }
        }
    }

    private static void ApplyWish(Pawn pawn, PawnMind mind, ParsedReflection parsed, List<MindMemory> reflected, string source)
    {
        string wish = parsed.Wish.NullOrEmpty() ? null : parsed.Wish;
        bool changed = wish != mind.wish;
        if (changed || mind.wishSource == null)
        {
            mind.wishSource = wish == null ? null : SourceMemory(reflected, wish);
        }
        mind.wish = wish;
        if (changed && wish != null)
        {
            Chronicle.Add(Chronicle.Wish, pawn, wish, mind.wishSource);
            WishGoal(pawn, mind, wish, source);
        }
    }

    private static void WishGoal(Pawn pawn, PawnMind mind, string wish, string source)
    {
        InnerConfig c = InnerLife.Config;
        if (c == null)
        {
            return;
        }
        string build = BuildTarget(wish);
        string work = WorkTarget(wish);
        string[] tokens = wish.ToLowerInvariant().Split(Separators, StringSplitOptions.RemoveEmptyEntries);
        var phrases = new HashSet<string>(tokens.Concat(tokens.Zip(tokens.Skip(1), (a, b) => a + " " + b)));
        List<Pawn> named = Nearby(pawn).Where(p => Names(p).Any(phrases.Contains)).ToList();
        Pawn person = named.Count == 1 ? named[0] : null;
        MindProposal proposal = BuildPlanner.WishTargets.Contains(build) ? new MindProposal { kind = InnerLife.Build, target = build }
            : DefDatabase<WorkTypeDef>.GetNamedSilentFail(work) is WorkTypeDef def && def.visible ? new MindProposal { kind = InnerLife.Work, target = def.defName }
            : person != null ? new MindProposal { kind = InnerLife.Social, target = person.LabelShort, targetId = person.thingIDNumber }
            : null;
        int now = Find.TickManager.TicksGame;
        string held = proposal == null ? "wish_text"
            : mind.goals.Any(g => g.kind == proposal.kind && g.target == proposal.target) ? "wish_goal_held"
            : mind.goals.Count(g => g.Active(now) && InnerLife.Capped(g)) >= c.Held ? "wish_goal_capped"
            : source == SourceModel && !Proposed(mind, MindProposal.Goal, proposal.kind, proposal.targetId >= 0 ? null : proposal.target, proposal.targetId) ? "wish_goal_not_proposed"
            : null;
        if (held != null)
        {
            NarrativeComponent.Count(held);
            return;
        }
        proposal.what = MindProposal.Goal;
        proposal.score = c.WishWeight;
        proposal.reason = "Minds_InnerWish".Translate(wish).Resolve();
        InnerLife.Adopt(pawn, mind, proposal, GoalDays * GenDate.TicksPerDay, now, OriginWish);
        NarrativeComponent.Count("wish_goal:" + proposal.kind);
    }

    private static string GoalWords(string kind, string target, string rawTarget)
    {
        WorkTypeDef work = kind == "work" ? DefDatabase<WorkTypeDef>.GetNamedSilentFail(target) : null;
        return work == null ? $"{target} {rawTarget}" : string.Join(" ", WorkNames(work).Append(rawTarget));
    }

    private static string SourceMemory(List<MindMemory> reflected, string text)
    {
        HashSet<string> stems = Stems(text);
        MindMemory best = null;
        int bestScore = 0;
        foreach (MindMemory memory in reflected)
        {
            int score = Stems(memory.text).Count(stems.Contains);
            if (score > bestScore || (score > 0 && score == bestScore && (memory.importance > best.importance || (memory.importance == best.importance && memory.seq > best.seq))))
            {
                best = memory;
                bestScore = score;
            }
        }
        return best?.text;
    }

    private static HashSet<string> Stems(string text)
    {
        var stems = new HashSet<string>();
        foreach (string word in Words(text ?? ""))
        {
            string stem = word.Length > StemLength ? word.Substring(0, StemLength) : word;
            if (word.Length >= MinWordLength && !StopWords.Contains(word) && !StopWords.Contains(stem))
            {
                stems.Add(stem);
            }
        }
        return stems;
    }

    private static string WorkTarget(string target)
    {
        List<WorkTypeDef> works = DefDatabase<WorkTypeDef>.AllDefsListForReading;
        WorkTypeDef exact = works.FirstOrDefault(w => WorkNames(w).Any(n => string.Equals(n, target, StringComparison.OrdinalIgnoreCase)));
        if (exact != null)
        {
            return exact.defName;
        }
        HashSet<string> words = Words(target);
        WorkTypeDef loose = works.FirstOrDefault(w => WorkNames(w).Any(n => words.Contains(n.ToLowerInvariant())));
        return loose?.defName ?? target;
    }

    private static IEnumerable<string> WorkNames(WorkTypeDef work)
    {
        return new[] { work.defName, work.label, work.labelShort, work.gerundLabel, work.pawnLabel }.Where(n => !n.NullOrEmpty());
    }

    private static string BuildTarget(string target)
    {
        string lower = target.ToLowerInvariant();
        if (BuildPlanner.WishTargets.Contains(lower))
        {
            return lower;
        }
        HashSet<string> words = Words(lower);
        return BuildPlanner.WishTargets.FirstOrDefault(t => words.Contains(t) || words.Contains(t + "s")) ?? target;
    }

    private static readonly char[] Separators = { ' ', ',', '.', '-', '_', '/', '!', '?', ':', ';', '"', '\'', '(', ')', '\n' };

    private static HashSet<string> Words(string text)
    {
        return new HashSet<string>(text.ToLowerInvariant().Split(Separators, StringSplitOptions.RemoveEmptyEntries));
    }

    private static List<Pawn> KnownPawns(Pawn pawn)
    {
        var known = new List<Pawn>();
        Map home = pawn.MapHeld ?? Find.AnyPlayerHomeMap;
        if (home != null)
        {
            known.AddRange(ColonyNeeds.ColonistsOf(home));
            known.AddRange(home.mapPawns.AllPawnsSpawned.Where(p => p.RaceProps.Humanlike && !known.Contains(p)));
        }
        foreach (DirectPawnRelation relation in pawn.relations?.DirectRelations ?? new List<DirectPawnRelation>())
        {
            if (relation.otherPawn != null && relation.otherPawn.RaceProps.Humanlike && !known.Contains(relation.otherPawn))
            {
                known.Add(relation.otherPawn);
            }
        }
        known.Remove(pawn);
        return known;
    }

    private static Pawn Resolve(List<Pawn> known, string name)
    {
        string key = name.Trim().ToLowerInvariant();
        foreach (Pawn other in known)
        {
            if (Names(other).Any(n => n == key))
            {
                return other;
            }
        }
        return null;
    }

    private static IEnumerable<string> Names(Pawn pawn)
    {
        yield return pawn.LabelShort.ToLowerInvariant();
        if (pawn.Name == null)
        {
            yield break;
        }
        yield return pawn.Name.ToStringShort.ToLowerInvariant();
        yield return pawn.Name.ToStringFull.ToLowerInvariant();
        if (pawn.Name is NameTriple triple)
        {
            yield return (triple.First ?? "").ToLowerInvariant();
            yield return (triple.Last ?? "").ToLowerInvariant();
            yield return $"{triple.First} {triple.Last}".ToLowerInvariant();
        }
    }
}
