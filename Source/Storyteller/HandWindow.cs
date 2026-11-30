using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
using WaylithMinds.Colony;
using WaylithMinds.Minds;

namespace WaylithMinds.Storytelling;

public class HandWindow : Window
{
    internal enum Tab
    {
        Incidents,
        Raid,
        World,
        Minds,
    }

    private const float TitleHeight = 36f;
    private const float HeaderHeight = 30f;
    private const float StatusHeight = 26f;
    private const float RowHeight = 24f;
    private const float ButtonHeight = 32f;
    private const float Gap = 6f;
    private const float SectionPadding = 10f;
    private const float ScrollbarWidth = 16f;
    private const float Indent = 12f;
    private const float PointsLabelWidth = 60f;
    private const float PointsFieldWidth = 90f;
    private const float SearchWidth = 280f;
    private const float PawnColumnWidth = 220f;
    private const float AxisCellWidth = 200f;
    private const float WordsHeight = 84f;
    private const float RefreshSeconds = 1f;
    private const float MaxPoints = 100000f;
    private const float MinStrength = 0.05f;
    private const float MaxStrength = 0.5f;
    private const float MinDays = 0.5f;
    private const float MaxDays = 15f;

    private static readonly Color DimColor = new(0.6f, 0.6f, 0.6f);
    private static readonly Color HeaderColor = new(0.85f, 0.8f, 0.6f);
    private static readonly Color OkColor = new(0.6f, 0.9f, 0.6f);
    private static readonly Color ErrorColor = new(0.95f, 0.55f, 0.5f);
    private static readonly string[] CategoryOrder =
    {
        "ThreatBig", "ThreatSmall", "Misc", "FactionArrival", "OrbitalVisitor", "AllyAssistance", "DiseaseHuman", "DiseaseAnimal",
        "ShipChunkDrop", "GiveQuest", "DeepDrillInfestation", "EndGame_ShipEscape", "Special",
    };

    private readonly QuickSearchWidget search = new();
    private readonly Dictionary<IncidentDef, bool> available = new();
    private readonly List<Faction> raidFactions = new();
    private readonly List<Faction> friendFactions = new();
    private readonly HashSet<(Faction, ArrivalKind)> sendable = new();
    private List<(IncidentCategoryDef category, List<IncidentDef> defs)> groups;
    private string groupsFilter;
    private Tab tab;
    private float points;
    private string pointsBuffer;
    private float threatPoints;
    private float refreshedAt = float.MinValue;
    private Map refreshedMap;
    private Vector2 incidentScroll;
    private Vector2 factionScroll;
    private Vector2 strategyScroll;
    private Vector2 arrivalScroll;
    private Vector2 friendScroll;
    private Vector2 weatherScroll;
    private Vector2 pawnScroll;
    private float incidentListHeight;
    private Faction raidFaction;
    private RaidStrategyDef raidStrategy;
    private PawnsArrivalModeDef raidArrival;
    private Faction friendFaction;
    private Pawn pawn;
    private string words = "";
    private float importance = 5f;
    private string axis;
    private float strength = 0.2f;
    private float days = 3f;
    private string status;
    private bool statusOk;

    public HandWindow() : this(Tab.Incidents)
    {
    }

    internal HandWindow(Tab tab)
    {
        this.tab = tab;
        layer = WindowLayer.GameUI;
        doCloseX = true;
        draggable = true;
        resizeable = true;
        preventCameraMotion = false;
        closeOnClickedOutside = false;
        absorbInputAroundWindow = false;
    }

    public override Vector2 InitialSize => new(960f, 700f);

    internal static HandWindow Open(Tab tab)
    {
        if (StorytellerMode.HandsOff)
        {
            return null;
        }
        HandWindow window = Find.WindowStack.WindowOfType<HandWindow>();
        if (window == null)
        {
            window = new HandWindow(tab);
            Find.WindowStack.Add(window);
        }
        window.tab = tab;
        return window;
    }

