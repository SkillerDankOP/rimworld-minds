using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using RimWorld;
using Verse;
using WaylithMinds.Narrative;

namespace WaylithMinds.Colony;

internal sealed class Want
{
    public string Id;
    public string Kind;
    public string Role;
    public string Stat;
    public string Label;
    public int MinStage;
    public int MinColonists;
    public bool Ritual;
    public int CountPer;
    public string Thought;
    public string Reason;
    public List<string> For = new();
    public float Support;
    public string Backers;
}

internal static class Ambition
{
    internal const string FileName = "ambition.json";
    private const string Format = "minds-ambition-v2";
    private static readonly string[] Kinds = { "room", "room_absent" };
    private static List<Want> wants;
    private static string failure;

    internal static bool Ready => failure == null;
    internal static string Failure => failure;
    internal static List<Want> Wants => wants ?? new List<Want>();

    internal static void Ensure()
    {
        if (wants != null || failure != null)
        {
            return;
        }
        string path = Path.Combine(MindsMod.RootDir, "Minds", FileName);
        if (!File.Exists(path))
        {
            failure = $"{FileName} not found at {path}";
            Log.Error($"{MindsMod.Tag} {failure}");
            return;
        }
        try
        {
            Parse(File.ReadAllText(path));
        }
        catch (System.Exception e)
        {
            failure = $"{FileName} did not load: {e.Message}";
            Log.Error($"{MindsMod.Tag} {failure}");
        }
    }

    private static void Parse(string text)
    {
        JsonNode root = JsonNode.Parse(text);
        if ((string)root["format"] != Format || root["wants"] is not JsonArray array)
        {
            throw new InvalidDataException($"not a {Format} file");
        }
        float support = (float?)root["personal"]?["want_support"] ?? 0.5f;
        var families = new HashSet<string>((root["personal"]?["families"] as JsonObject)?.Select(pair => pair.Key) ?? Enumerable.Empty<string>());
        var loaded = new List<Want>();
        foreach (JsonNode node in array)
        {
            var want = new Want
            {
                Id = (string)node["id"] ?? throw new InvalidDataException("a want has no id"),
                Kind = (string)node["kind"] ?? throw new InvalidDataException("a want has no kind"),
                Role = (string)node["role"] ?? throw new InvalidDataException($"{node["id"]} has no role"),
                Stat = (string)node["stat"],
                Label = (string)node["label"],
                MinStage = (int?)node["min_stage"] ?? 0,
                MinColonists = (int?)node["min_colonists"] ?? 0,
                Ritual = (bool?)node["ritual"] ?? false,
                CountPer = (int?)node["count_per"] ?? 0,
                Thought = (string)node["thought"],
                Reason = (string)node["reason"] ?? (string)node["id"],
                For = (node["for"] as JsonArray ?? new JsonArray()).Select(n => (string)n).Where(s => !s.NullOrEmpty()).ToList(),
                Support = (float?)node["support"] ?? support,
            };
            if (want.Thought != null && (want.Thought != ThoughtDefOf.SleptInBarracks.defName || want.Role != RoomRoleDefOf.Bedroom.defName))
            {
                throw new InvalidDataException($"{want.Id}: only a bedroom want is measured, by {ThoughtDefOf.SleptInBarracks.defName}");
            }
            if (!Kinds.Contains(want.Kind))
            {
                throw new InvalidDataException($"{want.Id}: {want.Kind} is not one of {string.Join(", ", Kinds)}");
            }
            if (want.Kind == "room" && (want.Stat.NullOrEmpty() || want.Label.NullOrEmpty()))
            {
                throw new InvalidDataException($"{want.Id}: a room want names a stat and a label");
            }
            if (want.For.Count == 0 || want.For.Any(f => !families.Contains(f)))
            {
                throw new InvalidDataException($"{want.Id}: for must name ambition families from personal.families");
            }
            if (want.Kind == "room")
            {
                RoomSpecs.Threshold(want.Stat, want.Label);
            }
            if (!RoomPlanner.KnownRole(want.Role))
            {
                throw new InvalidDataException($"{want.Id}: {want.Role} is not a room role the planner builds");
            }
            loaded.Add(want);
        }
        wants = loaded;
    }

