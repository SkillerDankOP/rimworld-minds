using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;

namespace WaylithMinds.Colony;

internal static partial class FoodSecurity
{
    private sealed class Hunter
    {
        internal Pawn Pawn;
        internal Thing Weapon;
        internal float Dps;
        internal float Damage;
        internal float Range;
        internal bool Armed;
    }

    private static List<Hunter> Armed(List<Pawn> colonists) => colonists
        .Where(p => p.equipment != null && !p.WorkTagIsDisabled(WorkTags.Violent) && PawnPick.Fits(p, WorkTypeDefOf.Hunting) && WorkGiver_HunterHunt.HasHuntingWeapon(p))
        .Select(p => Of(p, p.equipment.Primary, true)).Where(h => h != null).ToList();

    private static Hunter BestHunter(List<Pawn> colonists, Map map)
    {
        List<Hunter> armed = Armed(colonists);
        Pawn shot = PawnPick.Best(armed.Select(h => h.Pawn), WorkTypeDefOf.Hunting);
        if (shot != null) return armed.First(h => h.Pawn == shot);
        List<Thing> spares = map.listerThings.ThingsInGroup(ThingRequestGroup.Weapon).Where(t => t.Spawned && SupplyPlanner.Hunts(t) && !t.IsForbidden(Faction.OfPlayer)).ToList();
        if (spares.Count == 0) return null;
        bool Takes(Pawn p, Thing spare) => EquipmentUtility.CanEquip(spare, p) && p.CanReach(spare, PathEndMode.ClosestTouch, Danger.Deadly);
        Pawn taker = PawnPick.Best(colonists.Where(p => p.equipment != null && !p.WorkTagIsDisabled(WorkTags.Violent) && spares.Any(spare => Takes(p, spare))), WorkTypeDefOf.Hunting);
        return taker == null ? null : spares.Where(spare => Takes(taker, spare)).Select(spare => Of(taker, spare, false)).Where(h => h != null)
            .OrderByDescending(h => h.Dps).FirstOrDefault();
    }

    private static Hunter Of(Pawn pawn, Thing weapon, bool armed)
    {
        VerbProperties verb = weapon?.def.Verbs.FirstOrDefault(v => v.defaultProjectile?.projectile != null);
        float dps = verb == null ? 0f : Readiness.Offence(pawn, weapon.def, weapon.Stuff, weapon, verb.range).dps;
        if (verb == null || dps <= 0f) return null;
        return new Hunter
        {
            Pawn = pawn, Weapon = weapon, Dps = dps, Armed = armed, Range = verb.range,
            Damage = Math.Max(1f, verb.defaultProjectile.projectile.GetDamageAmount(weapon)),
        };
    }

    private static (float effort, int hits) HuntEffort(Hunter hunter, Pawn animal)
    {
        float health = animal.RaceProps.body?.corePart?.def.GetMaxHealth(animal) ?? 10f;
        int hits = Math.Max(1, (int)Math.Ceiling(health / hunter.Damage));
        float kill = health / hunter.Dps * 60f;
        float walk = Travel(hunter.Pawn.Position.DistanceTo(animal.Position), hunter.Pawn.GetStatValue(StatDefOf.MoveSpeed));
        float fetch = hunter.Armed ? 0f : Travel(hunter.Pawn.Position.DistanceTo(hunter.Weapon.PositionHeld), hunter.Pawn.GetStatValue(StatDefOf.MoveSpeed));
        return (kill + walk + fetch, hits);
    }

    private const float PackRadius = 24f;
    private const float PackJoinChance = 0.5f;

    private static (float loss, float wipe) Band(float odds)
    {
        double[][] revenge = Calming.Outcomes?.Revenge;
        if (revenge == null || revenge.Length == 0) return (Readiness.Loss(odds), odds <= 1f ? 1f : 0f);
        double[] band = revenge.FirstOrDefault(r => odds < r[0]) ?? revenge[^1];
        return ((float)band[1], (float)band[2]);
    }

    private static readonly Dictionary<(int hunter, int weapon, int animal, int health, int hits), (int tick, float loss, float wipe, float odds)> verdicts = new();
    private static readonly Dictionary<(int animal, int hunter), bool> verdictSafe = new();
    private static readonly Dictionary<int, (Pawn animal, float meat)> hunting = new();

