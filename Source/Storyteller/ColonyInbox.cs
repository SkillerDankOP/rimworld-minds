using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using Verse;
using WaylithMinds.Colony;
using WaylithMinds.Narrative;

namespace WaylithMinds.Storytelling;

internal static class ColonyInbox
{
    private static readonly Action<ChoiceLetter_GrowthMoment> PrepareGrowth =
        AccessTools.MethodDelegate<Action<ChoiceLetter_GrowthMoment>>(AccessTools.Method(typeof(ChoiceLetter_GrowthMoment), "TrySetChoices"));
    private static readonly ConditionalWeakTable<Letter, object> Faulted = new();
    private const int CheckInterval = 125;
    private const int ChoiceDelay = 500;
    private const int NoticeDelay = GenDate.TicksPerHour;
    private const int Budget = 6;

    internal static void Tick()
    {
        if (!SpectatorPacing.Active || Compat.Refusal.Blocked) return;
        int now = Find.TickManager.TicksGame;
        if (now % CheckInterval != 0) return;
        var stack = Find.LetterStack;
        if (stack == null || stack.LettersListForReading.Count == 0) return;
        foreach (Window window in Find.WindowStack.Windows)
        {
            if (window.layer == WindowLayer.Dialog && (SpectatorPacing.IsPlayerWindow(window)
                || window is Dialog_GrowthMomentChoices or Dialog_NodeTree)) return;
        }

        int handled = 0;
        foreach (Letter letter in stack.LettersListForReading.ToArray())
        {
            if (handled >= Budget) break;
            if (now - letter.arrivalTick < ChoiceDelay || Faulted.TryGetValue(letter, out _) || letter.ArchivedOnly) continue;
            try
            {
                if (Answer(letter, now - letter.arrivalTick)) handled++;
            }
            catch (Exception ex)
            {
                Faulted.GetValue(letter, _ => new object());
                SpectatorPacing.Count("inbox_failed");
                Log.Error($"{MindsMod.Tag} inbox could not finish {letter.GetType().Name} #{letter.ID}: {ex}");
            }
        }
    }

