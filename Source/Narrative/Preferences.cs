using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace WaylithMinds.Narrative;

public class MindPreferenceOption : IExposable
{
    public string option;
    public int count;
    public float mean;

    public void ExposeData()
    {
        Scribe_Values.Look(ref option, "option");
        Scribe_Values.Look(ref count, "count");
        Scribe_Values.Look(ref mean, "mean");
    }
}

public class MindPreferenceSample : IExposable
{
    public string option;
    public int tick = -1;
    public float mood;

    public void ExposeData()
    {
        Scribe_Values.Look(ref option, "option");
        Scribe_Values.Look(ref tick, "tick", -1);
        Scribe_Values.Look(ref mood, "mood");
    }
}

public class MindPreferences : IExposable
{
    internal const int SampleCap = 4;

    public List<MindPreferenceOption> options = new();
    public List<MindPreferenceSample> pending = new();

    internal MindPreferenceOption Find(string option)
    {
        return option == null ? null : options.FirstOrDefault(o => o.option == option);
    }

    internal int Count(string option)
    {
        return Find(option)?.count ?? 0;
    }

    internal float Mean(string option)
    {
        return Find(option)?.mean ?? 0f;
    }

    internal float Value(string option)
    {
        MindPreferenceOption found = Find(option);
        int count = found?.count ?? 0;
        return (found?.mean ?? 0f) + NarrativeConfig.Current.PreferenceOptimism / (float)Math.Sqrt(count + 1);
    }

    internal void Observe(string option, float reward)
    {
        MindPreferenceOption found = Find(option);
        if (found == null)
        {
            found = new MindPreferenceOption { option = option };
            options.Add(found);
        }
        found.count++;
        found.mean += (reward - found.mean) / found.count;
    }

    internal void Start(Pawn pawn, IEnumerable<string> ran, int now)
    {
        Settle(pawn, now);
        float mood = MoodOf(pawn);
        if (float.IsNaN(mood))
        {
            return;
        }
        foreach (string option in ran.Where(o => !o.NullOrEmpty()).Distinct())
        {
            if (pending.Count >= SampleCap)
            {
                break;
            }
            if (pending.All(s => s.option != option))
            {
                pending.Add(new MindPreferenceSample { option = option, tick = now, mood = mood });
            }
        }
    }

    internal void Settle(Pawn pawn, int now)
    {
        if (pending.Count == 0)
        {
            return;
        }
        int window = NarrativeConfig.Current.PreferenceWindowTicks;
        if (pending.All(s => now - s.tick < window))
        {
            return;
        }
        float mood = MoodOf(pawn);
        var waiting = new List<MindPreferenceSample>();
        foreach (MindPreferenceSample sample in pending)
        {
            if (now - sample.tick < window)
            {
                waiting.Add(sample);
                continue;
            }
            if (!float.IsNaN(mood))
            {
                float hours = Math.Max(0.25f, (now - sample.tick) / (float)GenDate.TicksPerHour);
                Observe(sample.option, (mood - sample.mood) * NarrativeConfig.Current.PreferenceMoodScale / hours);
                NarrativeComponent.Count("preference_settled");
            }
        }
        pending = waiting;
    }

    internal IEnumerable<MindPreferenceOption> Rated(bool likes, int shown)
    {
        NarrativeConfig config = NarrativeConfig.Current;
        return options
            .Where(o => o.count >= config.PreferenceMinSamples)
            .Where(o => likes ? o.mean > config.PreferenceThreshold : o.mean < -config.PreferenceThreshold)
            .OrderByDescending(o => likes ? o.mean : -o.mean)
            .Take(shown);
    }

    internal List<Dictionary<string, object>> Rows()
    {
        return options.OrderByDescending(o => o.count).ThenByDescending(o => o.mean).Select(o => new Dictionary<string, object>
        {
            ["option"] = o.option,
            ["label"] = PreferenceLabel.Of(o.option),
            ["count"] = o.count,
            ["mean"] = Math.Round(o.mean, 3),
        }).ToList();
    }

