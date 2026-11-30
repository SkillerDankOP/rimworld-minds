using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using WaylithMinds.Colony;
using WaylithMinds.Minds;
using WaylithMinds.Narrative;

namespace WaylithMinds.Storytelling;

internal enum ArrivalKind
{
    Trader,
    Visitors,
}

internal sealed class HandResult
{
    internal bool Ok;
    internal string Error;
    internal string Text;
    internal float Points = -1f;
    internal bool Letter;
    internal int Noticed;
    internal List<Pawn> Arrived = new();

    internal static HandResult Fail(string error)
    {
        return new HandResult { Error = error };
    }
}

internal static class Hand
{
    internal const string ChronicleKind = Chronicle.Hand;
    internal const string WhisperKind = "whisper";
    internal const string NoticeKind = "world";
    internal const string OmenKind = "omen";
    internal const int NoticeImportance = 3;
    internal const int WeatherImportance = 2;
    internal const int MinImportance = 1;
    internal const int MaxImportance = 10;
    internal const float MaxDays = 60f;
    internal const int RaidAttempts = 8;

    internal static int LettersReceived;

    private static readonly FieldInfo CacheTick = AccessTools.Field(typeof(IncidentWorker), "lastCheckCanRunTick");

    internal static Map Map => Find.CurrentMap ?? Find.AnyPlayerHomeMap;

    internal static string Name(Def def)
    {
        return def.label.NullOrEmpty() ? GenText.SplitCamelCase(def.defName) : def.LabelCap.Resolve();
    }

    internal static IIncidentTarget TargetFor(IncidentDef def, Map map)
    {
        if (map != null && def.TargetAllowed(map))
        {
            return map;
        }
        return def.TargetAllowed(Find.World) ? Find.World : null;
    }

    private static IncidentParms DefaultParms(IncidentCategoryDef category, IIncidentTarget target)
    {
        StorytellerComp comp = Find.Storyteller?.storytellerComps?.FirstOrDefault(c => c is StorytellerComp_OnOffCycle);
        return comp != null ? comp.GenerateParms(category, target) : StorytellerUtility.DefaultParmsNow(category, target);
    }

    internal static IncidentParms Parms(IncidentDef def, IIncidentTarget target, float points)
    {
        IncidentParms parms = DefaultParms(def.category, target);
        parms.forced = true;
        if (points > 0f)
        {
            parms.points = points;
        }
        else if (parms.points < 0f && def.pointsScaleable)
        {
            parms.points = StorytellerUtility.DefaultThreatPointsNow(target);
        }
        return parms;
    }

    internal static bool CanFire(IncidentDef def, Map map)
    {
        IIncidentTarget target = TargetFor(def, map);
        if (target == null)
        {
            return false;
        }
        IncidentParms parms = Parms(def, target, -1f);
        return Prepare(def, parms) == null && CanFireNow(def, parms);
    }

    private static bool CanFireNow(IncidentDef def, IncidentParms parms)
    {
        var worker = (IncidentWorker)Activator.CreateInstance(def.workerClass);
        worker.def = def;
        if (Find.TickManager.TicksGame == 0)
        {
            CacheTick.SetValue(worker, -1);
        }
        return worker.CanFireNow(parms);
    }

    private static string Prepare(IncidentDef def, IncidentParms parms)
    {
        if (!(def.Worker is IncidentWorker_Raid worker))
        {
            return null;
        }
        PawnGroupKindDef kind = parms.pawnGroupKind ?? PawnGroupKindDefOf.Combat;
        Rand.PushState(Find.TickManager.TicksGame);
        try
        {
            if (!ResolveFaction(worker, parms))
            {
                return "Minds_HandRaidNoFaction".Translate().Resolve();
            }
            if (parms.faction == null)
            {
                return null;
            }
            if (parms.faction.def.pawnGroupMakers?.Any(maker => maker.kindDef == kind) != true)
            {
                return "Minds_HandRaidNoFaction".Translate().Resolve();
            }
            worker.ResolveRaidStrategy(parms, kind);
            if (parms.raidArrivalMode == null && !worker.TryResolveRaidArriveMode(parms))
            {
                return "Minds_HandRaidNoArrival".Translate().Resolve();
            }
            parms.points = Math.Max(parms.points, parms.raidStrategy.Worker.MinimumPoints(parms.faction, kind) * 1.05f);
            return Place(parms) ? null : "Minds_HandRaidNoSpawn".Translate(Name(parms.raidArrivalMode)).Resolve();
        }
        finally
        {
            Rand.PopState();
        }
    }

