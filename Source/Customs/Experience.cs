using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using WaylithMinds.Colony;
using WaylithMinds.Narrative;

namespace WaylithMinds.Customs;

internal sealed class GraveEvent
{
    internal string Kind;
    internal int Tick;
    internal string Text;
    internal Pawn Victim;
    internal Pawn Cause;
    internal int VictimId = -1;
    internal int CauseId = -1;
    internal HashSet<Pawn> Participants = new();
    internal EventFacts Facts;
}

internal sealed class Touched
{
    internal Pawn Pawn;
    internal float Score;
    internal string Memory;
    internal string Value;
}

internal static class Experience
{
    private const string Animal = "animal_";

    internal static void RescueTended(CustomsComponent component, CustomsContract contract, RescueCareRecord rescue, Pawn doctor, Pawn patient, int now)
    {
        Map map = patient.Map;
        Pawn rescuer = map.mapPawns.FreeColonists.FirstOrDefault(p => p.thingIDNumber == rescue.rescuer && !p.Dead);
        string text = rescue.rescuer == doctor.thingIDNumber
            ? "Minds_CustomEventRescueTendedSamePawn".Translate(patient.LabelShort, rescue.rescuerName).Resolve()
            : "Minds_CustomEventRescueTended".Translate(patient.LabelShort, rescue.rescuerName, doctor.LabelShort).Resolve();
        var grave = new GraveEvent
        {
            Kind = RescueCare.TendedEvent, Tick = now, Victim = patient, VictimId = rescue.patient, Cause = rescuer, CauseId = rescue.rescuer,
            Text = text,
            Facts = new EventFacts { Kind = RescueCare.TendedEvent, Untreated = 1 },
        };
        grave.Participants.Add(patient);
        grave.Participants.Add(doctor);
        if (rescuer != null)
        {
            grave.Participants.Add(rescuer);
        }
        Hear(component, map, CustomsComponent.Player, contract, grave, now);
    }

    internal static void Scan(CustomsComponent component, Map map, Society society, CustomsContract contract, int now)
    {
        Dictionary<string, float> x = contract.Experience;
        foreach (Telemetry.DeathRecord death in Telemetry.ColonistDeaths)
        {
            if (component.seenDeaths.Contains(death.Id))
            {
                continue;
            }
            Pawn victim = PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead.FirstOrDefault(p => p.thingIDNumber == death.Id);
            Map where = victim?.Corpse?.MapHeld ?? victim?.MapHeld;
            if (victim == null || !victim.Dead || victim.Faction != Faction.OfPlayer || where != null && where != map)
            {
                continue;
            }
            component.seenDeaths.Add(death.Id);
            GraveEvent grave = FromDeath(component, map, death, victim, x, now);
            if (grave != null)
            {
                Hear(component, map, society, contract, grave, now, knownHome: where != null);
            }
        }
        foreach (HuntRecord hunt in component.hunts)
        {
            if (hunt.end < 0 || !hunt.harmed || hunt.heard || hunt.home >= 0 && hunt.home != map.uniqueID)
            {
                continue;
            }
            Pawn hunter = map.mapPawns.FreeColonists.FirstOrDefault(p => p.thingIDNumber == hunt.hunter);
            if (hunter == null || hunter.Dead)
            {
                continue;
            }
            hunt.home = map.uniqueID;
            hunt.heard = true;
            var grave = new GraveEvent
            {
                Kind = "hunt_downed", Tick = hunt.end, Victim = hunter, VictimId = hunter.thingIDNumber, CauseId = hunt.prey,
                Text = "Minds_CustomEventHuntDowned".Translate(hunter.LabelShort, hunt.preyDef ?? "Minds_CustomAnAnimal".Translate().Resolve()).Resolve(),
                Facts = new EventFacts { Kind = "hunt_downed", PreyPower = hunt.power, HunterReach = hunt.range, Party = hunt.party },
            };
            grave.Participants.Add(hunter);
            Hear(component, map, society, contract, grave, now);
        }
        ColonyMindComponent local = ColonyMindComponent.For(map);
        Hunger(component, local, map, society, contract, x, now);
        Fire(component, map, society, contract, x, now);
        Costly(local, map, society, contract, x, now);
    }

