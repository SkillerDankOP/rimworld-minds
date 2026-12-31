using System;
using System.Linq;
using RimWorld;
using Verse;

namespace WaylithMinds.Colony;

internal static class BillService
{
    internal static Bill_Production Add(IBillGiver giver, RecipeDef recipe, Action<Bill_Production> configure, bool reclaim = false)
    {
        Bill_Production obsolete = giver.BillStack.Count >= BillStack.MaxCount && reclaim && ColonyMindComponent.For(giver.Map) is ColonyMindComponent state
            ? Economy.Production.ObsoleteAtFullBench(state, giver) : null;
        if (giver.BillStack.Count >= BillStack.MaxCount && obsolete == null || recipe.MakeNewBill() is not Bill_Production bill)
        {
            return null;
        }
        configure?.Invoke(bill);
        string need = Economy.Production.Admit(giver, bill);
        if (need == null)
        {
            return null;
        }
        if (obsolete != null) giver.BillStack.Delete(obsolete);
        giver.BillStack.AddBill(bill);
        Economy.Production.Record(giver, bill, need);
        return bill;
    }

    internal static Bill_Production Counted(IBillGiver giver, RecipeDef recipe, int count, Action<Bill_Production> configure = null, bool reclaim = false) => Add(giver, recipe, bill =>
    {
        bill.repeatMode = BillRepeatModeDefOf.RepeatCount;
        bill.repeatCount = count;
        configure?.Invoke(bill);
    }, reclaim);

    internal static bool Spent(Bill bill) => bill is Bill_Production { repeatCount: <= 0 } counted && counted.repeatMode == BillRepeatModeDefOf.RepeatCount;

    internal static OwnedBill Own(ColonyMindComponent state, Bill_Production bill, string kind, Pawn owner)
    {
        OwnedBill owned = state.Owned(bill);
        if (owned == null)
        {
            owned = new OwnedBill { id = bill.GetUniqueLoadID() };
            state.bills.Add(owned);
        }
        owned.kind = kind;
        owned.pawnId = owner.thingIDNumber;
        owned.pawnName = owner.LabelShort;
        owned.Take(bill);
        return owned;
    }

    internal static Bill_Production Ensure(IBillGiver giver, RecipeDef recipe, BillRepeatModeDef mode, int target, int unpause, bool pause, bool suspended, string kind,
        Pawn owner, ColonyMindComponent state, out bool created)
    {
        created = false;
        Bill_Production bill = giver.BillStack.Bills.OfType<Bill_Production>().FirstOrDefault(b => b.recipe == recipe && !Spent(b));
        if (bill == null)
        {
            bill = Add(giver, recipe, null);
            if (bill == null)
            {
                return null;
            }
            Apply(bill, mode, target, unpause, pause, suspended);
            Own(state, bill, kind, owner);
            created = true;
            return bill;
        }
        OwnedBill record = state.Owned(bill);
        if (record == null || !record.Matches(bill) || record.pawnId != owner.thingIDNumber)
        {
            return null;
        }
        Apply(bill, mode, target, unpause, pause, suspended);
        record.Take(bill);
        return bill;
    }

    internal static bool RaiseTarget(ColonyMindComponent state, Bill_Production bill, int target)
    {
        OwnedBill owned = state.Owned(bill);
        if (owned == null || !owned.Matches(bill) || bill.repeatMode != BillRepeatModeDefOf.TargetCount || target <= bill.targetCount)
        {
            return false;
        }
        bill.targetCount = target;
        bill.paused = false;
        owned.Take(bill);
        return true;
    }

    private static void Apply(Bill_Production bill, BillRepeatModeDef mode, int target, int unpause, bool pause, bool suspended)
    {
        bill.repeatMode = mode;
        if (mode == BillRepeatModeDefOf.TargetCount)
        {
            bill.targetCount = target;
            bill.pauseWhenSatisfied = pause;
            bill.unpauseWhenYouHave = pause ? unpause : bill.unpauseWhenYouHave;
        }
        bill.suspended = suspended;
    }
}
