using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;
using WaylithMinds.Colony;
using WaylithMinds.Narrative;

namespace WaylithMinds.Society;

internal readonly struct CaptiveResponse
{
    internal const int TermAlignment = -2;
    internal const int TermTreatment = -1;

    internal readonly float Defiance;
    internal readonly float Alignment;
    internal readonly float Resist;
    internal readonly float Escape;
    internal readonly float Convert;
    internal readonly int Term;
    internal readonly float TermValue;
    internal readonly int Second;
    internal readonly float SecondValue;

    internal CaptiveResponse(float defiance, float alignment, float resist, float escape, float convert, int term, float termValue, int second, float secondValue)
    {
        Defiance = defiance;
        Alignment = alignment;
        Resist = resist;
        Escape = escape;
        Convert = convert;
        Term = term;
        TermValue = termValue;
        Second = second;
        SecondValue = secondValue;
    }
}

internal static class CaptiveMath
{
    internal const string Willing = "willing";
    internal const string Wavering = "wavering";
    internal const string Defiant = "defiant";
    internal const string Recruit = "recruit";
    internal const string Release = "release";
    internal const string Keep = "keep";

    internal static float Alignment(float[] values, float[] colony)
    {
        if (values == null || colony == null)
        {
            return 0f;
        }
        double dot = 0, a = 0, b = 0;
        for (int i = 0; i < values.Length && i < colony.Length; i++)
        {
            dot += values[i] * colony[i];
            a += values[i] * values[i];
            b += colony[i] * colony[i];
        }
        return a < 1e-6 || b < 1e-6 ? 0f : (float)(dot / Math.Sqrt(a * b));
    }

    internal static float Factor(float exponent, CaptiveWeights w) => Math.Clamp((float)Math.Exp(w.Scale * exponent), w.Min, w.Max);

    internal static CaptiveResponse Respond(float[] values, float[] colony, float treatment, CaptiveWeights w)
    {
        float alignment = Alignment(values, colony);
        var terms = new List<(int term, float value)> { (CaptiveResponse.TermAlignment, -w.AlignmentWeight * alignment), (CaptiveResponse.TermTreatment, -w.TreatmentWeight * treatment) };
        float escapeLean = 0f;
        for (int a = 0; a < values.Length && a < w.Axes.Length; a++)
        {
            terms.Add((a, values[a] * w.Axes[a]));
            escapeLean += values[a] * w.EscapeAxes[a];
        }
        float defiance = terms.Sum(t => t.value);
        List<(int term, float value)> ranked = terms.OrderByDescending(t => Math.Abs(t.value)).ThenBy(t => t.term).ToList();
        float faith = w.FaithAxis < values.Length ? values[w.FaithAxis] : 0f;
        return new CaptiveResponse(defiance, alignment, Factor(defiance, w), Factor(-(defiance + escapeLean), w), Factor(defiance + faith * w.FaithWeight, w),
            ranked[0].term, ranked[0].value, ranked[1].term, ranked[1].value);
    }

    internal static string Stance(float defiance, CaptiveWeights w) => defiance <= w.Willing ? Willing : defiance >= w.Defiant ? Defiant : Wavering;

    internal static string Warden(float prospect, float[] warden, CaptiveWeights w, out float releaseAt)
    {
        float lean = 0f;
        for (int a = 0; warden != null && a < warden.Length && a < w.Lean.Length; a++)
        {
            lean += warden[a] * w.Lean[a];
        }
        releaseAt = Math.Min(w.ReleaseBelow + lean, w.RecruitAbove);
        return prospect >= w.RecruitAbove ? Recruit : prospect <= releaseAt ? Release : Keep;
    }

    internal static (int axis, float delta) Acculturate(float[] values, float[] colony, float sign, float step)
    {
        int axis = -1;
        float gap = 0f;
        for (int a = 0; values != null && colony != null && a < values.Length && a < colony.Length; a++)
        {
            float g = colony[a] - values[a];
            if (Math.Abs(g) > Math.Abs(gap))
            {
                gap = g;
                axis = a;
            }
        }
        return axis < 0 || sign == 0f || gap == 0f ? (-1, 0f) : (axis, step * Math.Sign(sign) * Math.Sign(gap));
    }
}

