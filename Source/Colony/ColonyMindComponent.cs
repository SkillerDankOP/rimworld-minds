using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using WaylithMinds.Customs;
using WaylithMinds.Narrative;

namespace WaylithMinds.Colony;

public class PlannedPlacement : IExposable
{
    public string kind;
    public ThingDef def;
    public ThingDef stuff;
    public IntVec3 cell;
    public Rot4 rot;
    public int zoneId = -1;
    public int tick;
    public int pawnId = -1;

    public void ExposeData()
    {
        Scribe_Values.Look(ref kind, "kind");
        Scribe_Defs.Look(ref def, "def");
        Scribe_Defs.Look(ref stuff, "stuff");
        Scribe_Values.Look(ref cell, "cell");
        Scribe_Values.Look(ref rot, "rot");
        Scribe_Values.Look(ref zoneId, "zoneId", -1);
        Scribe_Values.Look(ref tick, "tick");
        Scribe_Values.Look(ref pawnId, "pawnId", -1);
    }
}

public class PlannedRoom : IExposable
{
    public string role;
    public CellRect rect;
    public IntVec3 door;
    public Rot4 bedRot;
    public List<IntVec3> bedSlots = new();
    public int tick;
    public int pawnId = -1;

    public void ExposeData()
    {
        Scribe_Values.Look(ref role, "role");
        Scribe_Values.Look(ref rect, "rect");
        Scribe_Values.Look(ref door, "door");
        Scribe_Values.Look(ref bedRot, "bedRot");
        Scribe_Collections.Look(ref bedSlots, "bedSlots", LookMode.Value);
        Scribe_Values.Look(ref tick, "tick");
        Scribe_Values.Look(ref pawnId, "pawnId", -1);
        bedSlots ??= new List<IntVec3>();
    }
}

public class OwnedBill : IExposable
{
    public string id;
    public string kind;
    public int pawnId = -1;
    public string pawnName;
    public string mode;
    public int target;
    public bool suspended;
    public bool pause;
    public int unpause;
    public string need;
    public int held = -1;
    public string queueSettings;

    internal bool Matches(Bill_Production bill)
    {
        return bill.repeatMode?.defName == mode && bill.targetCount == target && bill.suspended == suspended && bill.pauseWhenSatisfied == pause && bill.unpauseWhenYouHave == unpause;
    }

    internal void Take(Bill_Production bill)
    {
        mode = bill.repeatMode?.defName;
        target = bill.targetCount;
        suspended = bill.suspended;
        pause = bill.pauseWhenSatisfied;
        unpause = bill.unpauseWhenYouHave;
    }

    public void ExposeData()
    {
        Scribe_Values.Look(ref id, "id");
        Scribe_Values.Look(ref kind, "kind");
        Scribe_Values.Look(ref pawnId, "pawnId", -1);
        Scribe_Values.Look(ref pawnName, "pawnName");
        Scribe_Values.Look(ref mode, "mode");
        Scribe_Values.Look(ref target, "target");
        Scribe_Values.Look(ref suspended, "suspended");
        Scribe_Values.Look(ref pause, "pause");
        Scribe_Values.Look(ref unpause, "unpause");
        Scribe_Values.Look(ref need, "need");
        Scribe_Values.Look(ref held, "held", -1);
        Scribe_Values.Look(ref queueSettings, "queueSettings");
    }
}

public class ColonyClaim : IExposable
{
    public string kind;
    public int pawnId = -1;
    public int until;

    public void ExposeData()
    {
        Scribe_Values.Look(ref kind, "kind");
        Scribe_Values.Look(ref pawnId, "pawnId", -1);
        Scribe_Values.Look(ref until, "until");
    }
}

