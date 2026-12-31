using System.Linq;
using RimWorld;
using Verse;
using WaylithMinds.Colony;
using WaylithMinds.Narrative;

namespace WaylithMinds.Society;

public class DepartureRecord : IExposable
{
    public int id = -1;
    public string name;
    public int tick;
    public int decided = -1;
    public string cause;

    public void ExposeData()
    {
        Scribe_Values.Look(ref id, "id", -1);
        Scribe_Values.Look(ref name, "name");
        Scribe_Values.Look(ref tick, "tick");
        Scribe_Values.Look(ref decided, "decided", -1);
        Scribe_Values.Look(ref cause, "cause");
    }
}

internal static class Departures
{
    internal const string DepartureKind = "departure";

    internal static MentalStateDef State
    {
        get
        {
            string name = SocietyConfig.Current?.DepartureState;
            return name == null ? null : DefDatabase<MentalStateDef>.GetNamedSilentFail(name);
        }
    }

    internal static void Lapsed(Pawn pawn, MindGrievance grievance)
    {
        MentalStateDef state = State;
        if (state == null || !pawn.IsFreeColonist || !pawn.Spawned || pawn.Downed || pawn.mindState?.mentalStateHandler == null)
        {
            return;
        }
        string why = "Minds_DepartWhy".Translate(grievance.cause, grievance.answers, grievance.answeredBy.Count == 0 ? "-" : string.Join(", ", grievance.answeredBy)).Resolve();
        if (!pawn.mindState.mentalStateHandler.TryStartMentalState(state, why, forced: true, forceWake: true))
        {
            NarrativeComponent.Count("departure_refused");
            return;
        }
        DecisionRecord.Write(pawn, DepartureKind, "Minds_DoDepart".Translate(grievance.cause).Resolve(), why);
        NarrativeComponent.Count("departure_started");
    }

    internal static void Leaving(Pawn pawn)
    {
        SocietyConfig config = SocietyConfig.Current;
        SocietyComponent state = SocietyComponent.Instance;
        MentalStateDef leaving = State;
        if (config == null || state == null || leaving == null || pawn?.Faction?.IsPlayer != true || pawn.MentalStateDef != leaving || !pawn.Spawned)
        {
            return;
        }
        PawnMind mind = NarrativeComponent.Instance?.MindOf(pawn.thingIDNumber);
        var record = new DepartureRecord
        {
            id = pawn.thingIDNumber, name = pawn.LabelShort, tick = Find.TickManager.TicksGame, cause = mind?.grievance?.cause,
            decided = mind?.grievance?.closed ?? -1,
        };
        state.Departed(record, config.DeparturesKept);
        Map map = pawn.Map;
        Chronicle.Add(Chronicle.Decision, pawn, "Minds_Departed".Translate(pawn.LabelShort, record.cause ?? "-").Resolve(), record.cause);
        string memory = config.DepartureMemory.Replace("{subject}", pawn.LabelShort);
        foreach (Pawn other in ColonyNeeds.ColonistsOf(map).Where(o => o != pawn).OrderBy(o => o.thingIDNumber))
        {
            NarrativeComponent.Remember(other, DepartureKind, memory, config.DepartureImportance, pawn);
        }
        pawn.SetFaction(null);
        NarrativeComponent.Count("departed");
    }
}
