using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI.Group;
using WaylithMinds.Narrative;

namespace WaylithMinds.Society;

internal sealed class AgendaKind
{
    internal float Base;
    internal float[] Axes;
    internal float PerDead;
    internal float PerOwnDead;
    internal float PerRaid;
}

internal sealed class AgendaWeights
{
    internal const string Press = "press";
    internal const string Regroup = "regroup";
    internal const string CallOff = "call_off";
    internal const string Other = "other";
    internal const string Steal = "steal";
    internal const string Kidnap = "kidnap";
    internal const string Flee = "flee";

    internal int DecideTicks;
    internal float PressOdds;
    internal int RegroupMax;
    internal Dictionary<string, HashSet<string>> Takes;
    internal Dictionary<string, AgendaKind> Kinds;
    internal float PriceBase;
    internal float[] PriceAxes;
    internal Dictionary<string, float> PriceExtra;
    internal float PriceMin;
    internal float PriceMax;
    internal float RegroupAt;
    internal int Kept;
    internal int FallenKept;
    internal Dictionary<string, string> GameToils;
}

internal readonly struct AgendaHistory
{
    internal readonly int Dead;
    internal readonly int OwnDead;
    internal readonly int Raids;

    internal AgendaHistory(int dead, int ownDead, int raids)
    {
        Dead = dead;
        OwnDead = ownDead;
        Raids = raids;
    }
}

internal static class AgendaMath
{
    internal const int TermBase = -1;
    internal const int TermDead = -2;
    internal const int TermOwnDead = -3;
    internal const int TermRaids = -4;

    internal static (string kind, float score, int term) Choose(float[] values, AgendaHistory history, AgendaWeights w)
    {
        string best = null;
        float bestScore = float.NegativeInfinity;
        int bestTerm = TermBase;
        foreach ((string kind, AgendaKind k) in w.Kinds)
        {
            var terms = new List<(int term, float value)> { (TermBase, k.Base), (TermDead, k.PerDead * history.Dead), (TermOwnDead, k.PerOwnDead * history.OwnDead), (TermRaids, k.PerRaid * history.Raids) };
            for (int a = 0; values != null && a < values.Length && a < k.Axes.Length; a++)
            {
                terms.Add((a, values[a] * k.Axes[a]));
            }
            float score = terms.Sum(t => t.value);
            if (score > bestScore)
            {
                best = kind;
                bestScore = score;
                bestTerm = terms.Where(t => t.term != TermBase).OrderByDescending(t => t.value).ThenBy(t => t.term).Select(t => t.value > 0f ? t.term : TermBase).FirstOrDefault();
            }
        }
        return (best, bestScore, bestTerm);
    }

    internal static float Price(float[] values, string kind, AgendaWeights w)
    {
        float price = w.PriceBase + w.PriceExtra.GetValueOrDefault(kind);
        for (int a = 0; values != null && a < values.Length && a < w.PriceAxes.Length; a++)
        {
            price += values[a] * w.PriceAxes[a];
        }
        return Groups.Clamp(price, w.PriceMin, w.PriceMax);
    }

    internal static float Lost(int everGained, int active) => everGained <= 0 ? 0f : Groups.Clamp(1f - (float)active / everGained, 0f, 1f);

    internal static string Decide(float price, float lost, bool leaderFell, AgendaWeights w, float odds = 0f, int regroups = 0, bool fightOn = false)
    {
        bool strong = odds >= w.PressOdds;
        if (lost >= price && !strong && !fightOn)
        {
            return AgendaWeights.CallOff;
        }
        if ((leaderFell || lost >= price * w.RegroupAt) && !strong)
        {
            return regroups < w.RegroupMax ? AgendaWeights.Regroup : odds >= 1f || fightOn ? AgendaWeights.Press : AgendaWeights.CallOff;
        }
        return AgendaWeights.Press;
    }

    internal static float Odds(float own, float colony) => own / Math.Max(colony, 0.05f);

