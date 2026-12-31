using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI.Group;

namespace WaylithMinds.Society;

public class GroupVisit : IExposable
{
    public int lord = -1;
    public string faction;
    public int baseTicks;
    public int set = -1;
    public float verdict;
    public int left = -1;
    public int goodwill;
    public bool gift;
    public string why;
    public int tradeCheck = -1;
    public int tradeTick = -1;
    public int tradeActor = -1;
    public int tradeSold;
    public int tradeBought;
    public string tradeProduct;
    public int tradeChange;
    public int greetingTick = -1;
    public int greetingHost = -1;
    public int greetingGuest = -1;
    public string greetingInteraction;
    public bool greetingProactive;

    public void ExposeData()
    {
        Scribe_Values.Look(ref lord, "lord", -1);
        Scribe_Values.Look(ref faction, "faction");
        Scribe_Values.Look(ref baseTicks, "baseTicks");
        Scribe_Values.Look(ref set, "set", -1);
        Scribe_Values.Look(ref verdict, "verdict");
        Scribe_Values.Look(ref left, "left", -1);
        Scribe_Values.Look(ref goodwill, "goodwill");
        Scribe_Values.Look(ref gift, "gift");
        Scribe_Values.Look(ref why, "why");
        Scribe_Values.Look(ref tradeCheck, "tradeCheck", -1);
        Scribe_Values.Look(ref tradeTick, "tradeTick", -1);
        Scribe_Values.Look(ref tradeActor, "tradeActor", -1);
        Scribe_Values.Look(ref tradeSold, "tradeSold");
        Scribe_Values.Look(ref tradeBought, "tradeBought");
        Scribe_Values.Look(ref tradeProduct, "tradeProduct");
        Scribe_Values.Look(ref tradeChange, "tradeChange");
        Scribe_Values.Look(ref greetingTick, "greetingTick", -1);
        Scribe_Values.Look(ref greetingHost, "greetingHost", -1);
        Scribe_Values.Look(ref greetingGuest, "greetingGuest", -1);
        Scribe_Values.Look(ref greetingInteraction, "greetingInteraction");
        Scribe_Values.Look(ref greetingProactive, "greetingProactive");
    }
}

public class SocietyComponent : GameComponent
{
    internal const int VisitsKept = 24;
    private const int Gate = GenTicks.TickRareInterval;

    private static SocietyComponent instance;
    private List<GroupVisit> visits = new();
    private List<GroupVisit> leftVisits = new();
    private List<GroupAgenda> agendas = new();
    private List<FallenRecord> fallen = new();
    private List<VeteranRecord> veterans = new();
    private List<DepartureRecord> departures = new();
    private int visitChecked = -1;

    internal static SocietyComponent Instance => instance;

    internal IReadOnlyList<GroupVisit> LeftVisits => leftVisits;

    internal IReadOnlyList<GroupAgenda> AllAgendas => agendas;

    internal IReadOnlyList<VeteranRecord> AllVeterans => veterans;

    internal IReadOnlyList<DepartureRecord> AllDepartures => departures;

    internal void Departed(DepartureRecord record, int kept)
    {
        departures.Add(record);
        if (departures.Count > kept)
        {
            departures.RemoveRange(0, departures.Count - kept);
        }
    }

    internal VeteranRecord VeteranOf(int id) => veterans.FirstOrDefault(v => v.id == id);

    internal void AddVeteran(VeteranRecord record) => veterans.Add(record);

    internal void RemoveVeteran(VeteranRecord record) => veterans.Remove(record);

    internal IEnumerable<FallenRecord> FallenOf(Faction faction) => fallen.Where(f => f.faction == faction?.loadID);

    internal bool Fell(int dead) => fallen.Any(f => f.dead == dead);

    internal IEnumerable<GroupAgenda> AgendasOf(Faction faction) => agendas.Where(a => a.faction == faction?.loadID);

    internal void AddAgenda(GroupAgenda agenda, int kept)
    {
        agendas.Add(agenda);
        while (agendas.Count > kept)
        {
            int done = agendas.FindIndex(a => a.ended >= 0);
            agendas.RemoveAt(done >= 0 ? done : 0);
        }
    }

