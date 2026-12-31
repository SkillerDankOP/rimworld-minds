using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using WaylithMinds.Colony;
using WaylithMinds.Narrative;

namespace WaylithMinds.Customs;

internal static class Teaching
{
    internal const string Newcomer = "newcomer";
    private const int ShownHandoffs = 4;

    internal static void RecoverHistory(Society society)
    {
        foreach (Custom custom in society.customs.Where(c => c.teachings == null))
        {
            custom.teachings = new List<CustomTeaching>();
            Proposal origin = society.proposals.FirstOrDefault(p => p.custom == custom.id && p.decided == custom.adopted && p.kind is Proposal.Adopt or Proposal.Upbringing);
            custom.originReason ??= origin?.reason;
            custom.originDecision ??= origin?.decidedBy;
            foreach (Holding holding in society.holdings.Where(h => h.custom == custom.id && h.teacher >= 0 && h.learnedAt >= 0).OrderBy(h => h.learnedAt))
            {
                string learner = NarrativeComponent.Instance?.MindOf(holding.pawn)?.name;
                custom.RecordTeaching(holding, learner);
            }
        }
    }

    internal static bool CanLearn(Pawn pawn) => pawn.DevelopmentalStage.Child() || pawn.DevelopmentalStage.Adult();

    internal static void Reconcile(Society society, CustomsContract contract, int now)
    {
        if (society.holdings.Count == 0 && society.watchers.Count == 0 && society.displacedWatchers.Count == 0 && !society.Active.Any())
        {
            return;
        }
        var living = PawnsFinder.AllMapsWorldAndTemporary_Alive
            .Where(p => !p.Destroyed && p.Faction == Faction.OfPlayer && CanLearn(p)).Select(p => p.thingIDNumber).ToHashSet();
        society.holdings.RemoveAll(h => !living.Contains(h.pawn));
        society.watchers.RemoveAll(pawn => !living.Contains(pawn));
        society.displacedWatchers.RemoveWhere(pawn => !living.Contains(pawn));
        foreach (Custom custom in society.Active.ToList())
        {
            if (society.holdings.Any(h => h.custom == custom.id && h.hold >= contract.Teaching["bind_hold"]))
            {
                continue;
            }
            Moot.Lapse(society, custom, now, Custom.Forgotten);
            string name = CustomsText.Name(custom.template, custom.parameters);
            Chronicle.Add(CustomsText.ChronicleKind, -1, null, "Minds_CustomForgotten".Translate(name).Resolve(), null);
        }
    }

    internal static void Teach(Map map, Society society, CustomsContract contract, int now)
    {
        Dictionary<string, float> t = contract.Teaching;
        List<Pawn> colonists = ColonyNeeds.ColonistsOf(map).Where(CanLearn).ToList();
        foreach (Pawn pawn in colonists)
        {
            society.members.TryAdd(pawn.thingIDNumber, now);
        }
        float hours = contract.ThinkTicks / (float)GenDate.TicksPerHour;
        foreach (Custom custom in society.Active.ToList())
        {
            var holds = colonists.ToDictionary(p => p, p => society.HoldingOf(p.thingIDNumber, custom.id));
            var teachers = colonists.Where(p => p.Spawned && holds[p]?.hold >= t["bind_hold"] && p.Awake())
                .OrderBy(p => p.thingIDNumber).Select(p => (pawn: p, strength: holds[p].hold)).ToList();
            foreach (Pawn learner in colonists)
            {
                Holding holding = holds[learner];
                if (holding == null)
                {
                    holding = new Holding { pawn = learner.thingIDNumber, custom = custom.id, hold = 0f, stance = Newcomer, since = now };
                    society.holdings.Add(holding);
                }
                if (holding.hold >= 1f || !learner.Spawned || teachers.Count == 0 || !learner.Awake())
                {
                    continue;
                }
                float exposure = 0f;
                float strongest = 0f;
                Pawn example = null;
                foreach ((Pawn teacher, float strength) in teachers)
                {
                    if (teacher == learner || !teacher.Position.InHorDistOf(learner.Position, t["radius"]))
                    {
                        continue;
                    }
                    float opinion = learner.relations?.OpinionOf(teacher) ?? 0;
                    float influence = strength * System.Math.Max(0f, 1f + t["opinion_weight"] * opinion / 100f);
                    exposure += influence;
                    if (influence > strongest)
                    {
                        strongest = influence;
                        example = teacher;
                    }
                }
                if (exposure <= 0f)
                {
                    continue;
                }
                bool child = learner.DevelopmentalStage.Child();
                float before = holding.hold;
                holding.hold = CustomRules.Learn(before, exposure, child, hours, t);
                if (before < t["bind_hold"] && holding.hold >= t["bind_hold"])
                {
                    holding.learnedAt = now;
                    holding.teacher = example.thingIDNumber;
                    holding.teacherName = example.LabelShort;
                    custom.RecordTeaching(holding, learner.LabelShort);
                    string text = "Minds_CustomLearned".Translate(CustomsText.Name(custom.template, custom.parameters), holding.teacherName).Resolve().CapitalizeFirst();
                    Chronicle.Add(CustomsText.ChronicleKind, learner, text, "Minds_CustomLearnedWhy".Translate(((now - holding.since) / GenDate.TicksPerHour).ToString()).Resolve());
                    NarrativeComponent.Remember(learner, CustomsText.MemoryKind, text, (int)contract.Breach["memory_importance"], example);
                }
            }
        }
        society.holdings.RemoveAll(h => society.customs.All(c => c.id != h.custom || !c.Active));
        Upbringing(map, society, contract, colonists, now);
    }

