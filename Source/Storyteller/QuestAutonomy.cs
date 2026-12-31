using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;
using WaylithMinds.Colony;

namespace WaylithMinds.Storytelling;

public sealed class QuestAutonomy : GameComponent
{
    private const string MonumentQuest = "BuildMonument_Basic";
    private const int Interval = 600;
    private const int RescueInterval = 250;
    private const int MaxSide = 8;
    private static readonly Action<MonumentMarker, SketchEntity, ThingDef> PlaceBlueprint =
        AccessTools.MethodDelegate<Action<MonumentMarker, SketchEntity, ThingDef>>(
            AccessTools.Method(typeof(MonumentMarker), "PlaceBlueprint"));

    private int questId = -1;
    private int markerId = -1;
    private int mapId = -1;
    private IntVec3 site = IntVec3.Invalid;
    private bool installationOrdered;
    private bool buildingOrdered;
    private int nextCheck;
    private int nextRescueCheck;

    public QuestAutonomy(Game game) { }

    public override void ExposeData()
    {
        Scribe_Values.Look(ref questId, "questId", -1);
        Scribe_Values.Look(ref markerId, "markerId", -1);
        Scribe_Values.Look(ref mapId, "mapId", -1);
        Scribe_Values.Look(ref site, "site", IntVec3.Invalid);
        Scribe_Values.Look(ref installationOrdered, "installationOrdered");
        Scribe_Values.Look(ref buildingOrdered, "buildingOrdered");
    }

    internal static bool TryConsider(Quest quest) =>
        Current.Game?.GetComponent<QuestAutonomy>()?.Consider(quest) == true;

    internal (int quest, IntVec3 site, bool installing, bool building) Claim =>
        (questId, site, installationOrdered, buildingOrdered);

    public override void GameComponentTick()
    {
        int now = Find.TickManager.TicksGame;
        if (!StorytellerMode.Active || Compat.Refusal.Blocked)
            return;

        if (now >= nextRescueCheck)
        {
            nextRescueCheck = now + RescueInterval;
            CrashPodCare.LookForPatient();
        }
        if (!ModsConfig.RoyaltyActive || now < nextCheck)
            return;

        nextCheck = now + Interval;
        List<Quest> quests = Find.QuestManager.QuestsListForReading;
        Quest active = questId < 0 ? null : quests.Find(q => q.id == questId);
        Map home = questId < 0 ? null : Find.Maps.Find(m => m.uniqueID == mapId && m.IsPlayerHome);
        if (active is { State: QuestState.Ongoing } && home != null)
        {
            FollowThrough(home);
            return;
        }

        if (questId >= 0)
        {
            questId = markerId = mapId = -1;
            site = IntVec3.Invalid;
            installationOrdered = buildingOrdered = false;
        }
        foreach (Quest quest in quests)
        {
            if (TryConsider(quest))
                break;
        }
    }

