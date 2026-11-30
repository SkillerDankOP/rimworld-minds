using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;
using WaylithMinds.Narrative;

namespace WaylithMinds.Minds;

[StaticConstructorOnStartup]
internal static class TemperamentStartup
{
    static TemperamentStartup()
    {
        if (PostureContract.Loaded)
        {
            TraitClassifier.Start();
            Temperament.MapAll();
        }
    }
}

internal static class Temperament
{
    private static readonly Dictionary<(TraitDef, int), float[]> traits = new();
    private static readonly Dictionary<GeneDef, float[]> genes = new();
    private static readonly Dictionary<PreceptDef, float[]> precepts = new();
    private static readonly Dictionary<int, float[]> pawnAxes = new();

    internal static void Invalidate(Pawn pawn)
    {
        if (pawn != null)
        {
            pawnAxes.Remove(pawn.thingIDNumber);
        }
        SocialStyle.Invalidate(pawn);
    }

    internal static void InvalidateAll()
    {
        pawnAxes.Clear();
        SocialStyle.InvalidateAll();
    }

    internal static void ClearMappings()
    {
        traits.Clear();
        pawnAxes.Clear();
    }

    internal static void MapAll()
    {
        foreach (TraitDef def in DefDatabase<TraitDef>.AllDefsListForReading)
        {
            foreach (TraitDegreeData data in def.degreeDatas)
            {
                For(def, data.degree);
            }
        }
        foreach (GeneDef def in DefDatabase<GeneDef>.AllDefsListForReading)
        {
            For(def);
        }
        foreach (PreceptDef def in DefDatabase<PreceptDef>.AllDefsListForReading)
        {
            For(def);
        }
    }

    internal static float[] Compute(Pawn pawn)
    {
        TraitClassifier.Pump();
        var axes = new float[PostureContract.Axes.Length];
        Add(axes, Identity(pawn), 1f);
        Ideo ideo = pawn.Ideo;
        if (ideo != null)
        {
            Precept_Role role = ideo.GetRole(pawn);
            if (role != null)
            {
                Add(axes, For(role.def), 1f);
            }
        }
        Need_Mood mood = pawn.needs?.mood;
        MentalBreaker breaker = pawn.mindState?.mentalBreaker;
        if (mood != null && breaker != null && mood.CurLevel < breaker.BreakThresholdMinor)
        {
            Add(axes, PostureContract.MoodBelowMinorBreak, 1f);
        }
        if (pawn.Faction != null && pawn.Faction == Faction.OfPlayer)
        {
            Add(axes, PostureContract.PlayerRoleBias, 1f);
        }
        else if (pawn.RaceProps.Humanlike)
        {
            Add(axes, PostureContract.HostileRoleBias, 1f);
        }
        NarrativeComponent.AddBias(pawn, axes);
        if (Compat.PsycheAdapter.Any)
        {
            Add(axes, Compat.PsycheAdapter.Temperament(pawn, PostureContract.Axes), 1f);
        }
        for (int a = 0; a < axes.Length; a++)
        {
            axes[a] = Mathf.Clamp(axes[a], PostureContract.AxisMin, PostureContract.AxisMax);
        }
        return axes;
    }

    private static float[] Identity(Pawn pawn)
    {
        if (!pawnAxes.TryGetValue(pawn.thingIDNumber, out float[] axes))
        {
            axes = IdentityOf(pawn);
            pawnAxes[pawn.thingIDNumber] = axes;
        }
        return axes;
    }

    private static float[] IdentityOf(Pawn pawn)
    {
        var axes = new float[PostureContract.Axes.Length];
        if (pawn.story?.traits != null)
        {
            foreach (Trait trait in pawn.story.traits.allTraits)
            {
                if (!trait.Suppressed)
                {
                    Add(axes, For(trait.def, trait.Degree), 1f);
                }
            }
        }
        if (ModsConfig.BiotechActive && pawn.genes != null)
        {
            foreach (Gene gene in pawn.genes.GenesListForReading)
            {
                if (gene.Active)
                {
                    Add(axes, For(gene.def), 1f);
                }
            }
        }
        Ideo ideo = pawn.Ideo;
        if (ideo != null)
        {
            foreach (Precept precept in ideo.PreceptsListForReading)
            {
                if (precept is not Precept_Role)
                {
                    Add(axes, For(precept.def), 1f);
                }
            }
        }
        return axes;
    }

