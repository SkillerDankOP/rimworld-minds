using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RimWorld;
using Verse;
using WaylithMinds.Narrative;

namespace WaylithMinds.Colony;

internal sealed class AskOutcome
{
    internal bool Accepted;
    internal float Score;
    internal float Opinion;
    internal float Mood;
    internal float Traits;
    internal string TraitNames;
    internal float Values;
    internal string ValueWhy;
    internal float Belief;
    internal string BeliefWhy;

    internal string MindWhy => ValueWhy == null ? BeliefWhy : BeliefWhy == null ? ValueWhy : ValueWhy + "; " + BeliefWhy;
}

internal static class Delegation
{
    internal const string MemoryKind = "request";
    internal const string AnswerKind = "answer";
    private static List<(TraitDef trait, int degree, float delta)> traits;

    internal static int Hours(float hours)
    {
        return (int)(hours * GenDate.TicksPerHour);
    }

    internal static bool AskedRecently(PawnMind mind, string kind, int to, int now)
    {
        int cooldown = Hours(PlannerWeights.Deliberation.AskCooldownHours);
        return mind.asks.Any(ask => ask.kind == kind && (to < 0 || ask.to == to) && now - ask.tick < cooldown);
    }

    internal static bool FailedBefore(PawnMind mind, string kind, int to, int now)
    {
        int cooldown = Hours(PlannerWeights.Deliberation.AskCooldownHours);
        return mind.asks.Any(ask => ask.kind == kind && ask.to == to && ask.accepted && !ask.delivered && now - ask.tick < cooldown);
    }

    internal static void Delivered(PawnMind asker, string kind, int to, bool delivered)
    {
        MindAsk ask = asker?.asks.LastOrDefault(a => a.kind == kind && a.to == to);
        if (ask != null)
        {
            ask.delivered = delivered;
        }
    }

    internal static AskOutcome Weigh(Pawn asked, Pawn asker, string kind = null)
    {
        DeliberationWeights weights = PlannerWeights.Deliberation;
        var outcome = new AskOutcome
        {
            Opinion = asked.relations?.OpinionOf(asker) ?? 0f,
            Mood = asked.needs?.mood?.CurLevel ?? 0.5f,
        };
        var names = new List<string>();
        if (asked.story?.traits != null)
        {
            foreach ((TraitDef trait, int degree, float delta) in Traits())
            {
                if (asked.story.traits.HasTrait(trait, degree))
                {
                    outcome.Traits += delta;
                    names.Add(asked.story.traits.GetTrait(trait)?.Label ?? trait.defName);
                }
            }
        }
        outcome.TraitNames = names.Count == 0 ? "-" : string.Join(", ", names);
        outcome.Values = Narrative.Values.Acceptance(asked, kind, out outcome.ValueWhy);
        outcome.Belief = Beliefs.Regard(asked, asker, Beliefs.Request, out MindBelief held);
        outcome.BeliefWhy = Beliefs.Why(asked, held);
        outcome.Score = Concerns.Acceptance(outcome.Opinion, outcome.Mood, outcome.Traits, weights) + outcome.Values + outcome.Belief;
        outcome.Accepted = outcome.Score >= weights.AcceptThreshold;
        return outcome;
    }

