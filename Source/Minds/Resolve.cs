using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.AI.Group;
using WaylithMinds.Colony;
using WaylithMinds.Society;

namespace WaylithMinds.Minds;

internal sealed class ResolveWeights
{
    internal int HoldTicks;
    internal int HurtTicks;
    internal float FleeHp;
    internal float StandHp;
    internal float DefendHp;
    internal float JoinCells;
    internal int JoinAllies;
    internal float GuardCells;
    internal float CoverDownedCells;
    internal float RallyCells;
    internal float RallyOdds;
    internal float PressCells;
    internal int FightBleedTicks;
    internal float SharedAim;
}

internal static class Resolve
{
    internal const string Policy = "policy";
    internal const string Held = "hold";
    internal const string FleeVeto = "flee_veto";
    internal const string Fight = "fight_in_reach";
    internal const string Commit = "commit";
    internal const string Order = "leader_";
    internal const string Volley = "volley";
    internal const string Together = "advance_together";
    internal const string Alone = "no_lone_advance";
    internal const string Guard = "guard";
    internal const string Close = "engage_close";
    internal const string Carrier = "carrier_first";
    internal const string Cover = "cover_downed";
    internal const string Corner = "cornered";
    internal const string Support = "support";
    internal const string Regroup = "rally";

    internal static ResolveWeights W { get; private set; }

    internal static void Load(JsonElement e, string path)
    {
        float F(string key) => e.TryGetProperty(key, out JsonElement v) ? v.GetSingle() : throw new InvalidDataException($"{path}: resolve has no {key}");
        W = new ResolveWeights
        {
            HoldTicks = (int)F("hold_ticks"), HurtTicks = (int)F("hurt_ticks"), FleeHp = F("flee_hp_at_or_below"), StandHp = F("stand_hp_above"), DefendHp = F("defend_hp_above"),
            JoinCells = F("join_cells"), JoinAllies = (int)F("join_allies"), GuardCells = F("guard_cells"), CoverDownedCells = F("cover_downed_cells"),
            RallyCells = F("rally_cells"), RallyOdds = F("rally_raiders_per_fighter_max"), PressCells = F("press_cells"), FightBleedTicks = (int)F("fight_bleed_ticks_above"), SharedAim = F("shared_aim_factor"),
        };
    }

    internal static (int action, string why) Direct(Pawn pawn, PostureContext ctx, PawnTrack track, int policy)
    {
        int now = Find.TickManager.TicksGame;
        bool hurt = CombatState.For(pawn.Map).DamagedWithin(pawn, now, W.HurtTicks) || CeBridge.Suppressed(pawn);
        float hp = pawn.health.summaryHealth.SummaryHealthPercent;
        return ctx.Hostile ? Raider(pawn, ctx, track, policy, hurt, hp, now) : Defender(pawn, ctx, policy, hp);
    }

    private static (int, string) Defender(Pawn pawn, PostureContext ctx, int policy, float hp)
    {
        if (Cornered(pawn) is { } attacker)
        {
            ctx.ChargeTarget = attacker;
            return (PostureContract.Charge, Corner);
        }
        if (ctx.NearestEnemy == null || hp <= W.DefendHp || pawn.WorkTagIsDisabled(WorkTags.Violent) || ThreatResponse.Holds(pawn) && ThreatResponse.PostOf(pawn) == null)
        {
            return (policy, Policy);
        }
        if (PostureActions.HoldsRanged(pawn))
        {
            List<Pawn> hittable = Hittable(pawn);
            if (hittable.Count > 0)
            {
                ctx.ShootTarget = Aim(pawn, hittable, out int urgency);
                return (PostureContract.Hold, urgency == 2 ? Carrier : urgency == 1 ? Cover : Volley);
            }
            if (!OnPost(pawn) && Rally.Attacker(pawn) is { } pressing)
            {
                ctx.ShootTarget = pressing;
                return (PostureContract.Advance, Support);
            }
            if (!OnPost(pawn) && Rally.Side(pawn) is { IsValid: true } line)
            {
                ctx.MoveCell = line;
                return (PostureContract.Fallback, Regroup);
            }
            return policy == PostureContract.Hold ? (policy, Policy) : OnPost(pawn) || !Joined(pawn) ? (PostureContract.Hold, Alone) : (PostureContract.Advance, Together);
        }
        Pawn carrier = CarrierNear(pawn);
        Pawn foe = carrier ?? ctx.ChargeTarget ?? ctx.NearestEnemy;
        if (carrier != null || foe.Position.InHorDistOf(pawn.Position, W.GuardCells) || Pinned(pawn, foe))
        {
            ctx.ChargeTarget = foe;
            return (PostureContract.Charge, carrier != null ? Carrier : Close);
        }
        if (!OnPost(pawn) && Rally.Attacker(pawn) is { } pressed)
        {
            ctx.ChargeTarget = pressed;
            return (PostureContract.Charge, Support);
        }
        if (!OnPost(pawn) && Rally.Side(pawn) is { IsValid: true } side)
        {
            ctx.MoveCell = side;
            return (PostureContract.Fallback, Regroup);
        }
        return (PostureContract.Hold, Guard);
    }