    internal void Fallen(Pawn dead, Pawn killer)
    {
        AgendaWeights w = SocietyConfig.Current?.Agenda;
        if (w == null || dead?.Faction == null || dead.Faction.IsPlayer || !dead.RaceProps.Humanlike || killer?.Faction?.IsPlayer != true)
        {
            return;
        }
        fallen.Add(new FallenRecord { faction = dead.Faction.loadID, dead = dead.thingIDNumber, name = dead.LabelShort, killer = killer.LabelShort, tick = Find.TickManager.TicksGame });
        if (fallen.Count > w.FallenKept)
        {
            fallen.RemoveRange(0, fallen.Count - w.FallenKept);
        }
    }

    public SocietyComponent(Game game)
    {
        instance = this;
        Veterans.Reset();
    }

    internal GroupVisit VisitOf(Lord lord)
    {
        GroupVisit visit = visits.FirstOrDefault(v => v.lord == lord.loadID);
        if (visit == null)
        {
            visit = new GroupVisit { lord = lord.loadID, faction = lord.faction?.Name };
            visits.Add(visit);
        }
        return visit;
    }

    internal void Left(GroupVisit visit)
    {
        visits.Remove(visit);
        leftVisits.Add(visit);
        if (leftVisits.Count > VisitsKept)
        {
            leftVisits.RemoveRange(0, leftVisits.Count - VisitsKept);
        }
    }

    public override void GameComponentTick()
    {
        int now = Find.TickManager.TicksGame;
        if (now % Gate != 0 || SocietyConfig.Current == null)
        {
            return;
        }
        long started = HookTimer.Start(Hook.Narrative);
        try
        {
            VisitorWeights w = SocietyConfig.Current.Visitors;
            if (now - visitChecked >= w.CheckTicks || now < visitChecked)
            {
                visitChecked = now;
                CheckVisits(now);
            }
            CheckHostiles(now);
        }
        catch (Exception e)
        {
            Log.ErrorOnce($"{MindsMod.Tag} society tick failed: {e}", 0x50c301);
        }
        finally
        {
            HookTimer.Stop(Hook.Narrative, started);
        }
    }

    private void CheckVisits(int now)
    {
        var live = new HashSet<int>();
        foreach (Map map in Find.Maps)
        {
            foreach (Lord lord in map.lordManager.lords)
            {
                if (Visitors.Hosted(lord))
                {
                    live.Add(lord.loadID);
                    Visitors.Stay(lord, this);
                    if (lord.LordJob is LordJob_TradeWithColony)
                    {
                        VisitorTrade.Consider(lord, VisitOf(lord), now);
                    }
                    else
                    {
                        VisitorGreeting.Consider(lord, VisitOf(lord));
                    }
                }
            }
        }
        visits.RemoveAll(v => !live.Contains(v.lord));
    }

    private void CheckHostiles(int now)
    {
        var live = new HashSet<int>();
        foreach (Map map in Find.Maps)
        {
            foreach (Lord lord in map.lordManager.lords)
            {
                if (!Agendas.Hostile(lord))
                {
                    continue;
                }
                live.Add(lord.loadID);
                GroupAgenda agenda = agendas.FirstOrDefault(a => a.lord == lord.loadID && a.ended < 0);
                if (agenda == null)
                {
                    Agendas.Begin(lord, this, now);
                }
                else
                {
                    Agendas.Weigh(lord, agenda, now);
                }
            }
        }
        foreach (GroupAgenda agenda in agendas.Where(a => a.ended < 0 && !live.Contains(a.lord)))
        {
            agenda.ended = now;
        }
    }

    public override void ExposeData()
    {
        Scribe_Collections.Look(ref visits, "visits", LookMode.Deep);
        Scribe_Collections.Look(ref leftVisits, "leftVisits", LookMode.Deep);
        Scribe_Collections.Look(ref agendas, "agendas", LookMode.Deep);
        Scribe_Collections.Look(ref fallen, "fallen", LookMode.Deep);
        Scribe_Collections.Look(ref veterans, "veterans", LookMode.Deep);
        Scribe_Collections.Look(ref departures, "departures", LookMode.Deep);
        if (Scribe.mode == LoadSaveMode.PostLoadInit)
        {
            departures ??= new List<DepartureRecord>();
            veterans ??= new List<VeteranRecord>();
            veterans.RemoveAll(v => v?.pawn == null || v.pawn.Discarded);
            visits ??= new List<GroupVisit>();
            leftVisits ??= new List<GroupVisit>();
            agendas ??= new List<GroupAgenda>();
            fallen ??= new List<FallenRecord>();
        }
    }
}