    private static void Costly(ColonyMindComponent local, Map map, Society society, CustomsContract contract, Dictionary<string, float> x, int now)
    {
        int window = (int)(x["cost_window_hours"] * GenDate.TicksPerHour);
        if (local == null || local.customHuntCostAt < 0 || now - local.customHuntCostAt > window || now < local.customHuntCostAt)
        {
            return;
        }
        GraveRecord hunger = society.events.LastOrDefault(e => e.home == map.uniqueID && (e.kind is "hunger" or "starvation") && now - e.tick <= window && now >= e.tick);
        Custom costly = society.customs.FirstOrDefault(c => c.id == local.customHuntCost && c.Active && c.costs > 0);
        if (hunger != null && costly != null)
        {
            var grave = new GraveEvent { Kind = hunger.kind, Tick = hunger.tick, Text = hunger.text, Facts = new EventFacts { Kind = hunger.kind } };
            grave.Participants.UnionWith(ColonyNeeds.ColonistsOf(map).Where(p => p.needs?.food?.Starving == true));
            Loosen(map, society, contract, costly, grave, now);
        }
    }

    internal static HuntRecord LinkedHunt(List<HuntRecord> records, int victim, int instigator, int tick, int window)
    {
        return instigator < 0 ? null : records.LastOrDefault(h => h.prey == instigator && h.tick <= tick
            && h.tick >= tick - window && h.outcome != "stopped" && (h.hunter == victim || h.escorts.Contains(victim)));
    }

    private static GraveEvent FromDeath(CustomsComponent component, Map map, Telemetry.DeathRecord death, Pawn victim, Dictionary<string, float> x, int now)
    {
        int window = (int)(x["hunt_window_hours"] * GenDate.TicksPerHour);
        Pawn cause = death.Instigator < 0 ? null : PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead.FirstOrDefault(p => p.thingIDNumber == death.Instigator)
            ?? map.listerThings.ThingsInGroup(ThingRequestGroup.Corpse).OfType<Corpse>().Select(c => c.InnerPawn).FirstOrDefault(p => p?.thingIDNumber == death.Instigator);
        ThingDef wounder = cause?.def ?? victim.health?.hediffSet?.hediffs.OfType<Hediff_Injury>().Select(h => h.sourceDef).LastOrDefault(d => d?.race?.Animal == true);
        string causeLabel = cause?.LabelShort ?? wounder?.label ?? "Minds_CustomAnAnimal".Translate().Resolve();
        IntVec3 anchor = BuildPlanner.Anchor(map);
        float distance = death.Pos.IsValid && anchor.IsValid ? death.Pos.DistanceTo(anchor) : 0f;
        var grave = new GraveEvent { Tick = death.Tick, Victim = victim, VictimId = death.Id, Cause = cause, CauseId = death.Instigator };
        string killer = death.Killer ?? "";
        HuntRecord hunt = killer.StartsWith(Animal) ? LinkedHunt(component.hunts, death.Id, death.Instigator, death.Tick, window) : null;
        if (hunt != null)
        {
            grave.Kind = "hunt_death";
            grave.Facts = new EventFacts { PreyPower = hunt.power, HunterReach = hunt.range, Party = hunt.party };
            grave.Text = "Minds_CustomEventHuntDeath".Translate(victim.LabelShort, cause?.LabelShort ?? hunt.preyDef ?? causeLabel).Resolve();
            hunt.heard = true;
            foreach (Pawn p in ColonyNeeds.ColonistsOf(map).Where(p => p.thingIDNumber == hunt.hunter || hunt.escorts.Contains(p.thingIDNumber)))
            {
                grave.Participants.Add(p);
            }
        }
        else if (killer is "animal_predator" or "animal_manhunter" or "animal_revenge")
        {
            grave.Kind = killer == "animal_predator" ? "predator_death" : "manhunter_death";
            grave.Facts = new EventFacts { Distance = distance };
            grave.Text = "Minds_CustomEventAnimalDeath".Translate(victim.LabelShort, causeLabel, (int)distance).Resolve();
        }
        else if (killer == "raider")
        {
            int hour = GenLocalDate.HourOfDay(map);
            bool night = x["night_from"] > x["night_to"] ? hour >= x["night_from"] || hour < x["night_to"] : hour >= x["night_from"] && hour < x["night_to"];
            int deaths = Telemetry.ColonistDeaths.Count(d => d.Killer == "raider" && d.Tick >= death.Tick - GenDate.TicksPerDay && d.Tick <= now);
            grave.Kind = night ? "night_raid_death" : "raid_death";
            grave.Facts = new EventFacts { Distance = distance, Deaths = deaths };
            grave.Text = "Minds_CustomEventRaidDeath".Translate(victim.LabelShort, (int)distance).Resolve();
        }
        else if (killer == "starvation")
        {
            grave.Kind = "starvation";
            int since = (victim.Corpse?.MapHeld ?? victim.MapHeld) == map ? ColonyMindComponent.For(map)?.customHungerSince ?? -1 : -1;
            int hungry = since >= 0 && since <= now ? now - since : 0;
            grave.Facts = new EventFacts { HungryDays = Math.Max(1f, hungry / (float)GenDate.TicksPerDay) };
            grave.Text = "Minds_CustomEventStarved".Translate(victim.LabelShort).Resolve();
        }
        else if (death.Cause == "Hypothermia")
        {
            grave.Kind = "freezing";
            grave.Facts = new EventFacts();
            grave.Text = "Minds_CustomEventFroze".Translate(victim.LabelShort).Resolve();
        }
        else if (death.Cause == "BloodLoss")
        {
            grave.Kind = "bleed_out";
            int untreated = ColonyMindComponent.For(map)?.View(now)?.Inputs.Untreated ?? 0;
            grave.Facts = new EventFacts { Untreated = Math.Max(1, untreated) };
            grave.Text = "Minds_CustomEventBledOut".Translate(victim.LabelShort).Resolve();
        }
        else
        {
            return null;
        }
        grave.Facts.Kind = grave.Kind;
        return grave;
    }

