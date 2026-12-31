using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace WaylithMinds.Colony;

internal sealed class WildMeal
{
    internal int Tick;
    internal int Animal;
    internal string AnimalLabel;
    internal int Food;
    internal string FoodLabel;
    internal float Nutrition;
    internal float Value;
    internal IntVec3 Cell;
}

internal sealed class StoresTotals
{
    internal float Lost;
    internal float FoodLost;
    internal float FoodLostValue;
    internal float WildEaten;
    internal float WildEatenValue;
    internal int WildMeals;
    internal int Hauled;
    internal int Opened;
    internal int Built;
    internal int FirstStore = -1;
    internal readonly HashSet<int> OpenJobs = new();
    internal readonly Dictionary<string, int> Fired = new();
    internal readonly List<WildMeal> Meals = new();
}

internal static class StoresLedger
{
    private const int MealsKept = 64;
    private static readonly Dictionary<int, StoresTotals> totals = new();

    static StoresLedger() => GameReset.Register(totals.Clear);

    internal static StoresTotals For(Map map)
    {
        if (!totals.TryGetValue(map.uniqueID, out StoresTotals found)) totals[map.uniqueID] = found = new StoresTotals();
        return found;
    }

    internal static void Fire(Map map, string step, int count = 1)
    {
        if (map == null || count <= 0) return;
        Dictionary<string, int> fired = For(map).Fired;
        fired[step] = fired.GetValueOrDefault(step) + count;
    }

    internal static bool Ours(Thing thing)
    {
        Map map = thing?.MapHeld;
        if (map == null || !map.IsPlayerHome || !thing.SpawnedOrAnyParentSpawned || thing is Corpse || thing.def.category != ThingCategory.Item
            || !thing.def.EverStorable(false)) return false;
        IntVec3 cell = thing.PositionHeld;
        return !cell.Fogged(map) && (StoreUtility.IsInAnyStorage(thing) || StorageCapacity.InColony(map, cell));
    }

    internal static bool OurCrop(Thing thing) => thing is Plant plant && plant.Spawned && plant.Map.IsPlayerHome && plant.Map.zoneManager.ZoneAt(plant.Position) is Zone_Growing;

    internal static void Worn(Map map, float before, float after)
    {
        if (before > after) For(map).Lost += before - after;
    }

    internal static void Rotted(Map map, float nutrition, float value)
    {
        StoresTotals found = For(map);
        found.Lost += value;
        found.FoodLost += nutrition;
        found.FoodLostValue += value;
    }

    internal static void Eaten(Map map, Pawn animal, Thing food, float nutrition, float value)
    {
        StoresTotals found = For(map);
        found.WildEaten += nutrition;
        found.WildEatenValue += value;
        found.WildMeals++;
        found.Meals.Add(new WildMeal { Tick = Find.TickManager.TicksGame, Animal = animal.thingIDNumber, AnimalLabel = animal.LabelShort, Food = food.thingIDNumber,
            FoodLabel = food.def.label, Nutrition = nutrition, Value = value, Cell = food.PositionHeld });
        if (found.Meals.Count > MealsKept) found.Meals.RemoveAt(0);
    }

    internal static void StoreSeen(Map map)
    {
        StoresTotals found = For(map);
        found.Built++;
        if (found.FirstStore < 0) found.FirstStore = Find.TickManager.TicksGame;
    }

    internal static float Worth(Thing thing) => thing.MarketValue * thing.stackCount;
}

[HarmonyPatch(typeof(Thing), nameof(Thing.TakeDamage))]
internal static class StoresWearObservation
{
    private static void Prefix(Thing __instance, DamageInfo dinfo, out (Map map, float value) __state)
    {
        __state = default;
        if ((dinfo.Def == DamageDefOf.Deterioration || dinfo.Def == DamageDefOf.Rotting) && StoresLedger.Ours(__instance)) __state = (__instance.MapHeld, StoresLedger.Worth(__instance));
    }