    private static float MoodOf(Pawn pawn)
    {
        return pawn?.needs?.mood == null ? float.NaN : pawn.needs.mood.CurLevel;
    }

    public void ExposeData()
    {
        Scribe_Collections.Look(ref options, "options", LookMode.Deep);
        Scribe_Collections.Look(ref pending, "pending", LookMode.Deep);
        if (Scribe.mode == LoadSaveMode.PostLoadInit)
        {
            options ??= new List<MindPreferenceOption>();
            pending ??= new List<MindPreferenceSample>();
            options.RemoveAll(o => o == null || o.option.NullOrEmpty());
            pending.RemoveAll(s => s == null || s.option.NullOrEmpty());
        }
    }
}

internal static class PreferenceLabel
{
    internal static string Of(string option)
    {
        int split = option?.IndexOf(':') ?? -1;
        if (split <= 0)
        {
            return option ?? "";
        }
        string family = option.Substring(0, split);
        string name = option.Substring(split + 1);
        if (family == Preferences.WhimPrefix)
        {
            return Whims.KindLabel(name);
        }
        if (family != Preferences.JoyPrefix)
        {
            return name;
        }
        JoyGiverDef giver = DefDatabase<JoyGiverDef>.GetNamedSilentFail(name);
        return giver == null ? name.CapitalizeFirst() : giver.label.CapitalizeFirst();
    }
}

internal static class Preferences
{
    internal const string WhimPrefix = "whim:";
    internal const string JoyPrefix = "joy:";

    internal static string Whim(string kind)
    {
        return WhimPrefix + kind;
    }

    internal static string Joy(JoyGiverDef def)
    {
        return def == null ? null : JoyPrefix + def.defName;
    }

    internal static string ReasonNew => "Minds_WhimTryNew".Translate().Resolve();

    internal static string ReasonBetter => "Minds_WhimFeltBetter".Translate().Resolve();

    internal static string Pick(PawnMind mind, IReadOnlyList<string> candidates, string fallback)
    {
        if (mind == null || fallback == null || candidates.Count < 2)
        {
            return fallback;
        }
        string best = fallback;
        float bestValue = mind.preferences.Value(fallback);
        foreach (string option in candidates)
        {
            float value = mind.preferences.Value(option);
            if (value > bestValue)
            {
                best = option;
                bestValue = value;
            }
        }
        return best;
    }

    internal static string Reason(PawnMind mind, string option)
    {
        return mind.preferences.Count(option) > 0 ? ReasonBetter : ReasonNew;
    }
}

[HarmonyPatch(typeof(Pawn_JobTracker), nameof(Pawn_JobTracker.StartJob))]
internal static class PreferenceJobPatch
{
    private static void Postfix(Pawn ___pawn, Job newJob)
    {
        string option = PreferenceJobs.OptionOf(newJob);
        if (option == null || !___pawn.IsFreeColonist)
        {
            return;
        }
        PawnMind mind = NarrativeComponent.Instance?.MindOf(___pawn.thingIDNumber);
        if (mind != null)
        {
            mind.preferences.Start(___pawn, new[] { option }, Find.TickManager.TicksGame);
        }
    }
}

internal static class PreferenceJobs
{
    private static Dictionary<JobDef, JoyGiverDef> byJob;

    internal static string OptionOf(Job job)
    {
        JobDef def = job?.def;
        if (def?.joyKind == null)
        {
            return null;
        }
        byJob ??= DefDatabase<JoyGiverDef>.AllDefsListForReading
            .Where(g => g.jobDef != null)
            .GroupBy(g => g.jobDef)
            .ToDictionary(group => group.Key, group => group.First());
        return byJob.TryGetValue(def, out JoyGiverDef giver) ? Preferences.Joy(giver) : null;
    }
}