    private static (float loss, float wipe, float odds) Risk(Hunter hunter, Pawn animal, int hits)
    {
        int now = Find.TickManager.TicksGame;
        var key = (hunter.Pawn.thingIDNumber, hunter.Weapon?.thingIDNumber ?? -1, animal.thingIDNumber, (int)(animal.health.summaryHealth.SummaryHealthPercent * 10f), hits);
        if (verdicts.TryGetValue(key, out var known) && now - known.tick < GenDate.TicksPerHour && now >= known.tick) return (known.loss, known.wipe, known.odds);
        if (verdicts.Count > 4096) verdicts.Clear();
        (float loss, float wipe, float odds) fresh = Price(hunter, animal, hits);
        verdicts[key] = (now, fresh.loss, fresh.wipe, fresh.odds);
        bool safe = fresh.odds >= PlannerWeights.Crisis.SubdueMargin;
        var who = (animal.thingIDNumber, hunter.Pawn.thingIDNumber);
        if (Gym.GymBoot.Active && (!verdictSafe.TryGetValue(who, out bool was) || was != safe))
        {
            Log.Message($"{MindsMod.Tag} food hunt verdict {animal.def.defName}#{animal.thingIDNumber} by {hunter.Pawn.LabelShort}: odds {fresh.odds:0.00} loss {fresh.loss:0.000} {(safe ? "safe" : "dangerous_prey")}");
        }
        if (verdictSafe.Count > 8192) verdictSafe.Clear();
        verdictSafe[who] = safe;
        return fresh;
    }

    private static void Hunted(Map map)
    {
        var live = map.designationManager.SpawnedDesignationsOfDef(DesignationDefOf.Hunt).Select(d => d.target.Thing).OfType<Pawn>().ToList();
        foreach (Pawn animal in live.Where(a => !hunting.ContainsKey(a.thingIDNumber)))
        {
            hunting[animal.thingIDNumber] = (animal, Effect("prey", animal.RaceProps.meatDef, animal));
        }
        if (hunting.Count > 1024) hunting.Clear();
        foreach ((int id, (Pawn animal, float meat)) in hunting.Where(h => h.Value.animal.MapHeld == map || h.Value.animal.Dead).ToList())
        {
            if (live.Contains(animal)) continue;
            hunting.Remove(id);
            if (animal.Dead && Gym.GymBoot.Active) Log.Message($"{MindsMod.Tag} food hunted {animal.def.defName}#{id} meat {meat:0.0}");
        }
    }

    private static (float loss, float wipe, float odds) Price(Hunter hunter, Pawn animal, int hits)
    {
        float chance = PawnUtility.GetManhunterOnDamageChance(animal, hunter.Pawn);
        float turns = 1f - (float)Math.Pow(1f - Math.Clamp(chance, 0f, 1f), hits);
        Fighter beast = Readiness.Of(animal, ShootTuning.MeleeRange);
        if (beast.Melee <= 0f || turns <= 0f) return (0f, 0f, float.MaxValue);
        Fighter[] side = { Readiness.Of(hunter.Pawn, hunter.Range) with { Dps = hunter.Dps, Range = hunter.Range } };
        bool blast = animal.RaceProps.DeathActionWorker?.DangerousInMelee == true;
        float Odds(float melee, float hp) => blast ? 0f : Readiness.Score(side, melee, hp, ShootTuning.MeleeRange).readiness;
        var kin = new HashSet<ThingDef>(animal.RaceProps.crossAggroWith ?? Enumerable.Empty<ThingDef>()) { animal.def };
        District district = animal.GetDistrict();
        List<Fighter> pack = animal.Map.mapPawns.AllPawnsSpawned.Where(p => p != animal && kin.Contains(p.def) && p.Faction == animal.Faction && !p.Dead && !p.Downed
            && p.Position.InHorDistOf(animal.Position, PackRadius) && p.GetDistrict() == district).Select(p => Readiness.Of(p, ShootTuning.MeleeRange)).ToList();
        float join = pack.Count > 0 && Find.Storyteller.difficulty.allowBigThreats ? PackJoinChance * PawnUtility.GetManhunterChanceFactorForInstigator(hunter.Pawn) : 0f;
        float lone = Odds(beast.Melee, beast.Hp);
        float worst = join > 0f ? Odds(beast.Melee + pack.Sum(f => f.Melee), beast.Hp + pack.Sum(f => f.Hp)) : lone;
        (float loss, float wipe) alone = Band(lone);
        (float loss, float wipe) herd = Band(worst);
        return (turns * ((1f - join) * alone.loss + join * herd.loss), turns * ((1f - join) * alone.wipe + join * herd.wipe), worst);
    }

