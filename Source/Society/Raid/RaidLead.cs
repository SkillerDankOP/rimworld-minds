using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;
using Verse.AI.Group;
using WaylithMinds.Colony;
using WaylithMinds.Minds;

namespace WaylithMinds.Society;

internal static class RaidLead
{
    internal static bool FightOn => Gym.DefenceOps.FightOn;

    internal static float Strength(Lord lord)
    {
        float sum = 0f;
        foreach (Pawn pawn in lord.ownedPawns)
        {
            if (Groups.Member(pawn) && pawn.Spawned && !pawn.Downed)
            {
                sum += pawn.health.summaryHealth.SummaryHealthPercent;
            }
        }
        return sum;
    }

    internal static float ColonyStrength(Map map)
    {
        float sum = 0f;
        foreach (Pawn pawn in map.mapPawns.FreeColonistsSpawned)
        {
            if (!pawn.Downed && !pawn.WorkTagIsDisabled(WorkTags.Violent))
            {
                sum += pawn.health.summaryHealth.SummaryHealthPercent;
            }
        }
        return sum;
    }

    internal static string Act(Lord lord, GroupAgenda agenda, string choice, int now)
    {
        LordToil current = lord.CurLordToil;
        if (agenda.withdrawn >= 0 || current == null)
        {
            return null;
        }
        if (choice == AgendaWeights.CallOff)
        {
            agenda.withdrawn = now;
            if (Leaving(current))
            {
                return null;
            }
            LordToil exit = lord.Graph.lordToils.FirstOrDefault(t => t is LordToil_ExitMap) ?? lord.Graph.lordToils.FirstOrDefault(t => t is LordToil_PanicFlee);
            if (exit == null || !lord.Map.CanEverExit)
            {
                return null;
            }
            lord.GotoToil(exit);
            return "withdraw";
        }
        if (choice == AgendaWeights.Press && current is LordToil_Stage && Exposed(lord, now))
        {
            Transition go = lord.Graph.transitions.FirstOrDefault(t => t.sources.Contains(current) && t.target != current && !Leaving(t.target));
            if (go != null)
            {
                go.Execute(lord);
                return "assault";
            }
        }
        return null;
    }

    private static bool Leaving(LordToil toil) => toil is LordToil_ExitMap or LordToil_PanicFlee or LordToil_StealCover or LordToil_KidnapCover;

    private static bool Exposed(Lord lord, int now)
    {
        CombatState state = CombatState.For(lord.Map);
        float sight = ThreatResponse.SightRange;
        List<Pawn> colonists = lord.Map.mapPawns.FreeColonistsSpawned.Where(c => !c.Downed).ToList();
        foreach (Pawn member in lord.ownedPawns)
        {
            if (!member.Spawned || member.Downed)
            {
                continue;
            }
            if (state.DamagedWithin(member, now, Agendas.Weights.DecideTicks) || colonists.Any(c => c.Position.InHorDistOf(member.Position, sight) && c.CanSee(member)))
            {
                return true;
            }
        }
        return false;
    }

    internal static (GroupAgenda agenda, string kind) Vetoed(Transition transition, Lord lord)
    {
        string kind = transition.target switch
        {
            LordToil_PanicFlee => AgendaWeights.Flee,
            LordToil_StealCover => AgendaWeights.Steal,
            LordToil_KidnapCover => AgendaWeights.Kidnap,
            _ => null,
        };
        if (kind == null || transition.sources.Any(Leaving)
            || kind == AgendaWeights.Flee && !transition.triggers.Any(t => t is Trigger_FractionPawnsLost))
        {
            return (null, null);
        }
        GroupAgenda agenda = Agendas.OpenOf(lord);
        if (agenda == null || agenda.withdrawn >= 0)
        {
            return (null, null);
        }
        string choice = agenda.decisions.LastOrDefault()?.choice ?? AgendaWeights.Press;
        bool veto = kind == AgendaWeights.Flee
            || (kind == AgendaWeights.Steal || kind == AgendaWeights.Kidnap) && AgendaMath.Objective(agenda.kind, choice, new[] { kind }, Agendas.Weights) == null;
        return veto ? (agenda, kind) : (null, null);
    }

    internal static bool Fires(Transition transition, Lord lord, TriggerSignal signal)
    {
        foreach (Trigger trigger in transition.triggers)
        {
            if (trigger.ActivateOn(lord, signal) && (trigger.filters == null || trigger.filters.All(f => f.AllowActivation(lord, signal))))
            {
                return true;
            }
        }
        return false;
    }
}

[HarmonyPatch(typeof(Transition), nameof(Transition.CheckSignal))]
internal static class RaidLeadVetoPatch
{
    private static bool Prefix(Transition __instance, Lord lord, TriggerSignal signal, ref bool __result)
    {
        try
        {
            (GroupAgenda agenda, string kind) = RaidLead.Vetoed(__instance, lord);
            if (agenda == null)
            {
                return true;
            }
            if (RaidLead.Fires(__instance, lord, signal))
            {
                Agendas.Vetoed(lord, agenda, kind, lord.CurLordToil?.GetType().Name ?? "none");
            }
        }
        catch (Exception e)
        {
            Log.ErrorOnce($"{MindsMod.Tag} the raid leader's veto failed: {e}", 0x7a1d02);
            return true;
        }
        __result = false;
        return false;
    }
}
