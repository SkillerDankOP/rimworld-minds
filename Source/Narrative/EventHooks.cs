using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;
using WaylithMinds.Customs;
using WaylithMinds.Minds;

namespace WaylithMinds.Narrative;

internal static class EventHooks
{
    internal const float DeathRadius = 30f;
    internal const int RepeatTicks = GenDate.TicksPerHour;
    internal const int MaxLetterChars = 160;
    internal const int HarvestMergeTicks = 6 * GenDate.TicksPerHour;
    internal const int HarvestPerImportance = 40;
    internal const int ConfrontFightTicks = 2 * GenDate.TicksPerHour;
    internal const string SocialKind = "social";
    internal const string PreceptKind = "precept";
    internal const string PreceptWitnessKind = "precept_witness";
    internal const string PreceptExperienceKind = "precept_experience";
    internal const string TendedKind = "tended";
    internal const string WoundedKind = "wounded";

    private static readonly Dictionary<string, (string mine, string theirs)> TaleTexts = new()
    {
        [nameof(TaleDefOf.Recruited)] = ("I recruited {other}.", "{other} recruited me."),
        [nameof(TaleDefOf.Marriage)] = ("I married {other}.", "I married {other}."),
        [nameof(TaleDefOf.GaveBirth)] = ("I gave birth to {other}.", "{other} gave birth to me."),
        [nameof(TaleDefOf.TradedWith)] = ("I traded with {other}.", "I traded with {other}."),
    };

    private static int incidentDepth;

    internal static void Fail(string hook, int key, Exception e)
    {
        Log.ErrorOnce($"{MindsMod.Tag} narrative {hook} hook failed: {e}", key);
    }

    internal static void Tale(TaleDef def, object[] args)
    {
        if (def == null || args == null || NarrativeComponent.Instance == null)
        {
            return;
        }
        List<Pawn> pawns = args.Select(arg => arg is DamageInfo dinfo ? dinfo.Instigator as Pawn : arg as Pawn).Where(p => p != null).Distinct().ToList();
        string things = string.Join(", ", args.OfType<Def>().Where(d => d is not ThingDef { race: not null }).Select(d => d.label).Where(l => !l.NullOrEmpty()));
        int importance = TaleImportance(def);
        int since = Find.TickManager.TicksGame - RepeatTicks;
        if (def == TaleDefOf.SocialFight)
        {
            NarrativeComponent.Count("social_fight");
            if (pawns.Any(p => pawns.Any(o => o != p && Confronted(p, o))))
            {
                NarrativeComponent.Count("social_fight:confront");
            }
        }
        for (int i = 0; i < pawns.Count; i++)
        {
            string text = TaleText(def, pawns, i, things);
            if (NarrativeComponent.Instance.MindOf(pawns[i].thingIDNumber)?.Repeats("tale", text, since) != true)
            {
                NarrativeComponent.Remember(pawns[i], "tale", text, importance, pawns.FirstOrDefault(p => p != pawns[i]));
            }
        }
    }

    private static int TaleImportance(TaleDef def)
    {
        if (def.baseInterest > 0f)
        {
            return Mathf.Clamp(Mathf.RoundToInt(2f + 2f * (float)Math.Log2(1f + def.baseInterest)), 2, 10);
        }
        return def.type == TaleType.Volatile ? 2 : 6;
    }

    private static string TaleText(TaleDef def, List<Pawn> pawns, int me, string things)
    {
        if (pawns.Count == 2 && TaleTexts.TryGetValue(def.defName, out (string mine, string theirs) table))
        {
            return (me == 0 ? table.mine : table.theirs).Replace("{other}", Who(pawns[me], pawns[1 - me]));
        }
        var text = new StringBuilder(def.LabelCap);
        string mine = Symbol(def, me);
        string theirs = pawns.Count == 2 ? Symbol(def, 1 - me) : null;
        if (mine != null && theirs != null)
        {
            text.Append($": I was the {mine}, {Who(pawns[me], pawns[1 - me])} the {theirs}");
        }
        else if (pawns.Count > 1)
        {
            text.Append($", with {string.Join(", ", pawns.Where((p, j) => j != me).Select(p => Who(pawns[me], p)))}");
        }
        if (!things.NullOrEmpty())
        {
            text.Append($" ({things})");
        }
        return text.Append('.').ToString();
    }

