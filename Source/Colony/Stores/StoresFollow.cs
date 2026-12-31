using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace WaylithMinds.Colony;

internal static class StoresFollow
{
    internal static string Protect(ColonyMindComponent state, int now)
    {
        Map map = state.map;
        StoresConfig config = StoresConfig.Current;
        StoresComponent stores = StoresComponent.For(map);
        if (config == null || stores == null) return null;
        List<ShelterRow> wasting = Wasting(map, now, config);
        if (wasting.Count == 0) return null;
        List<Pawn> colonists = ColonyNeeds.ColonistsOf(map);
        Pawn actor = PawnPick.Best(colonists, WorkTypeDefOf.Construction, BuildPlanner.Anchor(map)) ?? PawnPick.Best(colonists, WorkTypeDefOf.Hauling, BuildPlanner.Anchor(map));
        if (actor == null) return null;
        var roofing = new List<int>();
        (int cells, int pillars) = Roof(stores, state, actor, now, config, roofing);
        int sheltered = Interim(stores, state, wasting, actor, now, config, false);
        if (cells == 0 && pillars == 0 && sheltered == 0) return null;
        if (roofing.Count > 0 && stores.askTick < 0)
        {
            stores.askTick = now;
            stores.askWhat = wasting[0].Thing.LabelShort;
            stores.askLoss = wasting.Sum(r => r.Loss);
        }
        stores.askZones.AddRange(roofing.Except(stores.askZones));
        StoresLedger.Fire(map, "follow");
        return "Minds_DoStoresFollow".Translate(cells, pillars, sheltered, wasting.Sum(r => r.Loss).ToString("0.0"), wasting[0].Thing.LabelShort).Resolve();
    }

    internal static void Pass(StoresComponent stores, ColonyMindComponent state, List<Pawn> colonists, int now)
    {
        if (stores.askTick < 0) return;
        StoresConfig config = StoresConfig.Current;
        Map map = state.map;
        Pawn actor = PawnPick.Best(colonists, WorkTypeDefOf.Construction, BuildPlanner.Anchor(map)) ?? colonists.FirstOrDefault(Authority.Able);
        if (actor == null) return;
        List<Zone_Stockpile> asked = map.zoneManager.AllZones.OfType<Zone_Stockpile>().Where(z => stores.askZones.Contains(z.ID)).ToList();
        if (asked.Count == 0)
        {
            stores.askTick = -1;
            stores.askZones.Clear();
            return;
        }
        int roofed = asked.Sum(z => z.Cells.Count(c => c.Roofed(map)));
        int total = asked.Sum(z => z.CellCount);
        if (roofed < config.Follow.BuiltShare * total)
        {
            Roof(stores, state, actor, now, config, new List<int>());
            return;
        }
        DecisionRecord.Write(actor, "stores", "Minds_DoStoresBuilt".Translate(GenDate.DaysPassedAt(stores.askTick) + 1, stores.askWhat, stores.askLoss.ToString("0.0"),
            string.Join(", ", asked.Select(z => z.label)), roofed, total, GenDate.DaysPassedAt(now) + 1).Resolve(), "Minds_StoresBuiltWhy".Translate(stores.askWhat).Resolve());
        StoresLedger.Fire(map, "built");
        stores.askTick = -1;
        stores.askZones.Clear();
        if (stores.Zone(StoresConfig.Interim) is Zone_Stockpile interim)
        {
            stores.zones.Remove(StoresConfig.Interim);
            ZoneService.Remove(interim);
        }
    }

    private static List<ShelterRow> Wasting(Map map, int now, StoresConfig config) => Shelter.Census(map, now).Rows
        .Where(r => r.Loss >= config.Follow.InterimMinLoss && !StoresLayout.Indoors(map, r.Thing.Position)).OrderByDescending(r => r.Loss).ThenBy(r => r.Thing.thingIDNumber).ToList();

    private static (int cells, int pillars) Roof(StoresComponent stores, ColonyMindComponent state, Pawn actor, int now, StoresConfig config, List<int> roofing)
    {
        Map map = state.map;
        int cells = 0, pillars = 0;
        foreach (string kind in config.Follow.Roofed)
        {
            if (stores.Zone(kind) is not Zone_Stockpile zone) continue;
            List<IntVec3> open = zone.Cells.Where(c => !c.Roofed(map) && !map.areaManager.BuildRoof[c] && !map.areaManager.NoRoof[c]).ToList();
            if (open.Count == 0) continue;
            List<IntVec3> walls = Pillars(map, state, zone, open, config.Follow.MaxPillars);
            var proposal = new RenovationProposal { Kind = Renovation.RoofStorage, TargetKind = "zone", TargetId = zone.ID, TargetLabel = zone.label };
            proposal.Cells.AddRange(open.Select(c => new RenovationCell(c.x, c.z)));
            proposal.Walls.AddRange(walls.Select(c => new RenovationCell(c.x, c.z)));
            if (!Renovation.Apply(map, proposal, state, now, actor.thingIDNumber)) continue;
            cells += open.Count(c => map.areaManager.BuildRoof[c]);
            pillars += walls.Count;
            roofing.Add(zone.ID);
        }
        return (cells, pillars);
    }