    public override void DoWindowContents(Rect inRect)
    {
        Text.Font = GameFont.Medium;
        Widgets.Label(new Rect(inRect.x, inRect.y, inRect.width, TitleHeight), "Minds_HandTitle".Translate());
        Text.Font = GameFont.Small;
        Map map = Hand.Map;
        float y = inRect.y + TitleHeight;
        if (map == null)
        {
            Widgets.Label(new Rect(inRect.x, y, inRect.width, RowHeight), "Minds_HandNoMap".Translate());
            return;
        }
        Refresh(map);
        Header(new Rect(inRect.x, y, inRect.width, HeaderHeight));
        y += HeaderHeight + TabDrawer.TabHeight;
        var body = new Rect(inRect.x, y, inRect.width, inRect.yMax - y - StatusHeight - Gap);
        Widgets.DrawMenuSection(body);
        TabDrawer.DrawTabs(body, new List<TabRecord>
        {
            new("Minds_HandTabIncidents".Translate(), () => tab = Tab.Incidents, tab == Tab.Incidents),
            new("Minds_HandTabRaid".Translate(), () => tab = Tab.Raid, tab == Tab.Raid),
            new("Minds_HandTabWorld".Translate(), () => tab = Tab.World, tab == Tab.World),
            new("Minds_HandTabMinds".Translate(), () => tab = Tab.Minds, tab == Tab.Minds),
        });
        Rect inner = body.ContractedBy(SectionPadding);
        switch (tab)
        {
            case Tab.Incidents:
                Incidents(inner);
                break;
            case Tab.Raid:
                Raid(inner);
                break;
            case Tab.World:
                World(inner, map);
                break;
            case Tab.Minds:
                Minds(inner, map);
                break;
        }
        Status(new Rect(inRect.x, inRect.yMax - StatusHeight, inRect.width, StatusHeight));
    }

    private void Refresh(Map map)
    {
        if (Time.realtimeSinceStartup - refreshedAt < RefreshSeconds && refreshedMap == map)
        {
            return;
        }
        refreshedAt = Time.realtimeSinceStartup;
        refreshedMap = map;
        threatPoints = StorytellerUtility.DefaultThreatPointsNow(map);
        available.Clear();
        foreach (IncidentDef def in DefDatabase<IncidentDef>.AllDefsListForReading)
        {
            try
            {
                available[def] = Hand.CanFire(def, map);
            }
            catch (Exception e)
            {
                available[def] = false;
                Log.ErrorOnce($"{MindsMod.Tag} checking whether {def.defName} can fire failed: {e.Message}", def.shortHash ^ 0x4d1e40);
            }
        }
        List<Faction> factions = Find.FactionManager.AllFactionsListForReading;
        raidFactions.Clear();
        raidFactions.AddRange(factions.Where(f => Hand.CanSend(IncidentDefOf.RaidEnemy, f, map)));
        friendFactions.Clear();
        sendable.Clear();
        foreach (Faction faction in factions)
        {
            foreach (ArrivalKind kind in new[] { ArrivalKind.Trader, ArrivalKind.Visitors })
            {
                if (Hand.CanSend(Hand.ArrivalDef(kind), faction, map))
                {
                    sendable.Add((faction, kind));
                }
            }
            if (sendable.Contains((faction, ArrivalKind.Trader)) || sendable.Contains((faction, ArrivalKind.Visitors)))
            {
                friendFactions.Add(faction);
            }
        }
        if (raidFaction != null && !raidFactions.Contains(raidFaction))
        {
            raidFaction = null;
        }
        if (friendFaction != null && !friendFactions.Contains(friendFaction))
        {
            friendFaction = null;
        }
    }

    private void Header(Rect rect)
    {
        Text.Anchor = TextAnchor.MiddleLeft;
        Widgets.Label(new Rect(rect.x, rect.y, rect.width / 2f, rect.height), "Minds_HandThreatPoints".Translate(Math.Round(threatPoints).ToString(CultureInfo.InvariantCulture)));
        int left = HandComponent.Instance?.BudgetLeft ?? -1;
        if (left >= 0)
        {
            float width = rect.width / 2f - PointsFieldWidth - PointsLabelWidth - 2f * Gap;
            Widgets.Label(new Rect(rect.x + rect.width / 2f, rect.y, width, rect.height), "Minds_HandBudgetLeft".Translate(left));
        }
        var field = new Rect(rect.xMax - PointsFieldWidth, rect.y + (rect.height - RowHeight) / 2f, PointsFieldWidth, RowHeight);
        var label = new Rect(field.x - PointsLabelWidth - Gap, rect.y, PointsLabelWidth, rect.height);
        Text.Anchor = TextAnchor.MiddleRight;
        Widgets.Label(label, "Minds_HandPoints".Translate());
        Text.Anchor = TextAnchor.UpperLeft;
        Widgets.TextFieldNumeric(field, ref points, ref pointsBuffer, 0f, MaxPoints);
        TooltipHandler.TipRegion(new Rect(label.x, rect.y, field.xMax - label.x, rect.height), "Minds_HandPointsTip".Translate());
    }