    private static string Symbol(TaleDef def, int index)
    {
        string symbol = index switch
        {
            0 => def.firstPawnSymbol,
            1 => def.secondPawnSymbol,
            _ => null,
        };
        return symbol?.ToLowerInvariant();
    }

    private static bool Confronted(Pawn pawn, Pawn other)
    {
        WhimScheduler state = NarrativeComponent.Instance.MindOf(pawn.thingIDNumber)?.whims;
        return state != null && state.lastKind == "confront" && state.lastTarget == other.thingIDNumber && Find.TickManager.TicksGame - state.lastTick <= ConfrontFightTicks;
    }

    internal static void Interaction(Pawn initiator, Pawn recipient, InteractionDef intDef, string whim)
    {
        if (initiator == null || recipient == null || intDef == null || NarrativeComponent.Instance == null)
        {
            return;
        }
        if (whim != null)
        {
            NarrativeComponent.Count($"whim_interaction:{whim}:{intDef.defName}");
        }
        NarrativeConfig config = NarrativeConfig.Current;
        int importance = config.Social.TryGetValue(intDef.defName, out int value) ? value : config.SocialDefault;
        var entry = Find.PlayLog.AllEntries.FirstOrDefault() as PlayLogEntry_Interaction;
        if (entry != null && !(entry.Concerns(initiator) && entry.Concerns(recipient)))
        {
            entry = null;
        }
        string told = null;
        string heard = null;
        foreach ((Pawn me, Pawn other) in new[] { (initiator, recipient), (recipient, initiator) })
        {
            if (me.RaceProps.Humanlike)
            {
                string text = entry?.ToGameStringFromPOV(me).StripTags() ?? $"{intDef.LabelCap} with {Who(me, other)}.";
                NarrativeComponent.Remember(me, SocialKind, text, importance, other);
                if (me == initiator)
                {
                    told = text;
                }
                else
                {
                    heard = text;
                }
            }
        }
        if (heard != null)
        {
            Beliefs.Interaction(initiator, recipient, intDef, heard);
            Society.Regard.Interaction(initiator, recipient, intDef, heard);
        }
        Conversations.Notice(initiator, recipient, intDef, whim, told);
    }

    internal static void Damage(Pawn victim, Pawn instigator, float drop)
    {
        if (drop <= 0f || victim == null || NarrativeComponent.Instance == null)
        {
            return;
        }
        if (instigator == victim)
        {
            instigator = null;
        }
        if (victim.RaceProps.Humanlike)
        {
            Hurt(victim, instigator, "wounded", drop, amount => instigator != null
                ? $"{Who(victim, instigator).CapitalizeFirst()} hurt me{Weapon(instigator)}; I lost {amount.ToStringPercent()} of my health."
                : $"I got hurt and lost {amount.ToStringPercent()} of my health.",
                amount => Mathf.Clamp(Mathf.RoundToInt(2f + amount * 14f), 2, 9));
        }
        if (instigator != null && instigator.RaceProps.Humanlike)
        {
            Hurt(instigator, victim, "attacked", drop, amount => $"I hurt {Who(instigator, victim)}{Weapon(instigator)}; they lost {amount.ToStringPercent()} of their health.",
                amount => Mathf.Clamp(Mathf.RoundToInt(1f + amount * 10f), 1, 7));
        }
    }