    private static bool ResolveFaction(IncidentWorker_Raid worker, IncidentParms parms)
    {
        if (!(worker is IncidentWorker_RaidEnemy))
        {
            return true;
        }
        if (parms.faction != null && parms.faction.HostileTo(Faction.OfPlayer) && (!parms.faction.deactivated || parms.forced))
        {
            return true;
        }
        return PawnGroupMakerUtility.TryGetRandomFactionForCombatPawnGroupWeighted(parms, out parms.faction, f => worker.FactionCanBeGroupSource(f, parms), allowNonHostileToPlayer: true, allowHidden: true, allowDefeated: true)
            || PawnGroupMakerUtility.TryGetRandomFactionForCombatPawnGroupWeighted(parms, out parms.faction, f => worker.FactionCanBeGroupSource(f, parms, desperate: true), allowNonHostileToPlayer: true, allowHidden: true, allowDefeated: true);
    }

    private static bool Place(IncidentParms parms)
    {
        if (parms.raidStrategy == null || parms.raidArrivalMode == null)
        {
            return false;
        }
        if (parms.raidArrivalMode.Worker.TryResolveRaidSpawnCenter(parms))
        {
            return true;
        }
        foreach (PawnsArrivalModeDef mode in parms.raidStrategy.arriveModes ?? new List<PawnsArrivalModeDef>())
        {
            if (mode == parms.raidArrivalMode || !mode.Worker.CanUseWith(parms))
            {
                continue;
            }
            parms.raidArrivalMode = mode;
            parms.spawnCenter = IntVec3.Invalid;
            if (mode.Worker.TryResolveRaidSpawnCenter(parms))
            {
                return true;
            }
        }
        return false;
    }

    private static bool Execute(IncidentWorker worker, IncidentParms parms, bool retry)
    {
        int attempts = retry ? RaidAttempts : 1;
        for (int attempt = 1; attempt <= attempts; attempt++)
        {
            if (worker.TryExecute(parms))
            {
                return true;
            }
            if (attempt < attempts)
            {
                Log.Warning($"{MindsMod.Tag} {worker.def.defName} raised nothing for {parms.faction?.Name} at {parms.points} points, retry {attempt} of {attempts - 1}");
                parms.spawnCenter = IntVec3.Invalid;
                Place(parms);
            }
        }
        return false;
    }

    private static HandResult Pacing(string action, string label)
    {
        string error = HandComponent.Instance?.Refuse(action, label);
        return error == null ? null : HandResult.Fail(error);
    }

    private static void Record(string action)
    {
        HandComponent.Instance?.RecordAction(action);
    }

