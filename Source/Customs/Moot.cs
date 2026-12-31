using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI.Group;
using WaylithMinds.Colony;
using WaylithMinds.Narrative;

namespace WaylithMinds.Customs;

internal sealed class StanceResult
{
    internal Pawn Pawn;
    internal bool For;
    internal float Score;
    internal string Reason;
}

internal static class Moot
{
    internal const string Party = "party";
    internal const string Meeting = "meeting";

    internal static void Tick(Map map, Society society, CustomsContract contract, int now)
    {
        Proposal current = society.proposals.FirstOrDefault(p => p.id == society.mootProposal);
        if (society.mootProposal >= 0 && (current == null || !current.Open))
        {
            Clear(society);
            current = null;
        }
        if (current != null)
        {
            if (current.home != map.uniqueID)
            {
                return;
            }
            Lord lord = map.lordManager.lords.FirstOrDefault(l => l.loadID == society.mootLord);
            foreach (Pawn pawn in lord?.ownedPawns ?? new List<Pawn>())
            {
                if (pawn.IsFreeColonist && Teaching.CanLearn(pawn) && !society.mootAttendees.Contains(pawn.thingIDNumber))
                {
                    society.mootAttendees.Add(pawn.thingIDNumber);
                }
            }
            if (lord == null || now >= society.mootDeadline || now < society.mootStart)
            {
                Resolve(map, society, contract, current, Voters(map, society, contract), now);
            }
            return;
        }
        Proposal next = society.proposals.Where(p => p.state == Proposal.Pending).OrderBy(p => p.id).FirstOrDefault();
        if (next == null || next.home != map.uniqueID)
        {
            return;
        }
        Pawn organizer = Organizer(map, next);
        if (organizer != null && TryGather(map, society, contract, next, organizer, now))
        {
            return;
        }
        if (now - next.tick >= contract.Moot["meeting_hours"] * GenDate.TicksPerHour || now < next.tick)
        {
            Meet(map, society, contract, next, organizer, now);
        }
    }

    internal static Pawn Organizer(Map map, Proposal proposal)
    {
        Pawn proposer = ColonyNeeds.ColonistsOf(map).FirstOrDefault(p => p.thingIDNumber == proposal.proposer && Teaching.CanLearn(p));
        return proposer != null && Colony.Authority.Able(proposer) ? proposer : CustomsHandlers.Authority(map);
    }

    private static bool TryGather(Map map, Society society, CustomsContract contract, Proposal proposal, Pawn organizer, int now)
    {
        GatheringDef party = GatheringDefOf.Party;
        GatheringWorker worker = party?.Worker;
        if (worker == null || !GatheringsUtility.AcceptableGameConditionsToStartGathering(map, party) || !worker.CanExecute(map, organizer))
        {
            return false;
        }
        var before = map.lordManager.lords.Select(l => l.loadID).ToHashSet();
        if (!worker.TryExecute(map, organizer))
        {
            return false;
        }
        Lord lord = map.lordManager.lords.FirstOrDefault(l => !before.Contains(l.loadID) && l.LordJob is LordJob_Joinable_Gathering);
        if (lord == null)
        {
            return false;
        }
        society.mootProposal = proposal.id;
        society.mootKind = Party;
        society.mootLord = lord.loadID;
        society.mootStart = now;
        society.mootDeadline = now + (int)(contract.Moot["hear_hours"] * GenDate.TicksPerHour);
        society.mootAttendees = new List<int> { organizer.thingIDNumber };
        proposal.state = Proposal.Heard;
        string phrase = "Minds_CustomMootCalled".Translate(CustomsText.Name(proposal.template, proposal.parameters)).Resolve();
        CustomsHandlers.Decide(organizer, phrase, proposal.reason);
        return true;
    }

    internal static void Meet(Map map, Society society, CustomsContract contract, Proposal proposal, Pawn organizer, int now)
    {
        society.mootProposal = proposal.id;
        society.mootKind = Meeting;
        society.mootLord = -1;
        society.mootStart = now;
        society.mootDeadline = now;
        society.mootAttendees = ColonyNeeds.ColonistsOf(map).Where(Teaching.CanLearn).Where(Colony.Authority.Able).Select(p => p.thingIDNumber).ToList();
        proposal.state = Proposal.Heard;
        if (organizer != null)
        {
            CustomsHandlers.Decide(organizer, "Minds_CustomMeetingCalled".Translate(CustomsText.Name(proposal.template, proposal.parameters)).Resolve(), proposal.reason);
        }
        Resolve(map, society, contract, proposal, Voters(map, society, contract), now);
    }