    private static void Upbringing(Map map, Society society, CustomsContract contract, List<Pawn> colonists, int now)
    {
        Ideo home = Faction.OfPlayer.ideos?.PrimaryIdeo;
        int wait = (int)(contract.Experience["upbringing_days"] * GenDate.TicksPerDay);
        foreach (Pawn pawn in colonists.Where(p => p.Ideo != null && p.Ideo != home && Colony.Authority.Able(p)))
        {
            if (!society.members.TryGetValue(pawn.thingIDNumber, out int since) || now - since < wait || now < since)
            {
                continue;
            }
            foreach (Precept precept in pawn.Ideo.PreceptsListForReading)
            {
                if (precept?.def == null || !contract.Precepts.TryGetValue(precept.def.defName, out PreceptCustom inherited) || society.Holding(inherited.Template) != null
                    || home?.PreceptsListForReading.Any(p => p.def == precept.def) == true
                    || society.proposals.Any(p => p.kind == Proposal.Upbringing && p.proposer == pawn.thingIDNumber && p.template == inherited.Template))
                {
                    continue;
                }
                string text = "Minds_CustomEventUpbringing".Translate(pawn.LabelShort, precept.def.LabelCap, pawn.Ideo.name).Resolve();
                var grave = new GraveEvent { Kind = "upbringing", Tick = now, Text = text, Facts = new EventFacts { Kind = "upbringing" } };
                grave.Participants.Add(pawn);
                society.events.Add(new GraveRecord { tick = now, home = map.uniqueID, kind = grave.Kind, text = text, outcome = "upbringing" });
                string outcome = Experience.Offer(map, society, contract, contract.Templates[inherited.Template], Proposal.Upbringing, new Dictionary<string, float>(inherited.Params),
                    grave, pawn, Experience.StrongestAxis(contract.Templates[inherited.Template], Values.Of(pawn), ValuesConfig.Current?.Axes ?? System.Array.Empty<string>(), 1f),
                    now, out Proposal proposal);
                society.events[society.events.Count - 1].proposal = proposal?.id ?? -1;
                society.events[society.events.Count - 1].outcome = outcome;
            }
        }
    }

