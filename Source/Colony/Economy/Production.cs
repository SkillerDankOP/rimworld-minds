using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using RimWorld;
using Verse;

namespace WaylithMinds.Colony.Economy;

internal readonly record struct Demand(int Wanted, int Held, int UnderWay, string Need)
{
    internal int Open => Math.Max(0, Wanted - Held - UnderWay);
}

internal static class Production
{
    internal const string Kind = "made";
    internal const string Layer = "layer";
    internal const string Climate = "climate";
    internal const string Spare = "spare";
    internal const string Protection = "protection";
    internal const string Arms = "arms";
    internal const string Stock = "stock";
    internal const string Trade = "trade";
    private const string Gate = "production";

    private static ProductionWeights Weights => EconomyConfig.Production;

    private static int Hours(float hours) => (int)(hours * GenDate.TicksPerHour);

    internal static List<Pawn> Colonists(Map map) => ColonyNeeds.ColonistsOf(map).Where(p => p.Spawned && !p.Dead).ToList();

    internal static bool Wears(Pawn pawn, ThingDef def)
    {
        ApparelProperties apparel = def.apparel;
        if (apparel == null || pawn.apparel == null || !apparel.PawnCanWear(pawn) || !ApparelUtility.HasPartsToWear(pawn, def)) return false;
        if (apparel.blocksVision || apparel.slaveApparel && !pawn.IsSlave || apparel.mechanitorApparel && pawn.mechanitor == null) return false;
        return pawn.outfits?.CurrentApparelPolicy?.filter.Allows(def) != false;
    }

    internal static string NeedOf(Pawn pawn, ThingDef def, ThingDef stuff, IReadOnlyDictionary<int, (float cold, float heat)> exposure)
    {
        if (Readiness.Weapon(def))
        {
            ThingDef held = pawn.equipment?.Primary?.def;
            return pawn.equipment != null && !pawn.WorkTagIsDisabled(WorkTags.Violent) && (held == null || !Readiness.Weapon(held)) ? Arms : null;
        }
        if (!Wears(pawn, def)) return null;
        List<Apparel> worn = pawn.apparel.WornApparel;
        List<Apparel> displaced = worn.Where(a => !ApparelUtility.CanWearTogether(def, a.def, pawn.RaceProps.body)).ToList();
        if (pawn.apparel.AllRequirements.Any(r => r.requirement.IsActive(pawn) && !r.requirement.IsMet(pawn) && r.requirement.RequiredForPawn(pawn, def))) return Layer;
        if (MindsBare(pawn) && (Bare(def, worn, BodyPartGroupDefOf.Torso) || Bare(def, worn, BodyPartGroupDefOf.Legs))) return Layer;
        if (displaced.Any(a => a.WornByCorpse || a.def.useHitPoints && a.HitPoints < a.MaxHitPoints * Weights.SpareBelow)) return Spare;
        if (exposure.TryGetValue(pawn.thingIDNumber, out (float cold, float heat) exposed)
            && (exposed.cold > 0f && Gains(def, stuff, displaced, StatDefOf.Insulation_Cold, 0f) || exposed.heat > 0f && Gains(def, stuff, displaced, StatDefOf.Insulation_Heat, 0f)))
            return Climate;
        if (Readiness.Armour(def) && Readiness.Protects(pawn) && Gains(def, stuff, displaced, StatDefOf.ArmorRating_Sharp, Weights.ArmourMargin)) return Protection;
        return null;
    }

    private static bool MindsBare(Pawn pawn) => ThoughtUtility.CanGetThought(pawn, ThoughtDefOf.Naked, checkIfNullified: true);

    private static bool Bare(ThingDef def, List<Apparel> worn, BodyPartGroupDef group) =>
        def.apparel.bodyPartGroups.Contains(group) && !worn.Any(a => a.def.apparel.bodyPartGroups.Contains(group));

