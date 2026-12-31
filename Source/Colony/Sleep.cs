using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;

namespace WaylithMinds.Colony;

internal sealed record BedMove(Building_Bed Bed, Pawn Partner, float Gain, string Reason);

internal static class Sleep
{
    private static ThoughtDef lover;

    internal static BedMove Best(Pawn pawn, Map map)
    {
        ColonyMindComponent state = map.GetComponent<ColonyMindComponent>();
        if (pawn.ownership == null || pawn.needs?.mood == null || !pawn.Spawned || pawn.Map != map || !Movable(pawn, state))
        {
            return null;
        }
        Pawn partner = Partner(pawn, map);
        partner = partner != null && Movable(partner, state) ? partner : null;
        float mine = Mood(pawn, pawn.ownership.OwnedBed, partner);
        float theirs = partner == null ? 0f : Mood(partner, partner.ownership.OwnedBed, pawn);
        BedOwnerType owner = pawn.IsSlave ? BedOwnerType.Slave : BedOwnerType.Colonist;
        BedMove best = null;
        foreach (Building_Bed bed in map.listerBuildings.AllBuildingsColonistOfClass<Building_Bed>())
        {
            if (!bed.Spawned || bed.Medical || bed.ForOwnerType != owner || !bed.def.building.bed_humanlike || bed.IsBurning() || !Usable(pawn, bed)
                || bed == pawn.ownership.OwnedBed && (partner == null || partner.ownership.OwnedBed == bed))
            {
                continue;
            }
            bool couple = partner != null && bed.SleepingSlotsCount >= 2 && bed.OwnersForReading.All(other => other == pawn || other == partner) && Usable(partner, bed);
            bool together = partner != null && pawn.ownership.OwnedBed != null && partner.ownership.OwnedBed == pawn.ownership.OwnedBed;
            if (!couple && (together || bed.OwnersForReading.Any(other => other != pawn)))
            {
                continue;
            }
            float partnerGain = couple ? Mood(partner, bed, pawn, pawn) - theirs : 0f;
            float gain = (couple ? Mood(pawn, bed, partner, partner) : Mood(pawn, bed, partner)) - mine + partnerGain;
            if (partnerGain >= 0f && gain > (best?.Gain ?? 0f))
            {
                best = new BedMove(bed, couple ? partner : null, gain, Reason(pawn, bed));
            }
        }
        return best != null && best.Gain >= PlannerWeights.Schedule.BedMoveMood ? best : null;
    }

    internal static bool Move(Pawn pawn, BedMove move)
    {
        ColonyMindComponent state = move.Bed.Map.GetComponent<ColonyMindComponent>();
        Building_Bed previous = pawn.ownership.OwnedBed;
        if (!CanClaim(pawn, move.Bed) || move.Partner != null && (!CanClaim(move.Partner, move.Bed)
            || !BedUtility.WillingToShareBed(pawn, move.Partner))) return false;
        if (!pawn.ownership.ClaimBedIfNonMedical(move.Bed))
        {
            return false;
        }
        if (move.Partner != null && !move.Partner.ownership.ClaimBedIfNonMedical(move.Bed))
        {
            if (previous == null || !CanClaim(pawn, previous) || !pawn.ownership.ClaimBedIfNonMedical(previous))
            {
                pawn.ownership.UnclaimBed();
            }
            return false;
        }
        foreach (Pawn moved in new[] { pawn, move.Partner }.Where(moved => moved != null))
        {
            state.bedSet[moved.thingIDNumber] = move.Bed.thingIDNumber;
        }
        return true;
    }

    internal static bool CanClaim(Pawn pawn, Building_Bed bed)
    {
        return pawn.ownership != null && (!pawn.IsFreeman || !bed.CompAssignableToPawn.IdeoligionForbids(pawn));
    }

    private static bool Usable(Pawn pawn, Building_Bed bed)
    {
        return CanClaim(pawn, bed) && RestUtility.CanUseBedEver(pawn, bed.def) && !bed.IsForbidden(pawn) && pawn.CanReach(bed, PathEndMode.OnCell, Danger.Some);
    }