    private static void Hurt(Pawn me, Pawn other, string kind, float drop, Func<float, string> text, Func<float, int> importance)
    {
        NarrativeComponent component = NarrativeComponent.Instance;
        if (me.Dead)
        {
            return;
        }
        PawnMind mind = component.MindOf(me, true);
        int now = Find.TickManager.TicksGame;
        MindMemory memory = mind.Recent(kind, other?.thingIDNumber ?? -1, now - RepeatTicks);
        float amount = (memory?.amount ?? 0f) + drop;
        if (memory != null)
        {
            memory.text = text(amount);
            memory.importance = importance(amount);
            memory.amount = amount;
            return;
        }
        MindMemory added = NarrativeComponent.Remember(me, kind, text(amount), importance(amount), other);
        if (added != null)
        {
            added.amount = amount;
        }
    }

    internal static void Death(Pawn dead, Map map, IntVec3 pos, DamageInfo? dinfo)
    {
        if (dead == null || !dead.Dead || NarrativeComponent.Instance == null)
        {
            return;
        }
        Pawn killer = dinfo?.Instigator as Pawn;
        Society.SocietyComponent.Instance?.Fallen(dead, killer);
        int importance = NarrativeConfig.Current.Death;
        var told = new HashSet<Pawn> { dead };
        if (dead.RaceProps.Humanlike && map != null && dead.Faction != null && pos.IsValid)
        {
            foreach (Pawn other in map.mapPawns.AllPawnsSpawned.ToList())
            {
                if (other.Faction == dead.Faction && other.RaceProps.Humanlike && !other.Dead && other.Position.InHorDistOf(pos, DeathRadius) && told.Add(other))
                {
                    NarrativeComponent.Remember(other, "death", $"{Who(other, dead).CapitalizeFirst()} died{KilledBy(other, killer, dead)}.", importance, dead, Doer(other, killer, dead));
                }
            }
        }
        foreach (Pawn other in dead.relations?.RelatedPawns.ToList() ?? new List<Pawn>())
        {
            if (other.RaceProps.Humanlike && !other.Dead && (other.Spawned || other.IsColonist) && told.Add(other))
            {
                string relation = other.GetMostImportantRelation(dead)?.GetGenderSpecificLabel(dead) ?? "acquaintance";
                NarrativeComponent.Remember(other, "death", $"My {relation} {dead.LabelShort} died{KilledBy(other, killer, dead)}.", importance, dead, Doer(other, killer, dead));
            }
        }
    }

    private static Pawn Doer(Pawn me, Pawn killer, Pawn dead) => killer == null || killer == dead || killer == me ? null : killer;

    internal static void Felt(Pawn doer, Pawn pawn, string kind, Society.FeltMemory felt)
    {
        NarrativeComponent component = NarrativeComponent.Instance;
        if (component == null || felt == null || doer == null || pawn == null || doer == pawn || !pawn.RaceProps.Humanlike || pawn.Dead)
        {
            return;
        }
        int now = Find.TickManager.TicksGame;
        if (component.MindOf(pawn.thingIDNumber)?.Recent(kind, doer.thingIDNumber, now - felt.MergeTicks) != null)
        {
            return;
        }
        NarrativeComponent.Remember(pawn, kind, felt.Text.Replace("{doer}", Who(pawn, doer)).CapitalizeFirst(), felt.Importance, doer);
    }

    private static string KilledBy(Pawn me, Pawn killer, Pawn dead)
    {
        if (killer == null || killer == dead)
        {
            return "";
        }
        return killer == me ? ", killed by my hand" : $", killed by {Who(me, killer)}";
    }

    internal static void EnterIncident()
    {
        incidentDepth++;
    }

    internal static void LeaveIncident()
    {
        incidentDepth = Math.Max(0, incidentDepth - 1);
    }

    private static bool Announcement(Letter letter)
    {
        return incidentDepth == 0 && letter.lookTargets?.IsValid != true && letter.relatedFaction == null && (letter as ChoiceLetter)?.quest == null;
    }

