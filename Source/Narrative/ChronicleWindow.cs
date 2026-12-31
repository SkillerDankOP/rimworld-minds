using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace WaylithMinds.Narrative;

public class ChronicleWindow : Window
{
    internal const string ExportFolder = "Chronicles";
    private const float TitleHeight = 36f;
    private const float ToolbarHeight = 30f;
    private const float FilterWidth = 200f;
    private const float ExportWidth = 140f;
    private const float ToggleWidth = 240f;
    private const float JumpWidth = 34f;
    private const float TimeWidth = 100f;
    private const float KindWidth = 90f;
    private const float PawnWidth = 110f;
    private const float ColumnGap = 6f;
    private const float RowHeight = 24f;
    private const float RowGap = 4f;
    private const float ScrollbarWidth = 16f;

    private static readonly Color ReasonColor = new(0.68f, 0.68f, 0.68f);

    private readonly List<ChronicleEntry> shown = new();
    private readonly List<float> heights = new();
    private int? pawnFilter;
    private string kindFilter;
    private Vector2 scroll;
    private float listHeight;
    private Chronicle cachedChronicle;
    private int cachedTrims = -1;
    private int cachedCount;
    private float cachedWidth = -1f;
    private bool filterChanged = true;
    private Pawn followPawn;
    private int followFilter = int.MinValue;
    private Thing followSelected;

    public ChronicleWindow() : this(null)
    {
    }

    public ChronicleWindow(int? pawnId)
    {
        pawnFilter = pawnId;
        layer = WindowLayer.GameUI;
        doCloseX = true;
        draggable = true;
        resizeable = true;
        preventCameraMotion = false;
        closeOnClickedOutside = false;
        absorbInputAroundWindow = false;
    }

    public override Vector2 InitialSize => new(900f, 640f);

    public override void DoWindowContents(Rect inRect)
    {
        Text.Font = GameFont.Medium;
        Widgets.Label(new Rect(inRect.x, inRect.y, inRect.width, TitleHeight), "Minds_ChronicleTitle".Translate());
        Text.Font = GameFont.Small;
        Chronicle chronicle = Chronicle.Instance;
        var body = new Rect(inRect.x, inRect.y + TitleHeight, inRect.width, inRect.height - TitleHeight);
        if (chronicle == null)
        {
            Widgets.Label(body, "Minds_ChronicleNoGame".Translate());
            return;
        }
        var toolbar = new Rect(body.x, body.y, body.width, ToolbarHeight);
        var toggles = new Rect(body.x, toolbar.yMax + RowGap, body.width, ToolbarHeight);
        float used = ToolbarHeight * 2f + RowGap * 2f;
        var outer = new Rect(body.x, body.y + used, body.width, body.height - used);
        var view = new Rect(0f, 0f, outer.width - ScrollbarWidth, 0f);
        Refresh(chronicle, view.width);
        Toolbar(toolbar, chronicle);
        Toggles(toggles);
        view.height = Math.Max(listHeight, outer.height);
        if (shown.Count == 0)
        {
            Widgets.Label(outer, "Minds_ChronicleEmpty".Translate());
            return;
        }
        Widgets.BeginScrollView(outer, ref scroll, view);
        float y = 0f;
        for (int i = 0; i < shown.Count; i++)
        {
            float height = heights[i];
            if (y + height >= scroll.y && y <= scroll.y + outer.height)
            {
                Row(new Rect(0f, y, view.width, height), shown[i], i);
            }
            y += height;
        }
        Widgets.EndScrollView();
    }

