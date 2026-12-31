using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;

namespace WaylithMinds.Colony;

internal sealed record PainDose(Thing Drug, float Gain);

internal static class Pain
{
    private static readonly float[] Stages = { 0.0001f, 0.15f, 0.4f, 0.8f };
    private static ThoughtDef thought;

    internal static float Mood(Pawn pawn, float pain)
    {
        thought ??= DefDatabase<ThoughtDef>.GetNamedSilentFail("Pain");
        int stage = Stages.Count(s => pain >= s) - 1;
        if (thought?.stages == null || stage < 0 || stage >= thought.stages.Count || ThoughtUtility.ThoughtNullified(pawn, thought)) return 0f;
        return thought.stages[stage].baseMoodEffect;
    }

    internal static bool Lasting(Pawn pawn) => pawn.health.hediffSet.hediffs.Any(h => h.PainOffset > 0f && (h.def.chronic || h is Hediff_Injury && (h.IsPermanent() || h.IsTended())));

    internal static PainDose Relief(Pawn pawn, ColonyMindComponent state, int now)
    {
        if (!Able(pawn) || !Lasting(pawn) || HealthAIUtility.ShouldSeekMedicalRest(pawn)
            || !state.cooldowns.Ready(Cooldowns.Dose, now, (int)(PlannerWeights.Crisis.DoseHours * GenDate.TicksPerHour), pawn.thingIDNumber)) return null;
        float pain = pawn.health.hediffSet.PainTotal;
        float mood = Mood(pawn, pain);
        if (mood >= 0f) return null;
        return Drugs(pawn).Where(t => t.def.GetCompProperties<CompProperties_Drug>() is { } comp
                && (comp.addictiveness <= PlannerWeights.Crisis.PainAddictionMax || Addicted(pawn, comp.chemical)) && pawn.CanTakeDrug(t.def) && Allowed(pawn, t.def))
            .Select(t => new PainDose(t, Mood(pawn, pain * Factor(t.def)) - mood)).Where(d => d.Gain > 0f)
            .OrderByDescending(d => d.Gain).ThenBy(d => d.Drug.Position.DistanceToSquared(pawn.Position)).ThenBy(d => d.Drug.thingIDNumber).FirstOrDefault();
    }

    internal static Hediff_Addiction Withdrawal(Pawn pawn) => pawn.health?.hediffSet.hediffs.OfType<Hediff_Addiction>().FirstOrDefault(a => a.CurStageIndex == 1);

    internal static Thing Dose(Pawn pawn, Hediff_Addiction addiction, ColonyMindComponent state, int now)
    {
        if (addiction == null || !Able(pawn)
            || !state.cooldowns.Ready(Cooldowns.Dose, now, (int)(PlannerWeights.Crisis.DoseHours * GenDate.TicksPerHour), pawn.thingIDNumber)) return null;
        return Drugs(pawn).Where(t => t.def.GetCompProperties<CompProperties_Drug>()?.chemical == addiction.Chemical
                && (PawnUtility.CanTakeDrugForDependency(pawn, t.def) || pawn.CanTakeDrug(t.def)))
            .OrderBy(t => t.Position.DistanceToSquared(pawn.Position)).ThenBy(t => t.thingIDNumber).FirstOrDefault();
    }

    internal static bool Take(Pawn pawn, Thing drug, ColonyMindComponent state, int now)
    {
        Job job = JobMaker.MakeJob(JobDefOf.Ingest, drug);
        job.count = 1;
        if (!pawn.jobs.TryTakeOrderedJob(job, JobTag.Misc)) return false;
        job.playerForced = false;
        state.cooldowns.Mark(Cooldowns.Dose, now, pawn.thingIDNumber);
        return true;
    }

    private static bool Able(Pawn pawn) => pawn.Spawned && !pawn.Downed && !pawn.Drafted && !pawn.InMentalState && pawn.jobs != null && pawn.RaceProps.IsFlesh;

    private static IEnumerable<Thing> Drugs(Pawn pawn) => pawn.Map.listerThings.ThingsInGroup(ThingRequestGroup.Drug)
        .Where(t => t.Spawned && t.def.ingestible != null && !t.IsForbidden(pawn) && !t.IsBurning() && !Active(pawn, t.def)
            && pawn.CanReserveAndReach(t, PathEndMode.ClosestTouch, Danger.Some));

    private static IEnumerable<HediffDef> Highs(ThingDef drug) => drug.ingestible.outcomeDoers?.OfType<IngestionOutcomeDoer_GiveHediff>()
        .Select(o => o.hediffDef).Where(h => h != null) ?? Enumerable.Empty<HediffDef>();

    private static bool Active(Pawn pawn, ThingDef drug) => Highs(drug).Any(h => pawn.health.hediffSet.HasHediff(h));

    private static float Factor(ThingDef drug)
    {
        float factor = 1f;
        foreach (IngestionOutcomeDoer_GiveHediff give in drug.ingestible.outcomeDoers?.OfType<IngestionOutcomeDoer_GiveHediff>() ?? Enumerable.Empty<IngestionOutcomeDoer_GiveHediff>())
        {
            HediffDef high = give.hediffDef;
            if (high?.stages == null || high.stages.Count == 0) continue;
            int stage = high.StageAtSeverity(give.severity > 0f ? give.severity : high.initialSeverity);
            factor *= high.stages[Math.Clamp(stage, 0, high.stages.Count - 1)].painFactor;
        }
        return factor;
    }

    private static bool Addicted(Pawn pawn, ChemicalDef chemical) => chemical != null && AddictionUtility.IsAddicted(pawn, chemical);

    private static bool Allowed(Pawn pawn, ThingDef drug)
    {
        DrugPolicy policy = pawn.drugs?.CurrentPolicy;
        if (policy == null) return true;
        for (int i = 0; i < policy.Count; i++)
        {
            if (policy[i].drug == drug) return policy[i].allowedForJoy || policy[i].allowScheduled;
        }
        return false;
    }
}