    internal static void Letter(Letter letter, int delayTicks)
    {
        if (delayTicks > 0 || letter?.def == null || NarrativeComponent.Instance == null || !Find.LetterStack.LettersListForReading.Contains(letter))
        {
            return;
        }
        if (Announcement(letter))
        {
            NarrativeComponent.Count("letter_dropped");
            return;
        }
        NarrativeComponent.Count("letter_kept");
        NarrativeConfig config = NarrativeConfig.Current;
        int importance = config.Letter.TryGetValue(letter.def.defName, out int value) ? value : config.LetterDefault;
        string label = letter.Label.Resolve().StripTags().Trim();
        string body = letter is ChoiceLetter choice ? FirstSentence(choice.Text.Resolve().StripTags()) : null;
        string text = body.NullOrEmpty() ? $"News: {label}." : $"News: {label}. {body}";
        foreach (Pawn colonist in PawnsFinder.AllMaps_FreeColonists.ToList())
        {
            NarrativeComponent.Remember(colonist, "letter", text, importance, null);
        }
    }

    internal static void Harvest(Pawn worker, Thing harvested)
    {
        NarrativeComponent component = NarrativeComponent.Instance;
        if (worker == null || harvested == null || harvested.stackCount <= 0 || component == null || !worker.RaceProps.Humanlike || worker.Dead)
        {
            return;
        }
        string label = harvested.def.label;
        PawnMind mind = component.MindOf(worker, true);
        int now = Find.TickManager.TicksGame;
        MindMemory memory = null;
        for (int i = mind.memories.Count - 1; i >= 0 && mind.memories[i].tick >= now - HarvestMergeTicks; i--)
        {
            MindMemory candidate = mind.memories[i];
            if (candidate.kind == "harvest" && candidate.seq > mind.reflectedSeq && candidate.text.EndsWith($" {label}."))
            {
                memory = candidate;
                break;
            }
        }
        float amount = (memory?.amount ?? 0f) + harvested.stackCount;
        string text = $"I harvested {amount:0} {label}.";
        int importance = Mathf.Clamp(2 + Mathf.RoundToInt(amount / HarvestPerImportance), 2, 5);
        if (memory != null)
        {
            memory.text = text;
            memory.importance = importance;
            memory.amount = amount;
            return;
        }
        MindMemory added = NarrativeComponent.Remember(worker, "harvest", text, importance, null);
        if (added != null)
        {
            added.amount = amount;
        }
    }

    internal static void QuestAccepted(Quest quest, Pawn by)
    {
        if (quest == null || by == null || NarrativeComponent.Instance == null)
        {
            return;
        }
        string name = (quest.name ?? "").StripTags();
        NarrativeConfig config = NarrativeConfig.Current;
        foreach (Pawn colonist in PawnsFinder.AllMaps_FreeColonists.ToList())
        {
            bool mine = colonist == by;
            string text = mine ? $"I accepted the quest {name}." : $"{Who(colonist, by).CapitalizeFirst()} accepted the quest {name} for us.";
            NarrativeComponent.Remember(colonist, "quest", text, mine ? config.QuestAccepter : config.Quest, mine ? null : by);
        }
    }

    internal static void Precept(Pawn pawn, Thought_Memory thought)
    {
        NarrativeComponent component = NarrativeComponent.Instance;
        Precept precept = thought?.sourcePrecept;
        if (component == null || pawn == null || precept?.def == null || pawn.Dead || !pawn.RaceProps.Humanlike || thought.MoodOffset() >= 0f)
        {
            return;
        }
        NarrativeConfig config = NarrativeConfig.Current;
        string tip = $"{precept.def.issue?.LabelCap}: {precept.def.LabelCap}".StripTags();
        string label = thought.LabelCap.StripTags();
        Pawn doer = thought.otherPawn != null && thought.otherPawn != pawn ? thought.otherPawn : null;
        string kind;
        string text;
        int importance;
        if (thought is Thought_MemoryObservation)
        {
            kind = PreceptExperienceKind;
            text = "Minds_PreceptObservation".Translate(label).Resolve();
            importance = config.PreceptWitness;
        }
        else if (doer != null && precept.def.comps?.Any(c => c is PreceptComp_KnowsMemoryThought knows && knows.thought == thought.def && ActionEvent(knows.eventDef)) == true)
        {
            kind = PreceptWitnessKind;
            text = config.PreceptWitnessMemory.Replace("{name}", doer.LabelShort).Replace("{precept}", tip).Replace("{label}", label);
            importance = config.PreceptWitness;
        }
        else if (doer == null && precept.def.comps?.Any(c => c is PreceptComp_SelfTookMemoryThought self && self.thought == thought.def && ActionEvent(self.eventDef)) == true)
        {
            kind = PreceptKind;
            text = config.PreceptMemory.Replace("{precept}", tip).Replace("{label}", label);
            importance = config.Precept;
        }
        else
        {
            kind = PreceptExperienceKind;
            text = "Minds_PreceptExperience".Translate(label, tip).Resolve();
            importance = config.PreceptWitness;
        }
        int now = Find.TickManager.TicksGame;
        if (component.MindOf(pawn.thingIDNumber)?.Repeats(kind, text, now - RepeatTicks) == true)
        {
            return;
        }
        NarrativeComponent.Remember(pawn, kind, text, importance, kind == PreceptWitnessKind ? doer : null);
        string counter = kind == PreceptExperienceKind ? "precept_experience:" : "precept_violation:";
        NarrativeComponent.Count(counter + precept.def.defName);
    }

