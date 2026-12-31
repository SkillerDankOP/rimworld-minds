using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;
using WaylithMinds.Narrative;

namespace WaylithMinds.Colony;

internal sealed class SleepConcern : IConcernHandler
{
    public IReadOnlyList<string> Kinds { get; } = new[] { Concerns.Sleep };

    public string Decide(string kind, Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now)
    {
        BedMove move = Sleep.Best(pawn, view.Map);
        if (move == null || !Sleep.Move(pawn, move))
        {
            return null;
        }
        string gain = move.Gain.ToString("0");
        return move.Partner != null ? "Minds_DoSleepTogether".Translate(move.Bed.LabelShort, move.Partner.LabelShort, move.Reason, gain).Resolve()
            : "Minds_DoSleepMove".Translate(move.Bed.LabelShort, move.Reason, gain).Resolve();
    }
}

internal sealed class ArmsConcern : IConcernHandler
{
    public IReadOnlyList<string> Kinds { get; } = new[] { Concerns.Arms };

    public string Decide(string kind, Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now)
    {
        Readiness.WeaponSwap swap = Readiness.Respected(pawn);
        Job job = swap == null ? null : JobMaker.MakeJob(JobDefOf.Equip, swap.Weapon);
        if (job == null || !pawn.jobs.TryTakeOrderedJob(job, JobTag.Misc))
        {
            return null;
        }
        job.playerForced = false;
        return "Minds_DoArmsRespect".Translate(swap.Weapon.LabelShort, swap.Held.LabelShort, swap.Gain.ToString("0")).Resolve();
    }
}

internal sealed class PainConcern : IConcernHandler
{
    public IReadOnlyList<string> Kinds { get; } = new[] { Concerns.Pain, Concerns.Withdrawal };

    public string Decide(string kind, Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now)
    {
        ColonyMindComponent state = view.Map.GetComponent<ColonyMindComponent>();
        if (kind == Concerns.Pain)
        {
            PainDose dose = Pain.Relief(pawn, state, now);
            return dose != null && Pain.Take(pawn, dose.Drug, state, now) ? "Minds_DoPainDose".Translate(dose.Drug.LabelNoCount, dose.Gain.ToString("0")).Resolve() : null;
        }
        Hediff_Addiction addiction = Pain.Withdrawal(pawn);
        if (addiction == null)
        {
            return null;
        }
        ConcernInputs own = ConcernEvaluator.Inputs(pawn, mind, view, now);
        Thing drug = Pain.Dose(pawn, addiction, state, now);
        if (drug != null && own.BreakGap < PlannerWeights.Schedule.ReliefBreakMargin)
        {
            return Pain.Take(pawn, drug, state, now) ? "Minds_DoWithdrawDose".Translate(drug.LabelNoCount, addiction.LabelBase).Resolve() : null;
        }
        if (own.ReliefSet)
        {
            return null;
        }
        List<string> hours = SchedulePlanner.Relieve(pawn, mind, PlannerWeights.Schedule.ReliefBreakHours, 0);
        mind.tasks.Add(new MindTask { kind = Concerns.Relief, created = now, until = now + (int)(PlannerWeights.Schedule.ReliefDays * GenDate.TicksPerDay), hours = hours });
        return "Minds_DoWithdrawRide".Translate(addiction.LabelBase, hours.Count).Resolve();
    }
}

internal sealed class ReliefConcern : IConcernHandler
{
    public IReadOnlyList<string> Kinds { get; } = new[] { Concerns.Relief };

    public string Decide(string kind, Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now)
    {
        ConcernInputs own = ConcernEvaluator.Inputs(pawn, mind, view, now);
        ScheduleWeights schedule = PlannerWeights.Schedule;
        bool near = own.BreakGap < schedule.ReliefBreakMargin;
        int sleep = near && own.Rest < Need_Rest.ThreshTired ? 1 : 0;
        List<string> hours = SchedulePlanner.Relieve(pawn, mind, near ? schedule.ReliefBreakHours : schedule.ReliefJoyHours, sleep);
        if (hours.Count == 0)
        {
            return null;
        }
        mind.tasks.Add(new MindTask { kind = Concerns.Relief, created = now, until = now + (int)(schedule.ReliefDays * GenDate.TicksPerDay), hours = hours });
        return near ? "Minds_DoReliefBreak".Translate(hours.Count, sleep).Resolve() : "Minds_DoReliefJoy".Translate(hours.Count).Resolve();
    }
}

internal sealed class RecruitConcern : IConcernHandler
{
    public IReadOnlyList<string> Kinds { get; } = new[] { Concerns.Recruit };