    private static List<Pawn> Voters(Map map, Society society, CustomsContract contract)
    {
        List<Pawn> able = ColonyNeeds.ColonistsOf(map).Where(p => Teaching.CanLearn(p) && p.health.capacities.CapableOf(PawnCapacityDefOf.Talking)).ToList();
        List<Pawn> heard = able.Where(p => society.mootAttendees.Contains(p.thingIDNumber)).ToList();
        return heard.Count >= contract.Moot["min_voters"] ? heard : able;
    }

    private static void Clear(Society society)
    {
        society.mootProposal = -1;
        society.mootKind = null;
        society.mootLord = -1;
        society.mootStart = -1;
        society.mootDeadline = -1;
        society.mootAttendees.Clear();
    }

    internal static void SetAside(Society society, Proposal proposal, int now)
    {
        proposal.state = Proposal.Rejected;
        proposal.decided = now;
        proposal.decidedBy = "Minds_CustomMootNoHome".Translate().Resolve();
        if (society.mootProposal == proposal.id)
        {
            Clear(society);
        }
    }

    internal static StanceResult Stance(Pawn voter, Proposal proposal, Society society, CustomsContract contract, float bonus, int now)
    {
        Dictionary<string, float> m = contract.Moot;
        CustomTemplate template = contract.Templates[proposal.template];
        float side = proposal.kind is Proposal.Loosen or Proposal.Drop ? -1f : 1f;
        float[] values = Values.Of(voter);
        var terms = new List<(float score, string reason)>();
        float value = side * contract.Alignment(template, values) * m["value_weight"];
        string axis = Experience.StrongestAxis(template, values, ValuesConfig.Current?.Axes ?? Array.Empty<string>(), value >= 0f ? side : -side);
        terms.Add((value, axis == null ? null : "Minds_CustomStanceValue".Translate(axis).Resolve()));
        (float touch, string memory) = Remembered(voter, proposal, society, contract);
        terms.Add((Math.Min(1f, touch) * m["memory_weight"], memory == null ? null : "Minds_CustomReasonMemory".Translate(memory.TrimEnd('.')).Resolve()));
        Pawn proposer = PawnsFinder.AllMapsWorldAndTemporary_Alive.FirstOrDefault(p => p.thingIDNumber == proposal.proposer);
        if (proposer == voter)
        {
            terms.Add((1f, "Minds_CustomStanceOwn".Translate().Resolve()));
        }
        else if (proposer != null)
        {
            float opinion = voter.relations?.OpinionOf(proposer) ?? 0;
            terms.Add((opinion / 100f * m["opinion_weight"], "Minds_CustomStanceOpinion".Translate(proposer.LabelShort, ((int)opinion).ToString(CultureInfo.InvariantCulture)).Resolve()));
            float regard = Beliefs.Regard(voter, proposer, Beliefs.Authority, out MindBelief belief);
            if (belief != null)
            {
                terms.Add((regard / m["belief_scale"] * m["belief_weight"], "Minds_CustomStanceBelief".Translate(proposer.LabelShort, belief.word).Resolve()));
            }
        }
        Holding held = proposal.custom < 0 ? null : society.HoldingOf(voter.thingIDNumber, proposal.custom);
        if (held?.overruled == true && side < 0f)
        {
            terms.Add((contract.Breach["overruled_pull"], "Minds_CustomStanceOverruled".Translate().Resolve()));
        }
        float noise = (Rand.ValueSeeded(Gen.HashCombineInt(Gen.HashCombineInt(proposal.id, proposal.tick), voter.thingIDNumber)) - 0.5f) * 2f * m["noise"];
        float score = terms.Sum(t => t.score) + noise + bonus;
        bool forIt = score > 0f;
        string reason = terms.Where(t => t.reason != null && (forIt ? t.score > 0f : t.score < 0f)).OrderByDescending(t => Math.Abs(t.score)).Select(t => t.reason).FirstOrDefault()
            ?? "Minds_CustomStanceUnmoved".Translate().Resolve();
        return new StanceResult { Pawn = voter, For = forIt, Score = score, Reason = reason };
    }

    private static (float, string) Remembered(Pawn voter, Proposal proposal, Society society, CustomsContract contract)
    {
        GraveRecord grave = society.events.LastOrDefault(e => e.proposal == proposal.id)
            ?? society.events.LastOrDefault(e => e.home == proposal.home && e.tick == proposal.originTick && e.kind == proposal.origin);
        PawnMind mind = NarrativeComponent.Instance?.MindOf(voter, false);
        if (grave == null || mind == null)
        {
            return (0f, null);
        }
        int since = grave.tick - (int)(contract.Experience["hunt_window_hours"] * GenDate.TicksPerHour);
        float touch = 0f;
        MindMemory strongest = null;
        foreach (MindMemory memory in mind.memories)
        {
            if (memory.tick < since || !contract.TouchKinds.TryGetValue(memory.kind ?? "", out float weight)
                || !(grave.victim < 0 && grave.cause < 0 || memory.other >= 0 && (memory.other == grave.victim || memory.other == grave.cause)))
            {
                continue;
            }
            touch += weight * memory.importance / contract.Experience["touch_scale"];
            if (strongest == null || memory.importance > strongest.importance)
            {
                strongest = memory;
            }
        }
        return (touch, strongest?.text);
    }

