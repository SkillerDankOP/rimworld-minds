using System.Linq;
using RimWorld;
using Verse;
using Verse.AI.Group;

namespace WaylithMinds.Society;

internal static class Groups
{
    internal static bool Member(Pawn pawn) => pawn != null && !pawn.Dead && pawn.RaceProps.Humanlike;

    internal static Pawn Leader(Lord lord)
    {
        if (lord?.ownedPawns == null)
        {
            return null;
        }
        Pawn chief = lord.faction?.leader;
        if (lord.ownedPawns.Contains(chief) && Member(chief) && !chief.Downed)
        {
            return chief;
        }
        return lord.ownedPawns.Where(p => Member(p) && !p.Downed)
            .OrderByDescending(p => p.royalty?.MostSeniorTitle?.def.seniority ?? -1)
            .ThenByDescending(p => p.kindDef.combatPower)
            .ThenByDescending(p => p.skills?.GetSkill(SkillDefOf.Social)?.Level ?? 0)
            .ThenBy(p => p.thingIDNumber)
            .FirstOrDefault();
    }

    internal static float Clamp(float value, float min, float max) => value < min ? min : value > max ? max : value;
}