    private bool Consider(Quest quest)
    {
        if (!StorytellerMode.Active || Compat.Refusal.Blocked || questId >= 0 || quest is not { State: QuestState.NotYetAccepted }
            || quest.dismissed || quest.hidden || quest.hiddenInUI || quest.root?.defName != MonumentQuest || quest.root.modContentPack?.IsOfficialMod != true
            || !QuestUtility.CanAcceptQuest(quest).Accepted || quest.PartsListForReading.Any(UnsafePart))
            return false;

        List<QuestPart_Choice> choices = quest.PartsListForReading.OfType<QuestPart_Choice>().ToList();
        if (choices.Count != 1 || choices[0].choiceUsed)
            return false;

        QuestPart_Choice.Choice reward = choices[0].choices.FirstOrDefault(c =>
            c.rewards.Count > 0 && c.rewards.All(r => r is Reward_Items));
        if (reward == null)
            return false;

        QuestPart_DropPods delivery = quest.PartsListForReading.OfType<QuestPart_DropPods>()
            .FirstOrDefault(p => p.Things.Any(t => t.GetInnerIfMinified() is MonumentMarker));
        MonumentMarker marker = delivery?.Things.Select(t => t.GetInnerIfMinified()).OfType<MonumentMarker>().FirstOrDefault();
        Map map = delivery?.mapParent?.Map;
        if (!SafeHome(map) || marker == null || marker.Size.x > MaxSide || marker.Size.z > MaxSide)
            return false;

        Pawn builder = map.mapPawns.FreeColonistsSpawned.FirstOrDefault(p =>
            CanBuild(p, marker) && QuestUtility.CanPawnAcceptQuest(p, quest));
        if (builder == null || !TryMaterials(marker, builder, out _))
            return false;

        IntVec3 proposed = FindSite(marker, builder);
        if (!proposed.IsValid)
            return false;

        LetterDef offerDef = quest.root.questAvailableLetterDef ?? IncidentDefOf.GiveQuest_Random.letterDef;
        List<ChoiceLetter> offerLetters = Find.LetterStack.LettersListForReading.OfType<ChoiceLetter>()
            .Where(l => l.quest == quest && l.def == offerDef).ToList();
        choices[0].Choose(reward);
        quest.Accept(builder);
        if (quest.State != QuestState.Ongoing)
            return false;

        questId = quest.id;
        markerId = marker.thingIDNumber;
        mapId = map.uniqueID;
        site = proposed;
        installationOrdered = false;
        buildingOrdered = false;

        foreach (ChoiceLetter letter in offerLetters)
            Find.LetterStack.RemoveLetter(letter);
        return true;
    }

    private static bool UnsafePart(QuestPart part) => part is QuestPart_Incident
        || part is QuestPart_FactionGoodwillChange { ensureMakesHostile: true };

    private static bool SafeHome(Map map) => map?.IsPlayerHome == true
        && !GenHostility.AnyHostileActiveThreatToPlayer(map);

    private static bool CanBuild(Pawn pawn, MonumentMarker marker) =>
        Authority.Able(pawn) && pawn.ageTracker.Adult && !pawn.Drafted
        && pawn.workSettings?.GetPriority(WorkTypeDefOf.Construction) > 0
        && marker.sketch.Buildables.All(b => b.Buildable != null
            && pawn.skills.GetSkill(SkillDefOf.Construction).Level >= b.Buildable.constructionSkillPrerequisite
            && BuildCopyCommandUtility.FindAllowedDesignator(b.Buildable) != null);

    private static IntVec3 FindSite(MonumentMarker marker, Pawn builder)
    {
        Map map = builder.Map;
        ColonyMindComponent state = ColonyMindComponent.For(map);
        IntVec3 anchor = BuildPlanner.Anchor(map);
        return SiteSearch.Radial(map, anchor, 26f).Where(c => c.DistanceToSquared(anchor) >= 100).FirstOrDefault(
            c => ClearSite(marker, c, map, state) && builder.CanReach(c, PathEndMode.OnCell, Danger.None), IntVec3.Invalid);
    }

    private static bool ClearSite(MonumentMarker marker, IntVec3 at, Map map, ColonyMindComponent state)
    {
        CellRect footprint = marker.sketch.OccupiedRect.MovedBy(at).ExpandedBy(1);
        return footprint.All(cell => cell.InBounds(map) && cell.Standable(map) && !cell.Fogged(map)
            && !cell.Roofed(map) && map.zoneManager.ZoneAt(cell) == null && SiteSearch.Free(state, cell)
            && cell.GetThingList(map).All(t => t.def.category == ThingCategory.Plant
                && t.def.passability == Traversability.Standable && !t.def.plant.IsTree))
            && GenConstruct.CanPlaceBlueprintAt(marker.def, at, Rot4.North, map, thing: marker).Accepted;
    }

