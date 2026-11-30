using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using RimWorld;
using Verse;
using WaylithMinds.Compat;
using WaylithMinds.Minds;

namespace WaylithMinds.Narrative;

internal sealed class VoiceConfig
{
    internal float Threshold = 0.25f;
    internal float MoodLow = 0.3f;
    internal float MoodHigh = 0.75f;
    internal readonly Dictionary<string, Dictionary<string, float>> Tones = new();
    internal readonly Dictionary<string, (string low, string high)> Words = new();
    internal readonly Dictionary<string, string> MoodWords = new();
    internal int WordLimit = 3;
}

internal static class Voice
{
    private static VoiceConfig config;
    private static readonly Dictionary<int, (int tick, string tone)> tones = new();

    internal static VoiceConfig Config => config ??= Load();

    internal static void Reset()
    {
        config = null;
        tones.Clear();
    }

    private static VoiceConfig Load()
    {
        var parsed = new VoiceConfig();
        Read(Path.Combine(MindsMod.RootDir, "Minds", "social.json"), "social.json", parsed);
        foreach ((string path, string owner) in Extensions.Files("social.json"))
        {
            Read(path, owner, parsed);
        }
        return parsed;
    }

    private static void Read(string path, string owner, VoiceConfig into)
    {
        try
        {
            if (JsonNode.Parse(File.ReadAllText(path))?["voice"] is not JsonObject voice)
            {
                return;
            }
            into.Threshold = (float?)voice["threshold"] ?? into.Threshold;
            into.MoodLow = (float?)voice["mood_low"] ?? into.MoodLow;
            into.MoodHigh = (float?)voice["mood_high"] ?? into.MoodHigh;
            into.WordLimit = (int?)voice["word_limit"] ?? into.WordLimit;
            foreach ((string tone, JsonNode weights) in voice["tones"] as JsonObject ?? new JsonObject())
            {
                var table = into.Tones.TryGetValue(tone, out var known) ? known : into.Tones[tone] = new Dictionary<string, float>();
                foreach ((string axis, JsonNode weight) in weights as JsonObject ?? new JsonObject())
                {
                    table[axis] = (float)weight;
                }
            }
            foreach ((string axis, JsonNode pair) in voice["temperament_words"] as JsonObject ?? new JsonObject())
            {
                if (pair is JsonArray words && words.Count == 2)
                {
                    into.Words[axis] = ((string)words[0], (string)words[1]);
                }
            }
            foreach ((string band, JsonNode word) in voice["mood_words"] as JsonObject ?? new JsonObject())
            {
                into.MoodWords[band] = (string)word;
            }
        }
        catch (Exception e)
        {
            Log.Error($"{MindsMod.Tag} {owner} voice section did not load: {e.Message}");
        }
    }

    private static float Mood(Pawn pawn) => pawn.needs?.mood?.CurLevelPercentage ?? 0.5f;

    private static Dictionary<string, float> AxisValues(Pawn pawn)
    {
        var values = new Dictionary<string, float>();
        if (PostureContract.Loaded)
        {
            float[] axes = Temperament.Compute(pawn);
            for (int a = 0; a < axes.Length && a < PostureContract.Axes.Length; a++)
            {
                values[PostureContract.Axes[a]] = axes[a];
            }
        }
        float[] social = SocialStyle.Axes(pawn);
        string[] names = SocialStyle.Config?.Axes ?? Array.Empty<string>();
        for (int s = 0; s < social.Length && s < names.Length; s++)
        {
            values[names[s]] = social[s];
        }
        VoiceConfig c = Config;
        float mood = Mood(pawn);
        values["mood_low"] = mood < c.MoodLow ? 1f : 0f;
        values["mood_high"] = mood > c.MoodHigh ? 1f : 0f;
        if (pawn.ideo != null && ModsConfig.IdeologyActive)
        {
            values["certainty"] = pawn.ideo.Certainty;
        }
        return values;
    }

