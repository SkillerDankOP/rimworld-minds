using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace WaylithMinds.Narrative;

public class FollowCamera : GameComponent
{
    private const float MapEdge = 2f;
    private const float DriftCells = 0.05f;
    private const float ZoomEpsilon = 0.01f;
    private const float LabelPad = 12f;

    private static FollowCamera instance;

    private readonly Game game;
    private Pawn pawn;
    private Vector3 camera;
    private float zoom;
    private bool fresh;

    public FollowCamera(Game game)
    {
        this.game = game;
        instance = this;
    }

    private static FollowCamera Instance => instance != null && instance.game == Current.Game ? instance : null;

    internal static Pawn Followed => Instance?.pawn;

    internal static void Follow(Pawn pawn)
    {
        FollowCamera follow = Instance;
        if (follow == null || pawn == null || !pawn.Spawned)
        {
            return;
        }
        CameraJumper.TryJump(pawn, CameraJumper.MovementMode.Cut);
        follow.pawn = pawn;
        follow.fresh = true;
    }

    internal static void Stop()
    {
        if (Instance != null)
        {
            Instance.pawn = null;
        }
    }

    internal static void DoToggle(Rect rect, Pawn target)
    {
        Pawn followed = Followed;
        string name = followed?.LabelShort ?? target?.LabelShort ?? "Minds_ChronicleNone".Translate().Resolve();
        TaggedString label = followed != null ? "Minds_ChronicleFollowing".Translate(name) : "Minds_ChronicleFollow".Translate(name);
        if (!Widgets.ButtonText(rect, label.Resolve().Truncate(rect.width - LabelPad)))
        {
            return;
        }
        if (followed != null)
        {
            Stop();
        }
        else if (target != null)
        {
            Follow(target);
        }
        else
        {
            Messages.Message("Minds_ChronicleFollowNoPawn".Translate(), MessageTypeDefOf.RejectInput, historical: false);
        }
    }

    public override void GameComponentUpdate()
    {
        if (pawn == null)
        {
            return;
        }
        Map map = pawn.MapHeld;
        if (map == null || !pawn.Spawned || map != Find.CurrentMap || WorldRendererUtility.WorldSelected)
        {
            if (map == null || !pawn.Spawned || map != Find.CurrentMap)
            {
                pawn = null;
            }
            return;
        }
        Vector3 target = Clamp(map, pawn.DrawPos);
        if (fresh)
        {
            fresh = false;
            Place(map, target);
            return;
        }
        Vector3 live = map.rememberedCameraPos.rootPos;
        bool zoomed = Mathf.Abs(map.rememberedCameraPos.rootSize - zoom) > ZoomEpsilon;
        if (!zoomed && Mathf.Max(Mathf.Abs(live.x - camera.x), Mathf.Abs(live.z - camera.z)) > DriftCells)
        {
            pawn = null;
            return;
        }
        Place(map, target);
    }

    private void Place(Map map, Vector3 target)
    {
        Find.CameraDriver.JumpToCurrentMapLoc(target);
        camera = target;
        zoom = map.rememberedCameraPos.rootSize;
    }

    private static Vector3 Clamp(Map map, Vector3 loc)
    {
        return new Vector3(Mathf.Clamp(loc.x, MapEdge, map.Size.x - MapEdge), 0f, Mathf.Clamp(loc.z, MapEdge, map.Size.z - MapEdge));
    }
}
