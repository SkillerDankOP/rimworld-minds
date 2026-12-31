using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using WaylithMinds.Narrative;

namespace WaylithMinds.Society;

internal static class Outsiders
{
    internal const string ArrivalKind = "arrived";

    internal static SocietyConfig Config => SocietyConfig.Current;

    internal static bool Arrive(Pawn pawn, PawnMind mind, string status, int now)
    {
        SocietyConfig config = Config;
        bool fresh = mind.seen < 0 || now - mind.seen > (config?.NewVisitTicks ?? 0) || now < mind.seen;
        mind.seen = now;
        if (!fresh)
        {
            return false;
        }
        mind.arrived = now;
        mind.visits++;
        if (status == NarrativeComponent.StatusColonist || config == null)
        {
            return true;
        }
        Values.Form(pawn, mind, now);
        mind.thought = now;
        if (config.ArrivalMemories.TryGetValue(status, out string template))
        {
            NarrativeComponent.Remember(pawn, ArrivalKind, Fill(template, pawn), config.ArrivalImportance, null);
        }
        NarrativeComponent.Count("arrived:" + status);
        return true;
    }

    internal static bool Due(PawnMind mind, string status, int now)
    {
        if (mind.status != status || now - mind.thought >= (Config?.ThinkTicks ?? 0) || now < mind.thought)
        {
            mind.thought = now;
            return true;
        }
        return false;
    }

    internal static string Fill(string template, Pawn pawn)
    {
        return template.Replace("{colony}", Faction.OfPlayer?.Name ?? "the colony").Replace("{faction}", pawn.Faction?.Name ?? "no one").Replace("{name}", pawn.LabelShort);
    }

    internal static Faction Culture(Pawn pawn) => pawn.SlaveFaction ?? pawn.Faction;

    internal static List<Dictionary<string, object>> Roster(Map map)
    {
        NarrativeComponent component = NarrativeComponent.Instance;
        ValuesConfig values = ValuesConfig.Current;
        var rows = new List<Dictionary<string, object>>();
        foreach (Pawn pawn in map.mapPawns.AllPawnsSpawned.Where(p => p.RaceProps.Humanlike && !p.Dead).OrderBy(p => p.thingIDNumber))
        {
            PawnMind mind = component?.MindOf(pawn.thingIDNumber);
            float[] total = mind == null || values == null || mind.values.formed < 0 ? null : Values.Total(mind.values, values);
            rows.Add(new Dictionary<string, object>
            {
                ["id"] = pawn.thingIDNumber,
                ["name"] = pawn.LabelShort,
                ["faction"] = pawn.Faction?.def.defName,
                ["culture_faction"] = Culture(pawn)?.def.defName,
                ["status"] = NarrativeComponent.Status(pawn),
                ["spawned"] = pawn.TickSpawned,
                ["mind"] = mind != null,
                ["arrived"] = mind?.arrived ?? -1,
                ["formed"] = mind?.values.formed ?? -1,
                ["thought"] = mind?.thought ?? -1,
                ["visits"] = mind?.visits ?? 0,
                ["memories"] = mind?.memories.Count ?? 0,
                ["beliefs"] = mind?.beliefs.Count ?? 0,
                ["culture"] = total == null ? null : values.Axes.Select((axis, a) => (axis, a)).ToDictionary(p => p.axis, p => (object)System.Math.Round(mind.values.culture[p.a], 3)),
                ["values"] = total == null ? null : values.Axes.Select((axis, a) => (axis, a)).ToDictionary(p => p.axis, p => (object)System.Math.Round(total[p.a], 3)),
            });
        }
        return rows;
    }
}