    internal static HandResult Fire(IncidentDef def, float points = -1f, Faction faction = null, RaidStrategyDef strategy = null, PawnsArrivalModeDef arrival = null, string action = null)
    {
        string name = Name(def);
        string key = action ?? "incident:" + def.defName;
        HandResult refusal = Pacing(key, name);
        if (refusal != null)
        {
            return refusal;
        }
        IIncidentTarget target = TargetFor(def, Map);
        if (target == null)
        {
            return HandResult.Fail("Minds_HandNoTarget".Translate(name).Resolve());
        }
        if (strategy != null && arrival != null && strategy.arriveModes?.Contains(arrival) == false)
        {
            return HandResult.Fail("Minds_HandArrivalMismatch".Translate(Name(strategy), Name(arrival)).Resolve());
        }
        IncidentParms parms = Parms(def, target, points);
        parms.faction = faction;
        parms.raidStrategy = strategy;
        parms.raidArrivalMode = arrival;
        string reason = Prepare(def, parms);
        if (reason != null)
        {
            return HandResult.Fail(reason);
        }
        if (!CanFireNow(def, parms))
        {
            return HandResult.Fail("Minds_HandCannotFire".Translate(name).Resolve());
        }
        var map = target as Map;
        var before = new HashSet<Pawn>(map?.mapPawns.AllPawnsSpawned ?? new List<Pawn>());
        int letters = LettersReceived;
        float requested = parms.points;
        bool raid = def.Worker is IncidentWorker_Raid;
        bool fired;
        try
        {
            fired = Execute(def.Worker, parms, raid);
        }
        catch (Exception e)
        {
            Log.Error($"{MindsMod.Tag} the hand failed to fire {def.defName}: {e}");
            return HandResult.Fail("Minds_HandFailed".Translate(name, e.Message).Resolve());
        }
        if (!fired && raid)
        {
            return HandResult.Fail("Minds_HandRaidNoPawns".Translate(parms.faction?.Name ?? "-", Math.Round(parms.points).ToString(CultureInfo.InvariantCulture)).Resolve());
        }
        if (!fired)
        {
            return HandResult.Fail("Minds_HandDidNotFire".Translate(name).Resolve());
        }
        Record(key);
        var result = new HandResult { Ok = true, Points = requested, Letter = LettersReceived != letters };
        if (map != null)
        {
            result.Arrived = map.mapPawns.AllPawnsSpawned.Where(p => !before.Contains(p)).ToList();
        }
        result.Text = IncidentText(name, requested, parms.faction, parms.raidStrategy, parms.raidArrivalMode);
        Chronicle.Add(ChronicleKind, null, result.Text, null);
        if (!result.Letter && map != null)
        {
            result.Noticed = Notice(map, Plain("Minds_HandMemoryIncident".Translate(def.label.NullOrEmpty() ? name : def.label)), NoticeImportance);
        }
        return result;
    }

    private static string Plain(TaggedString text)
    {
        return text.Resolve().StripTags();
    }

    private static string IncidentText(string name, float points, Faction faction, RaidStrategyDef strategy, PawnsArrivalModeDef arrival)
    {
        string text = points >= 0f
            ? Plain("Minds_HandChronicleIncidentPoints".Translate(name, Math.Round(points).ToString(CultureInfo.InvariantCulture)))
            : Plain("Minds_HandChronicleIncident".Translate(name));
        string details = string.Join(", ", new[] { faction?.Name, strategy == null ? null : Name(strategy), arrival == null ? null : Name(arrival) }.Where(s => !s.NullOrEmpty()));
        return details.NullOrEmpty() ? text : Plain("Minds_HandChronicleDetails".Translate(text, details));
    }

    internal static string AxisLabel(string axis)
    {
        return axis.Replace('_', ' ');
    }

    internal static IncidentDef ArrivalDef(ArrivalKind kind)
    {
        return kind == ArrivalKind.Trader ? IncidentDefOf.TraderCaravanArrival : IncidentDefOf.VisitorGroup;
    }

    internal static bool CanSend(IncidentDef def, Faction faction, Map map)
    {
        return map != null && def.TargetAllowed(map) && def.Worker is IncidentWorker_PawnsArrive worker && worker.FactionCanBeGroupSource(faction, Parms(def, map, -1f), desperate: true);
    }

    private static HandResult Send(IncidentDef def, float points, Faction faction, RaidStrategyDef strategy, PawnsArrivalModeDef arrival, string action)
    {
        if (faction != null && !CanSend(def, faction, Map))
        {
            return HandResult.Fail("Minds_HandCannotSend".Translate(faction.Name, def.label.NullOrEmpty() ? Name(def) : def.label).Resolve());
        }
        return Fire(def, points, faction, strategy, arrival, action);
    }

    internal static HandResult Raid(float points = -1f, Faction faction = null, RaidStrategyDef strategy = null, PawnsArrivalModeDef arrival = null)
    {
        return Send(IncidentDefOf.RaidEnemy, points, faction, strategy, arrival, "raid");
    }

    internal static HandResult Arrival(ArrivalKind kind, Faction faction = null)
    {
        return Send(ArrivalDef(kind), -1f, faction, null, null, "arrival");
    }

    internal static HandResult Weather(WeatherDef def)
    {
        Map map = Map;
        if (map == null)
        {
            return HandResult.Fail("Minds_HandNoMap".Translate().Resolve());
        }
        HandResult refusal = Pacing("weather", Name(def));
        if (refusal != null)
        {
            return refusal;
        }
        map.weatherManager.TransitionTo(def);
        var result = new HandResult { Ok = true, Text = Plain("Minds_HandChronicleWeather".Translate(Name(def))) };
        Chronicle.Add(ChronicleKind, null, result.Text, null);
        Record("weather");
        result.Noticed = Notice(map, Plain("Minds_HandMemoryWeather".Translate(def.label.NullOrEmpty() ? Name(def) : def.label)), WeatherImportance);
        return result;
    }