    private static bool Answer(Letter letter, int age)
    {
        Type kind = letter.GetType();
        if (kind == typeof(DeferredWindowLetter))
        {
            var deferred = (DeferredWindowLetter)letter;
            if (deferred.Acknowledgement) return Close(letter, "dialog_acknowledged");
            if (deferred.Approach?.TryAdmit() == true)
            {
                deferred.Approach = null;
                deferred.Window = null;
                deferred.Label = "Minds_ApproachingGroupAdmittedLabel".Translate();
                deferred.Text = "Minds_Inbox_approaching_group_admitted".Translate();
                return Close(letter, "approaching_group_admitted");
            }
            return deferred.Window == null && age >= NoticeDelay && Close(letter, "old_dialog_archived");
        }
        if (kind.FullName == "NiceResearchTab.ResearchFinishedLetter" && kind.Assembly.GetName().Name == "NiceResearchTab")
            return age >= NoticeDelay && letter.CanDismissWithRightClick && Close(letter, "notice_read");
        bool joinerPlus = kind.FullName == "WandererJoinPlus.ChoiceLetter_AcceptJoinerPlus"
            && kind.Assembly.GetName().Name == "WandererJoinPlus" && letter is ChoiceLetter_AcceptJoiner;
        if (kind == typeof(StandardLetter) || kind == typeof(DeathLetter) || kind == typeof(NewQuestLetter))
        {
            var notice = (ChoiceLetter)letter;
            return age >= NoticeDelay && notice.quest?.State != QuestState.NotYetAccepted &&
                notice.CanDismissWithRightClick && Close(letter, "notice_read");
        }
        if ((!joinerPlus && kind.Assembly != typeof(Letter).Assembly) || !letter.CanShowInLetterStack) return false;
        if (kind == typeof(ChoiceLetter_BabyBirth))
            return NameNewborn((ChoiceLetter_BabyBirth)letter);
        if (kind == typeof(ChoiceLetter_GrowthMoment))
            return Grow((ChoiceLetter_GrowthMoment)letter);
        if (kind == typeof(ChoiceLetter_BabyToChild))
        {
            var child = (ChoiceLetter_BabyToChild)letter;
            if (child.lookTargets.TryGetPrimaryTarget().Thing is not Pawn { Dead: false, IsFreeColonist: true }) return false;
            return Choose(child, child.Choices.FirstOrDefault(c => c.action?.Method.Name == "ChoseColonist"), "child_remains_free");
        }
        if (kind == typeof(ChoiceLetter_AcceptJoiner) || joinerPlus)
        {
            var join = (ChoiceLetter_AcceptJoiner)letter;
            Map home = join.MapToUse;
            if (home == null || !home.IsPlayerHome) return false;
            bool admit = CanWelcome(home, 1);
            if ((admit ? join.signalAccept : join.signalReject).NullOrEmpty()) return false;
            return Choose(join, join.Choices.ElementAtOrDefault(admit ? 0 : 1), admit ? "joiner_welcomed" : "joiner_declined");
        }
        if (kind == typeof(ChoiceLetter_AcceptVisitors))
        {
            var visit = (ChoiceLetter_AcceptVisitors)letter;
            Map home = visit.pawns.FirstOrDefault(p => p?.Spawned == true)?.Map;
            if (home == null || !home.IsPlayerHome || visit.pawns.Any(p => p?.Map != home)) return false;
            bool admit = CanWelcome(home, visit.pawns.Count);
            if ((admit ? visit.acceptedSignal : visit.rejectedSignal).NullOrEmpty()) return false;
            if (!admit && visit.charity && ModsConfig.IdeologyActive && IdeoUtility.AllColonistsWithCharityPrecept().Any()) return false;
            return Choose(visit, visit.Choices.ElementAtOrDefault(admit ? 0 : 1), admit ? "visitors_welcomed" : "visitors_declined");
        }
        if (kind == typeof(ChoiceLetter_AcceptCreepJoiner))
        {
            var stranger = (ChoiceLetter_AcceptCreepJoiner)letter;
            if (stranger.pawn?.Spawned != true || stranger.speaker == null || !stranger.pawn.Map.IsPlayerHome) return false;
            bool admit = CanWelcome(stranger.pawn.Map, 1);
            if ((admit ? stranger.signalAccept : stranger.signalReject).NullOrEmpty()) return false;
            return Choose(stranger, stranger.Choices.ElementAtOrDefault(admit ? 0 : 2), admit ? "joiner_welcomed" : "joiner_declined");
        }
        if (kind == typeof(ChoiceLetter_RansomDemand))
        {
            var offer = (ChoiceLetter_RansomDemand)letter;
            if (offer.map?.IsPlayerHome != true || offer.fee <= 0 || offer.kidnapped == null || offer.kidnapped.Dead) return false;
            if (!TradeUtility.ColonyHasEnoughSilver(offer.map, offer.fee)) return false;
            return Choose(offer, offer.Choices.FirstOrDefault(), "ransom_paid");
        }
        if (kind == typeof(ChoiceLetter_ChoosePawn))
        {
            var request = (ChoiceLetter_ChoosePawn)letter;
            string signal = request.chosenPawnSignal;
            if (signal.NullOrEmpty() || (signal != "ChosenPawnForReward" && !signal.EndsWith(".ChosenPawnForReward", StringComparison.Ordinal))) return false;
            var people = request.pawns.Where(p => !p.DestroyedOrNull()).ToList();
            Pawn nominee = people.Where(p => Authority.Able(p) && p.DevelopmentalStage.Adult())
                .OrderByDescending(p => p.royalty?.MostSeniorTitle?.def.seniority ?? -1)
                .ThenByDescending(p => p.skills?.GetSkill(SkillDefOf.Social)?.Level ?? 0)
                .ThenBy(p => p.thingIDNumber).FirstOrDefault();
            return nominee != null && Choose(request, request.Choices.ElementAtOrDefault(people.IndexOf(nominee)), "reward_nominee");
        }
        if (kind == typeof(ChoiceLetter_EntityDiscovered))
            return age >= NoticeDelay && Close(letter, "discovery_read");
        return false;
    }

