using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;
using WaylithMinds.Colony;

namespace WaylithMinds.Customs;

public class CustomsComponent : GameComponent
{
    private static CustomsComponent instance;
    private readonly Game game;

    public List<Society> societies = new();
    public List<HuntRecord> hunts = new();
    public List<RescueCareRecord> rescues = new();
    public List<BindingRecord> bindings = new();
    public Dictionary<string, int> bindCounts = new();
    public List<int> seenDeaths = new();
    public int lastThink = -1;

    public CustomsComponent(Game game)
    {
        this.game = game;
        instance = this;
    }

    internal static CustomsComponent Instance => instance != null && instance.game == Current.Game ? instance : null;

    internal static Society SocietyOf(Faction faction, bool create)
    {
        CustomsComponent component = Instance;
        if (component == null || faction == null)
        {
            return null;
        }
        string key = faction.GetUniqueLoadID();
        Society society = component.societies.FirstOrDefault(s => s.faction == key);
        if (society == null && create)
        {
            society = new Society { faction = key };
            component.societies.Add(society);
        }
        return society;
    }

    internal static Society Player => SocietyOf(Faction.OfPlayer, true);

    public override void LoadedGame()
    {
        foreach (Society society in societies)
        {
            Teaching.RecoverHistory(society);
            RecoverLocalProceedings(society);
        }
        RecoverOpenHunts();
    }

    private static void RecoverLocalProceedings(Society society)
    {
        List<Map> homes = Find.Maps.Where(map => map.IsPlayerHome).ToList();
        foreach (Proposal proposal in society.proposals.Where(p => p.Open && p.home < 0))
        {
            Map host = society.mootProposal == proposal.id && society.mootLord >= 0
                ? homes.FirstOrDefault(map => map.lordManager.lords.Any(lord => lord.loadID == society.mootLord))
                : null;
            proposal.home = host?.uniqueID ?? LegacyHome(homes, proposal.proposer);
        }
        foreach (Answer answer in society.answers.Where(a => a.home < 0))
        {
            answer.home = LegacyHome(homes, answer.breaker);
        }
        CurfewEpisode legacy = society.TakeLegacyCurfew();
        if (homes.Count == 1 && society.faction == Faction.OfPlayer?.GetUniqueLoadID()
            && ColonyMindComponent.For(homes[0]) is ColonyMindComponent local)
        {
            local.curfew ??= legacy;
            int since = society.legacyHungerSince;
            int now = Find.TickManager.TicksGame;
            if (local.customHungerSince < 0 && since >= 0 && since <= now && homes[0].mapPawns.FreeColonistsSpawned.Any(pawn => pawn.needs?.food?.Starving == true))
            {
                local.customHungerSince = since;
                local.customHungerHeard = society.events.Any(e => e.kind == "hunger" && e.tick >= since && e.tick <= now);
            }
        }
    }

    private static int LegacyHome(List<Map> homes, int pawn)
    {
        if (homes.Count == 1)
        {
            return homes[0].uniqueID;
        }
        return homes.FirstOrDefault(map => map.mapPawns.FreeColonistsSpawned.Any(member => member.thingIDNumber == pawn))?.uniqueID ?? -1;
    }

    private static bool HasHome(int id)
    {
        foreach (Map map in Find.Maps)
        {
            if (map.uniqueID == id && map.IsPlayerHome)
            {
                return true;
            }
        }
        return false;
    }

    private void RecoverOpenHunts()
    {
        var hunters = hunts.Where(h => h.end < 0 && (h.livePrey == null || h.home < 0)).ToLookup(h => h.hunter);
        if (hunters.Count == 0)
        {
            return;
        }
        foreach (Map map in Find.Maps.Where(m => m.IsPlayerHome))
        {
            foreach (Pawn hunter in ColonyNeeds.ColonistsOf(map))
            {
                Job job = hunter.CurJob;
                if (job?.def != JobDefOf.Hunt || job.targetA.Thing is not Pawn prey)
                {
                    continue;
                }
                foreach (HuntRecord open in hunters[hunter.thingIDNumber])
                {
                    if (open.job == job.loadID && open.prey == prey.thingIDNumber && open.preyDef == prey.def.defName)
                    {
                        open.livePrey = prey;
                        if (open.home < 0) open.home = map.uniqueID;
                    }
                }
            }
        }
    }