    private static List<IntVec3> Pillars(Map map, ColonyMindComponent state, Zone zone, List<IntVec3> open, int most)
    {
        float reach = RoofCollapseUtility.RoofMaxSupportDistance;
        List<IntVec3> holders = map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint).Concat(map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingFrame))
            .Where(t => t.def.entityDefToBuild is ThingDef { holdsRoof: true }).Select(t => t.Position).ToList();
        List<IntVec3> bare = open.Where(c => !RoofCollapseUtility.WithinRangeOfRoofHolder(c, map) && !holders.Any(h => h.InHorDistOf(c, reach))).ToList();
        var chosen = new List<IntVec3>();
        if (bare.Count == 0) return chosen;
        ThingDef stuff = GenStuff.DefaultStuffFor(ThingDefOf.Wall);
        HashSet<IntVec3> interaction = SiteSearch.InteractionCells(map);
        List<IntVec3> spots = zone.Cells.SelectMany(c => GenAdj.AdjacentCells.Select(d => c + d)).Distinct()
            .Where(c => c.InBounds(map) && !zone.ContainsCell(c) && map.zoneManager.ZoneAt(c) == null && c.GetEdifice(map) == null && !interaction.Contains(c)
                && !SiteSearch.Reserved(c, state) && BuildService.Placeable(map, ThingDefOf.Wall, c, Rot4.North, stuff)).OrderBy(c => c.x).ThenBy(c => c.z).ToList();
        while (bare.Count > 0 && chosen.Count < most)
        {
            IntVec3 best = spots.OrderByDescending(s => bare.Count(c => s.InHorDistOf(c, reach))).DefaultIfEmpty(IntVec3.Invalid).First();
            if (!best.IsValid || !bare.Any(c => best.InHorDistOf(c, reach))) break;
            chosen.Add(best);
            spots.Remove(best);
            bare.RemoveAll(c => best.InHorDistOf(c, reach));
        }
        return chosen;
    }

    internal static int Interim(StoresComponent stores, ColonyMindComponent state, List<ShelterRow> wasting, Pawn actor, int now, StoresConfig config, bool enclosed)
    {
        Map map = state.map;
        List<Thing> goods = Worst(wasting.Select(r => r.Thing).ToList(), config.Follow.InterimStacks);
        Zone_Stockpile zone = stores.Zone(StoresConfig.Interim);
        if (goods.Count == 0 || stores.declined.Contains(StoresConfig.Interim)) return 0;
        List<ThingDef> defs = goods.Select(t => t.def).Distinct().ToList();
        int want = goods.Count - (zone?.CellCount ?? 0);
        if (want > 0)
        {
            List<IntVec3> roofed = StoresLayout.Candidates(map, state, BuildPlanner.Anchor(map), config).Where(c => c.Roofed(map) && (!enclosed || StoresLayout.Indoors(map, c))).ToList();
            List<IntVec3> cells = StoresLayout.Pick(map, StoreKinds.Perishable, zone, roofed, want, BuildPlanner.Anchor(map), config);
            if (cells.Count > 0 && zone == null)
            {
                zone = ZoneService.Stockpile(state, StorageSettingsPreset.DefaultStockpile, cells, s => { ZoneService.Allow(s, defs, true); s.Priority = config.Priority(StoresConfig.Interim); },
                    "stores/" + StoresConfig.Interim, cells[0], actor.thingIDNumber, now);
                if (zone != null) stores.zones[StoresConfig.Interim] = zone.ID;
            }
            else if (cells.Count > 0) ZoneService.Grow(zone, cells);
        }
        if (zone == null) { state.Skip("stores", "no_roofed_ground", now); return 0; }
        ZoneService.Allow(zone.settings, defs.Concat(zone.settings.filter.AllowedThingDefs).Distinct().ToList(), true);
        return goods.Count(t => zone.Accepts(t));
    }

    internal static List<Thing> Worst(List<Thing> wasting, int most) => wasting.Take(most).ToList();
}