    private void Toolbar(Rect toolbar, Chronicle chronicle)
    {
        var pawnButton = new Rect(toolbar.x, toolbar.y, FilterWidth, toolbar.height);
        if (Widgets.ButtonText(pawnButton, "Minds_ChroniclePawnFilter".Translate(PawnFilterLabel(chronicle))))
        {
            Find.WindowStack.Add(new FloatMenu(PawnOptions(chronicle)));
        }
        var kindButton = new Rect(pawnButton.xMax + ColumnGap, toolbar.y, FilterWidth, toolbar.height);
        if (Widgets.ButtonText(kindButton, "Minds_ChronicleKindFilter".Translate(kindFilter == null ? "Minds_ChronicleAll".Translate().Resolve() : Chronicle.KindLabel(kindFilter))))
        {
            Find.WindowStack.Add(new FloatMenu(KindOptions(chronicle)));
        }
        var exportButton = new Rect(toolbar.xMax - ExportWidth, toolbar.y, ExportWidth, toolbar.height);
        if (Widgets.ButtonText(exportButton, "Minds_ChronicleExport".Translate()))
        {
            Export();
        }
        Text.Anchor = TextAnchor.MiddleLeft;
        var count = new Rect(kindButton.xMax + ColumnGap * 2f, toolbar.y, exportButton.x - kindButton.xMax - ColumnGap * 3f, toolbar.height);
        Widgets.Label(count, "Minds_ChronicleCount".Translate(shown.Count, chronicle.Entries.Count));
        Text.Anchor = TextAnchor.UpperLeft;
    }

    private void Toggles(Rect row)
    {
        FollowCamera.DoToggle(new Rect(row.x, row.y, ToggleWidth, row.height), FollowTarget());
        var plan = new Rect(row.x + ToggleWidth + ColumnGap, row.y, ToggleWidth, row.height);
        string state = PlanOverlay.Shown ? "Minds_ChronicleOn".Translate().Resolve() : "Minds_ChronicleOff".Translate().Resolve();
        if (Widgets.ButtonText(plan, "Minds_ChroniclePlan".Translate(state)))
        {
            PlanOverlay.Shown = !PlanOverlay.Shown;
        }
        if (Widgets.ButtonText(new Rect(plan.xMax + ColumnGap, row.y, ToggleWidth, row.height), "Minds_ChronicleCustoms".Translate()))
        {
            Find.WindowStack.Add(new Customs.CustomsWindow());
        }
    }

    private Pawn FollowTarget()
    {
        Thing selected = Find.Selector.SingleSelectedThing;
        int filter = pawnFilter ?? int.MinValue;
        if (selected == followSelected && filter == followFilter)
        {
            return followPawn;
        }
        followSelected = selected;
        followFilter = filter;
        followPawn = ResolveFollow(selected);
        return followPawn;
    }

    private Pawn ResolveFollow(Thing selected)
    {
        if (selected is Pawn pawn)
        {
            return pawn;
        }
        if (pawnFilter is not int id || id < 0)
        {
            return null;
        }
        List<Map> maps = Find.Maps;
        for (int m = 0; m < maps.Count; m++)
        {
            IReadOnlyList<Pawn> pawns = maps[m].mapPawns.AllPawnsSpawned;
            for (int i = 0; i < pawns.Count; i++)
            {
                if (pawns[i].thingIDNumber == id)
                {
                    return pawns[i];
                }
            }
        }
        return null;
    }

    private string PawnFilterLabel(Chronicle chronicle)
    {
        if (pawnFilter == null)
        {
            return "Minds_ChronicleAll".Translate().Resolve();
        }
        ChronicleEntry entry = chronicle.Entries.LastOrDefault(e => e.pawnId == pawnFilter.Value);
        return entry != null ? Chronicle.PawnLabel(entry) : pawnFilter.Value < 0 ? "Minds_ChronicleColony".Translate().Resolve() : $"#{pawnFilter.Value}";
    }

    private List<FloatMenuOption> PawnOptions(Chronicle chronicle)
    {
        var options = new List<FloatMenuOption> { new("Minds_ChronicleAll".Translate(), () => SetPawnFilter(null)) };
        var seen = new Dictionary<int, string>();
        for (int i = chronicle.Entries.Count - 1; i >= 0; i--)
        {
            ChronicleEntry entry = chronicle.Entries[i];
            if (!seen.ContainsKey(entry.pawnId))
            {
                seen[entry.pawnId] = Chronicle.PawnLabel(entry);
            }
        }
        foreach (KeyValuePair<int, string> pawn in seen.OrderBy(p => p.Key >= 0).ThenBy(p => p.Value, StringComparer.CurrentCultureIgnoreCase))
        {
            int id = pawn.Key;
            options.Add(new FloatMenuOption(pawn.Value, () => SetPawnFilter(id)));
        }
        return options;
    }

