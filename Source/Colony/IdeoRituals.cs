using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace WaylithMinds.Colony;

internal sealed class RitualChance
{
    internal Precept_Ritual Ritual;
    internal RitualObligation Obligation;
    internal TargetInfo Target;
    internal float Utility;
    internal string Reason;
}

internal static class IdeoRituals
{
    private static readonly AccessTools.FieldRef<Dialog_BeginRitual, Dialog_BeginRitual.ActionCallback> Action =
        AccessTools.FieldRefAccess<Dialog_BeginRitual, Dialog_BeginRitual.ActionCallback>("action");
    private static readonly AccessTools.FieldRef<Dialog_BeginRitual, RitualRoleAssignments> Assignments =
        AccessTools.FieldRefAccess<Dialog_BeginRitual, RitualRoleAssignments>("assignments");
    private static readonly Dictionary<int, (int tick, RitualChance chance)> assessed = new();

    static IdeoRituals()
    {
        GameReset.Register(assessed.Clear);
    }

    internal static RitualChance Assess(Map map, ConcernInputs c, int now)
    {
        if (!IdeoValues.Active || map == null || c == null)
        {
            return null;
        }
        IdeologyConfig config = IdeoValues.Config;
        if (assessed.TryGetValue(map.uniqueID, out var known) && now - known.tick < config.RitualAssessTicks && now >= known.tick)
        {
            return known.chance;
        }
        RitualChance best = null;
        try
        {
            best = Best(map, c, now, config);
        }
        catch (Exception e)
        {
            Log.ErrorOnce($"{MindsMod.Tag} ritual assessment failed: {e}", 0x51a7);
        }
        assessed[map.uniqueID] = (now, best);
        return best;
    }

    private static RitualChance Best(Map map, ConcernInputs c, int now, IdeologyConfig config)
    {
        if (c.Threat || c.NutritionDays < config.RitualFoodDays || CrisisPlanner.Crisis(map) != null || Find.IdeoManager.GetActiveRituals(map).Count > 0)
        {
            return null;
        }
        if (ColonyMindComponent.For(map)?.cooldowns.Ready(Cooldowns.Ritual, now, config.RitualCooldownHours * GenDate.TicksPerHour) != true)
        {
            return null;
        }
        float gap = Math.Max(0f, config.RitualMoodTarget - c.AverageMood);
        RitualChance best = null;
        foreach (Ideo ideo in ColonyNeeds.ColonistsOf(map).Select(p => p.Ideo).Where(i => i != null).Distinct())
        {
            foreach (Precept_Ritual ritual in ideo.PreceptsListForReading.OfType<Precept_Ritual>())
            {
                if (ritual.behavior == null || ritual.obligationTargetFilter == null || ritual.def.isNonIdeoRitual && ritual.activeObligations.NullOrEmpty())
                {
                    continue;
                }
                if (!ritual.activeObligations.NullOrEmpty())
                {
                    foreach (RitualObligation obligation in ritual.activeObligations)
                    {
                        if (Usable(ritual, obligation, map) is TargetInfo target && (best == null || config.RitualObligation > best.Utility))
                        {
                            best = new RitualChance { Ritual = ritual, Obligation = obligation, Target = target, Utility = config.RitualObligation, Reason = "obligation" };
                        }
                    }
                    continue;
                }
                if (!ritual.isAnytime || ritual.RepeatPenaltyActive || gap <= 0f)
                {
                    continue;
                }
                float mood = BestMood(ritual);
                if (mood <= 0f)
                {
                    continue;
                }
                float utility = Math.Min(1f, gap * config.RitualMoodScale) * Math.Min(1f, mood / Math.Max(1f, config.RitualBestMoodScale));
                if ((best == null || utility > best.Utility) && Usable(ritual, null, map) is TargetInfo spot)
                {
                    best = new RitualChance { Ritual = ritual, Target = spot, Utility = utility, Reason = "mood" };
                }
            }
        }
        return best;
    }

    private static float BestMood(Precept_Ritual ritual)
    {
        RitualOutcomeEffectDef outcome = ritual.outcomeEffect?.def;
        if (outcome?.outcomeChances.NullOrEmpty() != false)
        {
            return 0f;
        }
        return outcome.outcomeChances.Where(o => o.positivityIndex > 0 && o.memory != null).Select(o => IdeoValues.Sustained(o.memory)).DefaultIfEmpty(0f).Max();
    }

