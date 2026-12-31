using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace WaylithMinds.Colony;

internal readonly record struct Fighter(float Dps, float Range, float Melee, float Hp, float Speed)
{
    internal float Best => Math.Max(Dps, Melee);
    internal float Reach => Dps >= Melee && Dps > 0f ? Range : ShootTuning.MeleeRange;
}

internal sealed class ReadinessSnapshot
{
    internal Map Map;
    internal int Tick;
    internal readonly Dictionary<int, Fighter> Colonists = new();
    internal float ThreatDps;
    internal float ThreatHp;
    internal float ThreatRange;
    internal float ThreatPoints;
    internal float ExpectedPoints;
    internal float LivePoints;
    internal float LiveDps;
    internal float LiveHp;
    internal float LiveRange;
    internal float Readiness;
    internal float Capacity;
    internal float Threat;
}

internal static class Readiness
{
    internal const string Basis = "combat_model";
    internal const string Source = "combat";
    private static readonly Func<IAttackTarget, bool> affectsDanger = AccessTools.MethodDelegate<Func<IAttackTarget, bool>>(
        AccessTools.Method(typeof(DangerWatcher), "AffectsStoryDanger"));
    private static ReadinessSnapshot cached;

    internal static bool Weapon(ThingDef def) => def != null && def.IsWeapon && def.equipmentType == EquipmentType.Primary && def.apparel == null;

    internal static bool Candidate(ThingDef def)
    {
        if (!Weapon(def)) return false;
        VerbProperties verb = Ranged(def);
        return verb == null ? def.tools?.Count > 0 : verb.defaultProjectile.projectile.explosionRadius <= 0f && !verb.CausesExplosion;
    }

    internal static bool Armour(ThingDef def) => def?.apparel != null && CapabilityIndex.Declares(def, StatDefOf.ArmorRating_Sharp);

    internal static bool Models(ThingDef def) => Candidate(def) || Armour(def);

    private static VerbProperties Ranged(ThingDef def) => def?.Verbs?.FirstOrDefault(v => !v.IsMeleeAttack && v.range > 0f && v.defaultProjectile?.projectile != null);

    private static float Stat(ThingDef def, ThingDef stuff, Thing thing, StatDef stat) => thing != null ? thing.GetStatValue(stat) : def.GetStatValueAbstract(stat, stuff);