    private void Status(Rect rect)
    {
        if (status.NullOrEmpty())
        {
            return;
        }
        GUI.color = statusOk ? OkColor : ErrorColor;
        Text.Anchor = TextAnchor.MiddleLeft;
        Widgets.Label(rect, status.Truncate(rect.width));
        Text.Anchor = TextAnchor.UpperLeft;
        GUI.color = Color.white;
    }

    private void Report(HandResult result)
    {
        status = result.Ok ? "Minds_HandDone".Translate(result.Text).Resolve() : result.Error;
        statusOk = result.Ok;
        refreshedAt = float.MinValue;
    }

    private List<(IncidentCategoryDef category, List<IncidentDef> defs)> Groups()
    {
        string filter = search.filter.Text ?? "";
        if (groups != null && groupsFilter == filter)
        {
            return groups;
        }
        groupsFilter = filter;
        groups = DefDatabase<IncidentDef>.AllDefsListForReading
            .Where(d => d.category != null && (!search.filter.Active || search.filter.Matches(Hand.Name(d)) || search.filter.Matches(d.defName)))
            .GroupBy(d => d.category)
            .OrderBy(g => CategoryRank(g.Key))
            .ThenBy(g => g.Key.defName)
            .Select(g => (g.Key, g.OrderBy(Hand.Name).ToList()))
            .ToList();
        return groups;
    }

    private static int CategoryRank(IncidentCategoryDef category)
    {
        int index = Array.IndexOf(CategoryOrder, category.defName);
        return index < 0 ? CategoryOrder.Length : index;
    }

    private static string CategoryLabel(IncidentCategoryDef category)
    {
        return ("Minds_HandCategory_" + category.defName).TryTranslate(out TaggedString label) ? label.Resolve() : GenText.SplitCamelCase(category.defName);
    }

    private void Incidents(Rect rect)
    {
        search.OnGUI(new Rect(rect.x, rect.y, Math.Min(SearchWidth, rect.width), QuickSearchWidget.WidgetHeight));
        float top = rect.y + QuickSearchWidget.WidgetHeight + Gap;
        var outer = new Rect(rect.x, top, rect.width, rect.yMax - top);
        List<(IncidentCategoryDef category, List<IncidentDef> defs)> shown = Groups();
        if (shown.Count == 0)
        {
            Widgets.Label(outer, "Minds_HandNoMatch".Translate());
            return;
        }
        var view = new Rect(0f, 0f, outer.width - ScrollbarWidth, Math.Max(incidentListHeight, outer.height));
        Widgets.BeginScrollView(outer, ref incidentScroll, view);
        float y = 0f;
        Text.Anchor = TextAnchor.MiddleLeft;
        foreach ((IncidentCategoryDef category, List<IncidentDef> defs) in shown)
        {
            GUI.color = HeaderColor;
            Widgets.Label(new Rect(0f, y, view.width, RowHeight), "Minds_HandCategoryCount".Translate(CategoryLabel(category), defs.Count));
            GUI.color = Color.white;
            y += RowHeight;
            foreach (IncidentDef def in defs)
            {
                if (y + RowHeight >= incidentScroll.y && y <= incidentScroll.y + outer.height)
                {
                    IncidentRow(new Rect(0f, y, view.width, RowHeight), def);
                }
                y += RowHeight;
            }
        }
        Text.Anchor = TextAnchor.UpperLeft;
        Widgets.EndScrollView();
        incidentListHeight = y;
    }

    private void IncidentRow(Rect row, IncidentDef def)
    {
        bool can = available.TryGetValue(def, out bool ok) && ok;
        Widgets.DrawHighlightIfMouseover(row);
        float nameWidth = (row.width - Indent) * 0.6f;
        GUI.color = can ? Color.white : DimColor;
        Widgets.Label(new Rect(row.x + Indent, row.y, nameWidth, row.height), Hand.Name(def).Truncate(nameWidth));
        GUI.color = DimColor;
        var code = new Rect(row.x + Indent + nameWidth, row.y, row.width - Indent - nameWidth, row.height);
        Widgets.Label(code, def.defName.Truncate(code.width));
        GUI.color = Color.white;
        string action = (can ? "Minds_HandFireTip" : "Minds_HandUnavailableTip").Translate().Resolve();
        TooltipHandler.TipRegion(row, def.description.NullOrEmpty() ? action : $"{def.description}\n\n{action}");
        if (Widgets.ButtonInvisible(row))
        {
            Report(Hand.Fire(def, points));
        }
    }

