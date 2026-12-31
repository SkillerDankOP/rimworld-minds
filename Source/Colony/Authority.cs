using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;
using WaylithMinds.Narrative;

namespace WaylithMinds.Colony;

internal static class Authority
{
    internal const string MoralistTag = "Moralist";
    private const string ExpectationsThought = "Expectations";
    private static readonly List<Thought> moodThoughts = new();
    private static ThoughtDef expectations;

    internal sealed class Holder
    {
        internal Pawn Pawn;
        internal Precept_Role Role;
        internal bool Speaker;
        internal string Why;

        internal string Title => Role != null ? Role.LabelCap : Speaker ? "Minds_RoleSpeaker".Translate().Resolve() : null;
    }

    internal static bool Able(Pawn pawn)
    {
        return pawn != null && pawn.Spawned && !pawn.Dead && !pawn.Downed && !pawn.InMentalState && pawn.IsFreeColonist;
    }

    internal static Precept_Role RoleOf(Pawn pawn)
    {
        if (!ModsConfig.IdeologyActive || pawn?.Ideo == null)
        {
            return null;
        }
        Precept_Role role = pawn.Ideo.GetRole(pawn);
        return role != null && role.Active ? role : null;
    }

    internal static bool IsMoralist(Precept_Role role)
    {
        return role?.def.roleTags?.Contains(MoralistTag) == true;
    }

    internal static Holder Leader(List<Pawn> colonists, Pawn speaker)
    {
        Pawn absent = null;
        foreach (Pawn pawn in colonists)
        {
            Precept_Role role = RoleOf(pawn);
            if (role?.def.leaderRole != true)
            {
                continue;
            }
            if (Able(pawn))
            {
                return new Holder { Pawn = pawn, Role = role };
            }
            absent = pawn;
        }
        if (speaker == null)
        {
            return null;
        }
        string why = absent != null
            ? "Minds_SpeakerLeaderAway".Translate(absent.LabelShort, speaker.LabelShort, Standing(speaker, colonists)).Resolve()
            : "Minds_SpeakerNoLeader".Translate(speaker.LabelShort, Standing(speaker, colonists)).Resolve();
        return new Holder { Pawn = speaker, Speaker = true, Why = why };
    }

    internal static Holder Moralist(List<Pawn> colonists, Holder leader)
    {
        foreach (Pawn pawn in colonists)
        {
            Precept_Role role = RoleOf(pawn);
            if (IsMoralist(role) && Able(pawn))
            {
                return new Holder { Pawn = pawn, Role = role };
            }
        }
        return leader;
    }

    internal static (Precept_Role role, List<Pawn> candidates) Vacancy(List<Pawn> colonists)
    {
        Ideo ideo = ModsConfig.IdeologyActive ? Faction.OfPlayer?.ideos?.PrimaryIdeo : null;
        if (ideo == null)
        {
            return (null, null);
        }
        foreach (Precept_Role role in ideo.RolesListForReading.Where(role => role is Precept_RoleSingle && (role.def.leaderRole || IsMoralist(role))).OrderByDescending(role => role.def.leaderRole))
        {
            if (!role.Active || role.ChosenPawnSingle() != null)
            {
                continue;
            }
            float gain = colonists.Sum(pawn => VacancyCost(role, pawn));
            List<Pawn> candidates = colonists.Where(pawn => Able(pawn) && Fits(role, pawn) && Pays(role, pawn, gain))
                .OrderByDescending(pawn => Score(pawn, colonists)).ThenBy(pawn => pawn.thingIDNumber).ToList();
            if (candidates.Count > 0)
            {
                return (role, candidates);
            }
        }
        return (null, null);
    }

    private static bool Fits(Precept_Role role, Pawn pawn)
    {
        return pawn.IsFreeNonSlaveColonist && pawn.Ideo == role.ideo && pawn.Ideo.GetRole(pawn) == null && role.RequirementsMet(pawn)
            && (!role.def.leaderRole || pawn.Ideo == Faction.OfPlayer.ideos.PrimaryIdeo);
    }