    internal static (float dps, float range, float melee) Offence(Pawn pawn, ThingDef weapon, ThingDef stuff, Thing thing, float distance)
    {
        if (pawn.WorkTagIsDisabled(WorkTags.Violent) || pawn.RaceProps.ToolUser && !pawn.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation)) return (0f, 0f, 0f);
        float melee = Finite(weapon == null || !Weapon(weapon)
            ? pawn.GetStatValue(StatDefOf.MeleeDPS)
            : Stat(weapon, stuff, thing, StatDefOf.MeleeWeapon_AverageDPS) * pawn.GetStatValue(StatDefOf.MeleeHitChance));
        VerbProperties verb = Ranged(weapon);
        if (verb == null) return (0f, 0f, melee);
        float at = Math.Max(ShootTuning.MeleeRange, Math.Min(verb.range, distance));
        float hit = ShotReport.HitFactorFromShooter(pawn, at) * verb.GetHitChanceFactor(thing, at);
        int burst = Math.Max(1, verb.burstShotCount);
        float cycle = verb.warmupTime * pawn.GetStatValue(StatDefOf.AimingDelayFactor) + Stat(weapon, stuff, thing, StatDefOf.RangedWeapon_Cooldown)
            + (burst - 1) * verb.ticksBetweenBurstShots / (float)GenTicks.TicksPerRealSecond;
        ProjectileProperties shot = verb.defaultProjectile.projectile;
        float damage = (thing != null ? shot.GetDamageAmount(thing) : shot.GetDamageAmount(weapon, stuff)) * burst;
        float ranged = cycle > 0f ? damage * hit / cycle : 0f;
        return (Finite(ranged), verb.range, melee);
    }

    internal static float Hp(Pawn pawn, IEnumerable<(ThingDef def, ThingDef stuff, Thing thing)> worn)
    {
        float core = pawn.RaceProps.body.corePart.def.GetMaxHealth(pawn) * pawn.health.summaryHealth.SummaryHealthPercent;
        float taken = Taken(pawn.GetStatValue(StatDefOf.ArmorRating_Sharp));
        foreach ((ThingDef def, ThingDef stuff, Thing thing) in worn)
        {
            if (def.apparel == null) continue;
            taken *= 1f - Math.Clamp(def.apparel.HumanBodyCoverage, 0f, 1f) * (1f - Taken(Stat(def, stuff, thing, StatDefOf.ArmorRating_Sharp)));
        }
        return taken > 0f ? Finite(core / taken) : Finite(core);
    }

    private static float Taken(float rating)
    {
        float armour = Math.Max(0f, Finite(rating));
        float deflect = Math.Min(1f, armour / 2f);
        float half = Math.Min(1f, armour) - deflect;
        return 1f - deflect - half / 2f;
    }

    private static float Finite(float value) => float.IsFinite(value) ? Math.Max(0f, value) : 0f;

    private static IEnumerable<(ThingDef, ThingDef, Thing)> Worn(Pawn pawn) =>
        pawn.apparel?.WornApparel.Select(a => (a.def, a.Stuff, (Thing)a)) ?? Enumerable.Empty<(ThingDef, ThingDef, Thing)>();

    internal static Fighter Of(Pawn pawn, float distance)
    {
        ThingWithComps primary = pawn.equipment?.Primary;
        (float dps, float range, float melee) = Offence(pawn, primary?.def, primary?.Stuff, primary, distance);
        return new Fighter(dps, range, melee, Hp(pawn, Worn(pawn)), Math.Max(0.1f, pawn.GetStatValue(StatDefOf.MoveSpeed)));
    }

    internal static ReadinessSnapshot Snapshot(Map map)
    {
        int now = Find.TickManager.TicksGame;
        if (cached != null && cached.Map == map && cached.Tick == now) return cached;
        CrisisWeights w = PlannerWeights.Crisis;
        ColonyMindComponent state = ColonyMindComponent.For(map);
        var snapshot = new ReadinessSnapshot { Map = map, Tick = now };
        var live = map.attackTargetsCache.TargetsHostileToColony.Where(t => t.Thing is Pawn p && !p.Dead && !p.Downed && p.Spawned && affectsDanger(t))
            .Select(t => (Pawn)t.Thing).ToList();
        float reference = Calibrated(state?.readinessRange, state, w.ReadinessRangeCells);
        foreach (Pawn hostile in live)
        {
            Fighter f = Of(hostile, reference);
            snapshot.LiveDps += f.Best;
            snapshot.LiveHp += f.Hp;
            snapshot.LiveRange += f.Reach * hostile.kindDef.combatPower;
            snapshot.LivePoints += hostile.kindDef.combatPower;
        }
        Rand.PushState(Gen.HashCombineInt(map.uniqueID, now));
        try { snapshot.ThreatPoints = StorytellerUtility.DefaultThreatPointsNow(map); }
        finally { Rand.PopState(); }
        snapshot.ExpectedPoints = Math.Max(snapshot.ThreatPoints, state?.readinessPeakPoints ?? 0f);
        if (snapshot.LivePoints > 0f && snapshot.LivePoints >= snapshot.ExpectedPoints)
        {
            snapshot.ThreatDps = snapshot.LiveDps;
            snapshot.ThreatHp = snapshot.LiveHp;
            snapshot.ThreatRange = snapshot.LiveRange / snapshot.LivePoints;
        }
        else
        {
            snapshot.ThreatDps = snapshot.ExpectedPoints * Calibrated(state?.readinessDps, state, w.ReadinessDpsPerPoint);
            snapshot.ThreatHp = snapshot.ExpectedPoints * Calibrated(state?.readinessHp, state, w.ReadinessHpPerPoint);
            snapshot.ThreatRange = reference;
        }
        foreach (Pawn pawn in ColonyNeeds.ColonistsOf(map).Where(p => p.Spawned && !p.Dead && !p.Downed))
            snapshot.Colonists[pawn.thingIDNumber] = Of(pawn, snapshot.ThreatRange);
        (snapshot.Readiness, snapshot.Capacity, snapshot.Threat) = Score(snapshot, -1, default);
        cached = snapshot;
        return snapshot;
    }

    internal static Fighter Expected(Map map, int raiders) => ForPoints(map, Snapshot(map).ExpectedPoints / Math.Max(1, raiders), true);

    internal static Fighter ForPoints(Map map, float points, bool ranged)
    {
        CrisisWeights w = PlannerWeights.Crisis;
        ColonyMindComponent state = ColonyMindComponent.For(map);
        float range = ranged ? Calibrated(state?.readinessRange, state, w.ReadinessRangeCells) : ShootTuning.MeleeRange;
        float dps = points * Calibrated(state?.readinessDps, state, w.ReadinessDpsPerPoint);
        ranged = range > ShootTuning.MeleeRange;
        return new Fighter(ranged ? dps : 0f, range, ranged ? 0f : dps, points * Calibrated(state?.readinessHp, state, w.ReadinessHpPerPoint), 1f);
    }

    private static float Calibrated(float? sum, ColonyMindComponent state, float prior)
    {
        float weight = PlannerWeights.Crisis.ReadinessPriorPoints;
        float points = state?.readinessPoints ?? 0f;
        return (prior * weight + (sum ?? 0f)) / Math.Max(0.0001f, weight + points);
    }

    internal static (float readiness, float capacity, float threat) Score(ReadinessSnapshot s, int swapped, Fighter replacement) =>
        Score(s.Colonists.Select(entry => entry.Key == swapped ? replacement : entry.Value), s.ThreatDps, s.ThreatHp, s.ThreatRange);

    internal static (float readiness, float capacity, float threat) Score(IEnumerable<Fighter> side, float threatDps, float threatHp, float threatRange)
    {
        float incoming = threatDps;
        bool ranged = threatRange > ShootTuning.MeleeRange;
        float dps = 0f;
        float hp = 0f;
        foreach (Fighter f in side)
        {
            float life = incoming > 0f ? f.Hp / incoming : float.PositiveInfinity;
            float Share(float range) => float.IsInfinity(life) ? 1f
                : life > 0f ? Math.Clamp((life - Math.Max(0f, threatRange - range) / f.Speed) / life, 0f, 1f) : 0f;
            float landed = Math.Max(f.Dps > 0f ? f.Dps * Share(f.Range) : 0f, ranged ? 0f : f.Melee * Share(ShootTuning.MeleeRange));
            if (landed <= 0f) continue;
            dps += landed;
            hp += f.Hp;
        }
        float capacity = Power(dps, hp);
        float threat = Power(threatDps, threatHp);
        float ceiling = PlannerWeights.Crisis.ReadinessCeiling;
        return (threat > 0f ? Math.Min(ceiling, capacity / threat) : ceiling, capacity, threat);
    }

    internal static float Loss(float odds) => odds <= 1f ? 1f : 1f - (float)Math.Sqrt(1f - 1f / (odds * odds));

    private static float Power(float dps, float hp) => (float)Math.Sqrt(Math.Max(0f, dps) * Math.Max(0f, hp));

    internal static void Calibrate(ColonyMindComponent state, int now)
    {
        ReadinessSnapshot s = Snapshot(state.map);
        if (s.LivePoints <= 0f) return;
        state.readinessPeakPoints = Math.Max(state.readinessPeakPoints, s.LivePoints);
        if (now % GenDate.TicksPerHour != 0) return;
        state.readinessPoints += s.LivePoints;
        state.readinessDps += s.LiveDps;
        state.readinessHp += s.LiveHp;
        state.readinessRange += s.LiveRange;
        if (Gym.GymBoot.Active)
            Log.Message($"{MindsMod.Tag} readiness sample: {s.LivePoints:0} live points, dps {s.LiveDps:0.00}, hp {s.LiveHp:0.0}, range {s.LiveRange / s.LivePoints:0.0}; "
                + $"storyteller {s.ThreatPoints:0} points; readiness {s.Readiness:0.00} capacity {s.Capacity:0.0} threat {s.Threat:0.0}");
    }

    internal static float? Observe(Pawn pawn, string def)
    {
        if (pawn.Map == null || !PlannerWeights.Ready) return null;
        ReadinessSnapshot s = Snapshot(pawn.Map);
        bool own = s.Colonists.TryGetValue(pawn.thingIDNumber, out Fighter f);
        return def switch
        {
            "readiness" => s.Readiness,
            "capacity" => s.Capacity,
            "threat" => s.Threat,
            "outlook" => ThreatResponse.Outlook(pawn.Map),
            "dps" => own ? f.Best : 0f,
            "hp" => own ? f.Hp : 0f,
            _ => null,
        };
    }

    internal static Dictionary<string, float> Project(Pawn pawn, CapabilityProposal proposal)
    {
        ThingDef def = proposal.Product == null ? null : DefDatabase<ThingDef>.GetNamedSilentFail(proposal.Product);
        if (pawn.Map == null || def == null || !Models(def) && !(proposal.Action == "remove_apparel" && def.apparel != null)) return null;
        ReadinessSnapshot s = Snapshot(pawn.Map);
        if (!s.Colonists.TryGetValue(pawn.thingIDNumber, out Fighter own)) return null;
        Thing target = proposal.Action is "stock" or "remove_apparel" ? CapabilityPlanner.FindThing(pawn.Map, proposal.Target) : null;
        if (target != null && target.GetInnerIfMinified().def != def) target = null;
        ThingDef stuff = target?.Stuff ?? (proposal.Stuff == null ? null : DefDatabase<ThingDef>.GetNamedSilentFail(proposal.Stuff));
        Fighter after = own;
        if (Weapon(def))
        {
            (float dps, float range, float melee) = Offence(pawn, def, stuff, target, s.ThreatRange);
            after = own with { Dps = dps, Range = range, Melee = melee };
        }
        else if (proposal.Action == "remove_apparel")
        {
            after = own with { Hp = Hp(pawn, Worn(pawn).Where(a => a.Item3 != target)) };
        }
        else
        {
            var conflicts = ObjectiveModel.Conflicts(pawn, def).Cast<Thing>().ToHashSet();
            after = own with { Hp = Hp(pawn, Worn(pawn).Where(a => !conflicts.Contains(a.Item3)).Append((def, stuff, target))) };
        }
        (float readiness, float capacity, _) = Score(s, pawn.thingIDNumber, after);
        var result = new Dictionary<string, float>();
        foreach (ObservationBinding binding in ColonyDecisionContract.Current.Observations.Where(b => b.Source == Source))
        {
            float? value = binding.Def switch
            {
                "readiness" => readiness,
                "capacity" => capacity,
                "dps" => after.Best,
                "hp" => after.Hp,
                _ => null,
            };
            if (value.HasValue) result[binding.Metric] = value.Value;
        }
        float wield = Weapon(def) ? WieldMood(pawn, def) - WieldMood(pawn, pawn.equipment?.Primary?.def) : 0f;
        if (wield != 0f && pawn.needs?.mood != null)
            foreach (ObservationBinding binding in ColonyDecisionContract.Current.Observations.Where(b => b.Source == "need" && b.Def == pawn.needs.mood.def.defName))
                result[binding.Metric] = pawn.needs.mood.CurLevel + wield / 100f;
        return result;
    }

    internal static bool Demanded(Pawn pawn, Dictionary<string, float> observed) => ColonyDecisionContract.Current.Objectives
        .Any(spec => ColonyDecisionContract.Current.Observations.Any(b => b.Source == Source && b.Metric == spec.Value)
            && ObjectiveModel.State(spec, observed).Demand > 0f);

    internal static bool Protects(Pawn pawn) => pawn.equipment != null && !pawn.WorkTagIsDisabled(WorkTags.Violent) && Demanded(pawn, ObjectiveModel.Observe(pawn));

    internal static List<ThingDef> Products(Pawn pawn)
    {
        Map map = pawn.Map;
        var present = map.listerThings.ThingsInGroup(ThingRequestGroup.Weapon).Concat(map.listerThings.ThingsInGroup(ThingRequestGroup.Apparel))
            .Select(t => t.def).Where(Models).ToHashSet();
        var benches = map.listerBuildings.allBuildingsColonist.Where(b => b is IBillGiver).Select(b => b.def).ToHashSet();
        foreach (ThingDef def in Craftable())
        {
            if (CapabilityIndex.Recipes(def).Any(r => r.AvailableNow && CapabilityIndex.Users(r).Overlaps(benches))) present.Add(def);
        }
        return present.OrderBy(d => d.defName, StringComparer.Ordinal).ToList();
    }

    private static List<ThingDef> craftable;

    private static List<ThingDef> Craftable() => craftable ??= DefDatabase<ThingDef>.AllDefsListForReading
        .Where(d => Models(d) && CapabilityIndex.Recipes(d).Any()).OrderBy(d => d.defName, StringComparer.Ordinal).ToList();

    internal const string GearReason = "readiness";

    internal static List<CapacityTarget> Gear(ColonyMindComponent state, int now, int limit)
    {
        var result = new List<CapacityTarget>();
        Map map = state.map;
        if (limit <= 0 || !PlannerWeights.Ready) return result;
        CapabilityIndex.Ensure();
        var present = map.listerThings.ThingsInGroup(ThingRequestGroup.Weapon).Concat(map.listerThings.ThingsInGroup(ThingRequestGroup.Apparel))
            .Select(t => t.def).ToHashSet();
        var benches = map.listerBuildings.allBuildingsColonist.Where(b => b is IBillGiver).Select(b => b.def).ToHashSet();
        var options = new List<(ThingDef def, ThingDef stuff)>();
        foreach (ThingDef def in Craftable().Where(d => !present.Contains(d)))
        {
            List<RecipeDef> recipes = CapabilityIndex.Recipes(def).Where(r => r.AvailableNow).ToList();
            if (recipes.Count == 0 || recipes.Any(r => CapabilityIndex.Users(r).Overlaps(benches))
                || !recipes.Any(r => CapabilityIndex.Users(r).Any(u => u.BuildableByPlayer && u.IsResearchFinished))) continue;
            options.Add((def, StuffFor(map, def, recipes)));
        }
        if (options.Count == 0) return result;
        float food = Math.Clamp(FoodSecurity.Current(state, ColonyNeeds.Compute(map), BuildPlanner.Anchor(map), now).Demand, 0f, 1f);
        var best = new Dictionary<ThingDef, float>();
        foreach (Pawn pawn in ColonyNeeds.ColonistsOf(map).Where(p => p.Spawned && !p.Dead && !p.Downed && p.equipment != null && !p.WorkTagIsDisabled(WorkTags.Violent)))
        {
            Dictionary<string, float> observed = ObjectiveModel.Observe(pawn);
            if (!Demanded(pawn, observed)) continue;
            foreach (bool weapon in new[] { true, false })
            {
                (ThingDef def, float gain) top = default;
                foreach ((ThingDef def, ThingDef stuff) in options.Where(o => Weapon(o.def) == weapon))
                {
                    if (!weapon && (pawn.apparel == null || !def.apparel.PawnCanWear(pawn) || !ApparelUtility.HasPartsToWear(pawn, def)
                        || pawn.outfits?.CurrentApparelPolicy?.filter.Allows(def) == false)) continue;
                    var proposal = new CapabilityProposal { Actor = pawn.thingIDNumber, Action = "recipe", Product = def.defName, Stuff = stuff?.defName };
                    if (!weapon)
                        foreach (EffectMapping mapping in ColonyDecisionContract.Current.EffectMappings.Where(m => m.Kind == "apparel"))
                            if (DefDatabase<StatDef>.GetNamedSilentFail(mapping.Stat) is StatDef stat) proposal.Effects[mapping.Stat] = def.GetStatValueAbstract(stat, stuff);
                    float gain = ObjectiveModel.Improvement(observed, ObjectiveModel.Project(pawn, proposal, observed));
                    if (float.IsFinite(gain) && gain > top.gain) top = (def, gain);
                }
                if (top.def != null && top.gain > best.GetValueOrDefault(top.def)) best[top.def] = top.gain;
            }
        }
        foreach ((ThingDef def, float gain) in best.Select(p => (p.Key, p.Value * (1f - food))).Where(p => p.Item2 > 0f)
            .OrderByDescending(p => p.Item2).ThenBy(p => p.Key.defName, StringComparer.Ordinal).Take(limit))
            result.Add(new CapacityTarget { Kind = Acquisition.Material, Def = def.defName, Count = 1, Reason = GearReason, Value = gain });
        return result;
    }

    private static ThingDef StuffFor(Map map, ThingDef def, List<RecipeDef> recipes) => !def.MadeFromStuff ? null
        : GenStuff.AllowedStuffsFor(def).Where(s => recipes.Any(r => r.fixedIngredientFilter?.Allows(s) != false && r.ingredients.Any(i => i.filter.Allows(s))))
            .OrderByDescending(s => Acquisition.Accessible(map, s)).ThenBy(s => s.BaseMarketValue).ThenBy(s => s.defName, StringComparer.Ordinal).FirstOrDefault();

    internal static string Blocker(Pawn pawn, ThingDef def, Thing target, string action)
    {
        if (action is not ("stock" or "recipe")) return "unsupported_action";
        if (pawn.equipment == null || pawn.WorkTagIsDisabled(WorkTags.Violent)) return "cannot_fight";
        if (target is ThingWithComps weapon && action == "stock" && (weapon.ParentHolder is Pawn_EquipmentTracker || !EquipmentUtility.CanEquip(weapon, pawn)))
            return "cannot_equip";
        float mood = WieldMood(pawn, def);
        ThingDef stuff = target?.Stuff ?? (def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null);
        if (mood < 0f && pawn.Spawned && Alternatives(pawn, mood, Power(pawn, def, stuff, target) * PlannerWeights.Crisis.WeaponAdequacy).Any())
            return "despised_weapon";
        return null;
    }

    internal sealed record WeaponSwap(ThingWithComps Weapon, ThingWithComps Held, float Gain, float Power);

    private static ThoughtDef wielding;

    internal static float WieldMood(Pawn pawn, ThingDef def)
    {
        if (!ModsConfig.IdeologyActive || pawn.Ideo == null || !Weapon(def)) return 0f;
        wielding ??= DefDatabase<ThoughtDef>.GetNamedSilentFail("WieldingNobleOrDespisedWeapon");
        if (wielding?.stages == null || wielding.stages.Count < 2 || ThoughtUtility.ThoughtNullified(pawn, wielding)) return 0f;
        return pawn.Ideo.GetDispositionForWeapon(def) switch
        {
            IdeoWeaponDisposition.Noble => wielding.stages[0].baseMoodEffect,
            IdeoWeaponDisposition.Despised => wielding.stages[1].baseMoodEffect,
            _ => 0f,
        };
    }

    private static float Power(Pawn pawn, ThingDef def, ThingDef stuff, Thing thing)
    {
        (float dps, _, float melee) = Offence(pawn, def, stuff, thing, Snapshot(pawn.Map).ThreatRange);
        return Math.Max(dps, melee);
    }

    private static IEnumerable<WeaponSwap> Alternatives(Pawn pawn, float mood, float floor) => pawn.Map.listerThings.ThingsInGroup(ThingRequestGroup.Weapon)
        .OfType<ThingWithComps>()
        .Where(w => w.Spawned && Weapon(w.def) && WieldMood(pawn, w.def) > mood && !w.IsForbidden(pawn) && !w.IsBurning() && !w.Position.Fogged(w.Map)
            && EquipmentUtility.CanEquip(w, pawn) && pawn.CanReserveAndReach(w, PathEndMode.ClosestTouch, Danger.Some))
        .Select(w => new WeaponSwap(w, pawn.equipment?.Primary, WieldMood(pawn, w.def) - mood, Power(pawn, w.def, w.Stuff, w)))
        .Where(s => s.Power >= floor);

    internal static WeaponSwap Respected(Pawn pawn)
    {
        ThingWithComps held = pawn.equipment?.Primary;
        if (held == null || !pawn.Spawned || pawn.Drafted || pawn.WorkTagIsDisabled(WorkTags.Violent) || !PlannerWeights.Ready
            || held.TryGetComp<CompBladelinkWeapon>()?.CodedPawn == pawn) return null;
        float mood = WieldMood(pawn, held.def);
        if (mood >= 0f) return null;
        return Alternatives(pawn, mood, Power(pawn, held.def, held.Stuff, held) * PlannerWeights.Crisis.WeaponAdequacy)
            .OrderByDescending(s => s.Gain).ThenByDescending(s => s.Power).ThenBy(s => s.Weapon.thingIDNumber).FirstOrDefault();
    }
}