    private static bool Movable(Pawn pawn, ColonyMindComponent state)
    {
        if (pawn.IsPrisoner || pawn.CurrentBed()?.Medical == true || pawn.ownership.OwnedBed?.Medical == true)
        {
            return false;
        }
        return !state.bedSet.TryGetValue(pawn.thingIDNumber, out int given) || pawn.ownership.OwnedBed?.thingIDNumber == given;
    }

    private static float Mood(Pawn pawn, Building_Bed bed, Pawn partner, Pawn sharing = null)
    {
        if (pawn.needs?.mood == null)
        {
            return 0f;
        }
        Room room = bed?.GetRoom();
        float temperature = room?.Temperature ?? pawn.Map?.mapTemperature.OutdoorTemp ?? 21f;
        float mood = 0f;
        if (temperature < Comfy(pawn, StatDefOf.ComfyTemperatureMin))
        {
            mood += Offset(pawn, ThoughtDefOf.SleptInCold, 0);
        }
        if (temperature > Comfy(pawn, StatDefOf.ComfyTemperatureMax))
        {
            mood += Offset(pawn, ThoughtDefOf.SleptInHeat, 0);
        }
        if (room == null || room.PsychologicallyOutdoors)
        {
            mood += Offset(pawn, ThoughtDefOf.SleptOutside, 0);
        }
        if (bed == null || bed.CostListAdjusted().Count == 0)
        {
            mood += Offset(pawn, ThoughtDefOf.SleptOnGround, 0);
        }
        ThoughtDef roomThought = room?.Role == RoomRoleDefOf.Bedroom ? ThoughtDefOf.SleptInBedroom : room?.Role == RoomRoleDefOf.Barracks ? ThoughtDefOf.SleptInBarracks : null;
        if (roomThought != null && !bed.ForPrisoners && pawn.story?.traits.HasTrait(TraitDefOf.Ascetic) != true)
        {
            mood += Offset(pawn, roomThought, RoomStatDefOf.Impressiveness.GetScoreStageIndex(room.GetStat(RoomStatDefOf.Impressiveness)));
        }
        if (room != null && !room.PsychologicallyOutdoors && room.ContainedBeds.SelectMany(other => other.OwnersForReading).Any(other => other != pawn && other != partner))
        {
            mood += Offset(pawn, ThoughtDefOf.SleepDisturbed, 0);
        }
        if (partner != null && (sharing != partner && partner.ownership.OwnedBed != bed || bed == null))
        {
            mood += Offset(pawn, lover ??= DefDatabase<ThoughtDef>.GetNamed("WantToSleepWithSpouseOrLover"), 0);
        }
        return mood;
    }

    private static float Offset(Pawn pawn, ThoughtDef thought, int stage)
    {
        return thought?.stages != null && stage < thought.stages.Count && thought.stages[stage] != null && ThoughtUtility.CanGetThought(pawn, thought) ? thought.stages[stage].baseMoodEffect : 0f;
    }

    private static float Comfy(Pawn pawn, StatDef stat)
    {
        float value = pawn.def.GetStatValueAbstract(stat);
        if (ModsConfig.BiotechActive && pawn.genes != null)
        {
            value += pawn.genes.GenesListForReading.Where(gene => gene.Active).Sum(gene => gene.def.statOffsets.GetStatOffsetFromList(stat));
        }
        return value;
    }

    private static Pawn Partner(Pawn pawn, Map map)
    {
        Pawn partner = LovePartnerRelationUtility.ExistingMostLikedLovePartner(pawn, false);
        return partner != null && partner.IsColonist && partner.Spawned && partner.Map == map && partner.IsSlave == pawn.IsSlave && partner.ownership != null
            && BedUtility.WillingToShareBed(pawn, partner) ? partner : null;
    }

    private static string Reason(Pawn pawn, Building_Bed bed)
    {
        Room room = bed.GetRoom();
        return room?.Role == RoomRoleDefOf.Bedroom ? "Minds_SleepBedroom".Translate().Resolve()
            : pawn.ownership.OwnedBed == null ? "Minds_SleepNoBed".Translate().Resolve()
            : "Minds_SleepBetter".Translate().Resolve();
    }
}