    private void Raid(Rect rect)
    {
        float width = (rect.width - 2f * Gap) / 3f;
        float height = rect.height - ButtonHeight - Gap;
        RadioColumn(new Rect(rect.x, rect.y, width, height), "Minds_HandFactions".Translate(), "Minds_HandAnyHostile".Translate(), raidFactions, FactionLabel, _ => true,
            ref raidFaction, ref factionScroll);
        RaidStrategyDef before = raidStrategy;
        RadioColumn(new Rect(rect.x + width + Gap, rect.y, width, height), "Minds_HandStrategies".Translate(), "Minds_HandChosenByRaid".Translate(),
            DefDatabase<RaidStrategyDef>.AllDefsListForReading, Hand.Name, _ => true, ref raidStrategy, ref strategyScroll);
        if (raidStrategy != before && raidArrival != null && !Arrives(raidStrategy, raidArrival))
        {
            raidArrival = null;
        }
        RadioColumn(new Rect(rect.x + 2f * (width + Gap), rect.y, width, height), "Minds_HandArrivalModes".Translate(), "Minds_HandChosenByRaid".Translate(),
            DefDatabase<PawnsArrivalModeDef>.AllDefsListForReading, Hand.Name, mode => Arrives(raidStrategy, mode), ref raidArrival, ref arrivalScroll);
        if (Widgets.ButtonText(new Rect(rect.x, rect.yMax - ButtonHeight, width, ButtonHeight), "Minds_HandSendRaid".Translate()))
        {
            Report(Hand.Raid(points, raidFaction, raidStrategy, raidArrival));
        }
    }

    private static bool Arrives(RaidStrategyDef strategy, PawnsArrivalModeDef mode)
    {
        return strategy?.arriveModes == null || strategy.arriveModes.Contains(mode);
    }

    private static string FactionLabel(Faction faction)
    {
        return $"{faction.Name} ({faction.def.LabelCap})";
    }

    private static void RadioColumn<T>(Rect rect, string title, string none, IList<T> items, Func<T, string> label, Func<T, bool> enabled, ref T chosen, ref Vector2 scroll)
        where T : class
    {
        GUI.color = HeaderColor;
        Widgets.Label(new Rect(rect.x, rect.y, rect.width, RowHeight), title);
        GUI.color = Color.white;
        int first = none == null ? 0 : 1;
        var outer = new Rect(rect.x, rect.y + RowHeight, rect.width, rect.height - RowHeight);
        var view = new Rect(0f, 0f, outer.width - ScrollbarWidth, (items.Count + first) * RowHeight);
        float labelWidth = view.width - RowHeight - Gap;
        Widgets.BeginScrollView(outer, ref scroll, view);
        if (none != null && Widgets.RadioButtonLabeled(new Rect(0f, 0f, view.width, RowHeight), none.Truncate(labelWidth), chosen == null))
        {
            chosen = null;
        }
        for (int i = 0; i < items.Count; i++)
        {
            T item = items[i];
            if (Widgets.RadioButtonLabeled(new Rect(0f, (i + first) * RowHeight, view.width, RowHeight), label(item).Truncate(labelWidth), chosen == item, !enabled(item)))
            {
                chosen = item;
            }
        }
        Widgets.EndScrollView();
    }

    private void World(Rect rect, Map map)
    {
        float width = (rect.width - Gap) / 2f;
        float height = rect.height - ButtonHeight - Gap;
        RadioColumn(new Rect(rect.x, rect.y, width, height), "Minds_HandFactions".Translate(), "Minds_HandAnyFriendly".Translate(), friendFactions, FactionLabel, _ => true,
            ref friendFaction, ref friendScroll);
        float button = (width - Gap) / 2f;
        bool trader = friendFaction == null || sendable.Contains((friendFaction, ArrivalKind.Trader));
        bool visitors = friendFaction == null || sendable.Contains((friendFaction, ArrivalKind.Visitors));
        if (Widgets.ButtonText(new Rect(rect.x, rect.yMax - ButtonHeight, button, ButtonHeight), "Minds_HandTrader".Translate(), active: trader))
        {
            Report(Hand.Arrival(ArrivalKind.Trader, friendFaction));
        }
        if (Widgets.ButtonText(new Rect(rect.x + button + Gap, rect.yMax - ButtonHeight, button, ButtonHeight), "Minds_HandVisitors".Translate(), active: visitors))
        {
            Report(Hand.Arrival(ArrivalKind.Visitors, friendFaction));
        }
        Weather(new Rect(rect.x + width + Gap, rect.y, width, rect.height), map);
    }