    private static void Hunger(CustomsComponent component, ColonyMindComponent local, Map map, Society society, CustomsContract contract, Dictionary<string, float> x, int now)
    {
        if (local == null)
        {
            return;
        }
        List<Pawn> starving = ColonyNeeds.ColonistsOf(map).Where(p => p.needs?.food?.Starving == true).ToList();
        if (starving.Count == 0)
        {
            local.customHungerSince = -1;
            local.customHungerHeard = false;
            return;
        }
        if (local.customHungerSince < 0 || local.customHungerSince > now)
        {
            local.customHungerSince = now;
            local.customHungerHeard = false;
        }
        int elapsed = now - local.customHungerSince;
        if (local.customHungerHeard || elapsed < x["hunger_hours"] * GenDate.TicksPerHour)
        {
            return;
        }
        var grave = new GraveEvent
        {
            Kind = "hunger", Tick = now, Text = "Minds_CustomEventHunger".Translate(starving.Count, elapsed / GenDate.TicksPerHour).Resolve(),
            Facts = new EventFacts { Kind = "hunger", HungryDays = elapsed / (float)GenDate.TicksPerDay },
        };
        grave.Participants.UnionWith(starving);
        local.customHungerHeard = true;
        Hear(component, map, society, contract, grave, now);
    }

    private static void Fire(CustomsComponent component, Map map, Society society, CustomsContract contract, Dictionary<string, float> x, int now)
    {
        Area home = map.areaManager?.Home;
        if (home == null)
        {
            return;
        }
        List<Thing> fires = map.listerThings.ThingsOfDef(ThingDefOf.Fire).Where(f => home[f.Position]).ToList();
        int cooldown = (int)(x["cooldown_days"] * GenDate.TicksPerDay);
        if (fires.Count < x["fire_cells"] || society.events.Any(e => e.kind == "fire" && now - e.tick < cooldown && now >= e.tick))
        {
            return;
        }
        var grave = new GraveEvent
        {
            Kind = "fire", Tick = now, Text = "Minds_CustomEventFire".Translate(fires.Count).Resolve(),
            Facts = new EventFacts { Kind = "fire", Deaths = 1 },
        };
        grave.Participants.UnionWith(ColonyNeeds.ColonistsOf(map).Where(p => fires.Any(f => f.Position.InHorDistOf(p.Position, 12f))));
        Hear(component, map, society, contract, grave, now);
    }