    private static bool Gains(ThingDef def, ThingDef stuff, List<Apparel> displaced, StatDef stat, float margin)
    {
        float offered = def.GetStatValueAbstract(stat, def.MadeFromStuff ? stuff ?? GenStuff.DefaultStuffFor(def) : null);
        return offered > 0f && offered > displaced.Sum(a => a.GetStatValue(stat)) + margin;
    }

    internal static Demand For(Map map, ThingDef product, ThingDef stuff, Pawn only, Func<Bill_Production, bool> counts)
    {
        string family = Families.Of(product);
        var exposure = ClimatePreparedness.Exposure(map);
        var needers = new List<Pawn>();
        string need = null;
        foreach (Pawn pawn in only != null ? new List<Pawn> { only } : Colonists(map))
        {
            string kind = NeedOf(pawn, product, stuff, exposure);
            if (kind == null) continue;
            needers.Add(pawn);
            need ??= kind;
        }
        int trade = TradeDemand.Wanted(map, product);
        if (needers.Count + trade == 0) return new Demand(0, 0, 0, null);
        bool Serves(ThingDef def, ThingDef made) => def == product && trade > 0 || needers.Any(p => NeedOf(p, def, made, exposure) != null);
        int held = map.listerThings.ThingsInGroup(family == Families.Weapon ? ThingRequestGroup.Weapon : ThingRequestGroup.Apparel)
            .Count(t => Families.Of(t.def) == family && Usable(map, t) && Serves(t.def, t.Stuff));
        int underway = 0;
        foreach (Bill_Production bill in Bills(map).Select(b => b.bill))
        {
            ThingDef made = bill.recipe.ProducedThingDef;
            if (bill.suspended || Families.Of(made) != family || !counts(bill) || !Serves(made, StuffOf(map, bill, made))) continue;
            underway += Remaining(bill, needers.Count + trade);
        }
        return new Demand(needers.Count + trade, held, underway, need ?? Trade);
    }

    private static readonly Dictionary<(int map, ThingDef product, ThingDef stuff), (int tick, int open)> opened = new();

    static Production()
    {
        GameReset.Register(opened.Clear);
    }

    internal static int Open(Map map, ThingDef product, ThingDef stuff)
    {
        if (!EconomyConfig.Ready || product == null || !Families.Kept(Families.Of(product))) return int.MaxValue;
        int now = Find.TickManager.TicksGame;
        if (opened.TryGetValue((map.uniqueID, product, stuff), out (int tick, int open) known) && known.tick == now) return known.open;
        if (opened.Count > 4096) opened.Clear();
        int open = For(map, product, stuff, null, _ => true).Open;
        opened[(map.uniqueID, product, stuff)] = (now, open);
        return open;
    }

    private static bool Usable(Map map, Thing thing) => thing.Spawned && !thing.Position.Fogged(map) && !thing.IsForbidden(Faction.OfPlayer) && !thing.IsBurning()
        && thing is not Apparel { WornByCorpse: true } && (!thing.def.useHitPoints || thing.HitPoints >= thing.MaxHitPoints * Weights.SpareBelow);

    private static int Remaining(Bill_Production bill, int open)
    {
        if (bill.repeatMode == BillRepeatModeDefOf.RepeatCount) return bill.repeatCount;
        if (bill.repeatMode == BillRepeatModeDefOf.TargetCount) return Math.Max(0, bill.targetCount - bill.recipe.WorkerCounter.CountProducts(bill));
        return open;
    }

    internal static ThingDef StuffOf(Map map, Bill_Production bill, ThingDef product) => product?.MadeFromStuff != true ? null
        : bill.ingredientFilter.AllowedThingDefs.Where(d => d.IsStuff && d.stuffProps.CanMake(product))
            .OrderByDescending(d => map.resourceCounter.GetCount(d)).ThenBy(d => d.BaseMarketValue).ThenBy(d => d.defName, StringComparer.Ordinal).FirstOrDefault();