    private static int Notice(Map map, string text, int importance)
    {
        int count = 0;
        foreach (Pawn pawn in map.mapPawns.FreeColonistsSpawned.ToList())
        {
            if (!pawn.Downed && pawn.Awake() && NarrativeComponent.Remember(pawn, NoticeKind, text, importance, null) != null)
            {
                count++;
            }
        }
        return count;
    }

    private static string CheckMind(Pawn pawn)
    {
        return pawn == null || pawn.Dead || !pawn.RaceProps.Humanlike ? "Minds_HandNoMind".Translate(pawn?.LabelShort ?? "?").Resolve() : null;
    }

    private static string CheckWords(Pawn pawn, string text)
    {
        return CheckMind(pawn) ?? (text.NullOrEmpty() || text.Trim().Length == 0 ? "Minds_HandNoText".Translate().Resolve() : null);
    }

    internal static HandResult Whisper(Pawn pawn, string text, int importance)
    {
        HandResult refusal = Pacing("whisper", "Minds_HandWhisper".Translate().Resolve());
        if (refusal != null)
        {
            return refusal;
        }
        string error = CheckWords(pawn, text);
        if (error != null)
        {
            return HandResult.Fail(error);
        }
        text = text.Trim();
        if (NarrativeComponent.Remember(pawn, WhisperKind, text, importance, null) == null)
        {
            return HandResult.Fail("Minds_HandNoMind".Translate(pawn.LabelShort).Resolve());
        }
        var result = new HandResult { Ok = true, Noticed = 1, Text = Plain("Minds_HandChronicleWhisper".Translate(text)) };
        Chronicle.Add(ChronicleKind, pawn, result.Text, null);
        Record("whisper");
        return result;
    }

    internal static HandResult Omen(Pawn pawn, string text)
    {
        HandResult refusal = Pacing("omen", "Minds_HandOmen".Translate().Resolve());
        if (refusal != null)
        {
            return refusal;
        }
        string error = CheckWords(pawn, text);
        HandComponent hand = HandComponent.Instance;
        if (error != null || hand == null)
        {
            return HandResult.Fail(error ?? "Minds_HandNoMap".Translate().Resolve());
        }
        text = text.Trim();
        hand.AddOmen(pawn, text);
        var result = new HandResult { Ok = true, Text = Plain("Minds_HandChronicleOmen".Translate(text)) };
        Chronicle.Add(ChronicleKind, pawn, result.Text, null);
        Record("omen");
        return result;
    }

    internal static HandResult Bless(Pawn pawn, string axis, float strength, float days)
    {
        return Bias(pawn, axis, Math.Abs(strength), days, "Minds_HandChronicleBless", "bless", "Minds_HandBless");
    }

    internal static HandResult Curse(Pawn pawn, string axis, float strength, float days)
    {
        return Bias(pawn, axis, -Math.Abs(strength), days, "Minds_HandChronicleCurse", "curse", "Minds_HandCurse");
    }

    private static HandResult Bias(Pawn pawn, string axis, float delta, float days, string chronicleKey, string action, string labelKey)
    {
        HandResult refusal = Pacing(action, labelKey.Translate().Resolve());
        if (refusal != null)
        {
            return refusal;
        }
        string error = CheckMind(pawn);
        HandComponent hand = HandComponent.Instance;
        if (error != null || hand == null)
        {
            return HandResult.Fail(error ?? "Minds_HandNoMap".Translate().Resolve());
        }
        if (!PostureContract.Loaded)
        {
            return HandResult.Fail("Minds_HandNoContract".Translate().Resolve());
        }
        if (Array.IndexOf(PostureContract.Axes, axis) < 0)
        {
            return HandResult.Fail("Minds_HandNoAxis".Translate(axis).Resolve());
        }
        float span = PostureContract.AxisMax - PostureContract.AxisMin;
        if (delta == 0f || Math.Abs(delta) > span)
        {
            return HandResult.Fail("Minds_HandBadStrength".Translate(span.ToString("0.##", CultureInfo.InvariantCulture)).Resolve());
        }
        if (!(days > 0f) || days > MaxDays)
        {
            return HandResult.Fail("Minds_HandBadDays".Translate(MaxDays.ToString("0", CultureInfo.InvariantCulture)).Resolve());
        }
        hand.AddBias(pawn, axis, delta, days);
        string signed = delta.ToString("+0.00;-0.00", CultureInfo.InvariantCulture);
        var result = new HandResult { Ok = true, Text = Plain(chronicleKey.Translate(AxisLabel(axis), signed, days.ToString("0.##", CultureInfo.InvariantCulture))) };
        Chronicle.Add(ChronicleKind, pawn, result.Text, null);
        Record(action);
        return result;
    }
}