    internal static (float order, float freedom) Character(IEnumerable<Pawn> members, bool readOnly = false)
    {
        string[] axes = ValuesConfig.Current?.Axes ?? Array.Empty<string>();
        int o = Array.IndexOf(axes, "order");
        int f = Array.IndexOf(axes, "freedom");
        Func<Pawn, float[]> read = readOnly ? Values.Peek : Values.Of;
        var all = members.Where(Teaching.CanLearn).Select(read).Where(v => v != null).ToList();
        if (all.Count == 0 || o < 0 || f < 0)
        {
            return (0f, 0f);
        }
        return (all.Average(v => o < v.Length ? v[o] : 0f), all.Average(v => f < v.Length ? v[f] : 0f));
    }

    internal static void Resolve(Map map, Society society, CustomsContract contract, Proposal proposal, List<Pawn> voters, int now)
    {
        Clear(society);
        CustomTemplate template = contract.Templates[proposal.template];
        List<Pawn> members = ColonyNeeds.ColonistsOf(map).Where(Teaching.CanLearn).ToList();
        (float order, float freedom) = Character(members);
        string mode = CustomRules.Mode(order, freedom, contract.Decide);
        Pawn leader = CustomsHandlers.Authority(map);
        string name = CustomsText.Name(proposal.template, proposal.parameters);
        List<StanceResult> stances = voters.Where(Teaching.CanLearn).Select(v => Stance(v, proposal, society, contract, 0f, now)).ToList();
        foreach (StanceResult stance in stances)
        {
            string key = stance.For ? "Minds_CustomStoodFor" : "Minds_CustomStoodAgainst";
            Chronicle.Add(CustomsText.ChronicleKind, stance.Pawn, key.Translate(name).Resolve().CapitalizeFirst() + ".", stance.Reason);
        }
        bool? leaderFor = leader == null ? null : (stances.FirstOrDefault(s => s.Pawn == leader) ?? Stance(leader, proposal, society, contract, 0f, now)).For;
        bool carried = CustomRules.Carried(mode, stances.Count(s => s.For), stances.Count(s => !s.For), leaderFor, contract.Decide);
        Dictionary<string, float> adopted = proposal.parameters;
        if (!carried && proposal.kind is Proposal.Adopt or Proposal.Tighten or Proposal.Upbringing)
        {
            Custom target = society.customs.FirstOrDefault(c => c.id == proposal.custom);
            Dictionary<string, float> amended = CustomRules.Loosened(template, proposal.parameters);
            if (template.Void(amended))
            {
                amended = template.Params.Keys.ToDictionary(n => n, n => template.Binds.Contains(n) ? CustomRules.P(proposal.parameters, n) : amended[n]);
            }
            if (target != null)
            {
                amended = CustomRules.Stricter(template, target.parameters, amended);
            }
            bool differs = !template.Same(amended, proposal.parameters) && !template.Void(amended);
            if (differs)
            {
                var original = proposal.parameters;
                proposal.parameters = amended;
                List<StanceResult> second = voters.Select(v => Stance(v, proposal, society, contract, contract.Moot["amend_bonus"], now)).ToList();
                bool? leaderSecond = leader == null ? null : (second.FirstOrDefault(s => s.Pawn == leader) ?? Stance(leader, proposal, society, contract, contract.Moot["amend_bonus"], now)).For;
                if (CustomRules.Carried(mode, second.Count(s => s.For), second.Count(s => !s.For), leaderSecond, contract.Decide))
                {
                    carried = true;
                    stances = second;
                    leaderFor = leaderSecond;
                    adopted = amended;
                    proposal.state = Proposal.Amended;
                    Chronicle.Add(CustomsText.ChronicleKind, -1, null, "Minds_CustomAmended".Translate(name, CustomsText.Name(proposal.template, amended)).Resolve(), null);
                }
                else
                {
                    proposal.parameters = original;
                }
            }
        }
        int forCount = stances.Count(s => s.For);
        float share = stances.Count == 0 ? 0f : forCount / (float)stances.Count;
        proposal.decided = now;
        proposal.stances = stances.Select(Saved).ToList();
        proposal.decidedBy = mode == CustomRules.LeaderLed && leader != null
            ? "Minds_CustomByLeader".Translate(leader.LabelShort, forCount, stances.Count).Resolve()
            : (mode == CustomRules.ConsensusLed ? "Minds_CustomByConsensus" : "Minds_CustomByMajority").Translate(forCount, stances.Count).Resolve();
        if (proposal.state != Proposal.Amended)
        {
            proposal.state = carried ? Proposal.Carried : Proposal.Rejected;
        }
        proposal.verdict = mode;
        Custom custom = carried ? Apply(society, contract, proposal, adopted, share, members, stances, now) : null;
        Pawn actor = mode == CustomRules.LeaderLed && leader != null ? leader : leader ?? stances.Select(s => s.Pawn).FirstOrDefault(p => p.thingIDNumber == proposal.proposer) ?? stances.FirstOrDefault()?.Pawn;
        string result = CustomsText.Name(proposal.template, adopted);
        string phrase = carried ? CustomsText.Verdict(proposal.kind, result) : "Minds_CustomRejected".Translate(name).Resolve();
        string why = "Minds_CustomVerdictWhy".Translate(proposal.decidedBy, proposal.originText ?? "-").Resolve();
        CustomsHandlers.Decide(actor, phrase, why);
        Chronicle.Add(CustomsText.ChronicleKind, actor, phrase.CapitalizeFirst() + ".", why);
        foreach (StanceResult loser in stances.Where(s => s.For != carried))
        {
            string text = "Minds_CustomOverruled".Translate(name, proposal.decidedBy).Resolve();
            NarrativeComponent.Remember(loser.Pawn, CustomsText.MemoryKind, text, (int)contract.Breach["memory_importance"], mode == CustomRules.LeaderLed ? leader : null);
            if (custom != null)
            {
                Holding holding = society.HoldingOf(loser.Pawn.thingIDNumber, custom.id);
                if (holding != null)
                {
                    holding.overruled = true;
                }
            }
        }
    }

