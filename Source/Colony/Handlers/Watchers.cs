using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace WaylithMinds.Colony;

internal static class Watchers
{
    internal static void Watch(Map map, ColonyMindComponent state, int now)
    {
        List<Pawn> colonists = ColonyNeeds.ColonistsOf(map);
        if (colonists.Count == 0)
        {
            return;
        }
        FireResponse.Watch(map, state, colonists, now);
        WildlifeAssessment wildlife = Wildlife.Assess(map);
        bool retreatOver = CrisisPlanner.RetreatOver(map, state, now);
        bool turned = wildlife.Engage && state.retreatAreaId >= 0;
        bool loose = wildlife.Worst != null && (state.retreatAreaId < 0 || turned) && state.cooldowns.Ready(Cooldowns.DefenseWake, now, GenDate.TicksPerHour);
        if (loose || retreatOver)
        {
            state.cooldowns.Mark(Cooldowns.DefenseWake, now);
            state.Dirty(ViewDirty.World | ViewDirty.People);
            Deliberation.Wake(Authority.Leader(colonists, Authority.Speaker(colonists, state.speakerId))?.Pawn, now, urgent: true);
        }
        CrisisPlanner.ReleaseStrained(map, state);
        Wildlife.Settle(map, state);
        Wildlife.Dispatch(map, now);
        MentalCrisis.RescueBeforeHarm(map);
        CrisisPlanner.DispatchCare(map, state, colonists, now);
        if (now % GenDate.TicksPerHour != 0)
        {
            return;
        }
        FoodSecurity.Free(map, colonists);
        HarvestDelivery.Watch(state, colonists, now);
        MentalCrisis.Prevent(map, now);
        RoomPlanner.Rehouse(map, colonists);
        int patients = CrisisPlanner.Patients(colonists).Count;
        if (patients > state.patientsSeen)
        {
            state.Dirty(ViewDirty.People);
            Deliberation.Wake(Authority.ForWork(WorkTypeDefOf.Doctor, colonists)?.Pawn, now, urgent: true);
        }
        state.patientsSeen = patients;
        Building stove = RoomPlanner.ColdestStove(map, out float fuel);
        if (stove != null && fuel < PlannerWeights.Crisis.StoveFuelFloor && !state.claims.Any(claim => claim.kind == Concerns.Fuel && claim.until > now))
        {
            Deliberation.Wake(CrisisPlanner.NearestHauler(colonists, stove), now);
        }
    }
}
