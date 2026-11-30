using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;
using WaylithMinds.Colony;

namespace WaylithMinds.Narrative;

public class PlanOverlay : MapComponent
{
    private const int RebuildTicks = 30;
    private const float LabelPad = 4f;
    private const float MinLabelWidth = 48f;
    private static readonly Color RoomColor = new(0.35f, 0.85f, 1f);
    private static readonly Color PlacementColor = new(1f, 0.85f, 0.1f);

    internal static bool Shown;

    private readonly List<List<IntVec3>> roomCells = new();
    private readonly List<IntVec3> placementCells = new();
    private int builtAt = -1;

    public PlanOverlay(Map map) : base(map)
    {
    }

    public override void MapComponentDraw()
    {
        if (!Shown)
        {
            builtAt = -1;
            return;
        }
        Refresh();
        foreach (List<IntVec3> cells in roomCells)
        {
            GenDraw.DrawFieldEdges(cells, RoomColor);
        }
        if (placementCells.Count > 0)
        {
            GenDraw.DrawFieldEdges(placementCells, PlacementColor);
        }
    }

    public override void MapComponentOnGUI()
    {
        ColonyMindComponent state = Shown ? ColonyMindComponent.For(map) : null;
        if (state == null)
        {
            return;
        }
        CellRect view = Find.CameraDriver.CurrentViewRect;
        Text.Font = GameFont.Small;
        foreach (PlannedRoom room in state.rooms)
        {
            string label = ColonyMindComponent.PlanKindLabel(room.role);
            if (!label.NullOrEmpty() && room.rect.Overlaps(view))
            {
                Label(room.rect, label.CapitalizeFirst());
            }
        }
    }

    private static void Label(CellRect room, string text)
    {
        Vector2 center = room.CenterVector3.MapToUIPosition();
        float inside = (room.Width - 2) * UI.CurUICellSize() - LabelPad * 2f;
        float width = Mathf.Min(Text.CalcSize(text).x, Mathf.Max(MinLabelWidth, inside));
        float height = Text.CalcHeight(text, width);
        var box = new Rect(center.x - width / 2f - LabelPad, center.y - height / 2f, width + LabelPad * 2f, height);
        GUI.DrawTexture(box, TexUI.GrayTextBG);
        GUI.color = RoomColor;
        Text.Anchor = TextAnchor.MiddleCenter;
        Widgets.Label(box, text);
        Text.Anchor = TextAnchor.UpperLeft;
        GUI.color = Color.white;
    }

    private void Refresh()
    {
        int now = Find.TickManager.TicksGame;
        if (builtAt >= 0 && now - builtAt < RebuildTicks)
        {
            return;
        }
        builtAt = now;
        roomCells.Clear();
        placementCells.Clear();
        ColonyMindComponent state = ColonyMindComponent.For(map);
        if (state == null)
        {
            return;
        }
        foreach (PlannedRoom room in state.rooms)
        {
            roomCells.Add(new List<IntVec3>(room.rect.Cells));
        }
        foreach (PlannedPlacement placement in state.placements)
        {
            Thing queued = Queued(placement);
            if (queued != null)
            {
                placementCells.AddRange(queued.OccupiedRect().Cells);
            }
        }
    }

    private Thing Queued(PlannedPlacement placement)
    {
        if (placement.def == null || !placement.cell.InBounds(map))
        {
            return null;
        }
        List<Thing> things = placement.cell.GetThingList(map);
        for (int i = 0; i < things.Count; i++)
        {
            if ((things[i] is Blueprint or Frame) && things[i].def.entityDefToBuild == placement.def)
            {
                return things[i];
            }
        }
        return null;
    }
}

public class PlanOverlayState : GameComponent
{
    public PlanOverlayState(Game game)
    {
    }

    public override void FinalizeInit()
    {
        PlanOverlay.Shown = false;
    }
}