    private static bool ActionEvent(HistoryEventDef ev) => ev != null && ev.defName is not
        ("ObservedLayingCorpse" or "ObservedLayingRottingCorpse" or "BloodfeederDied" or "InnocentPrisonerDied"
        or "PrisonerDied" or "MinifiedTreeDied" or "TameVeneratedAnimalDied");

    private static string FirstSentence(string text)
    {
        if (text.NullOrEmpty())
        {
            return null;
        }
        text = text.Replace('\n', ' ').Replace('\r', ' ').Trim();
        int end = text.IndexOf(". ", StringComparison.Ordinal);
        if (end >= 0)
        {
            text = text.Substring(0, end + 1);
        }
        return text.Length <= MaxLetterChars ? text : text.Substring(0, MaxLetterChars) + "...";
    }

    private static string Who(Pawn me, Pawn other)
    {
        if (!other.RaceProps.Humanlike)
        {
            return other.LabelIndefinite();
        }
        return other.Faction != null && other.Faction != me.Faction ? $"{other.LabelShort} of {other.Faction.Name}" : other.LabelShort;
    }

    private static string Weapon(Pawn pawn)
    {
        ThingWithComps weapon = pawn.equipment?.Primary;
        return weapon == null ? "" : $" with {weapon.def.label}";
    }
}

[HarmonyPatch(typeof(TaleRecorder), nameof(TaleRecorder.RecordTale))]
internal static class TaleMemoryPatch
{
    private static void Postfix(TaleDef def, object[] args)
    {
        try
        {
            EventHooks.Tale(def, args);
        }
        catch (Exception e)
        {
            EventHooks.Fail("tale", 0x4d1e11, e);
        }
    }
}

[HarmonyPatch(typeof(Pawn_InteractionsTracker), nameof(Pawn_InteractionsTracker.TryInteractWith))]
internal static class InteractionMemoryPatch
{
    private static void Prefix(Pawn ___pawn, out string __state)
    {
        __state = null;
        try
        {
            __state = Whims.ActiveKind(___pawn);
        }
        catch (Exception e)
        {
            EventHooks.Fail("interaction", 0x4d1e12, e);
        }
    }

    private static void Postfix(Pawn ___pawn, Pawn recipient, InteractionDef intDef, bool __result, string __state)
    {
        if (!__result)
        {
            return;
        }
        try
        {
            EventHooks.Interaction(___pawn, recipient, intDef, __state);
        }
        catch (Exception e)
        {
            EventHooks.Fail("interaction", 0x4d1e12, e);
        }
    }
}