    private static IEnumerable<(IBillGiver giver, Bill_Production bill)> Bills(Map map) => map.listerBuildings.allBuildingsColonist.OfType<IBillGiver>()
        .Where(g => g.BillStack != null).SelectMany(g => g.BillStack.Bills.OfType<Bill_Production>().Select(b => (g, b)));

    internal static float UnitCost(Map map, RecipeDef recipe, ThingDef stuff)
    {
        float cost = recipe.WorkAmountForStuff(stuff) / GenDate.TicksPerHour * Weights.WorkHourCost;
        ThingDef product = recipe.ProducedThingDef;
        if (product == null) return cost;
        foreach (ThingDefCountClass part in product.CostListAdjusted(product.MadeFromStuff ? stuff ?? GenStuff.DefaultStuffFor(product) : null, false))
            cost += part.count * part.thingDef.BaseMarketValue * (map.resourceCounter.GetCount(part.thingDef) < Weights.ScarceStock ? Weights.ScarceFactor : 1f);
        return cost;
    }

    internal static List<(IBillGiver giver, Bill_Production bill, OwnedBill owned)> Cheapest(Map map, IEnumerable<(IBillGiver giver, Bill_Production bill, OwnedBill owned)> bills) => bills
        .OrderBy(b => UnitCost(map, b.bill.recipe, StuffOf(map, b.bill, b.bill.recipe.ProducedThingDef))).ThenBy(b => b.bill.GetUniqueLoadID(), StringComparer.Ordinal).ToList();

    internal static string Admit(IBillGiver giver, Bill_Production bill)
    {
        ThingDef product = bill.recipe.ProducedThingDef;
        if (!EconomyConfig.Ready || product == null || !Families.Kept(Families.Of(product))) return Stock;
        Map map = giver.Map;
        ColonyMindComponent state = ColonyMindComponent.For(map);
        float cost = UnitCost(map, bill.recipe, StuffOf(map, bill, product));
        bool Counts(Bill_Production other) => state?.Owned(other)?.need == null || UnitCost(map, other.recipe, StuffOf(map, other, other.recipe.ProducedThingDef)) <= cost;
        Demand demand = For(map, product, StuffOf(map, bill, product), bill.PawnRestriction, Counts);
        if (demand.Open <= 0)
        {
            state?.Skip(Gate, demand.Wanted == 0 ? "no_need" : "need_met", Find.TickManager.TicksGame);
            return null;
        }
        if (bill.repeatMode == BillRepeatModeDefOf.RepeatCount && bill.repeatCount > demand.Open) bill.repeatCount = demand.Open;
        return demand.Need;
    }

    internal static void Record(IBillGiver giver, Bill_Production bill, string need)
    {
        if (ColonyMindComponent.For(giver.Map) is not ColonyMindComponent state) return;
        var owned = new OwnedBill { id = bill.GetUniqueLoadID(), kind = Kind, need = need, pawnId = bill.PawnRestriction?.thingIDNumber ?? -1, pawnName = bill.PawnRestriction?.LabelShort };
        owned.Take(bill);
        if (bill.recipe.ProducedThingDef?.IsApparel == true) owned.queueSettings = QueueSettings(bill);
        state.bills.Add(owned);
    }