    private static bool TryMaterials(MonumentMarker marker, Pawn builder, out ThingDef stuff)
    {
        bool needsStuff = marker.sketch.Things.Any(t => t.def.MadeFromStuff && t.stuff == null);
        IEnumerable<ThingDef> materials = needsStuff
            ? marker.AllowedStuffs().OrderBy(s => s.BaseMarketValue).ThenBy(s => s.defName, StringComparer.Ordinal)
            : new ThingDef[] { null };
        Map map = builder.Map;
        var committed = new Dictionary<ThingDef, int>();
        foreach (Thing order in map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint)
            .Concat(map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingFrame)))
        {
            if (order.Faction != Faction.OfPlayer || order is not IConstructible construction)
                continue;
            foreach (ThingDefCountClass cost in construction.TotalMaterialCost())
                committed[cost.thingDef] = committed.GetValueOrDefault(cost.thingDef) + construction.ThingCountNeeded(cost.thingDef);
        }

        var available = new Dictionary<ThingDef, int>();
        float margin = -1f;
        stuff = null;
        foreach (ThingDef material in materials)
        {
            var costs = new Dictionary<ThingDef, int>();
            foreach (SketchBuildable piece in marker.sketch.Buildables)
            {
                ThingDef selected = piece.Stuff ?? (piece is SketchThing && piece.Buildable.MadeFromStuff ? material : null);
                foreach (ThingDefCountClass cost in piece.Buildable.CostListAdjusted(selected, false))
                    costs[cost.thingDef] = costs.GetValueOrDefault(cost.thingDef) + cost.count;
            }

            float slack = float.MaxValue;
            foreach (var cost in costs)
            {
                if (!available.TryGetValue(cost.Key, out int count))
                {
                    count = map.listerThings.ThingsOfDef(cost.Key)
                        .Where(t => !t.IsForbidden(builder) && builder.CanReserveAndReach(t, PathEndMode.ClosestTouch, Danger.None))
                        .Sum(t => t.stackCount) - committed.GetValueOrDefault(cost.Key);
                    available[cost.Key] = count;
                }
                slack = Math.Min(slack, count / (float)cost.Value);
            }

            if (slack >= 1f && slack > margin)
            {
                margin = slack;
                stuff = material;
            }
        }
        return margin >= 1f;
    }

    private void FollowThrough(Map map)
    {
        if (buildingOrdered)
            return;

        if (!SafeHome(map) || !site.InBounds(map))
            return;

        if (installationOrdered)
        {
            MonumentMarker installed = site.GetThingList(map).OfType<MonumentMarker>().FirstOrDefault(t => t.thingIDNumber == markerId);
            Pawn builder = installed == null ? null : map.mapPawns.FreeColonistsSpawned.FirstOrDefault(p =>
                CanBuild(p, installed) && p.CanReach(site, PathEndMode.Touch, Danger.None));
            if (builder == null || installed.IsForbidden(builder) || !TryMaterials(installed, builder, out ThingDef stuff))
                return;

            buildingOrdered = true;
            foreach (SketchEntity entity in installed.sketch.Entities)
                PlaceBlueprint(installed, entity, entity is SketchThing ? stuff : null);
            return;
        }

        MinifiedThing packed = map.listerThings.ThingsInGroup(ThingRequestGroup.MinifiedThing)
            .OfType<MinifiedThing>().FirstOrDefault(t => t.InnerThing.thingIDNumber == markerId);
        if (packed?.InnerThing is not MonumentMarker marker
            || map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint)
                .OfType<Blueprint_Install>().Any(b => b.ThingToInstall == marker))
            return;

        Pawn installer = map.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => CanBuild(p, marker) && !packed.IsForbidden(p)
            && p.CanReserveAndReach(packed, PathEndMode.ClosestTouch, Danger.None));
        if (installer == null)
            return;

        IntVec3 destination = ClearSite(marker, site, map, ColonyMindComponent.For(map))
            && installer.CanReach(site, PathEndMode.OnCell, Danger.None) ? site : FindSite(marker, installer);
        if (!destination.IsValid)
            return;

        GenConstruct.PlaceBlueprintForInstall(packed, destination, map, Rot4.North, Faction.OfPlayer);
        site = destination;
        installationOrdered = true;
    }
}