    private static void Postfix(Thing __instance, (Map map, float value) __state)
    {
        if (__state.map == null) return;
        try { StoresLedger.Worn(__state.map, __state.value, __instance.Destroyed ? 0f : StoresLedger.Worth(__instance)); }
        catch (Exception error) { Log.ErrorOnce($"{MindsMod.Tag} store wear observation failed: {error}", 0x5e01); }
    }
}

[HarmonyPatch(typeof(CompRottable), "TickInterval")]
internal static class StoresRotObservation
{
    private static void Prefix(CompRottable __instance, out (Map map, float nutrition, float value) __state)
    {
        __state = default;
        Thing parent = __instance.parent;
        if (parent is Corpse || !__instance.PropsRot.rotDestroys || !StoresLedger.Ours(parent)) return;
        __state = (parent.MapHeld, parent.def.IsNutritionGivingIngestible ? parent.GetStatValue(StatDefOf.Nutrition) * parent.stackCount : 0f, StoresLedger.Worth(parent));
    }

    private static void Postfix(CompRottable __instance, (Map map, float nutrition, float value) __state)
    {
        if (__state.map != null && __instance.parent.Destroyed) StoresLedger.Rotted(__state.map, __state.nutrition, __state.value);
    }
}

[HarmonyPatch(typeof(Thing), nameof(Thing.Ingested))]
internal static class StoresWildMealObservation
{
    private static void Prefix(Thing __instance, Pawn ingester, out (Map map, int count, float unit) __state)
    {
        __state = default;
        if (ingester?.RaceProps?.Animal != true || ingester.Faction != null || !(StoresLedger.Ours(__instance) || StoresLedger.OurCrop(__instance))) return;
        __state = (__instance.MapHeld, __instance.stackCount, __instance.MarketValue);
    }

    private static void Postfix(Thing __instance, Pawn ingester, float __result, (Map map, int count, float unit) __state)
    {
        if (__state.map == null) return;
        int left = __instance.Destroyed ? 0 : __instance.stackCount;
        float value = __instance is Plant ? __state.unit * Math.Min(1f, __result) : __state.unit * Math.Max(0, __state.count - left);
        StoresLedger.Eaten(__state.map, ingester, __instance, __result, value);
    }
}

[HarmonyPatch(typeof(Pawn_JobTracker), nameof(Pawn_JobTracker.EndCurrentJob))]
internal static class StoresHaulObservation
{
    private static void Prefix(Pawn ___pawn, JobCondition condition)
    {
        Job job = ___pawn?.CurJob;
        if (job == null || ___pawn.Faction != Faction.OfPlayer || ___pawn.Map?.IsPlayerHome != true) return;
        StoresTotals totals = StoresLedger.For(___pawn.Map);
        bool opening = totals.OpenJobs.Remove(job.loadID) || job.def == JobDefOf.Open;
        if (condition != JobCondition.Succeeded) return;
        if (opening) totals.Opened++;
        else if (job.def == JobDefOf.HaulToCell && job.haulMode == HaulMode.ToCellStorage || job.def == JobDefOf.HaulToContainer && job.targetB.Thing is IHaulDestination)
            totals.Hauled++;
    }
}

[HarmonyPatch(typeof(ZoneManager), nameof(ZoneManager.RegisterZone))]
internal static class StoresZoneObservation
{
    private static void Postfix(ZoneManager __instance, Zone newZone)
    {
        if (newZone is Zone_Stockpile && __instance.map?.IsPlayerHome == true) StoresLedger.StoreSeen(__instance.map);
    }
}

[HarmonyPatch(typeof(Building_Storage), nameof(Building_Storage.SpawnSetup))]
internal static class StoresBuildingObservation
{
    private static void Postfix(Building_Storage __instance, Map map, bool respawningAfterLoad)
    {
        if (!respawningAfterLoad && __instance.Faction == Faction.OfPlayer && map?.IsPlayerHome == true) StoresLedger.StoreSeen(map);
    }
}