    public override void GameComponentTick()
    {
        CustomsContract contract = CustomsContract.Current;
        int now = Find.TickManager.TicksGame;
        if (contract == null || !ColonyMindComponent.Enabled)
        {
            if (now % GenTicks.TickRareInterval == 0)
            {
                foreach (Map map in Find.Maps.Where(m => m.IsPlayerHome))
                {
                    CustomsHandlers.Release(map, SocietyOf(Faction.OfPlayer, false), now);
                }
            }
            return;
        }
        try
        {
            if (now % contract.EscortTicks == 0 || now % contract.ScanTicks == 0)
            {
                CustomsHandlers.Escort(this, now);
            }
            if (now % contract.ScanTicks == 0)
            {
                Scan(contract, now);
            }
            if (lastThink < 0 || now - lastThink >= contract.ThinkTicks || now < lastThink)
            {
                lastThink = now;
                Think(contract, now);
            }
        }
        catch (Exception e)
        {
            Log.ErrorOnce($"{MindsMod.Tag} customs tick failed: {e}", 0x6c75);
        }
    }

    private void Scan(CustomsContract contract, int now)
    {
        RescueCare.Prune(contract, now);
        Society society = Player;
        if (society != null)
        {
            foreach (Proposal proposal in society.proposals)
            {
                if (proposal.Open && !HasHome(proposal.home))
                {
                    Moot.SetAside(society, proposal, now);
                }
            }
            society.answers.RemoveAll(answer => !HasHome(answer.home));
        }
        var live = new HashSet<int>();
        foreach (Map map in Find.Maps.Where(m => m.IsPlayerHome))
        {
            Ledger(map, contract, live, now);
            Experience.Scan(this, map, society, contract, now);
            Moot.Tick(map, society, contract, now);
            Living.Answer(map, society, contract, now);
            CustomsHandlers.Curfew(map, society, now);
        }
        foreach (HuntRecord open in hunts.Where(h => h.end < 0 && !live.Contains(h.job)).ToList())
        {
            open.end = now;
            Pawn prey = open.livePrey;
            open.livePrey = null;
            Pawn hunter = PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead.FirstOrDefault(p => p.thingIDNumber == open.hunter);
            open.harmed |= hunter != null && (hunter.Dead || hunter.Downed);
            open.outcome = prey == null || prey.thingIDNumber != open.prey ? "unknown" : prey.Dead ? "killed" : open.harmed ? "harmed" : "broke_off";
            Custom custom = open.breach && open.harmed ? Player?.customs.FirstOrDefault(c => c.id == open.custom) : null;
            if (custom != null)
            {
                custom.proofs++;
            }
        }
    }

    private void Think(CustomsContract contract, int now)
    {
        Teaching.Reconcile(Player, contract, now);
        foreach (Map map in Find.Maps.Where(m => m.IsPlayerHome))
        {
            Teaching.Teach(map, Player, contract, now);
            CustomsHandlers.Watch(map, Player, now);
            Living.Judge(map, Player, contract, hunts, now);
        }
    }