    internal static bool Claim(Precept_Role role, Pawn pawn)
    {
        if (role == null || pawn?.MapHeld == null || !role.Active || role.ChosenPawnSingle() != null || !Fits(role, pawn)
            || !Pays(role, pawn, ColonyNeeds.ColonistsOf(pawn.MapHeld).Sum(colonist => VacancyCost(role, colonist))))
        {
            return false;
        }
        role.Assign(pawn, addThoughts: true);
        return role.IsAssigned(pawn);
    }

    private static bool Pays(Precept_Role role, Pawn pawn, float gain)
    {
        float apparel = pawn.apparel != null && role.apparelRequirements?.Any(need => need.requirement != null && !need.requirement.IsMet(pawn)) == true
            ? -StageMood(ThoughtDefOf.IdeoRoleApparelRequirementNotMet, 0) : 0f;
        MentalBreaker breaker = pawn.mindState?.mentalBreaker;
        float slack = pawn.needs?.mood == null || breaker == null ? 1f : pawn.needs.mood.CurInstantLevel - breaker.BreakThresholdMinor;
        return Concerns.RolePays(gain, VacancyCost(role, pawn), ExpectationCost(role, pawn) + apparel, slack, PlannerWeights.Deliberation.RoleMoodMargin);
    }

    private static float VacancyCost(Precept_Role role, Pawn pawn)
    {
        if (pawn.needs?.mood?.thoughts == null)
        {
            return 0f;
        }
        moodThoughts.Clear();
        pawn.needs.mood.thoughts.GetAllMoodThoughts(moodThoughts);
        return -moodThoughts.Where(thought => thought is Thought_IdeoRoleEmpty empty && empty.Role == role).Sum(thought => thought.MoodOffset());
    }

    private static float ExpectationCost(Precept_Role role, Pawn pawn)
    {
        expectations ??= DefDatabase<ThoughtDef>.GetNamedSilentFail(ExpectationsThought);
        ExpectationDef now = ExpectationsUtility.CurrentExpectationFor(pawn);
        if (expectations == null || now == null || role.def.expectationsOffset == 0 || MoveColonyUtility.TitleAndRoleRequirementsGracePeriodActive)
        {
            return 0f;
        }
        ExpectationDef raised = ExpectationsUtility.ExpectationForOrder(Math.Max(now.order + role.def.expectationsOffset, 0), forRole: true) ?? now;
        return StageMood(expectations, now.thoughtStage) - StageMood(expectations, raised.thoughtStage);
    }

    private static float StageMood(ThoughtDef thought, int stage)
    {
        return thought?.stages == null || stage < 0 || stage >= thought.stages.Count ? 0f : thought.stages[stage].baseMoodEffect;
    }

    internal static Holder ForWork(WorkTypeDef work, List<Pawn> colonists)
    {
        foreach (Pawn pawn in colonists)
        {
            Precept_Role role = RoleOf(pawn);
            if (role != null && !role.def.leaderRole && Covers(role, work) && Able(pawn) && !pawn.WorkTypeIsDisabled(work))
            {
                return new Holder { Pawn = pawn, Role = role };
            }
        }
        Pawn best = PawnPick.Best(colonists, work);
        return best == null ? null : new Holder { Pawn = best };
    }

    internal static bool Covers(Precept_Role role, WorkTypeDef work)
    {
        if ((role.def.roleRequiredWorkTags & work.workTags) != WorkTags.None)
        {
            return true;
        }
        return role.def.roleRequirements?.OfType<RoleRequirement_MinSkillAny>()
            .Any(requirement => requirement.skills?.Any(skill => work.relevantSkills?.Contains(skill.skill) == true) == true) == true;
    }

    internal static float Skill(Pawn pawn, WorkTypeDef work)
    {
        if (pawn.skills == null || work.relevantSkills.NullOrEmpty())
        {
            return 0f;
        }
        WorkWeights weights = PlannerWeights.Work;
        float total = 0f;
        foreach (SkillDef skill in work.relevantSkills)
        {
            SkillRecord record = pawn.skills.GetSkill(skill);
            total += record.Level + (record.passion == Passion.Major ? weights.MajorPassionBonus : record.passion == Passion.Minor ? weights.MinorPassionBonus : 0f);
        }
        return total / work.relevantSkills.Count;
    }

