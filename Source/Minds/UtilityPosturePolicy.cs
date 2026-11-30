using UnityEngine;
using Verse;

namespace WaylithMinds.Minds;

internal sealed class UtilityPosturePolicy : IPosturePolicy
{
    private const float TendPain = 0.4f;
    private const float Suppressed = -20f;

    private readonly struct Signals
    {
        internal readonly float LostHealth;
        internal readonly float Pain;
        internal readonly float Bleeding;
        internal readonly float Lameness;
        internal readonly float Ranged;
        internal readonly float Melee;
        internal readonly float Cover;
        internal readonly float CoverAhead;
        internal readonly float EnemyFar;
        internal readonly float Advantage;
        internal readonly float Outnumbered;
        internal readonly float AlliesClose;
        internal readonly float AlliesLost;
        internal readonly float UnderFire;
        internal readonly float BreakDeficit;
        internal readonly float Bravery;
        internal readonly float Aggression;
        internal readonly float SelfPreservation;
        internal readonly float Loyalty;
        internal readonly float PainTolerance;
        internal readonly float Recklessness;
        internal readonly float Discipline;
        internal readonly bool CanTend;

        internal Signals(float[] o)
        {
            LostHealth = 1f - o[ObsIndex.Hp];
            Bravery = o[ObsIndex.Bravery];
            Aggression = o[ObsIndex.Aggression];
            SelfPreservation = o[ObsIndex.SelfPreservation];
            Loyalty = o[ObsIndex.Loyalty];
            PainTolerance = o[ObsIndex.PainTolerance];
            Recklessness = o[ObsIndex.Recklessness];
            Discipline = o[ObsIndex.Discipline];
            Pain = o[ObsIndex.Pain] * (1f - 0.5f * PainTolerance);
            Bleeding = o[ObsIndex.Bleed];
            Lameness = 1f - o[ObsIndex.Moving];
            Ranged = o[ObsIndex.IsRanged];
            Melee = 1f - Ranged;
            Cover = o[ObsIndex.OwnCover];
            CoverAhead = Mathf.Max(0f, o[ObsIndex.BestCoverNear] - Cover);
            EnemyFar = o[ObsIndex.NearestEnemyDist];
            Advantage = o[ObsIndex.AlliesNear25] - o[ObsIndex.EnemiesNear25];
            Outnumbered = Mathf.Max(0f, -Advantage);
            AlliesClose = o[ObsIndex.AlliesNear10];
            AlliesLost = o[ObsIndex.AlliesLostFrac];
            UnderFire = o[ObsIndex.UnderFire];
            BreakDeficit = Mathf.Max(0f, -o[ObsIndex.BreakMargin]);
            CanTend = (o[ObsIndex.Bleed] > 0f || o[ObsIndex.Pain] > TendPain) && o[ObsIndex.EnemiesNear10] <= 0f;
        }
    }

    public int Decide(float[] obs, Pawn pawn)
    {
        var s = new Signals(obs);
        var scores = new float[PostureContract.ActionCount];
        scores[PostureContract.Hold] = Hold(s);
        scores[PostureContract.Advance] = Advance(s);
        scores[PostureContract.Charge] = Charge(s);
        scores[PostureContract.Fallback] = Fallback(s);
        scores[PostureContract.Flee] = Flee(s);
        scores[PostureContract.HideTend] = HideTend(s);
        scores[PostureContract.Rescue] = Suppressed;
        scores[PostureContract.Focus] = Suppressed;
        return PosturePolicies.Sample(PosturePolicies.ApplyStickiness(scores, pawn, PostureContract.StickinessLogit), pawn);
    }

    private static float Hold(in Signals s)
    {
        return 0.5f + 1.2f * s.Cover + 0.6f * s.Ranged - 0.6f * s.Melee + 0.5f * s.Discipline;
    }

    private static float Advance(in Signals s)
    {
        return 0.6f * s.Aggression + 0.5f * s.Bravery + 1.5f * s.Advantage + 1.0f * s.CoverAhead + 0.3f * s.Ranged + 0.5f * s.EnemyFar
            - 1.0f * s.LostHealth - 0.4f * s.UnderFire;
    }

    private static float Charge(in Signals s)
    {
        return 1.5f * s.Melee - 1.0f * s.Ranged + 0.7f * s.Aggression + 0.6f * s.Recklessness + 0.5f * s.Advantage
            - 2.0f * s.LostHealth - 0.8f * s.EnemyFar;
    }

    private static float Fallback(in Signals s)
    {
        return -0.5f + 1.5f * s.LostHealth + 1.0f * s.Pain + 0.8f * s.UnderFire + 1.0f * s.Outnumbered + 0.7f * s.SelfPreservation
            - 0.3f * s.Bravery;
    }

    private static float Flee(in Signals s)
    {
        return -2.0f + 2.0f * s.LostHealth + 3.0f * s.Bleeding + 1.5f * s.AlliesLost + 1.0f * s.SelfPreservation + 2.0f * s.BreakDeficit
            - 0.8f * s.Bravery - 0.8f * s.Loyalty * s.AlliesClose - 0.5f * s.Discipline;
    }

    private static float HideTend(in Signals s)
    {
        if (!s.CanTend)
        {
            return Suppressed;
        }
        return -1.0f + 3.0f * s.Bleeding + 1.0f * s.Pain + 1.5f * s.Lameness + 0.3f * s.SelfPreservation;
    }
}