internal static class Captives
{
    internal const string StanceKind = "captive";
    internal const string WardenKind = "warden";
    private static readonly Dictionary<int, (int tick, float[] culture)> cultures = new();

    internal static CaptiveWeights Weights => SocietyConfig.Current?.Captives;

    internal static bool Held(Pawn pawn) => pawn.IsPrisoner || pawn.IsSlave;

    internal static void Reset() => cultures.Clear();

    internal static float[] Culture(Map map, int now)
    {
        if (map == null)
        {
            return null;
        }
        int every = SocietyConfig.Current?.ThinkTicks ?? GenDate.TicksPerHour;
        if (cultures.TryGetValue(map.uniqueID, out (int tick, float[] culture) cached) && now - cached.tick < every && now >= cached.tick)
        {
            return cached.culture;
        }
        float[] sum = null;
        int count = 0;
        foreach (Pawn colonist in ColonyNeeds.ColonistsOf(map))
        {
            float[] values = Values.Of(colonist);
            if (values == null)
            {
                continue;
            }
            sum ??= new float[values.Length];
            ValueMath.Add(sum, values, 1f);
            count++;
        }
        if (sum != null)
        {
            for (int a = 0; a < sum.Length; a++)
            {
                sum[a] /= count;
            }
        }
        cultures[map.uniqueID] = (now, sum);
        return sum;
    }

    internal static CaptiveResponse? Assess(Pawn pawn, PawnMind mind, int now, out string reason)
    {
        reason = null;
        CaptiveWeights w = Weights;
        float[] values = w == null ? null : Values.Of(pawn, mind);
        if (values == null)
        {
            return null;
        }
        float treatment = Regard.Of(mind, Regard.Host(pawn), w.Treatment, out MindBelief strongest);
        CaptiveResponse response = CaptiveMath.Respond(values, Culture(pawn.MapHeld, now), treatment, w);
        reason = "Minds_CaptiveDefiance".Translate(Values.Signed(response.Defiance), Term(response.Term, response.TermValue, response, values, strongest),
            Term(response.Second, response.SecondValue, response, values, strongest)).Resolve();
        return response;
    }

    private static string Term(int term, float value, CaptiveResponse response, float[] values, MindBelief strongest)
    {
        string signed = Values.Signed(value);
        return term switch
        {
            CaptiveResponse.TermAlignment => (response.Alignment < 0f ? "Minds_CaptiveAgainst" : "Minds_CaptiveWith").Translate(Values.Signed(response.Alignment), signed).Resolve(),
            CaptiveResponse.TermTreatment => strongest == null ? "Minds_CaptiveUntreated".Translate(signed).Resolve()
                : "Minds_CaptiveTreated".Translate(strongest.word, strongest.confidence.ToString("0.00", CultureInfo.InvariantCulture), signed, strongest.source ?? "").Resolve(),
            _ => "Minds_CaptiveValue".Translate(Values.Label(ValuesConfig.Current.Axes[term]), Values.Signed(values[term]), signed).Resolve(),
        };
    }

    internal static void Think(Pawn pawn, PawnMind mind, int now)
    {
        CaptiveWeights w = Weights;
        string reason = null;
        CaptiveResponse? assessed = w == null ? null : Assess(pawn, mind, now, out reason);
        if (assessed is not { } response)
        {
            return;
        }
        mind.captive ??= new MindCaptive();
        MindCaptive captive = mind.captive;
        string stance = CaptiveMath.Stance(response.Defiance, w);
        captive.tick = now;
        captive.defiance = response.Defiance;
        captive.resist = response.Resist;
        captive.escape = response.Escape;
        captive.convert = response.Convert;
        captive.reason = reason;
        if (captive.stance != stance)
        {
            captive.stance = stance;
            NarrativeComponent.Count("captive_stance:" + stance);
            Record.Write(pawn, StanceKind, ("Minds_DoCaptiveStance_" + stance).Translate().Resolve(), captive.reason, true);
        }
    }

    internal static void Release(Pawn pawn, PawnMind mind)
    {
        if (mind?.captive != null && !Held(pawn))
        {
            mind.captive = null;
        }
    }

