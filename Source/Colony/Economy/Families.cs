using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace WaylithMinds.Colony.Economy;

internal static class Families
{
    internal const string Head = "head";
    internal const string Face = "face";
    internal const string Shell = "shell";
    internal const string Middle = "middle";
    internal const string Torso = "torso";
    internal const string Legs = "legs";
    internal const string Belt = "belt";
    internal const string Worn = "worn_other";
    internal const string Weapon = "weapon";
    internal const string Meal = "meal";
    internal const string Medicine = "medicine";
    internal const string Other = "other";

    private static readonly Dictionary<ThingDef, string> known = new();

    static Families()
    {
        GameReset.Register(known.Clear);
    }

    internal static string Of(ThingDef def)
    {
        if (def == null) return Other;
        if (known.TryGetValue(def, out string family)) return family;
        return known[def] = Classify(def);
    }

    internal static bool Kept(string family) => family is Head or Face or Shell or Middle or Torso or Legs or Belt or Worn or Weapon;

    private static string Classify(ThingDef def)
    {
        if (def.apparel is ApparelProperties apparel)
        {
            List<ApparelLayerDef> layers = apparel.layers ?? new List<ApparelLayerDef>();
            List<BodyPartGroupDef> groups = apparel.bodyPartGroups ?? new List<BodyPartGroupDef>();
            if (layers.Contains(ApparelLayerDefOf.Belt)) return Belt;
            if (groups.Contains(BodyPartGroupDefOf.Torso))
                return layers.Contains(ApparelLayerDefOf.OnSkin) ? Torso : layers.Contains(ApparelLayerDefOf.Shell) ? Shell : Middle;
            if (groups.Contains(BodyPartGroupDefOf.Legs)) return Legs;
            if (layers.Contains(ApparelLayerDefOf.Overhead) || groups.Contains(BodyPartGroupDefOf.FullHead) || groups.Contains(BodyPartGroupDefOf.UpperHead)) return Head;
            if (layers.Contains(ApparelLayerDefOf.EyeCover) || groups.Contains(BodyPartGroupDefOf.Eyes)) return Face;
            return Worn;
        }
        if (Readiness.Weapon(def)) return Weapon;
        if (def.IsMedicine) return Medicine;
        if (def.ingestible?.IsMeal == true) return Meal;
        return Other;
    }

    internal static int SlotsFor(string family, List<Pawn> colonists) => family == Weapon
        ? colonists.Count(p => !p.WorkTagIsDisabled(WorkTags.Violent))
        : Kept(family) ? colonists.Count : 0;
}