public class HandOmen : IExposable
{
    public int pawnId = -1;
    public int tick;
    public string text;

    public void ExposeData()
    {
        Scribe_Values.Look(ref pawnId, "pawnId", -1);
        Scribe_Values.Look(ref tick, "tick");
        Scribe_Values.Look(ref text, "text");
    }
}

public class HandBias : IExposable
{
    public int pawnId = -1;
    public string axis;
    public float delta;
    public int expires;

    public void ExposeData()
    {
        Scribe_Values.Look(ref pawnId, "pawnId", -1);
        Scribe_Values.Look(ref axis, "axis");
        Scribe_Values.Look(ref delta, "delta");
        Scribe_Values.Look(ref expires, "expires");
    }
}

public class HandComponent : GameComponent
{
    internal const int PruneInterval = 250;
    internal const int OmenPruneOffset = 163;

    private static HandComponent instance;

    private readonly Game game;
    private List<HandOmen> omens = new();
    private List<HandBias> biases = new();
    private Dictionary<string, int> lastAction = new();
    private bool onboarded;
    private int budgetDay = -1;
    private int budgetUsed;

    public HandComponent(Game game)
    {
        this.game = game;
        instance = this;
    }

    internal static HandComponent Instance => instance != null && instance.game == Current.Game ? instance : null;

    private static int Today => Find.TickManager.TicksGame / GenDate.TicksPerDay;

    internal int BudgetLeft
    {
        get
        {
            int budget = MindsMod.Settings?.handDailyBudget ?? 0;
            return budget <= 0 ? -1 : (Today == budgetDay ? Math.Max(0, budget - budgetUsed) : budget);
        }
    }

    internal string Refuse(string action, string label)
    {
        MindsSettings settings = MindsMod.Settings;
        if (settings == null)
        {
            return null;
        }
        if (StorytellerMode.HandsOff)
        {
            return "Minds_HandHandsOff".Translate().Resolve();
        }
        if (settings.handDailyBudget > 0 && Today == budgetDay && budgetUsed >= settings.handDailyBudget)
        {
            return "Minds_HandBudgetSpent".Translate(settings.handDailyBudget).Resolve();
        }
        if (settings.handCooldownHours > 0f && lastAction.TryGetValue(action, out int last))
        {
            int left = last + (int)(settings.handCooldownHours * GenDate.TicksPerHour) - Find.TickManager.TicksGame;
            if (left > 0)
            {
                return "Minds_HandCooldown".Translate(label, left.ToStringTicksToPeriod(allowSeconds: false, shortForm: true)).Resolve();
            }
        }
        return null;
    }

    internal void RecordAction(string action)
    {
        if (Today != budgetDay)
        {
            budgetDay = Today;
            budgetUsed = 0;
        }
        budgetUsed++;
        lastAction[action] = Find.TickManager.TicksGame;
    }

    internal List<HandOmen> Omens => omens;

    internal List<HandBias> Biases => biases;

    internal void AddOmen(Pawn pawn, string text)
    {
        omens.Add(new HandOmen { pawnId = pawn.thingIDNumber, tick = Find.TickManager.TicksGame, text = text });
    }

    internal List<HandOmen> TakeOmens(int pawnId)
    {
        List<HandOmen> taken = omens.Where(o => o.pawnId == pawnId).ToList();
        if (taken.Count > 0)
        {
            omens.RemoveAll(o => o.pawnId == pawnId);
        }
        return taken;
    }