    internal static void Acculturate(Pawn pawn, PawnMind mind, Faction regarded, string word, MindMemory memory)
    {
        CaptiveWeights w = Weights;
        if (w == null || w.Step <= 0f || !Held(pawn) || regarded != Regard.Host(pawn) || !w.Treatment.TryGetValue(word, out float weight))
        {
            return;
        }
        ValuesConfig config = ValuesConfig.Current;
        int now = Find.TickManager.TicksGame;
        float[] values = Values.Of(pawn, mind);
        (int axis, float delta) = CaptiveMath.Acculturate(values, Culture(pawn.MapHeld, now), weight, w.Step);
        if (axis < 0 || config == null)
        {
            return;
        }
        float before = mind.values.experience[axis];
        float after = Math.Clamp(before + delta, -config.ExperienceCap, config.ExperienceCap);
        if (after == before)
        {
            return;
        }
        mind.values.experience[axis] = after;
        Values.AddShift(mind, new MindShift { tick = now, what = MindShift.Value, axis = config.Axes[axis], delta = after - before, rule = "acculturation:" + memory.kind, memory = memory.text });
        Chronicle.Add(Chronicle.Values, pawn, "Minds_ValueShifted".Translate(pawn.LabelShort, $"{config.Axes[axis]} {Values.Signed(after - before)}").Resolve(), memory.text);
        NarrativeComponent.Count("acculturation:" + (delta > 0f == weight > 0f ? "toward" : "away"));
    }

    internal static PrisonerInteractionModeDef Choose(Pawn warden, Pawn prisoner, out string choice, out string reason)
    {
        choice = CaptiveMath.Recruit;
        reason = null;
        PawnMind mind = NarrativeComponent.Instance?.MindOf(prisoner, true);
        CaptiveWeights w = Weights;
        int now = Find.TickManager.TicksGame;
        CaptiveResponse? assessed = mind == null || w == null ? null : Assess(prisoner, mind, now, out reason);
        if (assessed is not { } response)
        {
            return PrisonerInteractionModeDefOf.AttemptRecruit;
        }
        choice = CaptiveMath.Warden(-response.Defiance, warden == null ? null : Values.Of(warden), w, out float releaseAt);
        reason = "Minds_WardenReason".Translate(prisoner.LabelShort, Values.Signed(-response.Defiance), Values.Signed(w.RecruitAbove), Values.Signed(releaseAt), reason).Resolve();
        return choice switch
        {
            CaptiveMath.Release => PrisonerInteractionModeDefOf.Release,
            CaptiveMath.Keep => PrisonerInteractionModeDefOf.ReduceResistance,
            _ => PrisonerInteractionModeDefOf.AttemptRecruit,
        };
    }

    private static MindCaptive StateOf(Pawn pawn)
    {
        return pawn == null || !Held(pawn) ? null : NarrativeComponent.Instance?.MindOf(pawn.thingIDNumber)?.captive;
    }

    internal static float Lever(Pawn pawn, Func<MindCaptive, float> factor, string lever)
    {
        MindCaptive captive = StateOf(pawn);
        if (captive == null)
        {
            return 1f;
        }
        NarrativeComponent.Count("captive_lever:" + lever);
        return factor(captive);
    }

    internal static void Worn(Pawn warden, Pawn captive, float before, float after, bool will, Action<float> set)
    {
        MindCaptive state = StateOf(captive);
        float drop = before - after;
        if (state == null || drop <= 0f || state.resist == 1f)
        {
            return;
        }
        float result = Math.Max(0f, before - drop / state.resist);
        if (after <= 0f && result > 0f)
        {
            return;
        }
        set(result);
        NarrativeComponent.Count("captive_lever:" + (will ? "will" : "resist"));
        string key = state.resist > 1f ? "Minds_DoCaptiveHeldOut" : "Minds_DoCaptiveSoftened";
        Record.Write(captive, StanceKind, key.Translate(warden?.LabelShort ?? "-", before.ToString("0.0", CultureInfo.InvariantCulture), result.ToString("0.0", CultureInfo.InvariantCulture), drop.ToString("0.0", CultureInfo.InvariantCulture), will ? "will" : "resistance").Resolve(), state.reason, false);
    }

    internal static void Escaped(Pawn initiator, string kind)
    {
        MindCaptive state = StateOf(initiator) ?? NarrativeComponent.Instance?.MindOf(initiator.thingIDNumber)?.captive;
        NarrativeComponent.Count("captive_" + kind);
        Record.Write(initiator, StanceKind, ("Minds_DoCaptive_" + kind).Translate().Resolve(), state?.reason, true);
    }
}