    internal static string Objective(string kind, string choice, IEnumerable<string> candidates, AgendaWeights w)
    {
        HashSet<string> allowed = choice == AgendaWeights.Press && w.Takes.TryGetValue(kind ?? "", out HashSet<string> kept) ? kept : null;
        return candidates.FirstOrDefault(take => allowed == null || allowed.Contains(take));
    }
}

public class AgendaDecision : IExposable
{
    public int tick;
    public int leader;
    public string choice;
    public string game;
    public string toil;
    public float lost;
    public float odds;
    public string act;

    public void ExposeData()
    {
        Scribe_Values.Look(ref tick, "tick");
        Scribe_Values.Look(ref leader, "leader");
        Scribe_Values.Look(ref choice, "choice");
        Scribe_Values.Look(ref game, "game");
        Scribe_Values.Look(ref toil, "toil");
        Scribe_Values.Look(ref lost, "lost");
        Scribe_Values.Look(ref odds, "odds");
        Scribe_Values.Look(ref act, "act");
    }
}

public class GroupAgenda : IExposable
{
    public int lord = -1;
    public int faction = -1;
    public string factionName;
    public int leader = -1;
    public string leaderName;
    public string kind;
    public float price;
    public string why;
    public int started;
    public int ended = -1;
    public int decided = -1;
    public int withdrawn = -1;
    public int regroups;
    public List<string> successions = new();
    public List<AgendaDecision> decisions = new();
    public Dictionary<string, int> vetoes = new();
    internal readonly Dictionary<string, int> vetoMarks = new();

    public void ExposeData()
    {
        Scribe_Values.Look(ref lord, "lord", -1);
        Scribe_Values.Look(ref faction, "faction", -1);
        Scribe_Values.Look(ref factionName, "factionName");
        Scribe_Values.Look(ref leader, "leader", -1);
        Scribe_Values.Look(ref leaderName, "leaderName");
        Scribe_Values.Look(ref kind, "kind");
        Scribe_Values.Look(ref price, "price");
        Scribe_Values.Look(ref why, "why");
        Scribe_Values.Look(ref started, "started");
        Scribe_Values.Look(ref ended, "ended", -1);
        Scribe_Values.Look(ref decided, "decided", -1);
        Scribe_Values.Look(ref withdrawn, "withdrawn", -1);
        Scribe_Values.Look(ref regroups, "regroups");
        Scribe_Collections.Look(ref successions, "successions", LookMode.Value);
        Scribe_Collections.Look(ref decisions, "decisions", LookMode.Deep);
        Scribe_Collections.Look(ref vetoes, "vetoes", LookMode.Value, LookMode.Value);
        if (Scribe.mode == LoadSaveMode.PostLoadInit)
        {
            successions ??= new List<string>();
            decisions ??= new List<AgendaDecision>();
            vetoes ??= new Dictionary<string, int>();
        }
    }
}

public class FallenRecord : IExposable
{
    public int faction = -1;
    public int dead = -1;
    public string name;
    public string killer;
    public int tick;

    public void ExposeData()
    {
        Scribe_Values.Look(ref faction, "faction", -1);
        Scribe_Values.Look(ref dead, "dead", -1);
        Scribe_Values.Look(ref name, "name");
        Scribe_Values.Look(ref killer, "killer");
        Scribe_Values.Look(ref tick, "tick");
    }
}

internal static class Agendas
{
    internal const string AgendaKindRecord = "agenda";
    internal const int DecisionsKept = 64;

    internal static AgendaWeights Weights => SocietyConfig.Current?.Agenda;

    internal static bool Hostile(Lord lord) => lord?.faction != null && lord.Map?.ParentFaction is { } host && lord.faction.HostileTo(host) && lord.ownedPawns.Any(Groups.Member);