    public string Decide(string kind, Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now)
    {
        ColonyMindComponent state = view.State;
        var parts = new List<string>();
        List<Pawn> capturable = view.Capturable;
        if (capturable.Count > 0 && !view.Inputs.PrisonerSpot)
        {
            string where = PrisonPlan.PlaceSpot(view.Map, view.Anchor, state, now, pawn.thingIDNumber);
            if (where != null)
            {
                parts.Add("Minds_DoPrisonSpot".Translate(where).Resolve());
            }
        }
        if (PrisonPlan.RestoreCell(view.Map))
        {
            parts.Add("Minds_DoPrisonCell".Translate().Resolve());
        }
        if (view.Inputs.RecruitOpen > 0)
        {
            Pawn warden = PrisonPlan.Warden(view.Needs.Colonists) ?? pawn;
            if (WorkPlanner.Raise(state, warden, WorkTypeDefOf.Warden, now, Concerns.Recruit))
            {
                parts.Add("Minds_DoWard".Translate(warden.LabelShort).Resolve());
            }
        }
        Pawn victim = capturable.FirstOrDefault();
        if (victim != null && state.cooldowns.Ready(Cooldowns.Capture, now, PlannerWeights.Concern.CaptureRetryTicks))
        {
            state.cooldowns.Mark(Cooldowns.Capture, now);
            Pawn arrestor = PrisonPlan.Arrestor(view.Map, view.Needs.Colonists, victim, pawn);
            if (arrestor != null && PrisonPlan.Arrest(arrestor, victim))
            {
                parts.Add("Minds_DoCapture".Translate(arrestor.LabelShort, victim.LabelShort).Resolve());
            }
        }
        int opened = PrisonPlan.Open(view.Map);
        if (opened > 0)
        {
            parts.Add("Minds_DoRecruitMode".Translate(opened).Resolve());
        }
        return ConcernHandlers.Join(parts);
    }
}

internal sealed class RoleConcern : IConcernHandler
{
    public IReadOnlyList<string> Kinds { get; } = new[] { Concerns.Role };

    public string Decide(string kind, Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now)
    {
        Precept_Role role = view.RoleVacancy;
        if (role == null || role.ChosenPawnSingle() != null)
        {
            return null;
        }
        bool voice = view.Leader?.Pawn == pawn;
        Pawn from = task == null ? null : view.Needs.Colonists.FirstOrDefault(colonist => colonist.thingIDNumber == task.from);
        if (task != null && !voice)
        {
            return Authority.Claim(role, pawn) ? "Minds_DoRoleAccepted".Translate(role.LabelCap, task.fromName ?? "-").Resolve() : null;
        }
        if (task != null && from != null && from != pawn)
        {
            return Authority.Claim(role, from) ? "Minds_DoRoleGiven".Translate(from.LabelShort, role.LabelCap).Resolve() : null;
        }
        if (!voice)
        {
            return null;
        }
        string reason = "Minds_ConcernRole".Translate(role.LabelCap, view.RoleCandidates[0].LabelShort, Authority.Standing(view.RoleCandidates[0], view.Needs.Colonists)).Resolve();
        foreach (Pawn candidate in view.RoleCandidates)
        {
            if (candidate == pawn)
            {
                return Authority.Claim(role, pawn) ? "Minds_DoRoleSelf".Translate(role.LabelCap).Resolve() : null;
            }
            if (Delegation.AskedRecently(mind, Concerns.Role, candidate.thingIDNumber, now))
            {
                continue;
            }
            string ask = "Minds_AskRoleTake".Translate(role.LabelCap).Resolve();
            return Delegation.Ask(pawn, mind, candidate, Concerns.Role, ask, reason, view, now) ? "Minds_DoRolePropose".Translate(candidate.LabelShort, role.LabelCap).Resolve() : null;
        }
        return null;
    }
}

internal sealed class RitualConcern : IConcernHandler
{
    public IReadOnlyList<string> Kinds { get; } = new[] { Concerns.Ritual };

    public string Decide(string kind, Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now) => IdeoRituals.Begin(pawn, ConcernEvaluator.Inputs(pawn, mind, view, now), now);
}

internal sealed class AmendsConcern : IConcernHandler
{
    public IReadOnlyList<string> Kinds { get; } = new[] { Concerns.Amends };

    public string Decide(string kind, Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now)
    {
        WorkTypeDef work = ConcernEvaluator.MeditationWork(pawn);
        if (work == null)
        {
            return null;
        }
        int was = pawn.workSettings.GetPriority(work);
        if (was != 1 && !Priorities.Set(pawn, mind, work, 1, now, adopt: false))
        {
            return null;
        }
        int span = Delegation.Hours(PlannerWeights.Deliberation.TaskHours);
        mind.tasks.Add(new MindTask
        {
            kind = Concerns.Amends,
            work = work.defName,
            from = pawn.thingIDNumber,
            fromName = pawn.LabelShort,
            reason = view.Inputs.AmendsReason,
            created = now,
            until = now + span,
            done = true,
            set = 1,
            restore = was,
        });
        return "Minds_DoAmends".Translate(ReflectionPrompt.Sentence(view.Inputs.AmendsReason ?? "", 90)).Resolve();
    }
}
