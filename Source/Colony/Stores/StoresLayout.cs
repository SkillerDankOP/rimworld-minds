using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace WaylithMinds.Colony;

internal static class StoresLayout
{
    internal static void Pass(StoresComponent stores, ColonyMindComponent state, List<Pawn> colonists, int now)
    {
        Map map = state.map;
        StoresConfig config = StoresConfig.Current;
        if (state.rooms.Count == 0 && now - stores.seen < config.Pass.FirstTicks) { state.Skip("stores", "rooms_unplanned", now); return; }
        IntVec3 anchor = BuildPlanner.Anchor(map);
        if (!anchor.IsValid) return;
        StoreSurvey survey = StoreSurveys.Of(map, now);
        Dictionary<string, int> need = Need(map, survey, config);
        List<IntVec3> candidates = null;
        Pawn actor = null;
        var done = new List<string>();
        foreach (string kind in StoreKinds.All)
        {
            Zone_Stockpile zone = stores.Zone(kind);
            if (stores.declined.Contains(kind) || !need.TryGetValue(kind, out int want) || want <= 0) continue;
            want = Math.Clamp(want, config.Layout.MinCells, kind == StoreKinds.Chunks ? config.Layout.ChunkCells : config.Layout.MaxCells);
            int have = zone?.CellCount ?? 0;
            if (have >= want) continue;
            candidates ??= Candidates(map, state, anchor, config);
            List<IntVec3> cells = Pick(map, kind, zone, candidates, Math.Min(want - have, config.Layout.GrowCells), anchor, config);
            if (cells.Count == 0) { state.Skip("stores", "no_site:" + kind, now); continue; }
            actor ??= PawnPick.Best(colonists, WorkTypeDefOf.Hauling, anchor) ?? colonists.FirstOrDefault(Authority.Able);
            if (actor == null) { state.Skip("stores", "no_actor", now); return; }
            if (zone == null)
            {
                zone = ZoneService.Stockpile(state, StorageSettingsPreset.DefaultStockpile, cells, s => Configure(s, kind, config), "stores/" + kind, cells[0], actor.thingIDNumber, now);
                if (zone == null) continue;
                stores.zones[kind] = zone.ID;
            }
            else ZoneService.Grow(zone, cells);
            candidates.RemoveAll(cells.Contains);
            int roofed = zone.Cells.Count(c => c.Roofed(map));
            done.Add("Minds_StoresLaid".Translate(("Minds_StoresKind_" + kind).Translate(), zone.CellCount, roofed, Standing(map, zone, kind, config).Label()).Resolve());
        }
        foreach (string kind in StoreKinds.All)
        {
            if (stores.Zone(kind) is not Zone_Stockpile zone) continue;
            StoragePriority wanted = Standing(map, zone, kind, config);
            if (zone.settings.Priority != wanted && (zone.settings.Priority == config.Priority(kind) || zone.settings.Priority == Exposed(kind, config))) zone.settings.Priority = wanted;
        }
        if (done.Count == 0) return;
        StoresLedger.Fire(map, "layout", done.Count);
        DecisionRecord.Write(actor, "stores", "Minds_DoStoresLayout".Translate(string.Join("; ", done)).Resolve(),
            "Minds_StoresLayoutWhy".Translate(survey.Count, survey.OpenCount, survey.Loss.ToString("0.0")).Resolve());
    }

    private static Dictionary<string, int> Need(Map map, StoreSurvey survey, StoresConfig config)
    {
        var need = survey.Slots.ToDictionary(p => p.Key, p => (int)Math.Ceiling(p.Value * config.Layout.Margin));
        var ripening = new Dictionary<ThingDef, float>();
        foreach (Zone_Growing field in map.zoneManager.AllZones.OfType<Zone_Growing>())
        {
            foreach (IntVec3 cell in field.Cells)
            {
                if (cell.GetPlant(map) is Plant plant && plant.def.plant?.harvestedThingDef is ThingDef product && plant.Growth >= config.Layout.HarvestGrowth)
                    ripening[product] = ripening.GetValueOrDefault(product) + plant.def.plant.harvestYield;
            }
        }
        foreach ((ThingDef product, float yield) in ripening)
        {
            if (StoreKinds.Of(product) is string kind) need[kind] = need.GetValueOrDefault(kind) + (int)Math.Ceiling(yield / Math.Max(1, product.stackLimit));
        }
        return need;
    }