    internal static string GameChoice(Lord lord, AgendaWeights w, out string toil)
    {
        toil = lord.CurLordToil?.GetType().Name ?? "none";
        return w.GameToils.TryGetValue(toil, out string choice) ? choice : AgendaWeights.Other;
    }

    internal static void Begin(Lord lord, SocietyComponent state, int now)
    {
        AgendaWeights w = Weights;
        Pawn leader = Groups.Leader(lord);
        PawnMind mind = leader == null ? null : NarrativeComponent.Instance?.MindOf(leader, true);
        float[] values = leader == null ? null : Values.Of(leader, mind);
        Faction host = lord.Map.ParentFaction;
        List<string> named = state.FallenOf(lord.faction).Select(f => f.name).Distinct().ToList();
        int ownDead = mind?.memories.Count(m => m.kind == "death" && m.other >= 0 && state.Fell(m.other)) ?? 0;
        int raids = state.AgendasOf(lord.faction).Count(a => a.lord != lord.loadID);
        var history = new AgendaHistory(named.Count, ownDead, raids);
        (string kind, float score, int term) = AgendaMath.Choose(values, history, w);
        float price = AgendaMath.Price(values, kind, w);
        var agenda = new GroupAgenda
        {
            lord = lord.loadID, faction = lord.faction.loadID, factionName = lord.faction.Name, leader = leader?.thingIDNumber ?? -1, leaderName = leader?.LabelShort,
            kind = kind, price = price, started = now,
            why = "Minds_AgendaWhy".Translate(Values.Signed(score), Term(term, values, history, named), (price * 100f).ToString("0", CultureInfo.InvariantCulture)).Resolve(),
        };
        state.AddAgenda(agenda, w.Kept);
        if (leader != null)
        {
            Record.Write(leader, AgendaKindRecord, ("Minds_DoAgenda_" + kind).Translate(host.Name).Resolve(), agenda.why, true);
        }
        NarrativeComponent.Count("agenda:" + kind);
    }

    private static string Term(int term, float[] values, AgendaHistory history, List<string> named)
    {
        return term switch
        {
            AgendaMath.TermDead => "Minds_AgendaDead".Translate(history.Dead, string.Join(", ", named.Take(3))).Resolve(),
            AgendaMath.TermOwnDead => "Minds_AgendaOwnDead".Translate(history.OwnDead).Resolve(),
            AgendaMath.TermRaids => "Minds_AgendaRaids".Translate(history.Raids).Resolve(),
            AgendaMath.TermBase => "Minds_AgendaCustom".Translate().Resolve(),
            _ => "Minds_AgendaValue".Translate(Values.Label(ValuesConfig.Current.Axes[term]), Values.Signed(values[term])).Resolve(),
        };
    }

