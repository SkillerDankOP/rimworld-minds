using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.AI.Group;
using WaylithMinds.Colony;

namespace WaylithMinds.Society;

internal static class VisitorTrade
{
    private const string Kind = "visitor_trade";
    private const int ReserveDays = 6;
    private const int CheckInterval = 2 * GenDate.TicksPerHour;
    private const int MaxMedicine = 4;
    private static ThingDef Corn => DefDatabase<ThingDef>.GetNamedSilentFail("RawCorn");
    private static JobDef Approach => DefDatabase<JobDef>.GetNamed("Minds_ApproachTrader");

    internal static void Consider(Lord lord, GroupVisit visit, int now)
    {
        if (!StorytellerMode.Active || TradeSession.Active || visit.tradeTick >= 0 || now < visit.tradeCheck
            || lord.LordJob is not LordJob_TradeWithColony || !OpenForTrade(lord)
            || !lord.Map.IsPlayerHome || lord.Map.dangerWatcher.DangerRating != StoryDanger.None || TraderCaravanUtility.FindTrader(lord) is not Pawn trader || !trader.CanTradeNow) return;

        Map map = lord.Map;
        if (LordHasApproach(map, trader)) return;
        Pawn actor = map.mapPawns.FreeColonistsSpawned.Where(Available).OrderByDescending(p => p.GetStatValue(StatDefOf.TradePriceImprovement))
            .ThenBy(p => p.thingIDNumber)
            .FirstOrDefault(p => !trader.IsForbidden(p) && p.CanReserveAndReach(trader, PathEndMode.Touch, Danger.None));
        if (actor == null) return;
        visit.tradeCheck = now + CheckInterval;
        ColonyNeeds needs = Needs(map);
        if (!TryBarter(actor, trader, visit, needs, execute: false)) return;

        Job job = JobMaker.MakeJob(Approach, trader);
        job.expiryInterval = GenDate.TicksPerHour;
        actor.jobs.StartJob(job, actor.CurJob == null ? JobCondition.None : JobCondition.InterruptOptional, cancelBusyStances: false, tag: JobTag.Misc, preToilReservationsCanFail: true);
    }

    private static bool LordHasApproach(Map map, Pawn trader) => map.mapPawns.FreeColonistsSpawned.Any(p => p.CurJob?.def == Approach && p.CurJob.targetA.Thing == trader);

    private static bool Available(Pawn pawn) => Eligible(pawn) && pawn.jobs.jobQueue.Count == 0
        && pawn.carryTracker.CarriedThing == null
        && (pawn.CurJob == null || pawn.CurJobDef == JobDefOf.Wait_Wander || pawn.CurJobDef == JobDefOf.GotoWander || (pawn.CurJobDef?.joyKind != null && pawn.needs?.joy?.CurLevel >= 0.65f));

    private static bool Eligible(Pawn pawn) => pawn.Spawned && pawn.IsFreeColonist && !pawn.Drafted && !pawn.Downed
        && pawn.Awake() && !pawn.InMentalState && pawn.CurJob?.playerForced != true
        && pawn.health.capacities.CapableOf(PawnCapacityDefOf.Talking) && !pawn.WorkTagIsDisabled(WorkTags.Social);

    internal static bool Contact(Pawn actor, Pawn trader)
    {
        Lord lord = trader.GetLord();
        if (!StorytellerMode.Active || !Eligible(actor) || TradeSession.Active || !Visitors.Hosted(lord)
            || lord.LordJob is not LordJob_TradeWithColony || !OpenForTrade(lord)
            || actor.Map.dangerWatcher.DangerRating != StoryDanger.None || !trader.CanTradeNow || trader.IsForbidden(actor) || actor.jobs.jobQueue.Count != 0
            || !actor.Position.AdjacentTo8WayOrInside(trader.Position)
            || SocietyComponent.Instance?.VisitOf(lord) is not GroupVisit visit || visit.tradeTick >= 0) return false;
        return TryBarter(actor, trader, visit, Needs(actor.Map), execute: true);
    }

    private static bool OpenForTrade(Lord lord) => lord.CurLordToil?.GetType().FullName == "RimWorld.LordToil_DefendTraderCaravan";

    private static ColonyNeeds Needs(Map map) => ColonyNeeds.Compute(map, ViewDirty.People | ViewDirty.World);
    private static int Wanted(ColonyNeeds needs) => Math.Min(MaxMedicine, needs.MedicineShortfall);

    private static int CornReserve(ColonyNeeds needs) => Corn == null || needs.DailyFoodFall <= 0f ? 0
        : Mathf.CeilToInt(ReserveDays * needs.DailyFoodFall / Corn.GetStatValueAbstract(StatDefOf.Nutrition))
            + needs.Committed.GetValueOrDefault(Corn);