    private void Ledger(Map map, CustomsContract contract, HashSet<int> live, int now)
    {
        foreach (Pawn hunter in ColonyNeeds.ColonistsOf(map))
        {
            if (hunter.CurJobDef != JobDefOf.Hunt || hunter.CurJob.targetA.Thing is not Pawn prey)
            {
                continue;
            }
            int job = hunter.CurJob.loadID;
            live.Add(job);
            List<Pawn> escorts = CustomsHandlers.EscortsOf(map, hunter, prey);
            int party = 1 + escorts.Count;
            HuntRecord record = hunts.FirstOrDefault(h => h.job == job && h.end < 0);
            if (record == null)
            {
                var facts = new OptionFacts { PreyPower = prey.kindDef?.combatPower ?? 0f, WeaponRange = CustomsGate.Reach(hunter), Party = party };
                CustomsGate.Verdict verdict = CustomsGate.Ask(hunter, CustomsContract.PointHunt, facts, false, now);
                record = new HuntRecord
                {
                    job = job, tick = now, hunter = hunter.thingIDNumber, home = map.uniqueID, name = hunter.LabelShort,
                    prey = prey.thingIDNumber, preyDef = prey.def.defName, livePrey = prey,
                    power = facts.PreyPower, range = facts.WeaponRange, party = party, custom = verdict.Held?.Custom?.id ?? -1,
                };
                hunts.Add(record);
                if (hunts.Count > contract.KeptHunts)
                {
                    hunts.RemoveRange(0, hunts.Count - contract.KeptHunts);
                }
                if (!verdict.Allowed && verdict.Held?.Custom != null && !hunter.CurJob.playerForced)
                {
                    if (Living.Breaks(hunter, verdict.Held, now, out float severity))
                    {
                        record.breach = true;
                        Living.Record(map, hunter, verdict.Held, $"{prey.LabelShort}: {verdict.Why}", severity, now, job);
                    }
                    else
                    {
                        record.end = now;
                        record.outcome = "stopped";
                        live.Remove(job);
                        record.livePrey = null;
                        Bound(verdict.Held, hunter, CustomsGate.Forbid, $"stopped hunting {prey.LabelShort}: {verdict.Why}", now);
                        hunter.jobs.EndCurrentJob(JobCondition.InterruptForced);
                        continue;
                    }
                }
            }
            foreach (Pawn companion in escorts)
            {
                if (!record.escorts.Contains(companion.thingIDNumber)) record.escorts.Add(companion.thingIDNumber);
            }
            record.party = Math.Max(record.party, party);
            record.harmed |= hunter.Downed;
        }
    }

    internal void Bound(CustomsGate.HeldCustom held, Pawn pawn, string verdict, string text, int now)
    {
        CustomsContract contract = CustomsContract.Current;
        string template = held.Template.Id;
        BindingRecord last = bindings.LastOrDefault(b => b.template == template && b.pawn == (pawn?.thingIDNumber ?? -1) && b.verdict == verdict);
        if (last != null && last.text == text && now - last.tick < GenDate.TicksPerHour && now >= last.tick)
        {
            return;
        }
        string key = template + ":" + held.Template.Point + ":" + verdict;
        bindCounts[key] = bindCounts.GetValueOrDefault(key) + 1;
        bindings.Add(new BindingRecord { tick = now, template = template, point = held.Template.Point, pawn = pawn?.thingIDNumber ?? -1, name = pawn?.LabelShort, verdict = verdict, text = text });
        if (bindings.Count > contract.KeptBindings)
        {
            bindings.RemoveRange(0, bindings.Count - contract.KeptBindings);
        }
        if (held.Custom != null)
        {
            held.Custom.bound++;
            held.Custom.lastBound = now;
        }
    }

    internal void Cost(CustomsGate.HeldCustom held, Map map, int now)
    {
        Custom custom = held?.Custom;
        if (custom == null)
        {
            return;
        }
        ColonyMindComponent local = ColonyMindComponent.For(map);
        if (local != null)
        {
            local.customHuntCost = custom.id;
            local.customHuntCostAt = now;
        }
        if (custom.lastCost < 0 || now - custom.lastCost >= GenDate.TicksPerHour || now < custom.lastCost)
        {
            custom.costs++;
            custom.lastCost = now;
        }
    }

    public override void ExposeData()
    {
        Scribe_Collections.Look(ref societies, "societies", LookMode.Deep);
        Scribe_Collections.Look(ref hunts, "hunts", LookMode.Deep);
        Scribe_Collections.Look(ref rescues, "rescues", LookMode.Deep);
        Scribe_Collections.Look(ref bindings, "bindings", LookMode.Deep);
        Scribe_Collections.Look(ref bindCounts, "bindCounts", LookMode.Value, LookMode.Value);
        Scribe_Collections.Look(ref seenDeaths, "seenDeaths", LookMode.Value);
        Scribe_Values.Look(ref lastThink, "lastThink", -1);
        if (Scribe.mode == LoadSaveMode.PostLoadInit)
        {
            seenDeaths ??= new List<int>();
            societies ??= new List<Society>();
            societies.RemoveAll(s => s == null || s.faction.NullOrEmpty());
            hunts ??= new List<HuntRecord>();
            hunts.RemoveAll(h => h == null);
            rescues ??= new List<RescueCareRecord>();
            rescues.RemoveAll(r => r == null);
            bindings ??= new List<BindingRecord>();
            bindings.RemoveAll(b => b == null);
            bindCounts ??= new Dictionary<string, int>();
        }
    }
}
