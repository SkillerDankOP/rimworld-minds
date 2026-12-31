using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using WaylithMinds.Colony;
using WaylithMinds.Narrative;

namespace WaylithMinds.Customs;

internal static class Living
{
    internal const string TaskKind = "custom";

    internal static WorkTypeDef BoundWork(string template) => template switch
    {
        "hunt" => WorkTypeDefOf.Hunting,
        "trees" => WorkTypeDefOf.PlantCutting,
        _ => null,
    };

    internal static bool Breaks(Pawn pawn, CustomsGate.HeldCustom held, int now, out float severity)
    {
        severity = 0f;
        CustomsContract contract = CustomsContract.Current;
        Custom custom = held?.Custom;
        Society society = custom == null ? null : CustomsComponent.SocietyOf(pawn.Faction, false);
        if (contract == null || society == null || pawn.Drafted || pawn.CurJob?.playerForced == true)
        {
            return false;
        }
        Holding holding = society.HoldingOf(pawn.thingIDNumber, custom.id);
        int hour = now / GenDate.TicksPerHour;
        if (holding != null && holding.lastBreach >= 0 && now >= holding.lastBreach)
        {
            if (holding.lastBreach / GenDate.TicksPerHour == hour)
            {
                severity = 1f;
                return true;
            }
            if (now - holding.lastBreach < contract.Breach["cooldown_hours"] * GenDate.TicksPerHour)
            {
                return false;
            }
        }
        float alignment = contract.Alignment(held.Template, Values.Of(pawn));
        float chance = CustomRules.BreachChance(alignment, holding?.overruled == true, held.Strength, holding?.hold ?? 1f, contract.Breach);
        severity = chance / contract.Breach["base"];
        return chance > 0f && Rand.ChanceSeeded(chance, Gen.HashCombineInt(Gen.HashCombineInt(pawn.thingIDNumber, custom.id), hour));
    }

    internal static int Record(Map map, Pawn breaker, CustomsGate.HeldCustom held, string what, float severity, int now, int hunt = -1)
    {
        CustomsContract contract = CustomsContract.Current;
        Custom custom = held?.Custom;
        Society society = custom == null ? null : CustomsComponent.SocietyOf(breaker.Faction, false);
        if (contract == null || society == null || map == null)
        {
            return -1;
        }
        Holding holding = society.HoldingOf(breaker.thingIDNumber, custom.id);
        if (holding == null)
        {
            holding = new Holding { pawn = breaker.thingIDNumber, custom = custom.id, hold = 0f, stance = "absent", since = now };
            society.holdings.Add(holding);
        }
        else if (holding.lastBreach >= 0 && holding.lastBreach / GenDate.TicksPerHour == now / GenDate.TicksPerHour)
        {
            return -1;
        }
        int witnesses = 0;
        holding.lastBreach = now;
        custom.breaches++;
        custom.lastBreach = now;
        string name = held.Label;
        string axis = Experience.StrongestAxis(held.Template, Values.Of(breaker), ValuesConfig.Current?.Axes ?? System.Array.Empty<string>(), -1f);
        string why = axis == null ? "Minds_CustomBreachWhyNone".Translate().Resolve() : "Minds_CustomBreachWhy".Translate(axis).Resolve();
        CustomsHandlers.Decide(breaker, "Minds_CustomBroke".Translate(name, what).Resolve(), why);
        CustomsComponent.Instance?.Bound(held, breaker, CustomsGate.Breach, what, now);
        Dictionary<string, float> b = contract.Breach;
        NarrativeComponent narrative = NarrativeComponent.Instance;
        foreach (Pawn witness in ColonyNeeds.ColonistsOf(map).Where(p => p != breaker && p.Spawned && breaker.Spawned && p.Awake()
            && p.Position.InHorDistOf(breaker.Position, b["witness_radius"]) && GenSight.LineOfSight(p.Position, breaker.Position, map)))
        {
            PawnMind mind = narrative?.MindOf(witness, true);
            if (mind == null)
            {
                continue;
            }
            bool approves = contract.Alignment(held.Template, Values.Of(witness)) < 0f;
            string word = approves ? contract.ApproveWord : contract.DisapproveWord;
            string text = "Minds_CustomWitnessed".Translate(breaker.LabelShort, name).Resolve();
            NarrativeComponent.Remember(witness, "witness", text, (int)b["memory_importance"], breaker);
            if (Beliefs.Known(word))
            {
                Beliefs.Shift(mind, breaker, word, b["word_delta"], text, now, witnessed: true);
            }
            Chronicle.Add(CustomsText.ChronicleKind, witness, text, "Minds_CustomWitnessBelief".Translate(breaker.LabelShort, word).Resolve());
            witnesses++;
        }
        society.answers.Add(new Answer
        {
            breaker = breaker.thingIDNumber, name = breaker.LabelShort, custom = custom.id, tick = now, deadline = now + (int)(b["answer_hours"] * GenDate.TicksPerHour),
            severity = severity, what = what, hunt = hunt, home = map.uniqueID,
        });
        return witnesses;
    }