    internal static bool Ask(Pawn asker, PawnMind askerMind, Pawn asked, string kind, string target, string reason, ColonyView view, int now)
    {
        NarrativeComponent component = NarrativeComponent.Instance;
        if (component == null || asked == null || asked == asker || !Authority.Able(asked))
        {
            return false;
        }
        if (FailedBefore(askerMind, kind, asked.thingIDNumber, now))
        {
            asked = Alternative(asker, asked, kind, view, askerMind, now) ?? asked;
        }
        if (AskedRecently(askerMind, kind, asked.thingIDNumber, now))
        {
            return false;
        }
        PawnMind askedMind = component.MindOf(asked, true);
        if (askedMind.tasks.Any(task => task.kind == kind && task.Open(now)))
        {
            return false;
        }
        DeliberationWeights weights = PlannerWeights.Deliberation;
        AskOutcome outcome = Weigh(asked, asker, kind);
        askerMind.AddAsk(new MindAsk { kind = kind, to = asked.thingIDNumber, tick = now, accepted = outcome.Accepted }, weights.AsksKept);
        ColonyMindComponent state = view.State;
        state.asked++;
        string what = What(kind, target);
        string why = "Minds_RequestWhy".Translate(Signed(outcome.Opinion), Number(outcome.Mood), outcome.TraitNames, Number(outcome.Score)).Resolve().StripTags();
        if (outcome.MindWhy != null)
        {
            why = "Minds_RequestWhyMind".Translate(why, outcome.MindWhy).Resolve().StripTags();
        }
        DecisionRecord.Write(asked, AnswerKind, (outcome.Accepted ? "Minds_DoAgree" : "Minds_DoRefuse").Translate(asker.LabelShort, what).Resolve(), why);
        if (!outcome.Accepted)
        {
            state.refused++;
            Chronicle.Add(Chronicle.Request, asked, "Minds_RequestRefused".Translate(asker.LabelShort, what).Resolve().StripTags(), "Minds_RequestReason".Translate(reason, why).Resolve().StripTags());
            NarrativeComponent.Remember(asked, MemoryKind, "Minds_MemoryRefused".Translate(asker.LabelShort, what, GameTerms.RefusalWhy(asked, asker, outcome.TraitNames)).Resolve().StripTags(), 4, asker);
            NarrativeComponent.Remember(asker, MemoryKind, "Minds_MemoryWasRefused".Translate(asked.LabelShort, what).Resolve().StripTags(), 4, asked);
            return true;
        }
        state.accepted++;
        askedMind.tasks.RemoveAll(task => task.kind == kind && task.from == asker.thingIDNumber);
        var created = new MindTask
        {
            kind = kind,
            target = target,
            from = asker.thingIDNumber,
            fromName = asker.LabelShort,
            reason = reason,
            created = now,
            until = now + Hours(weights.TaskHours),
        };
        askedMind.tasks.Add(created);
        Chronicle.Add(Chronicle.Request, asker, "Minds_RequestAccepted".Translate(asked.LabelShort, what).Resolve().StripTags(), "Minds_RequestReason".Translate(reason, why).Resolve().StripTags());
        NarrativeComponent.Remember(asker, MemoryKind, "Minds_MemoryAsked".Translate(asked.LabelShort, what).Resolve().StripTags(), 2, asked);
        NarrativeComponent.Remember(asked, MemoryKind, "Minds_MemoryAgreed".Translate(asker.LabelShort, what).Resolve().StripTags(), 2, asker);
        Deliberation.Take(asked, askedMind, created, view, now);
        Delivered(askerMind, kind, asked.thingIDNumber, created.done);
        if (!created.done)
        {
            created.until = now;
            NarrativeComponent.Count("ask_undelivered");
        }
        return true;
    }

    private static Pawn Alternative(Pawn asker, Pawn asked, string kind, ColonyView view, PawnMind askerMind, int now)
    {
        WorkTypeDef work = ConcernEvaluator.WorkDef(kind);
        foreach (Pawn candidate in view.Needs.Colonists)
        {
            if (candidate == asked || candidate == asker || !Authority.Able(candidate) || FailedBefore(askerMind, kind, candidate.thingIDNumber, now))
            {
                continue;
            }
            if (work != null && (candidate.workSettings?.EverWork != true || candidate.workSettings.GetPriority(work) == 0 || candidate.WorkTypeIsDisabled(work)))
            {
                continue;
            }
            return candidate;
        }
        return null;
    }

    internal static string What(string kind, string target)
    {
        string key = "Minds_Ask_" + kind;
        return key.TryTranslate(out TaggedString text) ? text.Formatted(target ?? "").Resolve() : kind;
    }

    internal static void Maintain(Pawn pawn, PawnMind mind, int now)
    {
        for (int i = mind.tasks.Count - 1; i >= 0; i--)
        {
            MindTask task = mind.tasks[i];
            if (task.Open(now) && (task.kind != Concerns.Rest || task.restore < 0 || HealthAIUtility.ShouldSeekMedicalRest(pawn)))
            {
                continue;
            }
            Release(pawn, mind, task, now);
            mind.tasks.RemoveAt(i);
        }
    }

    internal static void Release(Pawn pawn, PawnMind mind, MindTask task, int now)
    {
        WorkTypeDef work = task.work == null ? null : DefDatabase<WorkTypeDef>.GetNamedSilentFail(task.work);
        if (work != null && task.set >= 0 && task.restore >= 0 && pawn.workSettings?.EverWork == true && pawn.workSettings.GetPriority(work) == task.set)
        {
            Priorities.Set(pawn, mind, work, task.restore, now, adopt: false);
        }
        if (task.hours.Count > 0)
        {
            SchedulePlanner.Restore(pawn, mind, task.hours);
            task.hours.Clear();
        }
    }

    private static List<(TraitDef, int, float)> Traits()
    {
        if (traits != null)
        {
            return traits;
        }
        var bound = new List<(TraitDef, int, float)>();
        foreach ((string key, float delta) in PlannerWeights.Deliberation.AcceptTraits)
        {
            if (TraitKeys.TryResolve(key, "deliberation.accept_traits", out TraitDef def, out int degree))
            {
                bound.Add((def, degree, delta));
            }
        }
        traits = bound;
        return traits;
    }

    private static string Signed(float value)
    {
        return value.ToString("+0;-0;0", CultureInfo.InvariantCulture);
    }

    private static string Number(float value)
    {
        return value.ToString("0.00", CultureInfo.InvariantCulture);
    }
}