public class Cooldowns : IExposable
{
    internal const string Capture = "capture";
    internal const string DefenseWake = "defense_wake";
    internal const string FireAlarm = "fire_alarm";
    internal const string MedicineBill = "medicine_bill";
    internal const string RawFood = "raw_food";
    internal const string Rescue = "rescue";
    internal const string Ritual = "ritual";
    internal const string Care = "care";
    internal const string TreeSpare = "tree_spare";
    internal const string Dose = "dose";
    internal const string Climate = "climate";
    internal const string ClimateWear = "climate_wear";
    internal const string ClimateToggle = "climate_toggle";
    internal const string FoodCrop = "food_crop";
    internal const string ClimateCraft = "climate_craft";
    internal const string ClimateDressed = "climate_dressed";
    internal const string Shelter = "shelter";
    internal const string PowerShed = "power_shed";
    internal const string FieldBlocked = "field_blocked";
    internal const string GreenhouseBlocked = "greenhouse_blocked";
    internal const string Infirmary = "infirmary";
    internal const string InfirmaryBed = "infirmary_bed";
    internal const string InfirmaryFallback = "infirmary_fallback";
    internal const string Production = "production";
    internal const string LabourDay = "labour_day";
    internal const string Growth = "growth";
    internal const string Settlement = "settlement";
    internal const string Stores = "stores";
    internal const string StoresWild = "stores_wild";
    internal const string StoresHaul = "stores_haul";
    private Dictionary<string, int> marks = new();

    internal bool Ready(string kind, int now, int span, int id = -1)
    {
        return !marks.TryGetValue(Key(kind, id), out int tick) || now - tick >= span;
    }

    internal void Mark(string kind, int now, int id = -1)
    {
        marks[Key(kind, id)] = now;
    }

    internal bool Marked(string kind, int id) => marks.ContainsKey(Key(kind, id));

    private static string Key(string kind, int id) => kind + "/" + id;

    public void ExposeData()
    {
        Scribe_Collections.Look(ref marks, "marks", LookMode.Value, LookMode.Value);
        if (Scribe.mode == LoadSaveMode.PostLoadInit)
        {
            marks ??= new Dictionary<string, int>();
        }
    }
}

internal sealed class CookJob
{
    internal int tick;
    internal int id;
    internal string name;
    internal string job;
    internal string target;
}

public class ColonyMindComponent : MapComponent
{
    internal List<PlannedPlacement> placements = new();
    internal List<(ColonyDecision decision, DecisionAttempt attempt)> activeCache;
    internal int activeTick = -1;
    internal string upkeepKind;
    internal int upkeepTarget = -1;
    internal int upkeepTick = -1;
    internal int stageReached;
    internal List<PlannedRoom> rooms = new();
    internal List<ColonyClaim> claims = new();
    internal List<OwnedBill> bills = new();
    internal DecisionJournal journal;
    private string journalData;
    internal List<NeedObservation> needObservations = new();
    internal long needObservationDropped;
    private string needObservationData;
    internal List<WorkAssignment> workAssignments = new();
    private string workAssignmentData;
    internal CapacityState capacityState = new();
    private string capacityData;
    internal int retreatAreaId = -1;
    internal int retreatUntil = -1;
    internal int retreatBy = -1;
    internal int retreatThreat = -1;
    internal CurfewEpisode curfew;
    internal int customHungerSince = -1;
    internal bool customHungerHeard;
    internal int customHuntCost = -1;
    internal int customHuntCostAt = -1;
    internal List<int> wildlifeMarks = new();
    internal int mealsEmptySince = -1;
    internal Cooldowns cooldowns = new();
    internal ShelterMemory shelter = new();
    internal SettlementState settlement = new();
    internal int speakerId = -1;
    internal bool manualByMinds;
    internal Dictionary<int, int> hungrySince = new();
    internal List<int> climateIdled = new();
    internal List<ClimateSwap> climateSwaps = new();
    internal List<PlannedPlacement> fireWatched = new();
    internal int fireSeen = -1;
    internal Dictionary<int, int> careSet = new();
    internal Dictionary<int, RestingFeed> restingFeeds = new();
    internal Dictionary<int, int> bedSet = new();
    internal string researchSet;
    internal readonly List<CookJob> cookJobs = new();
    internal readonly Dictionary<int, int> decisionsBy = new();
    internal readonly Dictionary<string, int> skips = new();
    internal string lastSkip;
    internal int lastSkipTick = -1;
    internal int deliberations;
    internal double deliberationMs;
    internal double deliberationMaxMs;
    internal int asked;
    internal int accepted;
    internal int refused;
    internal int patientsSeen;
    internal float readinessPoints;
    internal float readinessDps;
    internal float readinessHp;
    internal float readinessRange;
    internal float readinessPeakPoints;
    private ColonyView view;
    private int viewTick = -1;
    private ViewDirty viewDirty;
    private int peopleTick = -1;
    private int worldTick = -1;
    private int weatherTick = -1;
    private bool failureLogged;
    private static WorkTypeDef cookWork;
    private const int CookJobCap = 400;