    private List<FloatMenuOption> KindOptions(Chronicle chronicle)
    {
        var options = new List<FloatMenuOption> { new("Minds_ChronicleAll".Translate(), () => SetKindFilter(null)) };
        foreach (string kind in chronicle.Entries.Select(e => e.kind).Distinct().OrderBy(KindOrder))
        {
            string chosen = kind;
            options.Add(new FloatMenuOption(Chronicle.KindLabel(kind), () => SetKindFilter(chosen)));
        }
        return options;
    }

    private static int KindOrder(string kind)
    {
        int index = Array.IndexOf(Chronicle.Kinds, kind);
        return index >= 0 ? index : int.MaxValue;
    }

    private void SetPawnFilter(int? pawnId)
    {
        pawnFilter = pawnId;
        filterChanged = true;
        scroll = Vector2.zero;
    }

    private void SetKindFilter(string kind)
    {
        kindFilter = kind;
        filterChanged = true;
        scroll = Vector2.zero;
    }

    private bool Matches(ChronicleEntry entry)
    {
        return (pawnFilter == null || entry.pawnId == pawnFilter.Value) && (kindFilter == null || entry.kind == kindFilter);
    }

    private void Refresh(Chronicle chronicle, float width)
    {
        List<ChronicleEntry> entries = chronicle.Entries;
        bool rebuild = filterChanged || chronicle != cachedChronicle || chronicle.Trims != cachedTrims || entries.Count < cachedCount || !Mathf.Approximately(width, cachedWidth);
        if (!rebuild && entries.Count == cachedCount)
        {
            return;
        }
        if (rebuild)
        {
            shown.Clear();
            heights.Clear();
            listHeight = 0f;
        }
        int from = rebuild ? 0 : cachedCount;
        filterChanged = false;
        cachedChronicle = chronicle;
        cachedTrims = chronicle.Trims;
        cachedCount = entries.Count;
        cachedWidth = width;
        float textWidth = TextWidth(width);
        var fresh = new List<ChronicleEntry>();
        var freshHeights = new List<float>();
        for (int i = entries.Count - 1; i >= from; i--)
        {
            ChronicleEntry entry = entries[i];
            if (!Matches(entry))
            {
                continue;
            }
            float height = Text.CalcHeight(entry.text, textWidth);
            if (entry.reason != null)
            {
                height += Text.CalcHeight(ReasonLine(entry), textWidth);
            }
            height = Math.Max(height, RowHeight) + RowGap;
            fresh.Add(entry);
            freshHeights.Add(height);
            listHeight += height;
        }
        shown.InsertRange(0, fresh);
        heights.InsertRange(0, freshHeights);
    }

    private static float TextWidth(float width)
    {
        return Math.Max(RowHeight, width - TimeWidth - KindWidth - PawnWidth - JumpWidth - ColumnGap * 4f);
    }

    private static string ReasonLine(ChronicleEntry entry)
    {
        return "Minds_ChronicleReason".Translate(entry.reason).Resolve();
    }

    private void Row(Rect row, ChronicleEntry entry, int index)
    {
        if (index % 2 == 1)
        {
            Widgets.DrawAltRect(row);
        }
        Widgets.DrawHighlightIfMouseover(row);
        float x = row.x;
        Widgets.Label(new Rect(x, row.y, TimeWidth, RowHeight), Chronicle.When(entry.tick));
        x += TimeWidth + ColumnGap;
        Widgets.Label(new Rect(x, row.y, KindWidth, RowHeight), Chronicle.KindLabel(entry.kind).CapitalizeFirst());
        x += KindWidth + ColumnGap;
        Widgets.Label(new Rect(x, row.y, PawnWidth, RowHeight), Chronicle.PawnLabel(entry).Truncate(PawnWidth));
        x += PawnWidth + ColumnGap;
        float textWidth = TextWidth(row.width);
        float textHeight = Text.CalcHeight(entry.text, textWidth);
        Widgets.Label(new Rect(x, row.y, textWidth, textHeight), entry.text);
        if (entry.reason != null)
        {
            string reason = ReasonLine(entry);
            GUI.color = ReasonColor;
            Widgets.Label(new Rect(x, row.y + textHeight, textWidth, Text.CalcHeight(reason, textWidth)), reason);
            GUI.color = Color.white;
        }
        if (entry.pawnId >= 0 || entry.cell != null)
        {
            var jump = new Rect(row.xMax - JumpWidth, row.y, JumpWidth, RowHeight);
            if (Widgets.ButtonText(jump, "Minds_ChronicleJump".Translate()))
            {
                Jump(entry);
            }
            TooltipHandler.TipRegion(jump, "Minds_ChronicleJumpTip".Translate().Resolve());
        }
    }

