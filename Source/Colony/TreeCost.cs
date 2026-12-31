using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using RimWorld;
using Verse;

namespace WaylithMinds.Colony;

internal static class TreeCost
{
    private static int[] thresholds;
    private static float expireDays;
    private static string unbound;

    internal static float MoodDays(List<Pawn> colonists, Map map, Pawn cutter, int extra)
    {
        if (!ModsConfig.IdeologyActive || !Bind())
        {
            return 0f;
        }
        int count = map.treeDestructionTracker.PlayerResponsibleTreeDestructionCount + extra;
        float total = 0f;
        foreach (Pawn pawn in colonists)
        {
            foreach (PreceptComp_Thought comp in Comps(pawn))
            {
                if (comp is PreceptComp_SelfTookMemoryThought self && self.eventDef == HistoryEventDefOf.CutTree && pawn == cutter
                    || comp is PreceptComp_KnowsMemoryThought knows && knows.eventDef == HistoryEventDefOf.CutTree && pawn != cutter && !knows.thought.IsSocial)
                {
                    total += Memory(pawn, comp.thought, pawn == cutter ? 0 : extra);
                }
                else if (comp is PreceptComp_SituationalThought && comp.thought.workerClass == typeof(ThoughtWorker_Precept_TreeDensity) && ThoughtUtility.CanGetThought(pawn, comp.thought))
                {
                    total += Density(comp.thought, count);
                }
            }
        }
        return total;
    }

    internal static float Self(Pawn pawn)
    {
        return !ModsConfig.IdeologyActive ? 0f : Comps(pawn).OfType<PreceptComp_SelfTookMemoryThought>().Where(self => self.eventDef == HistoryEventDefOf.CutTree)
            .Sum(self => Memory(pawn, self.thought, 0));
    }

    private static IEnumerable<PreceptComp_Thought> Comps(Pawn pawn)
    {
        return pawn.Ideo == null || pawn.needs?.mood == null ? Enumerable.Empty<PreceptComp_Thought>()
            : pawn.Ideo.PreceptsListForReading.SelectMany(precept => precept.def.comps ?? new List<PreceptComp>()).OfType<PreceptComp_Thought>().Where(comp => comp.thought != null);
    }

    private static float Memory(Pawn pawn, ThoughtDef thought, int extra)
    {
        int held = pawn.needs.mood.thoughts.memories.NumMemoriesOfDef(thought) + extra;
        if (held >= thought.stackLimit || !ThoughtUtility.CanGetThought(pawn, thought) || thought.stages.Count == 0)
        {
            return 0f;
        }
        return Math.Max(0f, -thought.stages[0].baseMoodEffect) * (float)Math.Pow(thought.stackedEffectMultiplier, held) * thought.durationDays;
    }

    private static float Density(ThoughtDef thought, int count)
    {
        int stage = thresholds.Count(threshold => count >= threshold);
        if (stage >= thresholds.Length || stage + 1 >= thought.stages.Count)
        {
            return 0f;
        }
        int band = thresholds[stage] - (stage == 0 ? 0 : thresholds[stage - 1]);
        return Math.Max(0f, thought.stages[stage].baseMoodEffect - thought.stages[stage + 1].baseMoodEffect) / band * expireDays;
    }

    private static bool Bind()
    {
        if (thresholds != null || unbound != null)
        {
            return unbound == null;
        }
        try
        {
            FieldInfo field = typeof(ThoughtWorker_Precept_TreeDensity).GetField("treeDestructionThresholds", BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new MissingFieldException(nameof(ThoughtWorker_Precept_TreeDensity), "treeDestructionThresholds");
            FieldInfo expire = typeof(TreeDestructionTracker).GetField("DestructionsExpireInTicks", BindingFlags.NonPublic | BindingFlags.Static);
            if (expire == null || !expire.IsLiteral)
            {
                throw new MissingFieldException(nameof(TreeDestructionTracker), "DestructionsExpireInTicks");
            }
            expireDays = (int)expire.GetRawConstantValue() / (float)GenDate.TicksPerDay;
            thresholds = (int[])field.GetValue(null);
        }
        catch (Exception error) when (error is MissingFieldException or InvalidCastException or NullReferenceException)
        {
            unbound = error.Message;
            Log.Error($"{MindsMod.Tag} tree pricing is off: {unbound}");
        }
        return unbound == null;
    }
}