    public ColonyMindComponent(Map map) : base(map)
    {
    }

    internal static bool Enabled => MindsMod.Settings?.colonyPlanner == true && PlannerWeights.Ready && ColonyDecisionContract.Ready && !Compat.Refusal.Blocked;

    internal static ColonyMindComponent For(Map map)
    {
        return map?.GetComponent<ColonyMindComponent>();
    }

    private const int CapacityPhase = 1, WorkPhase = 2, DeliberationPhase = 3, ClimatePhase = 4, FoodPhase = 5, WorldPhase = 6;
    private static readonly int[] PhaseOffsets = { 0, 95, 140, 190, 20, 45, 70 };

    internal int SelectDeadline(int now) => now + TicksUntil(now, CapacityPhase) - 1;

    internal int AllocationDeadline(int now) => now + TicksUntil(now, DeliberationPhase) - 1;

    private int TicksUntil(int now, int phase)
    {
        for (int ahead = 1; ahead <= GenTicks.TickRareInterval; ahead++)
        {
            if (Due(now + ahead, phase)) return ahead;
        }
        return GenTicks.TickRareInterval;
    }

    private bool Due(int now, int phase)
    {
        int offset = phase > 0 ? PhaseOffsets[phase] + (int)((uint)Gen.HashCombineInt(map.uniqueID, 0x5bd1) % 31u) : 0;
        return (now - offset) % GenTicks.TickRareInterval == 0;
    }

    public override void MapComponentTick()
    {
        int now = Find.TickManager.TicksGame;
        bool aligned = now % GenTicks.TickRareInterval == 0;
        if (!Compat.Refusal.Blocked)
        {
            if (aligned)
            {
                if (ColonyDecisionContract.Ready) CapabilityPlanner.Tick(this, now);
                else Skip("planner", "contract_not_ready", now);
            }
            if (Due(now, CapacityPhase) && ColonyDecisionContract.Ready && (!Gym.CapabilityExecutionProbe.Isolated(map) || Gym.CapacityProbe.Enabled)) CapacityPlanner.Tick(this, now);
            if (Due(now, WorkPhase) && ColonyDecisionContract.Ready && (!Gym.CapabilityExecutionProbe.Isolated(map) || Gym.CapabilityExecutionProbe.WorkEnabled)
                && (!Gym.CapacityProbe.Enabled || Gym.CapacityProbe.NativeWorkReady(this))) WorkOpportunities.Tick(this, now);
            if (aligned) ColonyDecisions.Tick(this, now);
            if (selectRun != null && selectRun.Tick != now) CapabilityPlanner.Continue(this, now);
            if (allocationRun != null && allocationRun.Tick != now) WorkPlanner.Continue(this, now);
        }
        if (MindsMod.Settings?.colonyPlanner != true || Compat.Refusal.Blocked || !map.IsPlayerHome)
        {
            return;
        }
        if (!PlannerWeights.Ready || !ColonyDecisionContract.Ready)
        {
            if (!failureLogged)
            {
                failureLogged = true;
                Log.Error($"{MindsMod.Tag} colonist decisions are off: check planner weights and colony decision contract; {PlannerWeights.Failure}");
            }
            return;
        }
        if (aligned)
        {
            if (Gym.GymBoot.Active)
            {
                SampleCookJobs(now);
            }
            if (now % GenDate.TicksPerHour == 0)
            {
                Track(now);
            }
            Watchers.Watch(map, this, now);
        }
        Prefetch(now);
        if (Due(now, DeliberationPhase))
        {
            Deliberation.Tick(map, this, now);
        }
        else if (deliberationQueue.Count > 0)
        {
            Deliberation.Resume(map, this, now);
        }
    }

    internal readonly Queue<int> deliberationQueue = new();
    internal CapabilityPlanner.SelectRun selectRun;
    internal WorkPlanner.AllocationRun allocationRun;