    private static CustomStance Saved(StanceResult s) => new() { pawn = s.Pawn.thingIDNumber, name = s.Pawn.LabelShort, forIt = s.For, score = s.Score, reason = s.Reason };

    private static Custom Apply(Society society, CustomsContract contract, Proposal proposal, Dictionary<string, float> parameters, float share, List<Pawn> members,
        List<StanceResult> stances, int now)
    {
        Custom target = society.customs.FirstOrDefault(c => c.id == proposal.custom && c.Active);
        if (proposal.kind == Proposal.Drop && target != null)
        {
            Lapse(society, target, now, Custom.Dropped);
            return null;
        }
        if (proposal.kind is Proposal.Tighten or Proposal.Loosen && target != null)
        {
            target.parameters = new Dictionary<string, float>(parameters);
            target.stances = stances.Select(Saved).ToList();
            target.decidedBy = proposal.decidedBy;
            target.costs = 0;
            return target;
        }
        var custom = new Custom
        {
            id = society.nextId++, template = proposal.template, parameters = new Dictionary<string, float>(parameters),
            strength = CustomRules.AdoptedStrength(share, contract.Decide), adopted = now, origin = proposal.origin, originText = proposal.originText,
            originTick = proposal.originTick, proposer = proposal.proposer, proposerName = proposal.proposerName, decidedBy = proposal.decidedBy,
            originReason = proposal.reason, originDecision = proposal.decidedBy,
            stances = stances.Select(Saved).ToList(),
        };
        society.customs.Add(custom);
        proposal.custom = custom.id;
        Dictionary<string, float> t = contract.Teaching;
        foreach (Pawn member in members)
        {
            StanceResult stance = stances.FirstOrDefault(s => s.Pawn == member);
            float hold = member.thingIDNumber == proposal.proposer ? t["proposer_hold"] : stance == null ? t["adopt_absent"] : stance.For ? t["adopt_for"] : t["adopt_against"];
            society.holdings.Add(new Holding { pawn = member.thingIDNumber, custom = custom.id, hold = hold, stance = stance == null ? "absent" : stance.For ? "for" : "against", since = now });
        }
        return custom;
    }

    internal static void Lapse(Society society, Custom custom, int now, string lapse)
    {
        custom.state = Custom.Lapsed;
        custom.ended = now;
        custom.lapse = lapse;
        if (society.displacedWatchCustom == custom.id) society.SetWatchPractice(-1);
        society.holdings.RemoveAll(h => h.custom == custom.id);
        society.answers.RemoveAll(a => a.custom == custom.id);
        foreach (Proposal pending in society.proposals.Where(p => p.Open && p.custom == custom.id))
        {
            pending.state = Proposal.Rejected;
            pending.decided = now;
            if (society.mootProposal == pending.id)
            {
                Clear(society);
            }
        }
    }
}
