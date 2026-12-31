using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;
using Verse.AI.Group;
using WaylithMinds.Colony;

namespace WaylithMinds.Society;

internal static class VisitorGreeting
{
    private const float NearVisit = 30f;
    private static JobDef Greeting => DefDatabase<JobDef>.GetNamed("Minds_GreetVisitor");

    private static bool Ordinary(Lord lord) => Visitors.Hosted(lord) && lord.LordJob is LordJob_VisitColony;
    private static bool Settled(Lord lord) => Ordinary(lord) && lord.CurLordToil is LordToil_DefendPoint;

    internal static void Consider(Lord lord, GroupVisit visit)
    {
        if (!StorytellerMode.Active || visit.greetingTick >= 0 || !Settled(lord)
            || !lord.Map.IsPlayerHome || lord.Map.dangerWatcher.DangerRating != StoryDanger.None) return;

        Map map = lord.Map;
        var residents = map.mapPawns.FreeColonistsSpawned;
        if (residents.Any(p => p.CurJobDef == Greeting && p.CurJob.targetA.Pawn?.GetLord() == lord)) return;
        var guests = lord.ownedPawns.Where(ReceivesGreeting).ToList();
        var pair = (from host in residents
                    where Available(host)
                    from guest in guests
                    where guest.Position.InHorDistOf(host.Position, NearVisit) && !guest.IsForbidden(host)
                    orderby host.Position.DistanceToSquared(guest.Position), host.thingIDNumber, guest.thingIDNumber
                    select (Host: host, Guest: guest))
            .FirstOrDefault(candidate => candidate.Host.CanReach(candidate.Guest, PathEndMode.Touch, Danger.None));
        if (pair.Host == null) return;

        Job job = JobMaker.MakeJob(Greeting, pair.Guest);
        job.expiryInterval = GenDate.TicksPerHour;
        pair.Host.jobs.StartJob(job, pair.Host.CurJob == null ? JobCondition.None : JobCondition.InterruptOptional,
            cancelBusyStances: false, tag: JobTag.Misc);
    }

    private static bool Available(Pawn pawn) => HostCanTalk(pawn) && pawn.carryTracker.CarriedThing == null
        && (pawn.CurJob == null || pawn.CurJobDef == JobDefOf.Wait_Wander || pawn.CurJobDef == JobDefOf.GotoWander);

    private static bool HostCanTalk(Pawn pawn) => Authority.Able(pawn) && pawn.Awake() && !pawn.Drafted && !pawn.IsBurning()
        && pawn.CurJob?.playerForced != true && pawn.jobs.jobQueue.Count == 0
        && !(pawn.needs?.food?.CurCategory >= HungerCategory.UrgentlyHungry) && !(pawn.needs?.rest?.CurCategory >= RestCategory.VeryTired)
        && SocialInteractionUtility.CanInitiateInteraction(pawn, InteractionDefOf.Chitchat);

    private static bool ReceivesGreeting(Pawn pawn) => pawn.Spawned && pawn.RaceProps.Humanlike && !pawn.Downed
        && !pawn.InMentalState && !pawn.IsBurning() && !pawn.Drafted
        && SocialInteractionUtility.CanReceiveInteraction(pawn, InteractionDefOf.Chitchat);

    internal static bool CanContinue(Pawn host, Pawn guest) => StorytellerMode.Active && HostCanTalk(host) && ReceivesGreeting(guest)
        && host.Map.dangerWatcher.DangerRating == StoryDanger.None && !guest.IsForbidden(host)
        && Settled(guest.GetLord()) && SocietyComponent.Instance?.VisitOf(guest.GetLord()).greetingTick < 0;

    internal static void Contact(Pawn initiator, Pawn recipient, InteractionDef interaction)
    {
        if (initiator.Faction == recipient.Faction || !StorytellerMode.Active
            || (interaction != InteractionDefOf.Chitchat && interaction != InteractionDefOf.DeepTalk && interaction?.defName != "KindWords")) return;

        Pawn host = initiator.IsFreeColonist ? initiator : recipient;
        Pawn guest = host == initiator ? recipient : initiator;
        Lord lord = guest.GetLord();
        if (!host.IsFreeColonist || !Ordinary(lord) || SocietyComponent.Instance?.VisitOf(lord) is not GroupVisit visit
            || visit.greetingTick >= 0) return;

        visit.greetingTick = Find.TickManager.TicksGame;
        visit.greetingHost = host.thingIDNumber;
        visit.greetingGuest = guest.thingIDNumber;
        visit.greetingInteraction = interaction.defName;
        visit.greetingProactive = host == initiator && host.CurJobDef == Greeting;
        if (visit.greetingProactive)
            Record.Write(host, "visitor_greeting", "Minds_VisitorGreetingDone".Translate(guest.LabelShort).Resolve(),
                "Minds_VisitorGreetingWhy".Translate().Resolve(), true);
    }
}

public class JobDriver_MindsGreetVisitor : JobDriver
{
    private Pawn Guest => job.targetA.Pawn;

    public override bool TryMakePreToilReservations(bool errorOnFailed) => true;

    protected override IEnumerable<Toil> MakeNewToils()
    {
        this.FailOnDespawnedOrNull(TargetIndex.A);
        this.FailOn(() => !VisitorGreeting.CanContinue(pawn, Guest));
        Toil approach = Toils_Interpersonal.GotoInteractablePosition(TargetIndex.A);
        approach.socialMode = RandomSocialMode.Off;
        yield return approach;
        yield return Toils_Interpersonal.WaitToBeAbleToInteract(pawn);
        Toil close = Toils_Interpersonal.GotoInteractablePosition(TargetIndex.A);
        close.socialMode = RandomSocialMode.Off;
        yield return close;
        yield return Toils_General.Do(() =>
        {
            if (!pawn.interactions.TryInteractWith(Guest, InteractionDefOf.Chitchat)) EndJobWith(JobCondition.Incompletable);
        });
    }
}

[HarmonyPatch(typeof(Pawn_InteractionsTracker), nameof(Pawn_InteractionsTracker.TryInteractWith))]
internal static class VisitorGreetingPatch
{
    private static void Postfix(Pawn ___pawn, Pawn recipient, InteractionDef intDef, bool __result)
    {
        if (!__result || ___pawn == null || recipient == null) return;
        try
        {
            VisitorGreeting.Contact(___pawn, recipient, intDef);
        }
        catch (Exception e)
        {
            Log.ErrorOnce($"{MindsMod.Tag} visitor contact report failed: {e}", 0x50c203);
        }
    }
}