    private void Prefetch(int now)
    {
        if (view == null)
        {
            return;
        }
        int expiring = PlannerWeights.Deliberation.ViewWorldTicks - GenTicks.TickRareInterval;
        if (Due(now, ClimatePhase))
        {
            if (now - ClimatePreparedness.Current(this, view.Needs, now).Tick > expiring)
            {
                view.Needs.Apply(map, ViewDirty.World);
                ClimatePreparedness.Current(this, view.Needs, now, fresh: true);
            }
        }
        else if (Due(now, FoodPhase))
        {
            if (now - FoodSecurity.Current(this, view.Needs, view.Anchor, now).Tick > expiring)
            {
                FoodSecurity.Current(this, view.Needs, view.Anchor, now, fresh: true);
            }
        }
        else if (Due(now, WorldPhase) && (now - worldTick >= expiring || (viewDirty & ViewDirty.World) != 0))
        {
            worldTick = now;
            Reconcile();
            view.Refresh(now, ViewDirty.World);
            viewDirty &= ~ViewDirty.World;
            viewTick = now;
        }
    }

    internal ColonyView View(int now)
    {
        if (view == null)
        {
            Reconcile();
            view = ColonyView.Compute(map, this, now);
            viewTick = now;
            peopleTick = worldTick = weatherTick = now;
            viewDirty = ViewDirty.None;
            return view;
        }
        DeliberationWeights weights = PlannerWeights.Deliberation;
        ViewDirty due = ViewDirty.None;
        if ((viewDirty & ViewDirty.People) != 0 || now - peopleTick >= weights.ViewPeopleTicks)
        {
            due |= ViewDirty.People;
            peopleTick = now;
        }
        if ((viewDirty & ViewDirty.World) != 0 || now - worldTick >= weights.ViewWorldTicks)
        {
            due |= ViewDirty.World;
            worldTick = now;
            Reconcile();
        }
        if ((viewDirty & ViewDirty.Weather) != 0 || now - weatherTick >= weights.ViewWeatherTicks)
        {
            due |= ViewDirty.Weather;
            weatherTick = now;
        }
        if (due != ViewDirty.None)
        {
            view.Refresh(now, due);
            viewDirty &= ~due;
            viewTick = now;
        }
        return view;
    }

    internal void Dirty()
    {
        viewDirty = ViewDirty.All;
    }

    internal void Dirty(ViewDirty parts)
    {
        viewDirty |= parts;
    }

    internal void Skip(string gate, string reason, int now)
    {
        string key = gate + ":" + reason;
        skips[key] = skips.GetValueOrDefault(key) + 1;
        lastSkip = key;
        lastSkipTick = now;
    }

    private void Reconcile()
    {
        var zones = new HashSet<int>(map.zoneManager.AllZones.Select(zone => zone.ID));
        placements.RemoveAll(placement => placement.zoneId >= 0 && !zones.Contains(placement.zoneId));
        placements.RemoveAll(placement => placement.zoneId < 0 && (placement.def == null || !placement.cell.InBounds(map) || !Settled(placement.cell)));
        int now = Find.TickManager.TicksGame;
        claims.RemoveAll(claim => claim.until <= now);
        var live = new HashSet<string>(map.listerBuildings.allBuildingsColonist.OfType<IBillGiver>().Where(giver => giver.BillStack != null)
            .SelectMany(giver => giver.BillStack.Bills).Select(bill => bill.GetUniqueLoadID()));
        bills.RemoveAll(owned => !live.Contains(owned.id));
        var built = new HashSet<int>(map.listerBuildings.allBuildingsColonist.Select(building => building.thingIDNumber));
        climateIdled.RemoveAll(id => !built.Contains(id));
        capacityState.Owned.RemoveAll(owned => owned.Kind == "zone" ? !zones.Contains(owned.Id) : !built.Contains(owned.Id));
    }

    private bool Settled(IntVec3 cell)
    {
        foreach (Thing thing in cell.GetThingList(map))
        {
            if (thing is Blueprint || thing is Frame || thing.def.category == ThingCategory.Building)
            {
                return true;
            }
        }
        return false;
    }