    internal static void Weigh(Lord lord, GroupAgenda agenda, int now)
    {
        AgendaWeights w = Weights;
        if (agenda.decided >= 0 && now - agenda.decided < w.DecideTicks && now >= agenda.decided)
        {
            return;
        }
        agenda.decided = now;
        Pawn leader = Groups.Leader(lord);
        bool fell = false;
        if (leader != null && leader.thingIDNumber != agenda.leader)
        {
            fell = agenda.leader >= 0;
            agenda.successions.Add($"{now}: {leader.LabelShort} after {agenda.leaderName ?? "-"}");
            agenda.leader = leader.thingIDNumber;
            agenda.leaderName = leader.LabelShort;
        }
        int active = lord.ownedPawns.Count(Groups.Member);
        float lost = AgendaMath.Lost(Math.Max(lord.numPawnsEverGained, active), active);
        string game = GameChoice(lord, w, out string toil);
        float odds = AgendaMath.Odds(RaidLead.Strength(lord), RaidLead.ColonyStrength(lord.Map));
        string choice = agenda.withdrawn >= 0 ? AgendaWeights.CallOff : AgendaMath.Decide(agenda.price, lost, fell, w, odds, agenda.regroups, RaidLead.FightOn);
        agenda.regroups = choice == AgendaWeights.Regroup ? agenda.regroups + 1 : 0;
        string act = RaidLead.Act(lord, agenda, choice, now);
        AgendaDecision last = agenda.decisions.LastOrDefault();
        agenda.decisions.Add(new AgendaDecision { tick = now, leader = agenda.leader, choice = choice, game = game, toil = toil, lost = lost, odds = odds, act = act });
        if (agenda.decisions.Count > DecisionsKept)
        {
            agenda.decisions.RemoveAt(0);
        }
        NarrativeComponent.Count("agenda_decision:" + choice + (choice == game ? ":agrees" : ":differs"));
        if (leader != null && (last == null || last.choice != choice || fell || act != null))
        {
            string why = "Minds_AgendaWeigh".Translate(agenda.kind, (lost * 100f).ToString("0", CultureInfo.InvariantCulture), (agenda.price * 100f).ToString("0", CultureInfo.InvariantCulture),
                fell ? "Minds_AgendaFell".Translate().Resolve() : "", game, toil).Resolve() + "Minds_AgendaOdds".Translate(odds.ToString("0.0", CultureInfo.InvariantCulture)).Resolve();
            Record.Write(leader, AgendaKindRecord, ("Minds_DoAgendaChoice_" + (act ?? choice)).Translate().Resolve(), why, act != null);
        }
    }

    internal static GroupAgenda OpenOf(Lord lord)
    {
        IReadOnlyList<GroupAgenda> all = lord == null ? null : SocietyComponent.Instance?.AllAgendas;
        if (all == null)
        {
            return null;
        }
        for (int i = all.Count - 1; i >= 0; i--)
        {
            if (all[i].lord == lord.loadID && all[i].ended < 0)
            {
                return all[i];
            }
        }
        return null;
    }

    internal static string OrderOf(Lord lord)
    {
        GroupAgenda agenda = OpenOf(lord);
        return agenda == null ? null : agenda.withdrawn >= 0 ? AgendaWeights.CallOff : agenda.decisions.LastOrDefault()?.choice;
    }

    internal static void Vetoed(Lord lord, GroupAgenda agenda, string kind, string toil)
    {
        if (agenda.vetoMarks.TryGetValue(kind, out int mark) && mark == agenda.decided)
        {
            return;
        }
        agenda.vetoMarks[kind] = agenda.decided;
        int seen = agenda.vetoes.GetValueOrDefault(kind);
        agenda.vetoes[kind] = seen + 1;
        Pawn leader = Groups.Leader(lord);
        if (seen == 0 && leader != null)
        {
            Record.Write(leader, AgendaKindRecord, ("Minds_DoAgendaVeto_" + kind).Translate().Resolve(), "Minds_AgendaVetoWhy".Translate(agenda.kind, toil).Resolve(), true);
        }
    }

    internal static Dictionary<string, object> Report(GroupAgenda agenda)
    {
        return new Dictionary<string, object>
        {
            ["lord"] = agenda.lord, ["faction"] = agenda.factionName, ["leader"] = agenda.leader, ["leader_name"] = agenda.leaderName, ["kind"] = agenda.kind,
            ["price"] = Math.Round(agenda.price, 3), ["why"] = agenda.why, ["started"] = agenda.started, ["ended"] = agenda.ended, ["successions"] = agenda.successions,
            ["decisions"] = agenda.decisions.Select(d => new Dictionary<string, object>
            {
                ["tick"] = d.tick, ["leader"] = d.leader, ["choice"] = d.choice, ["game"] = d.game, ["toil"] = d.toil, ["lost"] = Math.Round(d.lost, 3),
                ["odds"] = Math.Round(d.odds, 2), ["act"] = d.act,
            }).ToList(),
            ["differ"] = agenda.decisions.Count(d => d.choice != d.game),
            ["withdrawn"] = agenda.withdrawn, ["vetoes"] = agenda.vetoes,
        };
    }
}