    internal void AddBias(Pawn pawn, string axis, float delta, float days)
    {
        biases.Add(new HandBias { pawnId = pawn.thingIDNumber, axis = axis, delta = delta, expires = Find.TickManager.TicksGame + (int)(days * GenDate.TicksPerDay) });
    }

    internal void ApplyBias(Pawn pawn, float[] axes)
    {
        if (biases.Count == 0 || PostureContract.Axes == null)
        {
            return;
        }
        int now = Find.TickManager.TicksGame;
        foreach (HandBias bias in biases)
        {
            int index = bias.pawnId == pawn.thingIDNumber && bias.expires > now ? Array.IndexOf(PostureContract.Axes, bias.axis) : -1;
            if (index >= 0 && index < axes.Length)
            {
                axes[index] += bias.delta;
            }
        }
    }

    public override void GameComponentTick()
    {
        if (Compat.Refusal.Blocked)
        {
            return;
        }
        int now = Find.TickManager.TicksGame;
        Onboard();
        if (now % PruneInterval == 0 && biases.Count > 0)
        {
            biases.RemoveAll(b => b.expires <= now);
        }
        if (now % GenDate.TicksPerDay == OmenPruneOffset && omens.Count > 0)
        {
            var alive = new HashSet<int>(PawnsFinder.AllMapsWorldAndTemporary_Alive.Select(p => p.thingIDNumber));
            omens.RemoveAll(o => !alive.Contains(o.pawnId));
        }
    }

    private void Onboard()
    {
        if (onboarded || Hand.Map == null || !(StorytellerMode.Active || PlayerStoryteller.Selected))
        {
            return;
        }
        onboarded = true;
        string title = StorytellerMode.HandsOff ? "Minds_HandsOffLetterTitle" : "Minds_OnboardingLetterTitle";
        string text = StorytellerMode.HandsOff ? "Minds_HandsOffLetterText" : "Minds_OnboardingLetterText";
        Find.LetterStack.ReceiveLetter(title.Translate(), text.Translate(), LetterDefOf.NeutralEvent);
    }

    public override void ExposeData()
    {
        Scribe_Collections.Look(ref omens, "omens", LookMode.Deep);
        Scribe_Collections.Look(ref biases, "biases", LookMode.Deep);
        Scribe_Collections.Look(ref lastAction, "lastAction", LookMode.Value, LookMode.Value);
        Scribe_Values.Look(ref onboarded, "onboarded");
        Scribe_Values.Look(ref budgetDay, "budgetDay", -1);
        Scribe_Values.Look(ref budgetUsed, "budgetUsed");
        if (Scribe.mode == LoadSaveMode.PostLoadInit)
        {
            omens ??= new List<HandOmen>();
            biases ??= new List<HandBias>();
            lastAction ??= new Dictionary<string, int>();
            omens.RemoveAll(o => o == null);
            biases.RemoveAll(b => b == null);
        }
    }
}

[HarmonyPatch(typeof(LetterStack), nameof(LetterStack.ReceiveLetter), typeof(Letter), typeof(string), typeof(int), typeof(bool))]
internal static class HandLetterCountPatch
{
    private static void Postfix()
    {
        Hand.LettersReceived++;
    }
}

[HarmonyPatch(typeof(NarrativeComponent), nameof(NarrativeComponent.AddBias))]
internal static class HandBiasPatch
{
    private static void Postfix(Pawn pawn, float[] axes)
    {
        HandComponent.Instance?.ApplyBias(pawn, axes);
    }
}

[HarmonyPatch(typeof(ReflectionPrompt), nameof(ReflectionPrompt.Build))]
internal static class HandOmenPromptPatch
{
    private static void Prefix(PawnMind mind, out List<MindMemory> __state)
    {
        List<HandOmen> omens = HandComponent.Instance?.TakeOmens(mind.pawnId);
        __state = omens == null || omens.Count == 0
            ? null
            : omens.Select(o => new MindMemory { tick = o.tick, seq = int.MaxValue, kind = Hand.OmenKind, text = o.text, importance = Hand.MaxImportance }).ToList();
        if (__state != null)
        {
            mind.memories.AddRange(__state);
        }
    }

    private static void Finalizer(PawnMind mind, List<MindMemory> __state)
    {
        if (__state != null)
        {
            mind.memories.RemoveAll(__state.Contains);
        }
    }
}