    private void Track(int now)
    {
        bool meals = map.listerThings.ThingsInGroup(ThingRequestGroup.FoodSourceNotPlantOrTree)
            .Any(thing => thing.def.ingestible?.IsMeal == true && thing.Spawned && !thing.IsForbidden(Faction.OfPlayer));
        if (meals)
        {
            mealsEmptySince = -1;
        }
        else if (mealsEmptySince < 0)
        {
            mealsEmptySince = now;
        }
        var alive = new HashSet<int>();
        foreach (Pawn colonist in ColonyNeeds.ColonistsOf(map))
        {
            alive.Add(colonist.thingIDNumber);
            Need_Food food = colonist.needs?.food;
            if (food == null || food.CurCategory < HungerCategory.Hungry)
            {
                hungrySince.Remove(colonist.thingIDNumber);
            }
            else if (!hungrySince.ContainsKey(colonist.thingIDNumber))
            {
                hungrySince[colonist.thingIDNumber] = now;
            }
        }
        foreach (int id in hungrySince.Keys.Where(id => !alive.Contains(id)).ToList())
        {
            hungrySince.Remove(id);
        }
        ClimatePreparedness.Track(map);
    }

    private void SampleCookJobs(int now)
    {
        cookWork ??= DefDatabase<WorkTypeDef>.GetNamedSilentFail("Cooking");
        if (cookWork == null)
        {
            return;
        }
        foreach (Pawn pawn in map.mapPawns.FreeColonists)
        {
            if (pawn.Dead || pawn.workSettings?.EverWork != true)
            {
                continue;
            }
            int priority = pawn.workSettings.GetPriority(cookWork);
            if (priority <= 0 || priority > 2)
            {
                continue;
            }
            cookJobs.Add(new CookJob
            {
                tick = now,
                id = pawn.thingIDNumber,
                name = pawn.LabelShort,
                job = pawn.CurJobDef?.defName ?? "-",
                target = pawn.CurJob?.targetA.Thing?.LabelShort ?? "-",
            });
        }
        int cutoff = now - GenDate.TicksPerHour;
        int stale = 0;
        while (stale < cookJobs.Count && cookJobs[stale].tick < cutoff)
        {
            stale++;
        }
        if (stale > 0)
        {
            cookJobs.RemoveRange(0, stale);
        }
        if (cookJobs.Count > CookJobCap)
        {
            cookJobs.RemoveRange(0, cookJobs.Count - CookJobCap);
        }
    }

    internal void Record(string kind, BuildableDef def, ThingDef stuff, IntVec3 cell, Rot4 rot, int now, int zoneId = -1, int pawnId = -1)
    {
        placements.Add(new PlannedPlacement { kind = kind, def = def as ThingDef, stuff = stuff, cell = cell, rot = rot, zoneId = zoneId, tick = now, pawnId = pawnId });
    }

    internal bool Claimed(string kind, Pawn pawn, int now)
    {
        return claims.Any(claim => claim.kind == kind && claim.pawnId != pawn.thingIDNumber && claim.until > now);
    }

    internal void Claim(string kind, Pawn pawn, int until)
    {
        claims.RemoveAll(claim => claim.kind == kind);
        claims.Add(new ColonyClaim { kind = kind, pawnId = pawn.thingIDNumber, until = until });
    }

    internal OwnedBill Owned(Bill bill)
    {
        string id = bill.GetUniqueLoadID();
        return bills.FirstOrDefault(owned => owned.id == id);
    }

    internal static string PlanKindLabel(string kind)
    {
        return ("Minds_PlanKind_" + kind).TryTranslate(out TaggedString label) ? label.Resolve() : kind;
    }

    private static string Json<T>(T value) => System.Text.Json.JsonSerializer.Serialize(value, ColonyDecisionContract.Json);

    private static List<NeedObservation> RestoreNeeds(string json, long dropped)
    {
        List<NeedObservation> restored = System.Text.Json.JsonSerializer.Deserialize<List<NeedObservation>>(json, ColonyDecisionContract.Json) ?? new();
        if (restored.Count > ColonyDecisionContract.Current.Execution.MaxMonitorRecords
            || restored.Any(o => o == null || o.Actor < 0 || string.IsNullOrWhiteSpace(o.Goal)
                || o.Tick < 0 || o.NextQuery < 0 || !double.IsFinite(o.UnmetTicks) || o.UnmetTicks < 0d
                || !float.IsFinite(o.Severity) || o.Severity < 0f || o.Severity > 1f
                || !float.IsFinite(o.Demand) || o.Demand < 0f || o.Demand > 1f || !float.IsFinite(o.Current) || !float.IsFinite(o.Rate)
                || o.Epoch < 0 || !float.IsFinite(o.ProjectedDeficit))
            || restored.Select(o => (o.Actor, o.Goal)).Distinct().Count() != restored.Count || dropped < 0)
            throw new System.IO.InvalidDataException("invalid saved capability observations");
        return restored;
    }