    internal static void Answer(Map map, Society society, CustomsContract contract, int now)
    {
        if (!society.answers.Any(answer => answer.home == map.uniqueID))
        {
            return;
        }
        Pawn leader = CustomsHandlers.Authority(map);
        List<Pawn> colonists = ColonyNeeds.ColonistsOf(map);
        (float order, float freedom) = Moot.Character(colonists);
        string mode = CustomRules.Mode(order, freedom, contract.Decide);
        Dictionary<string, float> b = contract.Breach;
        foreach (Answer answer in society.answers.ToList())
        {
            if (answer.home != map.uniqueID)
            {
                continue;
            }
            Custom custom = society.customs.FirstOrDefault(c => c.id == answer.custom);
            Pawn breaker = colonists.FirstOrDefault(p => p.thingIDNumber == answer.breaker);
            if (custom == null || breaker == null)
            {
                society.answers.Remove(answer);
                continue;
            }
            bool late = now >= answer.deadline || now < answer.tick;
            bool rebuked = false;
            if (leader != null && leader != breaker && leader.Spawned && breaker.Spawned)
            {
                InteractionDef def = DefDatabase<InteractionDef>.GetNamedSilentFail(answer.severity > b["hard_above"] ? contract.RebukeHard : contract.Rebuke);
                rebuked = def != null && leader.interactions != null && leader.interactions.CanInteractNowWith(breaker, def) && leader.interactions.TryInteractWith(breaker, def);
            }
            if (!rebuked && !late)
            {
                Approach(leader, breaker, answer.deadline - now);
                continue;
            }
            society.answers.Remove(answer);
            string name = CustomsText.Name(custom.template, custom.parameters);
            bool barred = leader != null && leader != breaker && mode != CustomRules.ConsensusLed && Bar(breaker, leader, custom, contract, name, now);
            if (!rebuked && !barred)
            {
                custom.unanswered++;
                Chronicle.Add(CustomsText.ChronicleKind, breaker, "Minds_CustomUnanswered".Translate(breaker.LabelShort, name).Resolve(), null);
                continue;
            }
            string phrase = rebuked && barred ? "Minds_CustomRebukedBarred".Translate(breaker.LabelShort, name, (int)b["bar_days"]).Resolve()
                : rebuked ? "Minds_CustomRebuked".Translate(breaker.LabelShort, name).Resolve()
                : "Minds_CustomBarred".Translate(breaker.LabelShort, name, (int)b["bar_days"]).Resolve();
            string why = "Minds_CustomAnswerWhy".Translate(answer.what, CustomsText.Why(custom)).Resolve();
            CustomsHandlers.Decide(leader, phrase, why);
            NarrativeComponent.Remember(breaker, CustomsText.MemoryKind, "Minds_CustomAnswered".Translate(leader.LabelShort, name).Resolve(), (int)b["memory_importance"], leader);
        }
    }