    internal static List<Want> Unmet(Map map, ColonyNeeds needs, int stage, int now)
    {
        Ensure();
        if (wants == null)
        {
            return new List<Want>();
        }
        bool ritual = HasRitual();
        NarrativeComponent component = NarrativeComponent.Instance;
        var unmet = new List<Want>();
        foreach (Want want in wants)
        {
            if (want.Thought != null)
            {
                if (RoomPlanner.BarracksCost(map, needs.Colonists) > 0f && RoomPlanner.DesignFor(RoomPlanner.Bedroom, map, needs, out _, RoomPlanner.NextBedroomSize(map, needs.Colonists)) != null)
                {
                    unmet.Add(want);
                }
                continue;
            }
            if (want.MinStage > stage || want.MinColonists > needs.Colonists.Count || (want.Ritual && !ritual))
            {
                continue;
            }
            float support = 0f;
            var backers = new List<string>();
            foreach (Pawn pawn in needs.Colonists)
            {
                PawnMind mind = component?.MindOf(pawn.thingIDNumber);
                float backing = mind == null ? 0f : Ambitions.Support(pawn, mind, want.For, want.Role);
                if (backing > 0f)
                {
                    support += backing;
                    backers.Add(pawn.LabelShort);
                }
            }
            if (support < want.Support)
            {
                continue;
            }
            want.Backers = string.Join(", ", backers);
            if (!Met(map, want, needs.Colonists.Count))
            {
                unmet.Add(want);
            }
        }
        return unmet.OrderByDescending(w => w.Backers?.Split(',').Length ?? 0).ToList();
    }

    private static bool Met(Map map, Want want, int colonists)
    {
        RoomRoleDef role = DefDatabase<RoomRoleDef>.GetNamedSilentFail(want.Role);
        if (role == null)
        {
            return false;
        }
        List<Room> rooms = map.regionGrid.AllRooms.Where(room => room.Role == role).ToList();
        if (want.Kind == "room_absent")
        {
            int needed = want.CountPer > 0 ? System.Math.Max(1, colonists / want.CountPer) : 1;
            return rooms.Count >= needed;
        }
        float target = RoomSpecs.Threshold(want.Stat, want.Label);
        RoomStatDef stat = DefDatabase<RoomStatDef>.GetNamedSilentFail(want.Stat);
        return rooms.Any(room => room.GetStat(stat) >= target);
    }

    internal static bool HasRitual()
    {
        Ideo ideo = Faction.OfPlayer?.ideos?.PrimaryIdeo;
        return ideo != null && ideo.PreceptsListForReading.Any(precept => precept is Precept_Ritual);
    }

    internal static bool Measured(string id) => Wants.Any(want => want.Id == id && want.Thought != null);

    internal static RenovationProposal Proposal(Want want, Map map = null, ColonyNeeds needs = null)
    {
        string reason = want.Reason.Translate().Resolve().StripTags();
        return new RenovationProposal
        {
            Kind = want.Kind == "room_absent" ? Renovation.MoreRoom : Renovation.RaiseRoom,
            TargetKind = "room",
            TargetRole = want.Role,
            TargetLabel = want.Role,
            Stat = want.Stat,
            Label = want.Label,
            Want = want.Id,
            Reason = want.Backers.NullOrEmpty() ? reason : "Minds_WantBackedBy".Translate(reason, want.Backers).Resolve().StripTags(),
            EffortTicks = 1f,
            Benefit = want.Thought != null && map != null && needs != null ? RoomPlanner.BarracksCost(map, needs.Colonists) : 1f,
            Count = want.Thought != null && map != null && needs != null ? RoomPlanner.NextBedroomSize(map, needs.Colonists) : 0,
        };
    }
}