    internal static void Hear(CustomsComponent component, Map map, Society society, CustomsContract contract, GraveEvent grave, int now, bool knownHome = true)
    {
        grave.Text = grave.Text.StripTags();
        var record = new GraveRecord { tick = grave.Tick, home = knownHome ? map.uniqueID : -1, kind = grave.Kind, text = grave.Text, victim = grave.VictimId, cause = grave.CauseId };
        society.events.Add(record);
        if (society.events.Count > contract.KeptEvents)
        {
            society.events.RemoveRange(0, society.events.Count - contract.KeptEvents);
        }
        Chronicle.Add(CustomsText.ChronicleKind, -1, null, "Minds_CustomEventChronicle".Translate(grave.Text).Resolve(), null);
        if (!contract.Events.TryGetValue(grave.Kind, out (string Template, float Weight) bound))
        {
            record.outcome = "no_template";
            return;
        }
        CustomTemplate template = contract.Templates[bound.Template];
        Dictionary<string, float> parameters = CustomRules.Derive(template, grave.Facts, contract.Experience);
        Custom held = society.Holding(template.Id);
        string kind = Proposal.Adopt;
        if (held != null)
        {
            if (grave.Kind == RescueCare.TendedEvent || !CustomRules.Tightens(template, held.parameters, parameters))
            {
                record.outcome = "already_held";
                return;
            }
            kind = Proposal.Tighten;
            parameters = CustomRules.Stricter(template, held.parameters, parameters);
        }
        record.outcome = Propose(map, society, contract, template, kind, parameters, held, grave, bound.Weight, 1f, now, out Proposal proposal);
        record.proposal = proposal?.id ?? -1;
    }

    private static void Loosen(Map map, Society society, CustomsContract contract, Custom custom, GraveEvent grave, int now)
    {
        CustomTemplate template = contract.Templates[custom.template];
        Dictionary<string, float> loosened = CustomRules.Loosened(template, custom.parameters);
        string kind = template.Void(loosened) || template.Same(loosened, custom.parameters) ? Proposal.Drop : Proposal.Loosen;
        Propose(map, society, contract, template, kind, loosened, custom, grave, contract.Moot["loosen_cost_weight"], -1f, now, out _);
    }

    internal static string Propose(Map map, Society society, CustomsContract contract, CustomTemplate template, string kind, Dictionary<string, float> parameters, Custom target,
        GraveEvent grave, float weight, float side, int now, out Proposal proposal)
    {
        proposal = null;
        bool failedUnder = kind == Proposal.Tighten && target != null && grave.Tick >= target.adopted;
        string blocked = Blocked(society, contract, template, side, now, failedUnder);
        if (blocked != null)
        {
            return blocked;
        }
        Touched best = Proposer(map, contract, template, grave, weight, side, now);
        if (best == null)
        {
            return "untouched";
        }
        return Create(society, contract, template, kind, parameters, target, grave, best.Pawn, best.Memory, best.Value, side, now, out proposal);
    }

    internal static string Offer(Map map, Society society, CustomsContract contract, CustomTemplate template, string kind, Dictionary<string, float> parameters, GraveEvent grave,
        Pawn proposer, string value, int now, out Proposal proposal)
    {
        proposal = null;
        if (!Teaching.CanLearn(proposer))
        {
            return "ineligible_proposer";
        }
        return Blocked(society, contract, template, 1f, now) ?? Create(society, contract, template, kind, parameters, null, grave, proposer, null, value, 1f, now, out proposal);
    }

    private static string Blocked(Society society, CustomsContract contract, CustomTemplate template, float side, int now, bool failedUnder = false)
    {
        if (society.proposals.Any(p => p.Open && p.template == template.Id))
        {
            return "proposal_open";
        }
        if (failedUnder)
        {
            return null;
        }
        string key = template.Id + ":" + (side > 0f ? "up" : "down");
        return society.lastProposed.TryGetValue(key, out int last) && now - last < contract.Experience["cooldown_days"] * GenDate.TicksPerDay && now >= last ? "cooldown" : null;
    }