[HarmonyPatch(typeof(Pawn_InteractionsTracker), nameof(Pawn_InteractionsTracker.CanInteractNowWith))]
internal static class AvoidInteractionPatch
{
    private static bool Prefix(Pawn ___pawn, Pawn recipient, InteractionDef interactionDef, ref bool __result)
    {
        if (interactionDef != null || recipient == null)
        {
            return true;
        }
        try
        {
            if (Whims.Shuns(___pawn, recipient))
            {
                __result = false;
                return false;
            }
        }
        catch (Exception e)
        {
            EventHooks.Fail("avoid", 0x4d1e16, e);
        }
        return true;
    }
}

[HarmonyPatch(typeof(JobDriver), nameof(JobDriver.Cleanup))]
internal static class EncounterMemoryPatch
{
    internal static string EncounterPhrase(JobDef def)
    {
        string text = def.label.NullOrEmpty() ? def.reportString : def.label;
        if (text.NullOrEmpty())
        {
            return def.defName;
        }
        text = text.Replace("TargetA", "").Replace("TargetB", "").Replace("TargetC", "");
        text = string.Join(" ", text.Split(' ').Where(word => word.Length > 0)).TrimEnd('.').Trim();
        return text.NullOrEmpty() ? def.defName : text;
    }

    internal const int EncounterImportance = 6;
    private static readonly Dictionary<(int, int, JobDef), int> toldByPartner = new();

    static EncounterMemoryPatch() => Colony.GameReset.Register(toldByPartner.Clear);

    private static void Postfix(JobDriver __instance, JobCondition condition)
    {
        if (condition is JobCondition.InterruptForced or JobCondition.InterruptOptional)
        {
            return;
        }
        try
        {
            Job job = __instance.job;
            Pawn actor = __instance.pawn;
            if (actor == null || job == null || !actor.RaceProps.Humanlike || !SocialStyle.EncounterJob(job.def))
            {
                return;
            }
            Pawn partner = job.GetTarget(TargetIndex.A).Pawn ?? job.GetTarget(TargetIndex.B).Pawn;
            string what = EncounterPhrase(job.def);
            if (partner == null || partner == actor || !partner.RaceProps.Humanlike)
            {
                NarrativeComponent.Remember(actor, EventHooks.SocialKind, $"{what} alone.", EncounterImportance, null);
                NarrativeComponent.Count("encounter:" + job.def.defName);
                return;
            }
            int now = Find.TickManager.TicksGame;
            var pair = (Math.Min(actor.thingIDNumber, partner.thingIDNumber), Math.Max(actor.thingIDNumber, partner.thingIDNumber), job.def);
            if (toldByPartner.TryGetValue(pair, out int told) && now - told < GenDate.TicksPerHour)
            {
                return;
            }
            toldByPartner[pair] = now;
            NarrativeComponent.Remember(actor, EventHooks.SocialKind, $"{what} with {partner.LabelShort}.", EncounterImportance, partner);
            NarrativeComponent.Remember(partner, EventHooks.SocialKind, $"{what} with {actor.LabelShort}.", EncounterImportance, actor);
            NarrativeComponent.Count("encounter:" + job.def.defName);
            Beliefs.Encounter(actor, partner);
        }
        catch (Exception e)
        {
            EventHooks.Fail("encounter", 0x4d1e25, e);
        }
    }
}

[HarmonyPatch(typeof(MentalStateHandler), nameof(MentalStateHandler.TryStartMentalState))]
internal static class MentalStateMemoryPatch
{
    private static void Postfix(MentalStateHandler __instance, MentalStateDef stateDef, bool __result, Pawn ___pawn)
    {
        if (!__result || stateDef == null || ___pawn == null || !SocialStyle.StateKnown(stateDef))
        {
            return;
        }
        try
        {
            Pawn pawn = ___pawn;
            NarrativeComponent.Remember(pawn, EventHooks.SocialKind, $"I flew into a {stateDef.LabelCap}.", 5, null);
            NarrativeComponent.Count("mental_state:" + stateDef.defName);
        }
        catch (Exception e)
        {
            EventHooks.Fail("mental state", 0x4d1e26, e);
        }
    }
}

