using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;

namespace WaylithMinds.Colony;

internal static class StoresWild
{
    internal static void Pass(StoresComponent stores, ColonyMindComponent state, List<Pawn> colonists, int now)
    {
        Map map = state.map;
        StoresConfig config = StoresConfig.Current;
        List<WildMeal> meals = StoresLedger.For(map).Meals.Where(m => m.Tick > stores.wildSeen && now - m.Tick <= config.Wild.WindowTicks).ToList();
        float nutrition = meals.Sum(m => m.Nutrition);
        if (nutrition < config.Wild.MinNutrition || !state.cooldowns.Ready(Cooldowns.StoresWild, now, config.Wild.AnimalTicks)) return;
        Pawn actor = PawnPick.Best(colonists, WorkTypeDefOf.Hauling, meals[^1].Cell) ?? colonists.FirstOrDefault(Authority.Able);
        if (actor == null) return;
        state.cooldowns.Mark(Cooldowns.StoresWild, now);
        stores.wildSeen = meals.Max(m => m.Tick);
        List<Thing> food = map.listerThings.ThingsInGroup(ThingRequestGroup.FoodSourceNotPlantOrTree)
            .Where(t => t.Spawned && StoresLedger.Ours(t) && !StoresLayout.Indoors(map, t.Position)).OrderByDescending(StoresLedger.Worth).ThenBy(t => t.thingIDNumber).ToList();
        int moved = food.Count == 0 ? 0 : StoresFollow.Interim(stores, state, food.Select(t => Shelter.Row(t, map) ?? new ShelterRow { Thing = t, Value = StoresLedger.Worth(t) }).ToList(),
            actor, now, config, true);
        var actions = new List<string> { moved > 0 ? "Minds_StoresWildIndoors".Translate(moved).Resolve() : "Minds_StoresWildNoRoom".Translate().Resolve() };
        List<Pawn> animals = meals.Select(m => m.Animal).Distinct().Select(id => map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == id))
            .Where(p => p != null && !p.Dead && p.Faction == null && map.designationManager.DesignationOn(p, DesignationDefOf.Hunt) == null).ToList();
        List<Pawn> hunted = animals.Where(a => Wildlife.Quarry(a, colonists, map)).ToList();
        foreach (Pawn animal in hunted) map.designationManager.AddDesignation(new Designation(animal, DesignationDefOf.Hunt));
        if (hunted.Count > 0) actions.Add("Minds_StoresWildHunt".Translate(string.Join(", ", hunted.Select(a => a.LabelShort))).Resolve());
        if (animals.Count > hunted.Count) actions.Add("Minds_StoresWildLeft".Translate(string.Join(", ", animals.Except(hunted).Select(a => a.LabelShort))).Resolve());
        StoresLedger.Fire(map, "wild");
        StoresLedger.Fire(map, "wild_hunt", hunted.Count);
        StoresLedger.Fire(map, "wild_indoors", moved);
        DecisionRecord.Write(actor, "stores", "Minds_DoStoresWild".Translate(string.Join(", ", meals.Select(m => m.AnimalLabel).Distinct()), string.Join(", ", meals.Select(m => m.FoodLabel).Distinct()),
            nutrition.ToString("0.00"), meals.Sum(m => m.Value).ToString("0"), string.Join("; ", actions)).Resolve(), "Minds_StoresWildWhy".Translate(food.Count).Resolve());
    }
}