    private static string QueueSettings(Bill_Production bill)
    {
        ThingFilter filter = bill.ingredientFilter;
        string counting = FormattableString.Invariant($"{bill.repeatCount}|{bill.includeEquipped}|{bill.includeTainted}|{bill.hpRange}|{bill.qualityRange}|{bill.limitToAllowedStuff}");
        string work = FormattableString.Invariant($"{bill.ingredientSearchRadius}|{bill.allowedSkillRange}|{bill.PawnRestriction?.thingIDNumber}|{bill.SlavesOnly}|{bill.MechsOnly}|{bill.NonMechsOnly}");
        string styling = FormattableString.Invariant($"{bill.RenamableLabel}|{bill.style?.defName}|{bill.precept?.GetUniqueLoadID()}|{bill.globalStyle}|{bill.graphicIndexOverride}");
        string ranges = FormattableString.Invariant($"{filter.AllowedHitPointsPercents}|{filter.AllowedMentalBreakChance}|{filter.AllowedQualityLevels}");
        string things = string.Join(",", filter.AllowedThingDefs.Where(d => bill.recipe.fixedIngredientFilter?.Allows(d) != false)
            .Select(d => d.defName).OrderBy(n => n, StringComparer.Ordinal));
        string special = string.Join(",", DefDatabase<SpecialThingFilterDef>.AllDefs.Where(d => !filter.Allows(d)).Select(d => d.defName).OrderBy(n => n, StringComparer.Ordinal));
        string settings = string.Join("|", counting, work, styling, ranges, bill.GetStoreMode()?.defName, things, special);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(settings)));
    }

    internal static bool WorkOutstanding(Map map, Bill_Production bill) =>
        bill is Bill_ProductionWithUft { BoundUft: not null } || map.mapPawns.AllPawnsSpawned.Any(p => p.CurJob?.bill == bill
            || p.jobs?.jobQueue?.Any(q => q.job?.bill == bill) == true);

    internal static Bill_Production ObsoleteAtFullBench(ColonyMindComponent state, IBillGiver giver)
        => ObsoleteAtFullBench(state, giver, allowLegacyWait: false);

    internal static bool LegacyBillSlotPending(ColonyMindComponent state, IBillGiver giver) =>
        ObsoleteAtFullBench(state, giver, allowLegacyWait: true) != null;

    private static Bill_Production ObsoleteAtFullBench(ColonyMindComponent state, IBillGiver giver, bool allowLegacyWait)
    {
        if (!EconomyConfig.Ready || giver.BillStack.Count < BillStack.MaxCount
            || Authority.Speaker(Colonists(state.map), state.speakerId) == null) return null;
        Map map = state.map;
        foreach (Bill_Production bill in giver.BillStack.Bills.OfType<Bill_Production>())
        {
            OwnedBill owned = state.Owned(bill);
            if (!bill.suspended || owned is not { held: >= 0, need: not null } || !owned.Matches(bill) || bill.PawnRestriction != null
                || bill.GetIncludeSlotGroup() != null || bill.GetStoreMode() == BillStoreModeDefOf.SpecificStockpile || WorkOutstanding(map, bill)) continue;
            if (allowLegacyWait)
            {
                if (owned.queueSettings != null || Find.TickManager.TicksGame - owned.held >= Hours(Weights.RemoveAfterHours + Weights.ReconcileHours)) continue;
            }
            else if (owned.queueSettings == null || owned.queueSettings != QueueSettings(bill)) continue;
            ThingDef product = bill.recipe.ProducedThingDef;
            if (product?.IsApparel == true && For(map, product, StuffOf(map, bill, product), null, other => other != bill).Open <= 0)
                return bill;
        }
        return null;
    }

    internal static bool Held(ColonyMindComponent state, Bill_Production bill) => bill.suspended && state.Owned(bill) is { held: >= 0 } owned && owned.Matches(bill);

    internal static void Tick(ColonyMindComponent state, int now)
    {
        Map map = state.map;
        if (!EconomyConfig.Ready || !state.cooldowns.Ready(Cooldowns.Production, now, Hours(Weights.ReconcileHours))) return;
        state.cooldowns.Mark(Cooldowns.Production, now);
        List<Pawn> colonists = Colonists(map);
        if (colonists.Count == 0) return;
        var governed = Bills(map).Select(b => (b.giver, b.bill, owned: state.Owned(b.bill)))
            .Where(b => b.owned?.need != null && b.owned.Matches(b.bill) && Families.Kept(Families.Of(b.bill.recipe.ProducedThingDef))).ToList();
        if (governed.Count == 0) return;
        Pawn speaker = Authority.Speaker(colonists, state.speakerId);
        if (speaker == null) return;
        var ours = governed.Select(b => b.bill).ToHashSet();
        var kept = new HashSet<Bill_Production>();
        var changes = new List<string>();
        foreach (var family in governed.GroupBy(b => Families.Of(b.bill.recipe.ProducedThingDef)).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            foreach ((IBillGiver giver, Bill_Production bill, OwnedBill owned) in Cheapest(map, family))
            {
                string reason = Review(state, map, colonists, bill, owned, ours, kept, now, out bool remove);
                if (remove) giver.BillStack.Delete(bill);
                if (reason != null) changes.Add(reason);
            }
        }
        if (changes.Count == 0) return;
        DecisionRecord.Write(speaker, Concerns.Craft, "Minds_DoProductionReview".Translate(string.Join("; ", changes)).Resolve(), "Minds_ProductionWhy".Translate().Resolve());
    }

    private static string Review(ColonyMindComponent state, Map map, List<Pawn> colonists, Bill_Production bill, OwnedBill owned, HashSet<Bill_Production> ours,
        HashSet<Bill_Production> kept, int now, out bool remove)
    {
        remove = false;
        ThingDef product = bill.recipe.ProducedThingDef;
        string label = product.label;
        Pawn only = bill.PawnRestriction;
        if (only != null)
        {
            remove = only.Dead || !colonists.Contains(only);
            return remove ? "Minds_BillRemoved".Translate(label, "Minds_BillOwnerGone".Translate()).Resolve() : null;
        }
        if (bill.repeatMode == BillRepeatModeDefOf.RepeatCount && bill.repeatCount <= 0)
        {
            remove = true;
            return null;
        }
        if (!colonists.Any(p => product.IsApparel ? Wears(p, product) : !p.WorkTagIsDisabled(WorkTags.Violent)))
        {
            remove = true;
            return "Minds_BillRemoved".Translate(label, "Minds_BillNobody".Translate()).Resolve();
        }
        Demand demand = For(map, product, StuffOf(map, bill, product), null, other => other != bill && (!ours.Contains(other) || kept.Contains(other)));
        string why = Why(demand, owned.need);
        if (demand.Open <= 0)
        {
            if (!bill.suspended)
            {
                bill.suspended = true;
                owned.held = now;
                owned.Take(bill);
                return "Minds_BillHeld".Translate(label, why).Resolve();
            }
            if (owned.held < 0 || now - owned.held < Hours(Weights.RemoveAfterHours) || WorkOutstanding(map, bill)) return null;
            remove = true;
            return "Minds_BillRemoved".Translate(label, "Minds_BillLongHeld".Translate(Weights.RemoveAfterHours.ToString("0"))).Resolve();
        }
        string change = null;
        owned.need = demand.Need;
        if (bill.suspended && owned.held >= 0)
        {
            bill.suspended = false;
            owned.held = -1;
            owned.Take(bill);
            change = "Minds_BillResumed".Translate(label, Why(demand, owned.need)).Resolve();
        }
        if (!bill.suspended && bill.repeatMode == BillRepeatModeDefOf.RepeatCount && bill.repeatCount > demand.Open)
        {
            bool original = owned.queueSettings != null && owned.queueSettings == QueueSettings(bill);
            bill.repeatCount = demand.Open;
            if (original) owned.queueSettings = QueueSettings(bill);
            change = "Minds_BillTrimmed".Translate(label, demand.Open, Why(demand, owned.need)).Resolve();
        }
        if (!bill.suspended) kept.Add(bill);
        return change;
    }

    private static string Why(Demand demand, string need) =>
        "Minds_BillNeed".Translate(("Minds_Need_" + (demand.Need ?? need ?? Stock)).Translate(), demand.Wanted, demand.Held, demand.UnderWay).Resolve();
}