    private void Weather(Rect rect, Map map)
    {
        WeatherDef current = map.weatherManager.curWeather;
        GUI.color = HeaderColor;
        Widgets.Label(new Rect(rect.x, rect.y, rect.width, RowHeight), "Minds_HandWeather".Translate());
        GUI.color = DimColor;
        Widgets.Label(new Rect(rect.x, rect.y + RowHeight, rect.width, RowHeight), "Minds_HandWeatherNow".Translate(Hand.Name(current)));
        GUI.color = Color.white;
        List<WeatherDef> weathers = DefDatabase<WeatherDef>.AllDefsListForReading;
        var outer = new Rect(rect.x, rect.y + 2f * RowHeight, rect.width, rect.height - 2f * RowHeight);
        var view = new Rect(0f, 0f, outer.width - ScrollbarWidth, weathers.Count * RowHeight);
        Widgets.BeginScrollView(outer, ref weatherScroll, view);
        Text.Anchor = TextAnchor.MiddleLeft;
        for (int i = 0; i < weathers.Count; i++)
        {
            WeatherDef weather = weathers[i];
            var row = new Rect(0f, i * RowHeight, view.width, RowHeight);
            if (weather == current)
            {
                Widgets.DrawHighlightSelected(row);
            }
            Widgets.DrawHighlightIfMouseover(row);
            float nameWidth = (row.width - Indent) * 0.5f;
            Widgets.Label(new Rect(row.x + Indent, row.y, nameWidth, row.height), Hand.Name(weather).Truncate(nameWidth));
            GUI.color = DimColor;
            var code = new Rect(row.x + Indent + nameWidth, row.y, row.width - Indent - nameWidth, row.height);
            Widgets.Label(code, weather.defName.Truncate(code.width));
            GUI.color = Color.white;
            TooltipHandler.TipRegion(row, "Minds_HandWeatherTip".Translate());
            if (Widgets.ButtonInvisible(row))
            {
                Report(Hand.Weather(weather));
            }
        }
        Text.Anchor = TextAnchor.UpperLeft;
        Widgets.EndScrollView();
    }

    private void Minds(Rect rect, Map map)
    {
        List<Pawn> pawns = map.mapPawns.FreeColonistsSpawned.Where(p => p.RaceProps.Humanlike).ToList();
        if (pawns.Count == 0)
        {
            Widgets.Label(rect, "Minds_HandNoPawns".Translate());
            return;
        }
        if (pawn == null || !pawns.Contains(pawn))
        {
            pawn = pawns[0];
        }
        RadioColumn(new Rect(rect.x, rect.y, PawnColumnWidth, rect.height), "Minds_HandPawns".Translate(), null, pawns, p => p.LabelShort, _ => true, ref pawn, ref pawnScroll);
        var right = new Rect(rect.x + PawnColumnWidth + 2f * Gap, rect.y, rect.width - PawnColumnWidth - 2f * Gap, rect.height);
        float y = Words(right);
        Temperament(new Rect(right.x, y, right.width, right.yMax - y));
    }

    private float Words(Rect rect)
    {
        float y = rect.y;
        GUI.color = HeaderColor;
        Widgets.Label(new Rect(rect.x, y, rect.width, RowHeight), "Minds_HandWords".Translate());
        GUI.color = Color.white;
        y += RowHeight;
        words = Widgets.TextArea(new Rect(rect.x, y, rect.width, WordsHeight), words);
        y += WordsHeight + Gap;
        int level = Mathf.RoundToInt(importance);
        Widgets.Label(new Rect(rect.x, y, rect.width, RowHeight), "Minds_HandImportance".Translate(level));
        y += RowHeight;
        importance = Widgets.HorizontalSlider(new Rect(rect.x, y, rect.width, RowHeight), importance, Hand.MinImportance, Hand.MaxImportance, roundTo: 1f);
        y += RowHeight + Gap;
        float button = (rect.width - Gap) / 2f;
        var whisper = new Rect(rect.x, y, button, ButtonHeight);
        var omen = new Rect(rect.x + button + Gap, y, button, ButtonHeight);
        TooltipHandler.TipRegion(whisper, "Minds_HandWhisperTip".Translate());
        TooltipHandler.TipRegion(omen, "Minds_HandOmenTip".Translate());
        if (Widgets.ButtonText(whisper, "Minds_HandWhisper".Translate()))
        {
            Report(Hand.Whisper(pawn, words, level));
        }
        if (Widgets.ButtonText(omen, "Minds_HandOmen".Translate()))
        {
            Report(Hand.Omen(pawn, words));
        }
        y += ButtonHeight + Gap;
        int pending = HandComponent.Instance?.Omens.Count(o => o.pawnId == pawn.thingIDNumber) ?? 0;
        GUI.color = DimColor;
        Widgets.Label(new Rect(rect.x, y, rect.width, RowHeight), "Minds_HandPendingOmens".Translate(pending));
        GUI.color = Color.white;
        return y + RowHeight + 2f * Gap;
    }

