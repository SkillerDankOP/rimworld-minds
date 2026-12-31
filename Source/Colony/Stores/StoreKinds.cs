using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace WaylithMinds.Colony;

internal static class StoreKinds
{
    internal const string Perishable = "perishable";
    internal const string Medicine = "medicine";
    internal const string Gear = "gear";
    internal const string Hazard = "hazard";
    internal const string Materials = "materials";
    internal const string Chunks = "chunks";
    internal static readonly string[] All = { Perishable, Medicine, Gear, Hazard, Materials, Chunks };

    private static readonly Dictionary<ThingDef, string> kinds = new();
    private static readonly Dictionary<string, List<ThingDef>> members = new();
    private static readonly Dictionary<ThingDef, bool> soleUse = new();

    static StoreKinds() => GameReset.Register(() => { kinds.Clear(); members.Clear(); soleUse.Clear(); });

    internal static bool Storable(ThingDef def) => def != null && def.category == ThingCategory.Item && def.EverStorable(false) && !def.IsCorpse;

    internal static string Of(ThingDef def)
    {
        if (!Storable(def)) return null;
        if (kinds.TryGetValue(def, out string known)) return known;
        string kind = def.thingCategories?.Any(c => c == ThingCategoryDefOf.Chunks || c.Parents.Contains(ThingCategoryDefOf.Chunks)) == true ? Chunks
            : def.HasAssignableCompFrom(typeof(CompExplosive)) ? Hazard
            : def.GetCompProperties<CompProperties_Rottable>() != null || def.IsNutritionGivingIngestible && !def.IsDrug ? Perishable
            : def.IsMedicine || def.IsDrug ? Medicine
            : def.IsWeapon || def.IsApparel ? Gear
            : Materials;
        kinds[def] = kind;
        return kind;
    }

    internal static List<ThingDef> Members(string kind)
    {
        if (members.TryGetValue(kind, out List<ThingDef> known)) return known;
        known = DefDatabase<ThingDef>.AllDefsListForReading.Where(d => Of(d) == kind).OrderBy(d => d.defName, StringComparer.Ordinal).ToList();
        members[kind] = known;
        return known;
    }

    internal static bool SoleUse(ThingDef def)
    {
        if (soleUse.TryGetValue(def, out bool known)) return known;
        known = Storable(def) && !def.IsStuff && !def.IsIngestible && !def.IsApparel && !def.IsWeapon && !def.IsMedicine && !def.IsDrug && def.minifiedDef == null
            && !def.HasAssignableCompFrom(typeof(CompStudiable)) && !def.HasAssignableCompFrom(typeof(CompHoldingPlatformTarget)) && !def.HasAssignableCompFrom(typeof(CompInteractable))
            && !def.HasAssignableCompFrom(typeof(CompUsable)) && !DefDatabase<RecipeDef>.AllDefsListForReading.Any(r => r.ingredients.Any(i => i.filter.Allows(def)));
        soleUse[def] = known;
        return known;
    }

    internal static FloatMenuOption OpenOption(Thing thing, Pawn pawn)
    {
        if (thing is not ThingWithComps withComps || !SoleUse(thing.def) || pawn == null) return null;
        foreach (ThingComp comp in withComps.AllComps)
        {
            if (comp is CompForbiddable) continue;
            List<FloatMenuOption> options;
            try { options = comp.CompFloatMenuOptions(pawn)?.ToList(); }
            catch (Exception) { continue; }
            FloatMenuOption usable = options?.FirstOrDefault(o => o != null && !o.Disabled && o.action != null);
            if (usable != null) return usable;
        }
        return null;
    }

    internal static bool Openable(Thing thing, Pawn pawn) => thing.def.category == ThingCategory.Item && (thing is IOpenable { CanOpen: true } || OpenOption(thing, pawn) != null);
}