    internal static IEnumerable<(string text, string source)> Lines(Pawn pawn)
    {
        CustomsContract contract = CustomsContract.Current;
        Society society = pawn?.Faction == null ? null : CustomsComponent.SocietyOf(pawn.Faction, false);
        if (contract == null)
        {
            yield break;
        }
        float bind = contract.Teaching["bind_hold"];
        foreach (Custom custom in society?.Active ?? Enumerable.Empty<Custom>())
        {
            Holding holding = society.HoldingOf(pawn.thingIDNumber, custom.id);
            float hold = holding?.hold ?? 0f;
            string firmness = (hold >= 0.85f ? "Minds_CustomHoldFirm" : hold >= bind ? "Minds_CustomHoldHolds" : hold > 0f ? "Minds_CustomHoldLearning" : "Minds_CustomHoldNot").Translate().Resolve();
            string text = "Minds_TabCustomLine".Translate(CustomsText.Name(custom.template, custom.parameters).CapitalizeFirst(), firmness, hold.ToString("0.00"), custom.strength.ToString("0.00")).Resolve();
            string stance = holding?.stance ?? Newcomer;
            if (!(holding?.teacherName).NullOrEmpty())
            {
                string teacher = TeacherLabel(pawn, holding.teacher, holding.teacherName);
                stance = holding.learnedAt < 0 ? "Minds_CustomTeacher".Translate(teacher).Resolve()
                    : "Minds_CustomTeacherDated".Translate(teacher, Chronicle.When(holding.learnedAt)).Resolve();
            }
            string source = stance + (holding?.overruled == true ? ", " + "Minds_CustomOverruledShort".Translate().Resolve() : "") + "; " + CustomsText.Why(custom);
            yield return (text, source);
        }
        foreach (CustomsGate.HeldCustom inherited in contract.Templates.Values.Select(t => t.Point).Distinct().SelectMany(point => CustomsGate.Held(pawn, point)).Where(h => h.Precept != null))
        {
            yield return ("Minds_TabCustomRaised".Translate(inherited.Label.CapitalizeFirst(), inherited.Strength.ToString("0.00")).Resolve(), inherited.PreceptLabel);
        }
    }

    internal static (List<(string text, string note)> rows, int more) PastHandoffs(Pawn pawn)
    {
        Society society = CustomsComponent.SocietyOf(pawn.Faction, false);
        var rows = new List<(string, string)>();
        if (society == null)
        {
            return (rows, 0);
        }
        int id = pawn.thingIDNumber;
        var history = society.customs
            .SelectMany(custom => (custom.teachings ?? Enumerable.Empty<CustomTeaching>()).Select(handoff => (custom, handoff)))
            .Where(item => item.handoff.teacher == id || item.handoff.learner == id && !ShownInHolding(item.custom, item.handoff, society, id))
            .OrderByDescending(item => item.handoff.tick).ThenBy(item => item.custom.id).ToList();
        var notedLapses = new HashSet<int>();
        foreach (var (custom, handoff) in history.Take(ShownHandoffs))
        {
            bool taught = handoff.teacher == id;
            string person = taught ? handoff.learnerName : handoff.teacherName;
            if (person.NullOrEmpty())
            {
                person = "Minds_CustomsUnknownPerson".Translate().Resolve();
            }
            if (!taught)
            {
                person = TeacherLabel(pawn, handoff.teacher, person);
            }
            string key = "Minds_CustomHistoryTopic_" + custom.template;
            string topic = key.TryTranslate(out TaggedString label) ? label.Resolve() : CustomsText.Name(custom.template, custom.parameters);
            string text = (taught ? "Minds_TabCustomTaught" : "Minds_TabCustomLearned").Translate(topic, person).Resolve();
            if (handoff.tick >= 0)
            {
                text = "Minds_CustomsDated".Translate(Chronicle.When(handoff.tick), text).Resolve();
            }
            string note = null;
            if (!custom.Active && notedLapses.Add(custom.id))
            {
                note = custom.ended >= 0 ? "Minds_TabCustomHistoryLapsed".Translate(Chronicle.When(custom.ended)).Resolve()
                    : "Minds_TabCustomHistoryLapsedUndated".Translate().Resolve();
            }
            rows.Add((text, note));
        }
        return (rows, System.Math.Max(0, history.Count - ShownHandoffs));
    }

    private static bool ShownInHolding(Custom custom, CustomTeaching handoff, Society society, int pawn)
    {
        Holding holding = custom.Active ? society.HoldingOf(pawn, custom.id) : null;
        return holding != null && !holding.teacherName.NullOrEmpty() && holding.teacher == handoff.teacher && holding.learnedAt == handoff.tick;
    }

    private static string TeacherLabel(Pawn pawn, int teacher, string name)
    {
        return pawn.relations?.DirectRelations.Any(r => r.def == PawnRelationDefOf.Parent && r.otherPawn?.thingIDNumber == teacher) == true
            ? "Minds_TabCustomTeacherParent".Translate(name).Resolve() : name;
    }
}