    private void Temperament(Rect rect)
    {
        string[] axes = PostureContract.Axes;
        if (!PostureContract.Loaded || axes == null)
        {
            Widgets.Label(rect, "Minds_HandNoContract".Translate());
            return;
        }
        if (axis == null || Array.IndexOf(axes, axis) < 0)
        {
            axis = axes[0];
        }
        GUI.color = HeaderColor;
        Widgets.Label(new Rect(rect.x, rect.y, rect.width, RowHeight), "Minds_HandAxis".Translate());
        GUI.color = Color.white;
        float y = rect.y + RowHeight;
        float half = (rect.width - Gap) / 2f;
        int perColumn = (axes.Length + 1) / 2;
        float cellWidth = Math.Min(half, AxisCellWidth);
        for (int i = 0; i < axes.Length; i++)
        {
            var cell = new Rect(rect.x + (i < perColumn ? 0f : half + Gap), y + (i % perColumn) * RowHeight, cellWidth, RowHeight);
            Widgets.DrawHighlightIfMouseover(cell);
            if (Widgets.RadioButtonLabeled(cell, Hand.AxisLabel(axes[i]).CapitalizeFirst(), axis == axes[i]))
            {
                axis = axes[i];
            }
        }
        y += perColumn * RowHeight + Gap;
        Widgets.Label(new Rect(rect.x, y, half, RowHeight), "Minds_HandStrength".Translate(strength.ToString("0.00", CultureInfo.InvariantCulture)));
        Widgets.Label(new Rect(rect.x + half + Gap, y, half, RowHeight), "Minds_HandDays".Translate(days.ToString("0.#", CultureInfo.InvariantCulture)));
        y += RowHeight;
        strength = Widgets.HorizontalSlider(new Rect(rect.x, y, half, RowHeight), strength, MinStrength, MaxStrength, roundTo: 0.05f);
        days = Widgets.HorizontalSlider(new Rect(rect.x + half + Gap, y, half, RowHeight), days, MinDays, MaxDays, roundTo: 0.5f);
        y += RowHeight + Gap;
        if (Widgets.ButtonText(new Rect(rect.x, y, half, ButtonHeight), "Minds_HandBless".Translate()))
        {
            Report(Hand.Bless(pawn, axis, strength, days));
        }
        if (Widgets.ButtonText(new Rect(rect.x + half + Gap, y, half, ButtonHeight), "Minds_HandCurse".Translate()))
        {
            Report(Hand.Curse(pawn, axis, strength, days));
        }
        y += ButtonHeight + Gap;
        int now = Find.TickManager.TicksGame;
        GUI.color = DimColor;
        foreach (HandBias bias in HandComponent.Instance?.Biases.Where(b => b.pawnId == pawn.thingIDNumber && b.expires > now) ?? Enumerable.Empty<HandBias>())
        {
            if (y + RowHeight > rect.yMax)
            {
                break;
            }
            string delta = bias.delta.ToString("+0.00;-0.00", CultureInfo.InvariantCulture);
            Widgets.Label(new Rect(rect.x, y, rect.width, RowHeight), "Minds_HandActiveBias".Translate(Hand.AxisLabel(bias.axis).CapitalizeFirst(), delta, (bias.expires - now).ToStringTicksToPeriod(allowSeconds: false, shortForm: true)));
            y += RowHeight;
        }
        GUI.color = Color.white;
    }
}

public class MainButtonWorker_Hand : MainButtonWorker
{
    public override bool Visible => base.Visible && !StorytellerMode.HandsOff && (StorytellerMode.Active || PlayerStoryteller.Selected);

    public override void Activate()
    {
        if (StorytellerMode.HandsOff)
        {
            return;
        }
        HandWindow open = Find.WindowStack.WindowOfType<HandWindow>();
        if (open != null)
        {
            open.Close();
            return;
        }
        Find.WindowStack.Add(new HandWindow());
    }
}