    private static List<WorkAssignment> RestoreWork(string json)
    {
        List<WorkAssignment> restored = System.Text.Json.JsonSerializer.Deserialize<List<WorkAssignment>>(json, ColonyDecisionContract.Json) ?? new();
        if (restored.Count > ColonyDecisionContract.Current.WorkOpportunities.MaxRecords
            || restored.Any(w => w == null || w.Actor < 0 || w.Cursor < 0 || w.NextScan < 0 || w.Completed < 0 || w.Interrupted < 0
                || w.Offsets == null || w.Offsets.Count > ColonyDecisionContract.Current.WorkOpportunities.MaxGivers * 2 || w.Offsets.Any(p => p.Value < 0)
                || w.Active && (string.IsNullOrWhiteSpace(w.Work) || w.Before < 0 || w.Set != 1 || w.Until <= w.Issued))
            || restored.Select(w => w.Actor).Distinct().Count() != restored.Count)
            throw new System.IO.InvalidDataException("invalid saved work assignments");
        foreach (WorkAssignment assignment in restored) OutcomeLearning.Validate(assignment.Forecast, assignment.Outcome);
        return restored;
    }

    internal string RoundTripFault()
    {
        var sections = new (string name, string json, System.Func<string, string> reload)[]
        {
            ("capacity", Json(capacityState), json => Json(CapacityState.Restore(json))),
            ("journal", journal?.Serialize(), json => DecisionJournal.Restore(json).Serialize()),
            ("needs", Json(needObservations), json => Json(RestoreNeeds(json, needObservationDropped))),
            ("work", Json(workAssignments), json => Json(RestoreWork(json))),
        };
        foreach (var (name, json, reload) in sections.Where(s => s.json != null))
        {
            try
            {
                if (reload(json) != json) return $"{name} changes across reload";
            }
            catch (System.Exception error)
            {
                return $"{name}: {error.Message}";
            }
        }
        return null;
    }

    private const int RejectedExcerpt = 400;

    internal bool workOrphaned;

    private T Section<T>(string name, string json, System.Func<string, T> restore, T fresh)
    {
        try
        {
            return restore(json);
        }
        catch (System.Exception error)
        {
            string excerpt = json.Length > RejectedExcerpt ? json.Substring(0, RejectedExcerpt) + "..." : json;
            Log.Error($"{MindsMod.Tag} colony section {name} rejected on load and reset: {error.Message}; saved value {excerpt}");
            workOrphaned |= name is "work" or "journal";
            return fresh;
        }
    }