    private static string Create(Society society, CustomsContract contract, CustomTemplate template, string kind, Dictionary<string, float> parameters, Custom target,
        GraveEvent grave, Pawn proposer, string memory, string value, float side, int now, out Proposal proposal)
    {
        proposal = new Proposal
        {
            id = society.nextProposal++, kind = kind, template = template.Id, parameters = parameters, custom = target?.id ?? -1,
            origin = grave.Kind, originText = grave.Text, originTick = grave.Tick, proposer = proposer.thingIDNumber, proposerName = proposer.LabelShort,
            reason = CustomsText.ProposalReason(grave.Text, memory, value), tick = now, home = proposer.MapHeld?.uniqueID ?? -1,
        };
        society.proposals.Add(proposal);
        society.lastProposed[template.Id + ":" + (side > 0f ? "up" : "down")] = now;
        if (society.proposals.Count > contract.KeptProposals && society.proposals.Any(p => !p.Open))
        {
            society.proposals.Remove(society.proposals.First(p => !p.Open));
        }
        string phrase = CustomsText.ProposalPhrase(proposal, target);
        CustomsHandlers.Decide(proposer, phrase, proposal.reason);
        Chronicle.Add(CustomsText.ChronicleKind, proposer, phrase.CapitalizeFirst() + ".", proposal.reason);
        NarrativeComponent.Remember(proposer, CustomsText.MemoryKind, phrase.CapitalizeFirst() + ".", (int)contract.Breach["memory_importance"], grave.Victim ?? grave.Cause);
        return "proposed";
    }

    internal static Touched Proposer(Map map, CustomsContract contract, CustomTemplate template, GraveEvent grave, float weight, float side, int now)
    {
        Dictionary<string, float> x = contract.Experience;
        NarrativeComponent narrative = NarrativeComponent.Instance;
        int since = grave.Tick - (int)(x["hunt_window_hours"] * GenDate.TicksPerHour);
        string[] axes = ValuesConfig.Current?.Axes ?? Array.Empty<string>();
        Touched best = null;
        foreach (Pawn pawn in ColonyNeeds.ColonistsOf(map).Where(Teaching.CanLearn).Where(Colony.Authority.Able).OrderBy(p => p.thingIDNumber))
        {
            if (grave.Kind == RescueCare.TendedEvent && !grave.Participants.Contains(pawn))
            {
                continue;
            }
            PawnMind mind = narrative?.MindOf(pawn, false);
            float touch = 0f;
            MindMemory strongest = null;
            foreach (MindMemory memory in mind?.memories ?? new List<MindMemory>())
            {
                if (memory.tick < since || !contract.TouchKinds.TryGetValue(memory.kind ?? "", out float kindWeight))
                {
                    continue;
                }
                bool tied = grave.VictimId < 0 && grave.CauseId < 0 || memory.other >= 0 && (memory.other == grave.VictimId || memory.other == grave.CauseId);
                if (!tied)
                {
                    continue;
                }
                touch += kindWeight * memory.importance / x["touch_scale"];
                if (strongest == null || memory.importance > strongest.importance)
                {
                    strongest = memory;
                }
            }
            if (grave.Victim != null && grave.Victim != pawn && grave.Victim.relations?.RelatedPawns.Contains(pawn) == true)
            {
                touch += x["touch_kin"];
            }
            if (grave.Victim != null && pawn.needs?.mood?.thoughts?.memories?.Memories.Any(m => m.def == ThoughtDefOf.KnowColonistDied && m.otherPawn == grave.Victim) == true)
            {
                touch += x["touch_known_death"];
            }
            if (grave.Participants.Contains(pawn))
            {
                touch += x["touch_participant"];
            }
            float[] values = Values.Of(pawn);
            float alignment = side * contract.Alignment(template, values);
            float score = touch * weight * Math.Max(0f, 1f + alignment);
            if (score < x["propose_above"] || best != null && score <= best.Score)
            {
                continue;
            }
            string axis = StrongestAxis(template, values, axes, side);
            best = new Touched { Pawn = pawn, Score = score, Memory = strongest?.text, Value = axis };
        }
        return best;
    }

    internal static string StrongestAxis(CustomTemplate template, float[] values, string[] axes, float side)
    {
        string axis = null;
        float top = 0f;
        foreach ((string name, float w) in template.Values)
        {
            int a = Array.IndexOf(axes, name);
            float pull = a >= 0 && values != null && a < values.Length ? side * w * values[a] : 0f;
            if (pull > top)
            {
                top = pull;
                axis = name;
            }
        }
        return axis == null ? null : Values.Label(axis);
    }
}