    internal static bool FightsOn(Pawn pawn)
    {
        if (Cornered(pawn) != null)
        {
            return true;
        }
        if (pawn.WorkTagIsDisabled(WorkTags.Violent) || HealthUtility.TicksUntilDeathDueToBloodLoss(pawn) <= W.FightBleedTicks)
        {
            return false;
        }
        List<Pawn> raiders = Rally.Raiders(pawn);
        return raiders.Any(foe => foe.Position.InHorDistOf(pawn.Position, PostureObservation.ThreatRadius)) && !Rally.Outnumbered(pawn, raiders);
    }

    private static Pawn Cornered(Pawn pawn)
    {
        if (pawn.WorkTagIsDisabled(WorkTags.Violent))
        {
            return null;
        }
        Pawn best = null;
        foreach (IntVec3 offset in GenAdj.AdjacentCellsAndInside)
        {
            IntVec3 cell = pawn.Position + offset;
            if (cell.InBounds(pawn.Map) && cell.GetFirstPawn(pawn.Map) is { Downed: false } foe && foe.RaceProps.Humanlike && foe.HostileTo(pawn) && !foe.ThreatDisabled(pawn)
                && (best == null || foe.health.summaryHealth.SummaryHealthPercent < best.health.summaryHealth.SummaryHealthPercent))
            {
                best = foe;
            }
        }
        return best;
    }

    private static Pawn CarrierNear(Pawn pawn)
    {
        foreach (IAttackTarget target in pawn.Map.attackTargetsCache.GetPotentialTargetsFor(pawn))
        {
            if (target.Thing is Pawn foe && Urgency(foe, EmptyDowned) == 2 && foe.Position.InHorDistOf(pawn.Position, W.JoinCells) && pawn.CanReach(foe, PathEndMode.Touch, Danger.Deadly))
            {
                return foe;
            }
        }
        return null;
    }

    private static readonly List<Pawn> EmptyDowned = new();

    private static bool OnPost(Pawn pawn)
    {
        ThreatAssignment post = ThreatResponse.PostOf(pawn);
        return post != null && pawn.Position.InHorDistOf(post.Cell, Colony.Tactics.DefenceContract.Get.PostHoldCells);
    }

    private static List<Pawn> Hittable(Pawn pawn)
    {
        var found = new List<Pawn>();
        foreach (IAttackTarget target in pawn.Map.attackTargetsCache.GetPotentialTargetsFor(pawn))
        {
            if (target.Thing is Pawn foe && !foe.Downed && foe.RaceProps.Humanlike && InReach(pawn, foe))
            {
                found.Add(foe);
            }
        }
        return found;
    }

    private static Pawn Aim(Pawn pawn, List<Pawn> hittable, out int urgency)
    {
        CombatState state = CombatState.For(pawn.Map);
        List<Pawn> downed = state.DownedColonists();
        Pawn held = state.FocusOf(pawn.Faction);
        Verb verb = pawn.TryGetAttackVerb(hittable[0], !pawn.IsColonist);
        Pawn best = null;
        (int urgency, float worth) key = (-1, 0f);
        foreach (Pawn foe in hittable)
        {
            float chance = ShotReport.HitReportFor(pawn, verb, foe).TotalEstimatedHitChance;
            (int urgency, float worth) own = (Urgency(foe, downed), chance / Mathf.Max(foe.health.summaryHealth.SummaryHealthPercent, 0.1f) * (foe == held ? W.SharedAim : 1f));
            if (own.CompareTo(key) > 0)
            {
                (best, key) = (foe, own);
            }
        }
        urgency = key.urgency;
        if (held == null || !hittable.Contains(held) || urgency > Urgency(held, downed))
        {
            state.PressFocus(pawn.Faction, best);
        }
        return best;
    }