    private static void Jump(ChronicleEntry entry)
    {
        FollowCamera.Stop();
        GlobalTargetInfo target = JumpTarget(entry);
        if (!CameraJumper.CanJump(target))
        {
            Messages.Message("Minds_ChronicleJumpNone".Translate(), MessageTypeDefOf.RejectInput, historical: false);
            return;
        }
        CameraJumper.TryJumpAndSelect(target, CameraJumper.MovementMode.Cut);
    }

    private static GlobalTargetInfo JumpTarget(ChronicleEntry entry)
    {
        if (entry.pawnId >= 0 && FindThing(entry.pawnId) is Thing thing)
        {
            GlobalTargetInfo adjusted = CameraJumper.GetAdjustedTarget(thing);
            if (adjusted.HasThing)
            {
                return adjusted;
            }
        }
        Map map = Find.CurrentMap is { IsPlayerHome: true } current ? current : Find.AnyPlayerHomeMap;
        return entry.cell is IntVec3 cell && map != null ? new GlobalTargetInfo(cell, map) : GlobalTargetInfo.Invalid;
    }

    private static Thing FindThing(int pawnId)
    {
        foreach (Pawn pawn in PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead)
        {
            if (pawn.thingIDNumber == pawnId && pawn.Spawned)
            {
                return pawn;
            }
        }
        foreach (Map map in Find.Maps)
        {
            foreach (Thing thing in map.listerThings.ThingsInGroup(ThingRequestGroup.Corpse))
            {
                if (thing is Corpse corpse && corpse.InnerPawn?.thingIDNumber == pawnId)
                {
                    return corpse;
                }
            }
        }
        return null;
    }

    private void Export()
    {
        try
        {
            string folder = Path.Combine(GenFilePaths.SavedGamesFolderPath, ExportFolder);
            Directory.CreateDirectory(folder);
            string colony = Faction.OfPlayer?.Name;
            string stem = GenFile.SanitizedFileName(colony.NullOrEmpty() ? "colony" : colony);
            string name = $"{stem}-{DateTime.Now:yyyyMMdd-HHmmss}";
            string path = Path.Combine(folder, name + ".txt");
            for (int copy = 2; File.Exists(path); copy++)
            {
                path = Path.Combine(folder, $"{name}-{copy}.txt");
            }
            var text = new StringBuilder();
            for (int i = shown.Count - 1; i >= 0; i--)
            {
                ChronicleEntry entry = shown[i];
                text.AppendLine("Minds_ChronicleExportLine".Translate(Chronicle.When(entry.tick), Chronicle.KindLabel(entry.kind), Chronicle.PawnLabel(entry), entry.text).Resolve());
                if (entry.reason != null)
                {
                    text.AppendLine("Minds_ChronicleExportReason".Translate(entry.reason).Resolve());
                }
            }
            File.WriteAllText(path, text.ToString());
            Messages.Message("Minds_ChronicleExported".Translate(shown.Count, path), MessageTypeDefOf.TaskCompletion, historical: false);
        }
        catch (Exception e)
        {
            Messages.Message("Minds_ChronicleExportFailed".Translate(e.Message), MessageTypeDefOf.RejectInput, historical: false);
        }
    }
}

public class MainButtonWorker_Chronicle : MainButtonWorker
{
    public override void Activate()
    {
        ChronicleWindow open = Find.WindowStack.WindowOfType<ChronicleWindow>();
        if (open != null)
        {
            open.Close();
            return;
        }
        Find.WindowStack.Add(new ChronicleWindow());
    }
}