    internal static float FightLoss(List<Pawn> colonists, Pawn animal)
    {
        Fighter beast = Readiness.Of(animal, ShootTuning.MeleeRange);
        if (beast.Melee <= 0f) return 0f;
        List<Fighter> side = colonists.Where(p => p.Spawned && !p.Downed && Authority.Able(p)).Select(p => Readiness.Of(p, PlannerWeights.Crisis.ReadinessRangeCells)).ToList();
        bool blast = animal.RaceProps.DeathActionWorker?.DangerousInMelee == true;
        return Band(blast || side.Count == 0 ? 0f : Readiness.Score(side, beast.Melee, beast.Hp, ShootTuning.MeleeRange).readiness).loss;
    }

    internal static Func<Pawn, float> HuntRisk(List<Pawn> colonists, Map map)
    {
        Hunter hunter = BestHunter(colonists, map);
        return hunter == null ? null : animal => Risk(hunter, animal, HuntEffort(hunter, animal).hits).loss;
    }

    internal static (Func<Pawn, float> risk, Func<Pawn, float> effort) HuntEstimates(List<Pawn> colonists, Map map)
    {
        Hunter hunter = BestHunter(colonists, map);
        return hunter == null ? (null, null) : (animal => Risk(hunter, animal, HuntEffort(hunter, animal).hits).loss,
            animal => HuntEffort(hunter, animal).effort);
    }

    internal static float SafeHuntLoss => Calming.Outcomes?.Revenge is { Length: > 0 } revenge ? (float)revenge.Min(band => band[1]) : 0f;

    private static float Prevented(FoodState food, IEnumerable<FoodOption> chosen, FoodOption option)
    {
        List<FoodOption> before = chosen.ToList();
        return With(food, before, food.Near).days - With(food, before.Append(option), food.Near).days;
    }

    private static bool Worth(FoodOption option, float daysPrevented) => option.Kind != "hunt" || option.Risk <= 0f
        || Calming.Outcomes?.Starvation is { } starving && option.Risk < starving.Rate * daysPrevented;

    private static FoodOption HuntOption(FoodState food, Hunter hunter, Hunter weakest, Pawn animal, List<Pawn> colonists)
    {
        float meat = Effect("prey", animal.RaceProps.meatDef, animal);
        if (meat <= 0f) return null;
        (float effort, int hits) = HuntEffort(hunter, animal);
        (float loss, float wipe, float odds) risk = Risk(hunter, animal, hits);
        float weak = weakest == null || weakest == hunter ? risk.odds : Risk(weakest, animal, HuntEffort(weakest, animal).hits).odds;
        var option = new FoodOption { Kind = "hunt", Def = animal.def, EffortTicks = effort, Risk = risk.loss, Wipe = risk.wipe };
        if (Math.Min(risk.odds, weak) < PlannerWeights.Crisis.SubdueMargin) option.Blocker = "dangerous_prey";
        option.Targets.Add(animal);
        option.Adds.Add(new FoodLot(Delay(effort), meat, Shelf(food, animal.RaceProps.meatDef, Delay(effort))));
        if (ModsConfig.IdeologyActive)
        {
            bool innocent = HistoryEventUtility.IsKillingInnocentAnimal(hunter.Pawn, animal);
            int unwilling = colonists.Count(p => p.Ideo != null && (p.Ideo.IsVeneratedAnimal(animal)
                || innocent && !p.Ideo.MemberWillingToDo(new HistoryEvent(HistoryEventDefOf.KilledInnocentAnimal, p.Named(HistoryEventArgsNames.Doer)))));
            option.Cost = PlannerWeights.Supply.PreceptCost * unwilling / Math.Max(1, colonists.Count);
            if (hunter.Pawn.Ideo != null && (hunter.Pawn.Ideo.IsVeneratedAnimal(animal)
                || innocent && !hunter.Pawn.Ideo.MemberWillingToDo(new HistoryEvent(HistoryEventDefOf.KilledInnocentAnimal, hunter.Pawn.Named(HistoryEventArgsNames.Doer)))))
                option.Blocker = "hunter_unwilling";
        }
        if (!Worth(option, Prevented(food, Array.Empty<FoodOption>(), option))) option.Blocker ??= "risk_over_budget";
        if (!hunter.Pawn.CanReach(animal, PathEndMode.Touch, Danger.Deadly)) option.Blocker ??= "unreachable";
        option.Blocker ??= Customs.CustomsGate.HuntBlocker(hunter.Pawn, animal);
        return option;
    }
}
