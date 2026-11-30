using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using WaylithMinds.Narrative;

namespace WaylithMinds.Colony;

internal sealed class WorkLease
{
    public int Pawn { get; set; }
    public string Work { get; set; }
    public int Before { get; set; }
    public int Set { get; set; }
}

internal static class WorkLeases
{
    internal static bool Borrow(Pawn pawn, WorkTypeDef work, List<WorkLease> leases, int now)
    {
        if (work == null || pawn?.workSettings == null) return false;
        if (pawn.workSettings.GetPriority(work) > 0) return true;
        if (leases.Any(l => l.Pawn == pawn.thingIDNumber && l.Work == work.defName)) return true;
        PawnMind mind = NarrativeComponent.Instance?.MindOf(pawn, true);
        if (mind == null || !Priorities.Mine(pawn, mind, work, now)) return false;
        int before = pawn.workSettings.GetPriority(work);
        if (!Priorities.Set(pawn, mind, work, 1, now, adopt: false)) return false;
        leases.Add(new WorkLease { Pawn = pawn.thingIDNumber, Work = work.defName, Before = before, Set = 1 });
        return true;
    }

    internal static bool Held(Pawn pawn, WorkLease lease, int now)
    {
        WorkTypeDef work = DefDatabase<WorkTypeDef>.GetNamedSilentFail(lease?.Work);
        PawnMind mind = work == null || pawn == null ? null : NarrativeComponent.Instance?.MindOf(pawn, true);
        return mind != null && pawn.workSettings?.GetPriority(work) == lease.Set && Priorities.Mine(pawn, mind, work, now);
    }

    internal static void Restore(Pawn pawn, WorkLease lease, int now)
    {
        WorkTypeDef work = DefDatabase<WorkTypeDef>.GetNamedSilentFail(lease?.Work);
        PawnMind mind = work == null || pawn == null ? null : NarrativeComponent.Instance?.MindOf(pawn, true);
        if (mind == null || pawn.workSettings?.EverWork != true || pawn.workSettings.GetPriority(work) != lease.Set || !Priorities.Mine(pawn, mind, work, now)) return;
        Priorities.Set(pawn, mind, work, lease.Before, now, adopt: false);
    }

    internal static void Release(WorkLease lease, int now)
    {
        if (lease == null) return;
        Pawn pawn = PawnsFinder.AllMapsWorldAndTemporary_Alive.FirstOrDefault(p => p.thingIDNumber == lease.Pawn);
        if (pawn == null || pawn.Dead) return;
        Restore(pawn, lease, now);
    }

    internal static bool Validate(List<WorkLease> leases, int maximum)
    {
        return leases != null && leases.Count <= maximum
            && leases.All(l => l != null && l.Pawn > 0 && !string.IsNullOrWhiteSpace(l.Work) && l.Before >= 0 && l.Set is >= 1 and <= 4)
            && leases.Select(l => (l.Pawn, l.Work)).Distinct().Count() == leases.Count;
    }
}