[HarmonyPatch(typeof(Pawn_InteractionsTracker), nameof(Pawn_InteractionsTracker.SocialFightChance))]
internal static class ConfrontFightPatch
{
    private static void Postfix(Pawn initiator, ref float __result)
    {
        if (__result <= 0f || initiator == null)
        {
            return;
        }
        try
        {
            float factor = Whims.FightChanceFactor(initiator) * SocialStyle.FightFactor(initiator);
            if (factor != 1f)
            {
                __result = Mathf.Clamp01(__result * factor);
                NarrativeComponent.Count("confront_fight_rolls");
            }
        }
        catch (Exception e)
        {
            EventHooks.Fail("fight", 0x4d1e17, e);
        }
    }
}

[HarmonyPatch(typeof(IncidentWorker), nameof(IncidentWorker.TryExecute))]
[HarmonyPriority(Priority.First)]
internal static class IncidentScopePatch
{
    private static void Prefix()
    {
        EventHooks.EnterIncident();
    }

    private static void Finalizer()
    {
        EventHooks.LeaveIncident();
    }
}

[HarmonyPatch(typeof(GenGuest), nameof(GenGuest.PrisonerRelease))]
internal static class ReleaseCadencePatch
{
    private static void Postfix(Pawn p)
    {
        try
        {
            NarrativeComponent.Instance?.Track(p);
        }
        catch (Exception e)
        {
            EventHooks.Fail("release", 0x4d1e1a, e);
        }
    }
}

[HarmonyPatch(typeof(QuestManager), nameof(QuestManager.Notify_PlantHarvested))]
internal static class HarvestMemoryPatch
{
    private static void Postfix(Pawn worker, Thing harvested)
    {
        try
        {
            EventHooks.Harvest(worker, harvested);
        }
        catch (Exception e)
        {
            EventHooks.Fail("harvest", 0x4d1e18, e);
        }
    }
}

[HarmonyPatch(typeof(Quest), nameof(Quest.Accept))]
internal static class QuestMemoryPatch
{
    private static void Prefix(Quest __instance, out bool __state)
    {
        __state = __instance.State == QuestState.NotYetAccepted;
    }

    private static void Postfix(Quest __instance, Pawn by, bool __state)
    {
        if (!__state || __instance.State == QuestState.NotYetAccepted)
        {
            return;
        }
        try
        {
            EventHooks.QuestAccepted(__instance, by);
        }
        catch (Exception e)
        {
            EventHooks.Fail("quest", 0x4d1e19, e);
        }
    }
}

[HarmonyPatch(typeof(CombatState), "Record")]
internal static class DamageMemoryPatch
{
    private static void Postfix(Pawn victim, Pawn instigator, float drop)
    {
        try
        {
            EventHooks.Damage(victim, instigator, drop);
        }
        catch (Exception e)
        {
            EventHooks.Fail("damage", 0x4d1e13, e);
        }
    }
}

[HarmonyPatch(typeof(Pawn), nameof(Pawn.Kill))]
internal static class DeathMemoryPatch
{
    private static void Prefix(Pawn __instance, out (bool alive, Map map, IntVec3 pos) __state)
    {
        __state = (!__instance.Dead, __instance.MapHeld, __instance.PositionHeld);
    }

    private static void Postfix(Pawn __instance, DamageInfo? dinfo, (bool alive, Map map, IntVec3 pos) __state)
    {
        if (!__state.alive)
        {
            return;
        }
        try
        {
            EventHooks.Death(__instance, __state.map, __state.pos, dinfo);
        }
        catch (Exception e)
        {
            EventHooks.Fail("death", 0x4d1e14, e);
        }
    }
}

[HarmonyPatch(typeof(MemoryThoughtHandler), nameof(MemoryThoughtHandler.TryGainMemory), typeof(Thought_Memory), typeof(Pawn))]
internal static class PreceptMemoryPatch
{
    private static void Postfix(MemoryThoughtHandler __instance, Thought_Memory newThought)
    {
        try
        {
            if (newThought?.sourcePrecept != null && __instance.Memories.Any(t => ReferenceEquals(t, newThought)))
            {
                EventHooks.Precept(__instance.pawn, newThought);
            }
        }
        catch (Exception e)
        {
            EventHooks.Fail("precept", 0x4d1e1b, e);
        }
    }
}