    private static void Configure(StorageSettings settings, string kind, StoresConfig config)
    {
        ZoneService.Allow(settings, StoreKinds.Members(kind), true);
        settings.Priority = Exposed(kind, config);
    }

    private static StoragePriority Standing(Map map, Zone zone, string kind, StoresConfig config) =>
        zone.Cells.Count(c => c.Roofed(map)) >= config.Follow.BuiltShare * zone.CellCount ? config.Priority(kind) : Exposed(kind, config);

    private static StoragePriority Exposed(string kind, StoresConfig config) => (StoragePriority)Math.Min((int)config.Priority(kind), (int)config.Priority(StoresConfig.Exposed));

    internal static List<IntVec3> Candidates(Map map, ColonyMindComponent state, IntVec3 anchor, StoresConfig config)
    {
        HashSet<IntVec3> interaction = SiteSearch.InteractionCells(map);
        return SiteSearch.Radial(map, anchor, config.Layout.Radius, config.Layout.SiteChecks).Where(c => c.InBounds(map) && !c.Fogged(map)
            && Designator_ZoneAdd.IsZoneableCell(c, map).Accepted && map.zoneManager.ZoneAt(c) == null && c.GetEdifice(map) == null && c.Standable(map)
            && !c.GetTerrain(map).IsWater && !c.GetThingList(map).Any(t => t is Blueprint or Frame || t is Plant { def.plant.IsTree: true })
            && !interaction.Contains(c) && !SiteSearch.Reserved(c, state) && (c.Roofed(map) || !SitePlan.Growth(map, c)) && !Sleeping(c.GetRoom(map))).ToList();
    }

    private static bool Sleeping(Room room) => room != null && !room.UsesOutdoorTemperature && room.ContainedBeds.Any();

    internal static bool Indoors(Map map, IntVec3 cell)
    {
        Room room = cell.GetRoom(map);
        return room != null && !room.UsesOutdoorTemperature && cell.Roofed(map);
    }

    internal static List<IntVec3> Pick(Map map, string kind, Zone zone, List<IntVec3> candidates, int count, IntVec3 anchor, StoresConfig config)
    {
        List<IntVec3> heat = kind == StoreKinds.Hazard ? map.listerBuildings.allBuildingsColonist
            .Where(b => b.def.HasAssignableCompFrom(typeof(CompHeatPusher)) || b.def.HasAssignableCompFrom(typeof(CompFireOverlay))).Select(b => b.Position).ToList() : null;
        var pool = candidates.Where(c => heat == null || !heat.Any(h => h.InHorDistOf(c, config.Layout.HazardClearance))).ToHashSet();
        var chosen = new List<IntVec3>();
        while (chosen.Count < count && pool.Count > 0)
        {
            bool Touches(IntVec3 c) => GenAdj.CardinalDirections.Any(d => chosen.Contains(c + d) || zone != null && zone.ContainsCell(c + d));
            IEnumerable<IntVec3> next = chosen.Count == 0 && zone == null ? pool : pool.Where(Touches);
            IntVec3 best = next.OrderBy(c => Rank(map, kind, c, anchor)).ThenBy(c => c.x).ThenBy(c => c.z).DefaultIfEmpty(IntVec3.Invalid).First();
            if (!best.IsValid) break;
            chosen.Add(best);
            pool.Remove(best);
        }
        return chosen;
    }

    private static float Rank(Map map, string kind, IntVec3 cell, IntVec3 anchor)
    {
        bool roofed = cell.Roofed(map);
        bool indoors = Indoors(map, cell);
        float distance = cell.DistanceTo(anchor);
        return kind switch
        {
            StoreKinds.Chunks => (roofed ? 1000f : 0f) + distance,
            StoreKinds.Perishable or StoreKinds.Medicine => (roofed ? 0f : 1000f) + (indoors ? 0f : 500f) + Math.Max(-20f, cell.GetTemperature(map)) * 4f + distance,
            _ => (roofed ? 0f : 1000f) + distance,
        };
    }
}
