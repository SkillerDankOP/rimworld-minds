using System.Collections.Generic;
using UnityEngine;
using Verse;
using WaylithMinds.Narrative;

namespace WaylithMinds.Colony;

public class SettlementOverlay : MapComponent
{
    private static readonly Color DistrictColor = new(0.55f, 1f, 0.45f, 0.8f);

    private readonly List<(string name, List<IntVec3> cells, CellRect rect)> shown = new();
    private SettlementPlan drawn;
    private int revision = -1;

    public SettlementOverlay(Map map) : base(map)
    {
    }

    public override void MapComponentDraw()
    {
        if (!PlanOverlay.Shown)
        {
            return;
        }
        Refresh();
        foreach ((string _, List<IntVec3> cells, CellRect _) in shown)
        {
            GenDraw.DrawFieldEdges(cells, DistrictColor);
        }
    }

    public override void MapComponentOnGUI()
    {
        if (!PlanOverlay.Shown)
        {
            return;
        }
        Refresh();
        CellRect view = Find.CameraDriver.CurrentViewRect;
        Text.Font = GameFont.Tiny;
        GUI.color = DistrictColor;
        foreach ((string name, List<IntVec3> _, CellRect rect) in shown)
        {
            if (rect.Overlaps(view))
            {
                Vector2 at = new Vector3(rect.minX + 0.5f, 0f, rect.maxZ + 0.5f).MapToUIPosition();
                Widgets.Label(new Rect(at.x, at.y, 160f, 20f), ("Minds_District_" + name).CanTranslate() ? ("Minds_District_" + name).Translate().Resolve() : name);
            }
        }
        GUI.color = Color.white;
    }

    private void Refresh()
    {
        SettlementPlan plan = SettlementPlanner.Plan(map);
        if (plan == drawn && (plan?.revision ?? -1) == revision)
        {
            return;
        }
        drawn = plan;
        revision = plan?.revision ?? -1;
        shown.Clear();
        foreach (PlanDistrict district in plan?.districts ?? new List<PlanDistrict>())
        {
            CellRect rect = district.rect.ClipInsideMap(map);
            shown.Add((district.name, new List<IntVec3>(rect.EdgeCells), rect));
        }
    }
}