[HarmonyPatch(typeof(TendUtility), nameof(TendUtility.DoTend))]
internal static class TendMemoryPatch
{
    private static void Prefix(Pawn doctor, Pawn patient, out (float treatments, RescueTend care) __state)
    {
        __state = (patient?.records?.GetValue(RecordDefOf.TimesTendedTo) ?? 0f, null);
        try
        {
            __state.care = RescueCare.BeforeTend(doctor, patient);
        }
        catch (Exception e)
        {
            EventHooks.Fail("tend before treatment", 0x4d1e26, e);
        }
    }

    private static void Postfix(Pawn doctor, Pawn patient, (float treatments, RescueTend care) __state)
    {
        if (patient?.records == null || patient.records.GetValue(RecordDefOf.TimesTendedTo) <= __state.treatments)
        {
            return;
        }
        try
        {
            EventHooks.Felt(doctor, patient, EventHooks.TendedKind, Society.SocietyConfig.Current?.Tended);
            Beliefs.Tended(doctor, patient, Find.TickManager.TicksGame);
            RescueCare.AfterTend(__state.care, doctor, patient);
        }
        catch (Exception e)
        {
            EventHooks.Fail("tend", 0x4d1e1c, e);
        }
    }
}

[HarmonyPatch(typeof(RestUtility), nameof(RestUtility.TuckIntoBed))]
internal static class CompletedRescueMemoryPatch
{
    private static void Prefix(Building_Bed bed, Pawn taker, Pawn takee, bool rescued, out bool __state)
    {
        __state = rescued && taker != null && takee != null && taker != takee
            && taker.Spawned && taker.RaceProps.Humanlike && takee.RaceProps.Humanlike && !takee.Dead && takee.Downed
            && !takee.DevelopmentalStage.Baby() && (taker.CurJobDef == JobDefOf.Rescue || taker.CurJobDef == JobDefOf.TakeDownedPawnToBedDrafted)
            && taker.CurJob.targetA.Thing == takee && taker.CurJob.targetB.Thing == bed
            && taker.carryTracker?.CarriedThing == takee;
    }

    private static void Postfix(Building_Bed bed, Pawn taker, Pawn takee, bool __state)
    {
        if (!__state || takee.Dead || !takee.Spawned || takee.CurrentBed() != bed)
        {
            return;
        }
        try
        {
            int now = Find.TickManager.TicksGame;
            Beliefs.Rescued(taker, takee, now);
            RescueCare.Delivered(taker, takee, now);
        }
        catch (Exception e)
        {
            EventHooks.Fail("completed rescue", 0x4d1e25, e);
        }
    }
}

[HarmonyPatch(typeof(Pawn), nameof(Pawn.PostApplyDamage))]
internal static class HeldWoundMemoryPatch
{
    private static void Postfix(Pawn __instance, DamageInfo dinfo, float totalDamageDealt)
    {
        if (totalDamageDealt <= 0f || __instance.guest == null || (!__instance.IsPrisoner && !__instance.IsSlave) || dinfo.Instigator is not Pawn doer)
        {
            return;
        }
        try
        {
            EventHooks.Felt(doer, __instance, EventHooks.WoundedKind, Society.SocietyConfig.Current?.Wounded);
        }
        catch (Exception e)
        {
            EventHooks.Fail("wound", 0x4d1e1d, e);
        }
    }
}

[HarmonyPatch(typeof(LetterStack), nameof(LetterStack.ReceiveLetter), typeof(Letter), typeof(string), typeof(int), typeof(bool))]
internal static class LetterMemoryPatch
{
    private static void Postfix(Letter let, int delayTicks)
    {
        try
        {
            EventHooks.Letter(let, delayTicks);
        }
        catch (Exception e)
        {
            EventHooks.Fail("letter", 0x4d1e15, e);
        }
    }
}