    private static void Approach(Pawn leader, Pawn breaker, int left)
    {
        Verse.AI.Job job = leader?.CurJob;
        if (leader == null || leader == breaker || !leader.Spawned || !breaker.Spawned || leader.Drafted || leader.Downed || !Colony.Authority.Able(leader)
            || job != null && (!job.def.casualInterruptible || job.playerForced || job.def == JobDefOf.Goto && job.targetA.Cell.InHorDistOf(breaker.Position, 3f))
            || leader.Position.InHorDistOf(breaker.Position, 4f) || !leader.CanReach(breaker, Verse.AI.PathEndMode.Touch, Danger.Some))
        {
            return;
        }
        Verse.AI.Job go = JobMaker.MakeJob(JobDefOf.Goto, breaker.Position);
        go.expiryInterval = Math.Max(1, Math.Min(left, GenDate.TicksPerHour));
        leader.jobs.StartJob(go, Verse.AI.JobCondition.InterruptForced);
    }

    private static bool Bar(Pawn breaker, Pawn leader, Custom custom, CustomsContract contract, string name, int now)
    {
        WorkTypeDef work = BoundWork(custom.template);
        PawnMind mind = NarrativeComponent.Instance?.MindOf(breaker, true);
        if (work == null || mind == null || breaker.workSettings?.EverWork != true || breaker.WorkTypeIsDisabled(work))
        {
            return false;
        }
        int was = breaker.workSettings.GetPriority(work);
        if (was <= 0 || !Priorities.Set(breaker, mind, work, 0, now, adopt: false))
        {
            return false;
        }
        mind.tasks.Add(new MindTask
        {
            kind = TaskKind, work = work.defName, from = leader.thingIDNumber, fromName = leader.LabelShort, reason = name, created = now,
            until = now + (int)(contract.Breach["bar_days"] * GenDate.TicksPerDay), done = true, set = 0, restore = was,
        });
        return true;
    }

    internal static void Judge(Map map, Society society, CustomsContract contract, List<HuntRecord> hunts, int now)
    {
        Dictionary<string, float> s = contract.Strength;
        foreach (Custom custom in society.Active.ToList())
        {
            if (custom.lastJudged < 0 || custom.lastJudged > now)
            {
                custom.lastJudged = custom.adopted >= 0 && custom.adopted <= now ? custom.adopted : now;
            }
            if (now - custom.lastJudged < GenDate.TicksPerDay)
            {
                continue;
            }
            int since = custom.lastJudged;
            bool kept = custom.lastBound >= since;
            bool failed = society.events.Any(e => e.tick >= since && e.kind != RescueCare.TendedEvent
                && contract.Events.TryGetValue(e.kind ?? "", out var bound) && bound.Template == custom.template);
            bool proven = custom.template == "hunt"
                ? hunts.Any(h => h.custom == custom.id && h.end >= since && h.outcome == "killed" && !h.harmed && !h.breach)
                : kept && !failed;
            bool costly = custom.lastCost >= since;
            float before = custom.strength;
            custom.strength = CustomRules.Strengthen(custom.strength, kept, proven, custom.unanswered, custom.proofs, costly, failed, s);
            custom.unanswered = 0;
            custom.proofs = 0;
            custom.lastJudged = now;
            if (custom.strength > before)
            {
                custom.kept++;
            }
            if (!CustomRules.Lapses(custom.strength, s))
            {
                continue;
            }
            Moot.Lapse(society, custom, now, Custom.Weakened);
            string name = CustomsText.Name(custom.template, custom.parameters);
            Pawn leader = CustomsHandlers.Authority(map);
            string why = "Minds_CustomLapseWhy".Translate(custom.breaches, custom.costs).Resolve();
            if (leader != null)
            {
                CustomsHandlers.Decide(leader, "Minds_CustomLapsed".Translate(name).Resolve(), why);
            }
            Chronicle.Add(CustomsText.ChronicleKind, leader, "Minds_CustomLapsed".Translate(name).Resolve().CapitalizeFirst() + ".", why);
        }
    }
}