    private static int Urgency(Pawn foe, List<Pawn> downed)
    {
        if (foe == null)
        {
            return -1;
        }
        if (foe.carryTracker?.CarriedThing is Pawn { Faction: { IsPlayer: true } })
        {
            return 2;
        }
        float reach = W.CoverDownedCells * W.CoverDownedCells;
        return foe.CurJobDef == JobDefOf.Kidnap && downed.Any(d => d.Position.DistanceToSquared(foe.Position) <= reach) ? 1 : 0;
    }

    private static bool Joined(Pawn pawn)
    {
        int allies = 0;
        foreach (Pawn other in pawn.Map.mapPawns.FreeColonistsSpawned)
        {
            if (other != pawn && !other.Downed && !other.WorkTagIsDisabled(WorkTags.Violent) && PostureActions.HoldsRanged(other)
                && other.Position.InHorDistOf(pawn.Position, W.JoinCells) && ++allies >= W.JoinAllies)
            {
                return true;
            }
        }
        return false;
    }

    private static bool Pinned(Pawn pawn, Pawn foe)
    {
        foreach (Pawn other in pawn.Map.mapPawns.FreeColonistsSpawned)
        {
            if (other != pawn && !other.Downed && other.Position.AdjacentTo8WayOrInside(foe.Position) && other.CurJob?.targetA.Thing == foe)
            {
                return true;
            }
        }
        return foe.stances?.stunner?.Stunned == true || foe.carryTracker?.CarriedThing != null;
    }

    private static (int, string) Raider(Pawn pawn, PostureContext ctx, PawnTrack track, int policy, bool hurt, float hp, int now)
    {
        string order = Agendas.OrderOf(pawn.GetLord());
        bool ordered = order != track.HoldOrder;
        track.HoldOrder = order;
        if (order == AgendaWeights.CallOff || order == AgendaWeights.Regroup)
        {
            return (order == AgendaWeights.CallOff ? PostureContract.Flee : PostureContract.Fallback, Order + order);
        }
        bool targetLost = ctx.NearestEnemy == null || track.HoldTarget != null && (track.HoldTarget.Dead || track.HoldTarget.Downed || !track.HoldTarget.Spawned);
        track.HoldTarget = ctx.NearestEnemy;
        if (!hurt && !targetLost && !ordered && track.LastAction >= 0 && now - track.ActionSince < W.HoldTicks && RaiderAllows(track.LastAction, hp) && track.LastAction != policy)
        {
            return (track.LastAction, Held);
        }
        if (RaiderAllows(policy, hp))
        {
            return (policy, Policy);
        }
        return (PostureContract.Advance, policy == PostureContract.Flee ? FleeVeto : InReach(pawn, ctx.NearestEnemy) ? Fight : Commit);
    }

    private static bool RaiderAllows(int action, float hp)
    {
        if (action == PostureContract.Flee)
        {
            return hp <= W.FleeHp;
        }
        if (action == PostureContract.Fallback || action == PostureContract.HideTend)
        {
            return hp <= W.StandHp;
        }
        return true;
    }

    internal static bool InReach(Pawn pawn, Pawn target)
    {
        if (target == null || pawn.WorkTagIsDisabled(WorkTags.Violent))
        {
            return false;
        }
        Verb verb = pawn.TryGetAttackVerb(target, !pawn.IsColonist);
        return verb != null && (verb.verbProps.IsMeleeAttack ? pawn.Position.AdjacentTo8WayOrInside(target.Position) : Hittable(pawn, verb, target));
    }

    private static bool Hittable(Pawn pawn, Verb verb, Pawn target)
    {
        return pawn.Position.InHorDistOf(target.Position, verb.EffectiveRange) && verb.CanHitTarget(target);
    }
}