    internal static string Tone(Pawn pawn)
    {
        if (pawn == null)
        {
            return null;
        }
        int now = Find.TickManager?.TicksGame ?? 0;
        if (tones.TryGetValue(pawn.thingIDNumber, out var cached) && now - cached.tick < GenDate.TicksPerHour && now >= cached.tick)
        {
            return cached.tone;
        }
        VoiceConfig c = Config;
        Dictionary<string, float> values = AxisValues(pawn);
        string best = null;
        float bestScore = c.Threshold;
        foreach ((string tone, Dictionary<string, float> weights) in c.Tones)
        {
            float score = weights.Sum(w => values.TryGetValue(w.Key, out float v) ? v * w.Value : 0f);
            if (score > bestScore)
            {
                bestScore = score;
                best = tone;
            }
        }
        tones[pawn.thingIDNumber] = (now, best);
        return best;
    }

    internal static string Line(string key, Pawn pawn, params object[] args)
    {
        string tone = Tone(pawn);
        string chosen = tone != null && (key + "_" + tone).CanTranslate() ? key + "_" + tone : key;
        return chosen.Translate(args.Select(a => (NamedArgument)(a?.ToString() ?? "")).ToArray()).Resolve();
    }

    internal static string Describe(Pawn pawn, PawnMind mind)
    {
        VoiceConfig c = Config;
        Dictionary<string, float> values = AxisValues(pawn);
        var parts = new List<string>();
        List<string> words = c.Words
            .Select(w => (w.Key, value: values.TryGetValue(w.Key, out float v) ? v : 0f, w.Value))
            .Where(w => Math.Abs(w.value) >= c.Threshold)
            .OrderByDescending(w => Math.Abs(w.value))
            .Take(c.WordLimit)
            .Select(w => w.value > 0f ? w.Value.high : w.Value.low)
            .Where(w => !w.NullOrEmpty())
            .ToList();
        if (words.Count > 0)
        {
            parts.Add("temperament " + string.Join(", ", words));
        }
        float mood = Mood(pawn);
        string band = mood < c.MoodLow ? "low" : mood > c.MoodHigh ? "high" : "mid";
        if (c.MoodWords.TryGetValue(band, out string moodWord) && !moodWord.NullOrEmpty())
        {
            parts.Add("mood " + moodWord);
        }
        string tone = Tone(pawn);
        if (tone != null)
        {
            parts.Add("speaks " + ("Minds_Tone_" + tone).Translate().Resolve());
        }
        string ambitions = Ambitions.Summary(mind);
        if (ambitions != null)
        {
            parts.Add("pursuing " + ambitions);
        }
        if (ModsConfig.IdeologyActive && pawn.Ideo != null && pawn.ideo != null)
        {
            parts.Add($"faith in {pawn.Ideo.name} at {pawn.ideo.Certainty * 100f:0}% certainty");
        }
        MindMemory defining = mind?.memories.Where(m => m.importance >= 6).OrderByDescending(m => m.importance).ThenByDescending(m => m.tick).FirstOrDefault();
        if (defining != null)
        {
            parts.Add("marked by " + defining.text.TrimEnd('.'));
        }
        return parts.Count == 0 ? null : string.Join("; ", parts);
    }
}

internal static class IdeoDrift
{
    internal static void Changed(Pawn pawn, Ideo before, Ideo after)
    {
        if (pawn == null || before == null || after == null || before == after || Current.ProgramState != ProgramState.Playing
            || !pawn.Spawned || pawn.Faction != Faction.OfPlayer || !pawn.RaceProps.Humanlike)
        {
            return;
        }
        Chronicle.Add(Chronicle.Belief, pawn, "Minds_IdeoChanged".Translate(pawn.LabelShort, after.name, before.name).Resolve(),
            "Minds_IdeoChangedReason".Translate(before.name).Resolve());
        NarrativeComponent.Remember(pawn, "belief", "Minds_MemoryIdeoChanged".Translate(after.name, before.name).Resolve(), 6, null);
    }
}
