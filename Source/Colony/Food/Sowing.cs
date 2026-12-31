using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using RimWorld;
using Verse;
using Verse.AI;

namespace WaylithMinds.Colony;

internal static class Sowing
{
    private static int indexed = -1;
    private static Dictionary<ThingDef, List<ThingDef>> unlockers = new();
    private static readonly Dictionary<System.Type, FieldInfo[]> fields = new();

    internal static bool Available(ThingDef crop, Map map) => crop?.plant != null && map != null && Command_SetPlantToGrow.IsPlantAvailable(crop, map);

    internal static bool KnownConditions(ThingDef crop, Map map)
    {
        PlantProperties plant = crop?.plant;
        if (plant == null || map == null || !plant.Sowable) return false;
        if (plant.sowResearchPrerequisites?.Any(r => !r.IsFinished) == true) return false;
        if (plant.mustBePermanentDarknessToSow && !map.gameConditionManager.IsAlwaysDarkOutside) return false;
        return !plant.mustBeWildToSow || map.wildPlantSpawner.AllWildPlants.Contains(crop);
    }

    internal static bool Gated(ThingDef crop, Map map) => KnownConditions(crop, map) && !Available(crop, map);

    internal static List<ThingDef> Unlockers(ThingDef crop)
    {
        Index();
        return crop != null && unlockers.TryGetValue(crop, out List<ThingDef> list) ? list : new List<ThingDef>();
    }

    private static void Index()
    {
        if (indexed == DefDatabase<ThingDef>.AllDefsListForReading.Count) return;
        var found = new Dictionary<ThingDef, List<ThingDef>>();
        foreach (ThingDef item in DefDatabase<ThingDef>.AllDefsListForReading.Where(d => d.category == ThingCategory.Item && d.comps != null))
        {
            foreach (ThingDef crop in item.comps.SelectMany(Named).Where(d => d.plant != null).Distinct())
            {
                if (!found.TryGetValue(crop, out List<ThingDef> list)) found[crop] = list = new List<ThingDef>();
                if (!list.Contains(item)) list.Add(item);
            }
        }
        foreach (List<ThingDef> list in found.Values) list.Sort((a, b) => string.CompareOrdinal(a.defName, b.defName));
        unlockers = found;
        indexed = DefDatabase<ThingDef>.AllDefsListForReading.Count;
    }

    internal static IEnumerable<ThingDef> Named(CompProperties props)
    {
        if (props == null) yield break;
        System.Type type = props.GetType();
        if (!fields.TryGetValue(type, out FieldInfo[] list))
        {
            fields[type] = list = type.GetFields(BindingFlags.Public | BindingFlags.Instance)
                .Where(f => f.FieldType == typeof(ThingDef) || typeof(IEnumerable<ThingDef>).IsAssignableFrom(f.FieldType)).ToArray();
        }
        foreach (FieldInfo field in list)
        {
            object value = field.GetValue(props);
            if (value is ThingDef single) yield return single;
            else if (value is IEnumerable many)
                foreach (ThingDef def in many.OfType<ThingDef>()) yield return def;
        }
    }

    internal static bool Use(Pawn pawn, Thing item, ThingDef crop)
    {
        if (item is not ThingWithComps owner || pawn?.jobs == null || pawn.Drafted || !pawn.CanReserveAndReach(item, PathEndMode.Touch, Danger.Some)) return false;
        foreach (ThingComp comp in owner.AllComps.Where(c => Named(c.props).Contains(crop)))
        {
            foreach (FloatMenuOption option in comp.CompFloatMenuOptions(pawn) ?? Enumerable.Empty<FloatMenuOption>())
            {
                if (option == null || option.Disabled || option.action == null) continue;
                option.action();
                return pawn.CurJob?.targetA.Thing == item || pawn.jobs.jobQueue.Any(q => q.job.targetA.Thing == item);
            }
        }
        return false;
    }

    internal static bool Sown(Map map, ThingDef crop) => map.listerThings.ThingsOfDef(crop).OfType<Plant>().Any(p => p.Spawned && p.sown);
}
