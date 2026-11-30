using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using RimWorld;
using Verse;
using Verse.AI;
using WaylithMinds.Colony;

namespace WaylithMinds.Gym;

internal static class GymEngagement
{
    internal static Dictionary<string, object> ModelOp(JsonObject args)
    {
        if (args["mode"] != null || args["model"] != null) Engagement.SetMode(GymOps.OptionalStr(args, "mode"), args["model"]?.ToJsonString());
        if (!Engagement.Ready) return new Dictionary<string, object> { ["mode"] = Engagement.Margins, ["status"] = Engagement.LoadStatus, ["error"] = Engagement.LoadError };
        return Engagement.Status();
    }

    internal static Dictionary<string, object> RecordsOp(JsonObject args)
    {
        Map map = Find.CurrentMap;
        if (map != null && (args["finish"]?.GetValue<bool>() ?? false)) Wildlife.Finish(map, Find.TickManager.TicksGame);
        return Wildlife.Drain();
    }

    internal static Dictionary<string, object> PackOp(JsonObject args)
    {
        Map map = GymOps.RequireMap();
        if (GymOps.OptionalStr(args, "how") == "break") return Break(map, args);
        PawnKindDef kind = DefDatabase<PawnKindDef>.GetNamed(GymOps.Str(args, "kind"));
        if (kind.RaceProps?.Animal != true) throw new ArgumentException($"{kind.defName} is not an animal");
        int count = Math.Clamp(GymOps.Int(args, "count"), 1, 32);
        List<Pawn> colonists = ColonyNeeds.ColonistsOf(map).Where(p => p.Spawned && !p.Downed).ToList();
        if (colonists.Count == 0) throw new InvalidOperationException("no standing colonist to send a pack at");
        IntVec3 anchor = colonists.RandomElement().Position;
        if (!SpawnCell(args, map, anchor, out IntVec3 root) && !CellFinder.TryFindRandomEdgeCellWith(c => c.Standable(map) && !c.Fogged(map)
                && map.reachability.CanReach(c, anchor, PathEndMode.OnCell, TraverseMode.PassDoors, Danger.Deadly), map, CellFinder.EdgeRoadChance_Animal, out root))
            throw new InvalidOperationException("no reachable cell for the pack");
        string how = GymOps.OptionalStr(args, "how") ?? "manhunter";
        if (how is not ("manhunter" or "hunt" or "tame" or "wild")) throw new ArgumentException($"unknown pack kind {how}");
        if (how == "tame")
        {
            root = colonists.RandomElement().Position;
        }
        var ids = new List<int>();
        for (int i = 0; i < count; i++)
        {
            Pawn animal = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, how == "tame" ? Faction.OfPlayer : null, forceGenerateNewPawn: true));
            if (!CellFinder.TryFindRandomSpawnCellForPawnNear(root, map, out IntVec3 cell)) cell = root;
            GenSpawn.Spawn(animal, cell, map);
            if (how == "hunt")
            {
                map.designationManager.AddDesignation(new Designation(animal, DesignationDefOf.Hunt));
            }
            else if (how == "wild")
            {
                if (args["food"] != null && animal.needs?.food != null) animal.needs.food.CurLevelPercentage = Math.Clamp(args["food"].GetValue<float>(), 0f, 1f);
            }
            else if (!animal.mindState.mentalStateHandler.TryStartMentalState(how == "tame" ? MentalStateDefOf.Manhunter : MentalStateDefOf.ManhunterPermanent, forced: true))
            {
                throw new InvalidOperationException($"{kind.defName} refused the manhunter state");
            }
            ids.Add(animal.thingIDNumber);
        }
        return new Dictionary<string, object> { ["ids"] = ids, ["cell"] = new[] { root.x, root.z } };
    }

    private static Dictionary<string, object> Break(Map map, JsonObject args)
    {
        MentalStateDef state = DefDatabase<MentalStateDef>.GetNamed(GymOps.OptionalStr(args, "state") ?? MentalStateDefOf.Berserk.defName);
        List<Pawn> calm = ColonyNeeds.ColonistsOf(map).Where(p => p.Spawned && !p.Downed && !p.InMentalState).ToList();
        if (calm.Count < 2) throw new InvalidOperationException("a break needs a colonist to break and another to respond");
        Pawn pawn = calm.RandomElement();
        if (!pawn.mindState.mentalStateHandler.TryStartMentalState(state, forced: true, forceWake: true)) throw new InvalidOperationException($"{pawn.LabelShort} refused {state.defName}");
        return new Dictionary<string, object> { ["ids"] = new[] { pawn.thingIDNumber }, ["state"] = state.defName };
    }

    internal static void Prepare(JsonObject args, List<Pawn> colonists)
    {
        if (args["engagement"] is not JsonObject spec || spec["colonists"] is not JsonArray list) return;
        for (int i = 0; i < Math.Min(list.Count, colonists.Count); i++)
        {
            if (list[i] is not JsonObject entry) throw new ArgumentException("engagement colonists entries must be objects");
            Pawn pawn = colonists[i];
            foreach (JsonNode name in entry["apparel"] as JsonArray ?? new JsonArray())
            {
                ThingDef def = DefDatabase<ThingDef>.GetNamed((string)name);
                if (def.apparel == null) throw new ArgumentException($"{def.defName} is not apparel");
                var apparel = (Apparel)ThingMaker.MakeThing(def, GenStuff.DefaultStuffFor(def));
                if (ApparelUtility.HasPartsToWear(pawn, def)) pawn.apparel.Wear(apparel, dropReplacedApparel: false);
            }
            if (entry["food"] != null && pawn.needs?.food != null) pawn.needs.food.CurLevelPercentage = Math.Clamp(entry["food"].GetValue<float>(), 0f, 1f);
            if (entry["injury"] != null) Injure(pawn, Math.Clamp(entry["injury"].GetValue<float>(), 0f, 0.8f));
        }
    }

    private static void Injure(Pawn pawn, float fraction)
    {
        float floor = 1f - fraction;
        for (int tries = 0; tries < 80 && !pawn.Downed && !pawn.Dead && pawn.health.summaryHealth.SummaryHealthPercent > floor; tries++)
        {
            BodyPartRecord part = pawn.health.hediffSet.GetNotMissingParts(depth: BodyPartDepth.Outside).Where(p => p.coverageAbs > 0f).RandomElementByWeight(p => p.coverageAbs);
            float amount = Rand.Range(3f, 7f);
            HediffDef hediff = HealthUtility.GetHediffDefFromDamage(DamageDefOf.Blunt, pawn, part);
            if (pawn.health.WouldDieAfterAddingHediff(hediff, part, amount * pawn.GetStatValue(StatDefOf.IncomingDamageFactor))) continue;
            var damage = new DamageInfo(DamageDefOf.Blunt, amount, 999f, -1f, null, part);
            damage.SetAllowDamagePropagation(false);
            pawn.TakeDamage(damage);
        }
    }

    internal static bool SpawnCell(JsonObject args, Map map, IntVec3 colonists, out IntVec3 cell)
    {
        cell = IntVec3.Invalid;
        JsonNode node = args["engagement"] is JsonObject spec ? spec["distance"] : args["distance"];
        if (node == null) return false;
        float distance = node.GetValue<float>();
        int radius = (int)Math.Ceiling(distance) + 4;
        return CellFinder.TryFindRandomCellNear(colonists, map, radius, c => c.Standable(map) && !c.Fogged(map) && Math.Abs(c.DistanceTo(colonists) - distance) <= 3f
            && map.reachability.CanReach(c, colonists, PathEndMode.OnCell, TraverseMode.PassDoors, Danger.Deadly), out cell);
    }
}