    public override void ExposeData()
    {
        if (Scribe.mode == LoadSaveMode.Saving)
        {
            journalData = journal?.Serialize();
            needObservationData = Json(needObservations);
            workAssignmentData = Json(workAssignments);
            capacityData = Json(capacityState);
            string fault = RoundTripFault();
            if (fault != null) Log.Error($"{MindsMod.Tag} saved colony state will not reload: {fault}");
        }
        Scribe_Values.Look(ref journalData, "decisionJournal");
        Scribe_Values.Look(ref needObservationData, "capabilityNeeds");
        Scribe_Values.Look(ref workAssignmentData, "workOpportunities");
        Scribe_Values.Look(ref capacityData, "capacityPlanner");
        if (Scribe.mode == LoadSaveMode.PostLoadInit && capacityData != null)
        {
            capacityState = Section("capacity", capacityData, CapacityState.Restore, new CapacityState());
            capacityData = null;
        }
        Scribe_Values.Look(ref needObservationDropped, "capabilityNeedsDropped");
        if (Scribe.mode == LoadSaveMode.PostLoadInit && journalData != null)
        {
            journal = Section("journal", journalData, DecisionJournal.Restore, null);
            journalData = null;
        }
        if (Scribe.mode == LoadSaveMode.PostLoadInit && needObservationData != null)
        {
            needObservations = Section("needs", needObservationData, json => RestoreNeeds(json, needObservationDropped), null);
            if (needObservations == null)
            {
                needObservations = new();
                needObservationDropped = 0;
            }
            needObservationData = null;
        }
        if (Scribe.mode == LoadSaveMode.PostLoadInit && workAssignmentData != null)
        {
            workAssignments = Section("work", workAssignmentData, RestoreWork, new List<WorkAssignment>());
            workAssignmentData = null;
        }
        Scribe_Collections.Look(ref placements, "placements", LookMode.Deep);
        Scribe_Collections.Look(ref rooms, "rooms", LookMode.Deep);
        Scribe_Collections.Look(ref claims, "claims", LookMode.Deep);
        Scribe_Collections.Look(ref bills, "bills", LookMode.Deep);
        Scribe_Values.Look(ref retreatAreaId, "retreatAreaId", -1);
        Scribe_Values.Look(ref retreatUntil, "retreatUntil", -1);
        Scribe_Values.Look(ref retreatBy, "retreatBy", -1);
        Scribe_Values.Look(ref retreatThreat, "retreatThreat", -1);
        Scribe_Deep.Look(ref curfew, "customCurfew");
        Scribe_Values.Look(ref customHungerSince, "customHungerSince", -1);
        Scribe_Values.Look(ref customHungerHeard, "customHungerHeard");
        Scribe_Values.Look(ref customHuntCost, "customHuntCost", -1);
        Scribe_Values.Look(ref customHuntCostAt, "customHuntCostAt", -1);
        Scribe_Values.Look(ref mealsEmptySince, "mealsEmptySince", -1);
        Scribe_Deep.Look(ref cooldowns, "cooldowns");
        Scribe_Values.Look(ref speakerId, "speakerId", -1);
        Scribe_Values.Look(ref stageReached, "stageReached");
        Scribe_Values.Look(ref manualByMinds, "manualByMinds");
        Scribe_Values.Look(ref readinessPoints, "readinessPoints");
        Scribe_Values.Look(ref readinessDps, "readinessDps");
        Scribe_Values.Look(ref readinessHp, "readinessHp");
        Scribe_Values.Look(ref readinessRange, "readinessRange");
        Scribe_Values.Look(ref readinessPeakPoints, "readinessPeakPoints");
        Scribe_Collections.Look(ref hungrySince, "hungrySince", LookMode.Value, LookMode.Value);
        Scribe_Collections.Look(ref wildlifeMarks, "wildlifeMarks", LookMode.Value);
        Scribe_Collections.Look(ref climateIdled, "climateIdled", LookMode.Value);
        Scribe_Collections.Look(ref climateSwaps, "climateSwaps", LookMode.Deep);
        Scribe_Collections.Look(ref fireWatched, "fireWatched", LookMode.Deep);
        Scribe_Values.Look(ref fireSeen, "fireSeen", -1);
        Scribe_Deep.Look(ref shelter, "shelter");
        shelter ??= new ShelterMemory();
        Scribe_Deep.Look(ref settlement, "settlement");
        settlement ??= new SettlementState();
        Scribe_Collections.Look(ref careSet, "careSet", LookMode.Value, LookMode.Value);
        Scribe_Collections.Look(ref restingFeeds, "restingFeeds", LookMode.Value, LookMode.Deep);
        Scribe_Collections.Look(ref bedSet, "bedSet", LookMode.Value, LookMode.Value);
        Scribe_Values.Look(ref researchSet, "researchSet");
        if (Scribe.mode == LoadSaveMode.PostLoadInit)
        {
            careSet ??= new Dictionary<int, int>();
            restingFeeds ??= new Dictionary<int, RestingFeed>();
            bedSet ??= new Dictionary<int, int>();
            fireWatched ??= new List<PlannedPlacement>();
            wildlifeMarks ??= new List<int>();
            placements ??= new List<PlannedPlacement>();
            rooms ??= new List<PlannedRoom>();
            claims ??= new List<ColonyClaim>();
            bills ??= new List<OwnedBill>();
            hungrySince ??= new Dictionary<int, int>();
            climateIdled ??= new List<int>();
            climateSwaps ??= new List<ClimateSwap>();
            cooldowns ??= new Cooldowns();
        }
    }
}