    private static bool CanWelcome(Map home, int count)
    {
        var locals = home.mapPawns.FreeColonistsSpawned;
        if (locals.Count == 0) return true;
        if (locals.Any(p => p.needs?.food?.CurCategory == HungerCategory.Starving)) return false;
        return Find.TickManager.TicksGame < GenDate.TicksPerDay || ColonyNeeds.NutritionDaysOf(home) * locals.Count >= (locals.Count + count) * 0.5f;
    }

    private static bool NameNewborn(ChoiceLetter_BabyBirth letter)
    {
        if (letter.lookTargets.TryGetPrimaryTarget().Thing is not Pawn baby || baby.Dead || !baby.DevelopmentalStage.Baby()
            || baby.Faction != Faction.OfPlayer || baby.babyNamingDeadline < Find.TickManager.TicksGame) return false;
        if (baby.Name is NameTriple original && original.First == "Baby".Translate().CapitalizeFirst())
        {
            Name suggestion;
            Rand.PushState(baby.thingIDNumber);
            try
            {
                suggestion = PawnBioAndNameGenerator.GeneratePawnName(baby, NameStyle.Full, null, false, baby.genes?.Xenotype);
            }
            finally
            {
                Rand.PopState();
            }
            string first = suggestion is NameTriple triple ? triple.First : (suggestion as NameSingle)?.Name;
            if (first.NullOrEmpty()) return false;
            var chosen = new NameTriple(first, null, original.Last);
            if (!chosen.IsValid) return false;
            baby.Name = chosen;
        }
        if (baby.Name?.IsValid != true) return false;
        baby.babyNamingDeadline = -1;
        return Close(letter, "baby_named");
    }

    private static bool Grow(ChoiceLetter_GrowthMoment letter)
    {
        Pawn child = letter.pawn;
        if (letter.ArchiveView || child.Dead || !child.IsFreeColonist || child.skills == null || child.story == null) return false;
        PrepareGrowth(letter);
        List<SkillDef> skills = (letter.passionChoices ?? new List<SkillDef>())
            .Distinct().Where(s => s != null && !child.skills.GetSkill(s).TotallyDisabled && child.skills.GetSkill(s).passion != Passion.Major)
            .OrderByDescending(s => child.skills.GetSkill(s).passion)
            .ThenByDescending(s => child.skills.GetSkill(s).Level)
            .Take(letter.passionGainsCount).ToList();
        Trait trait = letter.traitChoices?.FirstOrDefault(t => t?.def != null && !child.story.traits.HasTrait(t.def));
        if (trait == null && letter.noTraitOptionShown) trait = ChoiceLetter_GrowthMoment.NoTrait;
        if (!letter.passionChoices.NullOrEmpty() && skills.Count != letter.passionGainsCount) return false;
        if (!letter.traitChoices.NullOrEmpty() && trait == null) return false;
        letter.MakeChoices(skills, trait);
        return letter.choiceMade && Close(letter, "growth_chosen");
    }

    private static bool Choose(ChoiceLetter letter, DiaOption option, string reason)
    {
        if (option == null || option.disabled || !option.resolveTree || option.action == null || letter.ArchivedOnly) return false;
        option.action();
        if (!letter.ArchivedOnly) return false;
        Record(letter, reason);
        return true;
    }

    private static void Record(Letter letter, string reason)
    {
        SpectatorPacing.Count(reason);
        if (reason is "notice_read" or "dialog_acknowledged" or "discovery_read" or "old_dialog_archived") return;
        Pawn subject = letter is ChoiceLetter_GrowthMoment growth ? growth.pawn :
            letter.lookTargets?.TryGetPrimaryTarget().Thing as Pawn;
        Chronicle.Add(Chronicle.Decision, subject, ("Minds_Inbox_" + reason).Translate().Resolve(), letter.Label.Resolve().StripTags());
    }

    private static bool Close(Letter letter, string reason)
    {
        if (!letter.ArchivedOnly) Find.LetterStack.RemoveLetter(letter);
        Record(letter, reason);
        return true;
    }
}