    internal static Pawn Speaker(List<Pawn> colonists, int chosen)
    {
        Pawn current = chosen < 0 ? null : colonists.FirstOrDefault(pawn => pawn.thingIDNumber == chosen);
        if (current != null && Able(current))
        {
            return current;
        }
        return colonists.Where(Able).OrderByDescending(pawn => Score(pawn, colonists)).ThenBy(pawn => pawn.thingIDNumber).FirstOrDefault();
    }

    private static float Score(Pawn pawn, List<Pawn> colonists)
    {
        DeliberationWeights weights = PlannerWeights.Deliberation;
        float social = pawn.skills?.GetSkill(SkillDefOf.Social).Level ?? 0f;
        return weights.SpeakerSocial * social + weights.SpeakerOpinion * Regard(pawn, colonists);
    }

    internal static float Regard(Pawn pawn, List<Pawn> colonists)
    {
        return Regard(pawn, colonists, out _, out _);
    }

    internal static float Regard(Pawn pawn, List<Pawn> colonists, out Pawn holder, out MindBelief strongest)
    {
        holder = null;
        strongest = null;
        List<Pawn> others = colonists.Where(other => other != pawn && other.relations != null).ToList();
        if (others.Count == 0)
        {
            return 0f;
        }
        float sum = 0f;
        float best = 0f;
        foreach (Pawn other in others)
        {
            float belief = Beliefs.Regard(other, pawn, Beliefs.Authority, out MindBelief held);
            sum += other.relations.OpinionOf(pawn) + belief;
            if (held != null && Math.Abs(belief) > Math.Abs(best))
            {
                best = belief;
                holder = other;
                strongest = held;
            }
        }
        return sum / others.Count;
    }

    internal static string Standing(Pawn pawn, List<Pawn> colonists)
    {
        int social = pawn.skills?.GetSkill(SkillDefOf.Social).Level ?? 0;
        float regard = Regard(pawn, colonists, out Pawn holder, out MindBelief strongest);
        string standing = "Minds_SpeakerStanding".Translate(social, regard.ToString("+0;-0;0", CultureInfo.InvariantCulture)).Resolve();
        return strongest == null ? standing : "Minds_RequestWhyMind".Translate(standing, Beliefs.Why(holder, strongest)).Resolve();
    }

    internal static List<Dictionary<string, object>> Report(Map map)
    {
        var holders = new List<Dictionary<string, object>>();
        List<Pawn> colonists = ColonyNeeds.ColonistsOf(map);
        foreach (Pawn pawn in colonists)
        {
            Precept_Role role = RoleOf(pawn);
            if (role != null)
            {
                holders.Add(new Dictionary<string, object> { ["id"] = pawn.thingIDNumber, ["name"] = pawn.LabelShort, ["role"] = role.def.defName, ["title"] = role.LabelCap, ["able"] = Able(pawn) });
            }
        }
        return holders;
    }
}

internal static class PawnPick
{
    internal static bool Fits(Pawn pawn, WorkTypeDef work)
    {
        return Authority.Able(pawn) && pawn.workSettings?.EverWork == true && !pawn.WorkTypeIsDisabled(work) && !pawn.Drafted && pawn.CurJob?.playerForced != true;
    }

    internal static IEnumerable<Pawn> Ranked(IEnumerable<Pawn> pawns, WorkTypeDef work, IntVec3? near = null)
    {
        return pawns.Where(pawn => Fits(pawn, work))
            .OrderBy(pawn => pawn.health.HasHediffsNeedingTend() ? 1 : 0)
            .ThenByDescending(pawn => Authority.Skill(pawn, work))
            .ThenByDescending(pawn => Passion(pawn, work))
            .ThenBy(pawn => near.HasValue ? pawn.Position.DistanceToSquared(near.Value) : 0)
            .ThenBy(pawn => Deliberation.Idle(pawn) ? 0 : 1)
            .ThenBy(pawn => pawn.thingIDNumber);
    }

    internal static Pawn Best(IEnumerable<Pawn> pawns, WorkTypeDef work, IntVec3? near = null)
    {
        return Ranked(pawns, work, near).FirstOrDefault();
    }

    private static int Passion(Pawn pawn, WorkTypeDef work)
    {
        if (pawn.skills == null || work.relevantSkills.NullOrEmpty())
        {
            return 0;
        }
        return work.relevantSkills.Max(skill => (int)pawn.skills.GetSkill(skill).passion);
    }
}
