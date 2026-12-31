using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using UnityEngine;
using Verse;

namespace WaylithMinds.Minds;

internal sealed class UtilityPosturePolicy : IPosturePolicy
{
    private const string Bias = "bias";

    private static readonly string[] SignalNames =
    {
        "lost_health", "pain", "bleeding", "lameness", "ranged", "melee", "cover", "cover_ahead", "enemy_far", "advantage", "outnumbered",
        "allies_lost", "under_fire", "break_deficit", "loyal_allies_close", "bravery", "aggression", "self_preservation", "recklessness", "discipline",
    };

    private static float painToleranceRelief;
    private static float tendPain;
    private static float suppressed;
    private static float[] biases;
    private static (int signal, float weight)[][] weights;

    internal static void Load(string modRoot)
    {
        string path = Path.Combine(modRoot, "Minds", "posture_utility.json");
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement root = doc.RootElement;
        painToleranceRelief = root.GetProperty("pain_tolerance_relief").GetSingle();
        tendPain = root.GetProperty("tend_pain").GetSingle();
        suppressed = root.GetProperty("suppressed").GetSingle();
        Resolve.Load(root.GetProperty("resolve"), path);
        var loadedBiases = new float[PostureContract.ActionCount];
        var loadedWeights = new (int, float)[PostureContract.ActionCount][];
        for (int a = 0; a < loadedBiases.Length; a++)
        {
            loadedBiases[a] = suppressed;
        }
        foreach (JsonProperty action in root.GetProperty("scores").EnumerateObject())
        {
            int index = Array.IndexOf(PostureContract.ActionNames, action.Name);
            if (index < 0 || !action.Value.TryGetProperty(Bias, out JsonElement bias))
            {
                throw new InvalidDataException($"{path}: scores.{action.Name} is no contract action or has no bias");
            }
            loadedBiases[index] = bias.GetSingle();
            var terms = new List<(int, float)>();
            foreach (JsonProperty term in action.Value.EnumerateObject().Where(t => t.Name != Bias))
            {
                int signal = Array.IndexOf(SignalNames, term.Name);
                if (signal < 0)
                {
                    throw new InvalidDataException($"{path}: scores.{action.Name}.{term.Name} is no signal");
                }
                terms.Add((signal, term.Value.GetSingle()));
            }
            loadedWeights[index] = terms.ToArray();
        }
        biases = loadedBiases;
        weights = loadedWeights;
    }

    private static float[] Signals(float[] o)
    {
        var s = new float[SignalNames.Length];
        float ranged = o[ObsIndex.IsRanged];
        float advantage = o[ObsIndex.AlliesNear25] - o[ObsIndex.EnemiesNear25];
        s[0] = 1f - o[ObsIndex.Hp];
        s[1] = o[ObsIndex.Pain] * (1f - painToleranceRelief * o[ObsIndex.PainTolerance]);
        s[2] = o[ObsIndex.Bleed];
        s[3] = 1f - o[ObsIndex.Moving];
        s[4] = ranged;
        s[5] = 1f - ranged;
        s[6] = o[ObsIndex.OwnCover];
        s[7] = Mathf.Max(0f, o[ObsIndex.BestCoverNear] - o[ObsIndex.OwnCover]);
        s[8] = o[ObsIndex.NearestEnemyDist];
        s[9] = advantage;
        s[10] = Mathf.Max(0f, -advantage);
        s[11] = o[ObsIndex.AlliesLostFrac];
        s[12] = o[ObsIndex.UnderFire];
        s[13] = Mathf.Max(0f, -o[ObsIndex.BreakMargin]);
        s[14] = o[ObsIndex.Loyalty] * o[ObsIndex.AlliesNear10];
        s[15] = o[ObsIndex.Bravery];
        s[16] = o[ObsIndex.Aggression];
        s[17] = o[ObsIndex.SelfPreservation];
        s[18] = o[ObsIndex.Recklessness];
        s[19] = o[ObsIndex.Discipline];
        return s;
    }

    public int Decide(float[] obs, Pawn pawn)
    {
        float[] s = Signals(obs);
        var scores = new float[PostureContract.ActionCount];
        for (int a = 0; a < scores.Length; a++)
        {
            float score = biases[a];
            foreach ((int signal, float weight) in weights[a] ?? Array.Empty<(int, float)>())
            {
                score += weight * s[signal];
            }
            scores[a] = score;
        }
        bool canTend = (obs[ObsIndex.Bleed] > 0f || obs[ObsIndex.Pain] > tendPain) && obs[ObsIndex.EnemiesNear10] <= 0f;
        if (!canTend)
        {
            scores[PostureContract.HideTend] = suppressed;
        }
        return PosturePolicies.Sample(PosturePolicies.ApplyStickiness(scores, pawn, PostureContract.StickinessLogit), pawn);
    }
}