[HarmonyPatch(typeof(InteractionWorker_RecruitAttempt), nameof(InteractionWorker_RecruitAttempt.Interacted))]
internal static class RecruitResistancePatch
{
    private static void Prefix(Pawn recipient, out float __state)
    {
        __state = recipient?.guest?.resistance ?? -1f;
    }

    private static void Postfix(Pawn initiator, Pawn recipient, float __state)
    {
        try
        {
            if (__state > 0f && recipient?.guest != null && !recipient.Dead)
            {
                Captives.Worn(initiator, recipient, __state, recipient.guest.resistance, false, value => recipient.guest.resistance = value);
            }
        }
        catch (Exception e)
        {
            Log.ErrorOnce($"{MindsMod.Tag} captive recruitment hook failed: {e}", 0x50c101);
        }
    }
}

[HarmonyPatch(typeof(InteractionWorker_EnslaveAttempt), nameof(InteractionWorker_EnslaveAttempt.Interacted))]
internal static class EnslaveWillPatch
{
    private static void Prefix(Pawn recipient, out float __state)
    {
        __state = recipient?.guest?.will ?? -1f;
    }

    private static void Postfix(Pawn initiator, Pawn recipient, float __state)
    {
        try
        {
            if (__state > 0f && recipient?.guest != null && !recipient.Dead)
            {
                Captives.Worn(initiator, recipient, __state, recipient.guest.will, true, value => recipient.guest.will = value);
            }
        }
        catch (Exception e)
        {
            Log.ErrorOnce($"{MindsMod.Tag} captive enslavement hook failed: {e}", 0x50c102);
        }
    }
}

[HarmonyPatch(typeof(Pawn_IdeoTracker), nameof(Pawn_IdeoTracker.IdeoConversionAttempt))]
internal static class ConversionCertaintyPatch
{
    private static void Prefix(Pawn ___pawn, ref float certaintyReduction)
    {
        try
        {
            certaintyReduction /= Captives.Lever(___pawn, c => c.convert, "convert");
        }
        catch (Exception e)
        {
            Log.ErrorOnce($"{MindsMod.Tag} captive conversion hook failed: {e}", 0x50c103);
        }
    }
}

[HarmonyPatch(typeof(PrisonBreakUtility), nameof(PrisonBreakUtility.InitiatePrisonBreakMtbDays))]
internal static class PrisonBreakIntervalPatch
{
    private static void Postfix(Pawn pawn, ref float __result)
    {
        if (__result > 0f)
        {
            __result *= Captives.Lever(pawn, c => c.escape, "escape");
        }
    }
}

[HarmonyPatch(typeof(SlaveRebellionUtility), nameof(SlaveRebellionUtility.InitiateSlaveRebellionMtbDays))]
internal static class SlaveRebellionIntervalPatch
{
    private static void Postfix(Pawn pawn, ref float __result)
    {
        if (__result > 0f)
        {
            __result *= Captives.Lever(pawn, c => c.escape, "rebel");
        }
    }
}

[HarmonyPatch(typeof(PrisonBreakUtility), nameof(PrisonBreakUtility.StartPrisonBreak), new[] { typeof(Pawn), typeof(string), typeof(string), typeof(LetterDef), typeof(List<Pawn>) },
    new[] { ArgumentType.Normal, ArgumentType.Out, ArgumentType.Out, ArgumentType.Out, ArgumentType.Out })]
internal static class PrisonBreakRecordPatch
{
    private static void Postfix(Pawn initiator)
    {
        try
        {
            Captives.Escaped(initiator, "escape");
        }
        catch (Exception e)
        {
            Log.ErrorOnce($"{MindsMod.Tag} prison break record failed: {e}", 0x50c104);
        }
    }
}

[HarmonyPatch(typeof(SlaveRebellionUtility), nameof(SlaveRebellionUtility.StartSlaveRebellion), typeof(Pawn), typeof(bool))]
internal static class SlaveRebellionRecordPatch
{
    private static void Postfix(Pawn initiator, bool __result)
    {
        try
        {
            if (__result)
            {
                Captives.Escaped(initiator, "rebel");
            }
        }
        catch (Exception e)
        {
            Log.ErrorOnce($"{MindsMod.Tag} slave rebellion record failed: {e}", 0x50c105);
        }
    }
}