    private static TargetInfo? Usable(Precept_Ritual ritual, RitualObligation obligation, Map map)
    {
        IEnumerable<TargetInfo> targets;
        try
        {
            targets = ritual.obligationTargetFilter.GetTargets(obligation, map).ToList();
        }
        catch (Exception)
        {
            return null;
        }
        foreach (TargetInfo target in targets)
        {
            if (target.Map != map || !ritual.CanUseTarget(target, obligation).canUse || ritual.behavior.CanStartRitualNow(target, ritual) != null)
            {
                continue;
            }
            return target;
        }
        return null;
    }

    internal static string Begin(Pawn pawn, ConcernInputs c, int now)
    {
        Map map = pawn.Map;
        RitualChance chance = Assess(map, c, now);
        if (chance == null)
        {
            return null;
        }
        Dialog_BeginRitual dialog = Prepared(chance);
        if (dialog == null || !dialog.CanBegin)
        {
            Refused(map, chance, "blocked: " + string.Join("; ", Issues(chance, map)));
            return null;
        }
        if (!Action(dialog)(Assignments(dialog)) || !Find.IdeoManager.GetActiveRituals(map).Any(lord => lord.Ritual == chance.Ritual))
        {
            Refused(map, chance, "no lord formed: " + (chance.Ritual.behavior.CanStartRitualNow(chance.Target, chance.Ritual) ?? "the behavior declined the target"));
            return null;
        }
        ColonyMindComponent.For(map)?.cooldowns.Mark(Cooldowns.Ritual, now);
        assessed.Remove(map.uniqueID);
        int people = Assignments(dialog).Participants.Count();
        string why = ("Minds_RitualWhy_" + chance.Reason).Translate(ConcernEvaluator.Number(c.AverageMood * 100f)).Resolve();
        return "Minds_DoRitual".Translate(chance.Ritual.LabelCap, people, why).Resolve();
    }

    private static readonly System.Reflection.MethodInfo BlockingIssues = AccessTools.Method(typeof(Dialog_BeginRitual), "BlockingIssues");

    private static readonly AccessTools.FieldRef<Dialog_BeginRitual, Dialog_BeginRitual.PawnFilter> Filter =
        AccessTools.FieldRefAccess<Dialog_BeginRitual, Dialog_BeginRitual.PawnFilter>("filter");

    private static Dialog_BeginRitual Prepared(RitualChance chance)
    {
        if (chance.Ritual.GetRitualBeginWindow(chance.Target, chance.Obligation) is not Dialog_BeginRitual dialog)
        {
            return null;
        }
        RitualRoleAssignments assignments = Assignments(dialog);
        assignments.FillPawns(Filter(dialog), chance.Target);
        RitualOutcomeEffectWorker outcome = chance.Ritual.outcomeEffect;
        foreach (RitualOutcomeComp comp in outcome?.def.comps ?? new List<RitualOutcomeComp>())
        {
            comp.Notify_AssignmentsChanged(assignments, outcome.DataForComp(comp));
        }
        return dialog;
    }

    private static IEnumerable<string> Issues(RitualChance chance, Map map)
    {
        if (Prepared(chance) is not Dialog_BeginRitual dialog)
        {
            return new[] { "no begin dialog" };
        }
        return (BlockingIssues?.Invoke(dialog, null) as IEnumerable<string> ?? Enumerable.Empty<string>()).Take(3).ToList();
    }

    private static void Refused(Map map, RitualChance chance, string why)
    {
        assessed.Remove(map.uniqueID);
        ColonyMindComponent.For(map)?.cooldowns.Mark(Cooldowns.Ritual, Find.TickManager.TicksGame - (IdeoValues.Config.RitualCooldownHours - RetryHours) * GenDate.TicksPerHour);
        Log.Message($"{MindsMod.Tag} {chance.Ritual.LabelCap} did not begin at {chance.Target}: {why}");
    }

    private const int RetryHours = 6;

    internal static string Reason(ConcernInputs c)
    {
        return c.RitualReason ?? "Minds_ConcernRitual".Translate().Resolve();
    }
}