    internal static float[] For(TraitDef def, int degree)
    {
        if (!traits.TryGetValue((def, degree), out float[] axes))
        {
            axes = Curated(def, degree) ?? Generic(def.DataAtDegree(degree));
            if (Zero(axes))
            {
                axes = TraitClassifier.Axes(def, degree) ?? axes;
            }
            traits[(def, degree)] = axes;
        }
        return axes;
    }

    private static bool Zero(float[] axes)
    {
        foreach (float value in axes)
        {
            if (value != 0f)
            {
                return false;
            }
        }
        return true;
    }

    internal static float[] For(GeneDef def)
    {
        if (!genes.TryGetValue(def, out float[] axes))
        {
            axes = Curated(def) ?? Generic(def);
            genes[def] = axes;
        }
        return axes;
    }

    internal static float[] For(PreceptDef def)
    {
        if (!precepts.TryGetValue(def, out float[] axes))
        {
            axes = Curated(def) ?? Generic(def);
            precepts[def] = axes;
        }
        return axes;
    }

    internal static float[] Curated(TraitDef def, int degree)
    {
        if (PostureContract.TraitAxes.TryGetValue(def.defName, out float[] direct))
        {
            return direct;
        }
        if (PostureContract.TraitAxesPerDegree.TryGetValue(def.defName, out float[] perDegree))
        {
            var axes = new float[perDegree.Length];
            Add(axes, perDegree, degree);
            return axes;
        }
        return null;
    }

    internal static float[] Curated(GeneDef def)
    {
        return PostureContract.GeneAxes.TryGetValue(def.defName, out float[] axes) ? axes : null;
    }

    internal static float[] Curated(PreceptDef def)
    {
        return PostureContract.PreceptAxes.TryGetValue(def.defName, out float[] axes) ? axes : null;
    }

    internal static float[] Generic(TraitDegreeData data)
    {
        float[] axes = Stats(data.statOffsets, data.statFactors);
        Skills(axes, data.skillGains, data.aptitudes);
        return axes;
    }

    internal static float[] Generic(GeneDef def)
    {
        float[] axes = Stats(def.statOffsets, def.statFactors);
        Skills(axes, null, def.aptitudes);
        return axes;
    }

    internal static float[] Generic(PreceptDef def)
    {
        float[] axes = Stats(def.statOffsets, def.statFactors);
        if (def.roleEffects != null)
        {
            foreach (RoleEffect effect in def.roleEffects)
            {
                if (effect is RoleEffect_PawnStatOffset offset)
                {
                    Stat(axes, offset.statDef, offset.modifier);
                }
                else if (effect is RoleEffect_PawnStatFactor factor)
                {
                    Stat(axes, factor.statDef, FactorAsOffset(factor.statDef, factor.modifier));
                }
            }
        }
        return axes;
    }

    private static float[] Stats(List<StatModifier> offsets, List<StatModifier> factors)
    {
        var axes = new float[PostureContract.Axes.Length];
        if (offsets != null)
        {
            foreach (StatModifier offset in offsets)
            {
                Stat(axes, offset.stat, offset.value);
            }
        }
        if (factors != null)
        {
            foreach (StatModifier factor in factors)
            {
                Stat(axes, factor.stat, FactorAsOffset(factor.stat, factor.value));
            }
        }
        return axes;
    }

    private static float FactorAsOffset(StatDef stat, float factor)
    {
        return stat == null ? 0f : (factor - 1f) * stat.defaultBaseValue;
    }

    private static void Stat(float[] axes, StatDef stat, float offset)
    {
        if (stat != null && PostureContract.StatOffsetAxes.TryGetValue(stat.defName, out float[] weights))
        {
            Add(axes, weights, offset);
        }
    }

    private static void Skills(float[] axes, List<SkillGain> gains, List<Aptitude> aptitudes)
    {
        if (gains != null)
        {
            foreach (SkillGain gain in gains)
            {
                Skill(axes, gain.skill, gain.amount);
            }
        }
        if (aptitudes != null)
        {
            foreach (Aptitude aptitude in aptitudes)
            {
                Skill(axes, aptitude.skill, aptitude.level);
            }
        }
    }

    private static void Skill(float[] axes, SkillDef skill, int levels)
    {
        if (skill != null && PostureContract.SkillGainAxes.TryGetValue(skill.defName, out float[] weights))
        {
            Add(axes, weights, levels);
        }
    }

    private static void Add(float[] axes, float[] weights, float scale)
    {
        for (int a = 0; a < axes.Length; a++)
        {
            axes[a] += weights[a] * scale;
        }
    }
}