    private static bool SurplusStack(Thing thing, Pawn actor)
    {
        Map map = actor.Map;
        return thing.Spawned && thing.Map == map && thing.def == Corn && thing.IsInValidStorage()
            && !thing.IsForbidden(actor) && !thing.IsForbidden(Faction.OfPlayer) && !thing.IsBurning() && !thing.IsNotFresh()
            && thing.GetRoom()?.IsPrisonCell != true && !map.reservationManager.IsReserved(thing)
            && !map.physicalInteractionReservationManager.IsReserved(thing)
            && !map.designationManager.AllDesignationsOn(thing).Any();
    }

    private static bool TryBarter(Pawn actor, Pawn trader, GroupVisit visit, ColonyNeeds needs, bool execute)
    {
        int wanted = Wanted(needs);
        int reserve = CornReserve(needs);
        if (wanted <= 0 || reserve <= 0 || needs.Items.GetValueOrDefault(Corn) <= reserve || TradeSession.Active) return false;
        try
        {
            TradeSession.SetupWith(trader, actor, giftMode: false);
            if (TradeSession.TradeCurrency != TradeCurrency.Silver) return false;
            TradeDeal deal = TradeSession.deal;
            Tradeable corn = deal.AllTradeables.FirstOrDefault(t => t.ThingDef == Corn && t.TraderWillTrade && t.thingsColony.Count > 0);
            Tradeable currency = deal.CurrencyTradeable;
            if (corn == null || currency == null) return false;
            corn.thingsColony.RemoveAll(t => !SurplusStack(t, actor));
            if (corn.thingsColony.Count == 0) return false;
            int saleLimit = corn.CountHeldBy(Transactor.Colony) - reserve;
            if (saleLimit <= 0) return false;
            float salePrice = corn.GetPriceFor(TradeAction.PlayerSells);
            if (!(salePrice > 0f) || !float.IsFinite(salePrice)) return false;
            var offers = deal.AllTradeables.Where(t => t.ThingDef?.IsMedicine == true && t.TraderWillTrade
                && t.CountHeldBy(Transactor.Trader) > 0)
                .Select(t => (Item: t, Price: t.GetPriceFor(TradeAction.PlayerBuys)))
                .Where(o => o.Price > 0f && float.IsFinite(o.Price))
                .OrderBy(o => o.Price).ThenBy(o => o.Item.ThingDef.defName, StringComparer.Ordinal);
            foreach (var offer in offers)
            {
                for (int buy = Math.Min(wanted, offer.Item.CountHeldBy(Transactor.Trader)); buy > 0; buy--)
                {
                    int sell = Mathf.CeilToInt(buy * offer.Price / salePrice);
                    if (sell <= 0 || sell > saleLimit || !corn.CanAdjustTo(-sell).Accepted || !offer.Item.CanAdjustTo(buy).Accepted) continue;
                    corn.AdjustTo(-sell);
                    offer.Item.AdjustTo(buy);
                    deal.UpdateCurrencyCount();
                    int change = currency.CountToTransferToSource;
                    bool feasible = corn.ActionToDo == TradeAction.PlayerSells && offer.Item.ActionToDo == TradeAction.PlayerBuys
                        && change >= 0 && currency.CountPostDealFor(Transactor.Colony) >= 0
                        && currency.CountPostDealFor(Transactor.Trader) >= 0;
                    if (feasible)
                    {
                        if (!execute) return true;
                        ThingDef medicine = offer.Item.ThingDef;
                        if (!deal.TryExecute(out bool traded) || !traded) return false;
                        visit.tradeTick = Find.TickManager.TicksGame;
                        visit.tradeActor = actor.thingIDNumber;
                        visit.tradeSold = sell;
                        visit.tradeBought = buy;
                        visit.tradeProduct = medicine.defName;
                        visit.tradeChange = change;
                        Record.Write(actor, Kind, "Minds_VisitorTradeDone".Translate(sell, buy, medicine.label, trader.LabelShort).Resolve(),
                            "Minds_VisitorTradeWhy".Translate(ReserveDays, reserve, change).Resolve(), true);
                        return true;
                    }
                    corn.AdjustTo(0);
                    offer.Item.AdjustTo(0);
                }
            }
            return false;
        }
        finally
        {
            TradeSession.Close();
        }
    }
}

public class JobDriver_MindsApproachTrader : JobDriver
{
    private Pawn Trader => (Pawn)job.targetA.Thing;

    public override bool TryMakePreToilReservations(bool errorOnFailed) =>
        pawn.Reserve(Trader, job, 1, -1, null, errorOnFailed);

    protected override IEnumerable<Toil> MakeNewToils()
    {
        this.FailOnDespawnedOrNull(TargetIndex.A);
        yield return Toils_Goto.GotoThing(TargetIndex.A, PathEndMode.Touch).FailOn(() => !StorytellerMode.Active || !Trader.CanTradeNow
            || Trader.IsForbidden(pawn) || pawn.Map.dangerWatcher.DangerRating != StoryDanger.None);
        yield return Toils_General.Do(() =>
        {
            if (!VisitorTrade.Contact(pawn, Trader)) EndJobWith(JobCondition.Incompletable);
        });
    }
}
