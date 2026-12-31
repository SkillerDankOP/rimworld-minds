using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using RimWorld;
using Verse;
using Verse.AI;
using Verse.AI.Group;
using WaylithMinds.Colony;

namespace WaylithMinds.Narrative;

internal sealed class WhimDef
{
    internal string Kind;
    internal string Description;
    internal string Target;
    internal bool NeedsTarget;
    internal float CooldownDays;
    internal int FromHour;
    internal int ToHour;
    internal string JobName;
    internal string FallbackJobName;
    internal string JoyName;
    internal string InteractionName;
    internal string Effect;
    internal float EffectDays;
    internal float FightChanceFactor = 1f;
    internal float InteractionChance = 1f;
    internal float WishWeight;
    internal List<string> Items = new();
    internal int Count;
    internal List<string> ProtectedWork = new();
    internal int Importance;
    internal string Memory;
    internal string TargetMemory;

    internal JobDef Job;
    internal JobDef FallbackJob;
    internal JoyGiverDef Joy;
    internal InteractionDef Interaction;
    internal List<ThingDef> ItemDefs = new();
    internal string Missing;

    internal bool PawnTarget => Target == Whims.TargetPawn;

    internal bool HourFits(int hour)
    {
        return hour >= FromHour && hour < ToHour;
    }
}

public class MindWhim : IExposable
{
    public string kind;
    public int target = -1;
    public string targetName;
    public string targetDef;
    public string reason;
    public int createdTick;
    public int expiresTick;
    public int nextTryTick;
    public int attempts;
    public string lastFailure;
    internal List<JoyGiverDef> joyGivers;

    public void ExposeData()
    {
        Scribe_Values.Look(ref kind, "kind");
        Scribe_Values.Look(ref target, "target", -1);
        Scribe_Values.Look(ref targetName, "targetName");
        Scribe_Values.Look(ref targetDef, "targetDef");
        Scribe_Values.Look(ref reason, "reason");
        Scribe_Values.Look(ref createdTick, "createdTick");
        Scribe_Values.Look(ref expiresTick, "expiresTick");
        Scribe_Values.Look(ref nextTryTick, "nextTryTick");
        Scribe_Values.Look(ref attempts, "attempts");
        Scribe_Values.Look(ref lastFailure, "lastFailure");
    }
}

public class WhimScheduler : IExposable
{
    public MindWhim pending;
    public Dictionary<string, int> cooldowns = new();
    public int activeJob = -1;
    public string activeKind;
    public int avoidPawn = -1;
    public int avoidUntil = -1;
    public string quitWork;
    public int quitSet;
    public int quitRestore;
    public int quitUntil = -1;
    public string lastKind;
    public int lastTarget = -1;
    public int lastTick = -1;
    public string lastText;

    internal bool OnCooldown(string kind, int now)
    {
        return cooldowns.TryGetValue(kind, out int until) && now < until;
    }

    internal bool Avoids(int other, int now)
    {
        return avoidPawn == other && now < avoidUntil;
    }

    internal bool Quits(string work, int now)
    {
        return quitWork == work && now < quitUntil;
    }

    public void ExposeData()
    {
        Scribe_Deep.Look(ref pending, "pending");
        Scribe_Collections.Look(ref cooldowns, "cooldowns", LookMode.Value, LookMode.Value);
        Scribe_Values.Look(ref activeJob, "activeJob", -1);
        Scribe_Values.Look(ref activeKind, "activeKind");
        Scribe_Values.Look(ref avoidPawn, "avoidPawn", -1);
        Scribe_Values.Look(ref avoidUntil, "avoidUntil", -1);
        Scribe_Values.Look(ref quitWork, "quitWork");
        Scribe_Values.Look(ref quitSet, "quitSet");
        Scribe_Values.Look(ref quitRestore, "quitRestore");
        Scribe_Values.Look(ref quitUntil, "quitUntil", -1);
        Scribe_Values.Look(ref lastKind, "lastKind");
        Scribe_Values.Look(ref lastTarget, "lastTarget", -1);
        Scribe_Values.Look(ref lastTick, "lastTick", -1);
        Scribe_Values.Look(ref lastText, "lastText");
        if (Scribe.mode == LoadSaveMode.PostLoadInit)
        {
            cooldowns ??= new Dictionary<string, int>();
        }
    }
}

internal static class Whims
{
    internal const string FileName = "whims.json";
    internal const string Format = "minds-whims-v1";
    internal const string ChronicleKind = "whim";
    internal const string MemoryKind = "whim";
    internal const string TargetNone = "none";
    internal const string TargetPawn = "pawn";
    internal const string TargetWork = "work";
    internal const string TargetBuild = "build";
    internal const string EffectAvoid = "avoid";
    internal const string EffectQuitWork = "quit_work";
    internal const string EffectBuildWish = "build_wish";
    internal const string EffectLeave = "leave";
    internal const string SocialJobName = "Minds_WhimSocial";
    private static readonly string[] TargetKinds = { TargetNone, TargetPawn, TargetWork, TargetBuild };
    private static readonly string[] Effects = { EffectAvoid, EffectQuitWork, EffectBuildWish, EffectLeave };

    private static readonly object loadLock = new();
    private static List<WhimDef> defs;
    private static Dictionary<string, string> targetHints;
    private static List<string> criticalJobNames;
    private static HashSet<JobDef> criticalJobs;
    private static float pendingDays;
    private static float retryHours;
    private static int maxAttempts;
    private static float wanderRadius;
    private static int dangerRegions;
    private static bool resolved;

    internal static List<WhimDef> All
    {
        get
        {
            lock (loadLock)
            {
                return defs ??= Load();
            }
        }
    }

    internal static int PendingTicks => Ticks(pendingDays);

    internal static WhimDef Get(string kind)
    {
        return kind == null ? null : All.FirstOrDefault(d => d.Kind == kind);
    }

    internal static string Normalize(string kind)
    {
        return kind?.Trim().ToLowerInvariant().Replace(' ', '_').Replace('-', '_');
    }

    internal static string PromptText()
    {
        return string.Join("\n", All.Select(d => $"  - {d.Kind}: {d.Description} (target: {targetHints.GetValueOrDefault(d.Target, d.Target)}{(d.NeedsTarget || d.Target == TargetNone ? "" : ", optional")})"));
    }

    private static int Ticks(float days)
    {
        return (int)(days * GenDate.TicksPerDay);
    }

    private static List<WhimDef> Load()
    {
        string path = Path.Combine(MindsMod.RootDir, "Minds", FileName);
        JsonObject root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new InvalidDataException($"{path} is not a JSON object");
        if ((string)root["format"] != Format || root["whims"] is not JsonArray list)
        {
            throw new InvalidDataException($"{path} is not a {Format} file");
        }
        pendingDays = (float)root["pending_days"];
        retryHours = (float)root["retry_hours"];
        maxAttempts = (int)root["max_attempts"];
        wanderRadius = (float)root["wander_radius"];
        dangerRegions = (int)root["danger_regions"];
        criticalJobNames = Strings(root["critical_jobs"]);
        targetHints = (root["targets"] as JsonObject ?? new JsonObject()).ToDictionary(p => p.Key, p => (string)p.Value);
        var loaded = new List<WhimDef>();
        foreach (JsonObject node in list.OfType<JsonObject>())
        {
            JsonArray hours = node["hours"] as JsonArray ?? throw new InvalidDataException($"{path}: a whim lacks hours");
            var def = new WhimDef
            {
                Kind = (string)node["kind"],
                Description = (string)node["description"],
                Target = (string)node["target"],
                NeedsTarget = (bool)node["needs_target"],
                CooldownDays = (float)node["cooldown_days"],
                FromHour = (int)hours[0],
                ToHour = (int)hours[1],
                JobName = (string)node["job"],
                FallbackJobName = (string)node["fallback_job"],
                JoyName = (string)node["joy"],
                InteractionName = (string)node["interaction"],
                Effect = (string)node["effect"],
                EffectDays = (float?)node["effect_days"] ?? 0f,
                FightChanceFactor = (float?)node["fight_chance_factor"] ?? 1f,
                InteractionChance = (float?)node["interaction_chance"] ?? 1f,
                WishWeight = (float?)node["wish_weight"] ?? 0f,
                Items = Strings(node["items"]),
                Count = (int?)node["count"] ?? 1,
                ProtectedWork = Strings(node["protected_work"]),
                Importance = (int)node["importance"],
                Memory = (string)node["memory"],
                TargetMemory = (string)node["target_memory"],
            };
            if (def.Kind.NullOrEmpty() || !TargetKinds.Contains(def.Target) || (def.Effect != null && !Effects.Contains(def.Effect)) || (def.Effect == null && def.JobName == null))
            {
                throw new InvalidDataException($"{path}: whim {def.Kind} has an unknown target, effect or no job");
            }
            loaded.Add(def);
        }
        return loaded;
    }

    private static List<string> Strings(JsonNode node)
    {
        return (node as JsonArray)?.Select(n => (string)n).Where(s => !s.NullOrEmpty()).ToList() ?? new List<string>();
    }

    internal static void Resolve()
    {
        if (resolved)
        {
            return;
        }
        List<WhimDef> all = All;
        criticalJobs = new HashSet<JobDef>((criticalJobNames ?? new List<string>()).Select(n => DefDatabase<JobDef>.GetNamedSilentFail(n)).Where(d => d != null));
        var skipped = new List<string>();
        foreach (WhimDef def in all)
        {
            def.Job = def.JobName == null ? null : DefDatabase<JobDef>.GetNamedSilentFail(def.JobName);
            def.FallbackJob = def.FallbackJobName == null ? null : DefDatabase<JobDef>.GetNamedSilentFail(def.FallbackJobName);
            def.Joy = def.JoyName == null ? null : DefDatabase<JoyGiverDef>.GetNamedSilentFail(def.JoyName);
            def.Interaction = def.InteractionName == null ? null : DefDatabase<InteractionDef>.GetNamedSilentFail(def.InteractionName);
            def.ItemDefs = (def.Items ?? new List<string>()).Select(n => DefDatabase<ThingDef>.GetNamedSilentFail(n)).Where(d => d != null).ToList();
            def.Missing = MissingData(def);
            if (def.Missing != null)
            {
                skipped.Add($"{def.Kind} ({def.Missing})");
            }
        }
        resolved = true;
        if (skipped.Count > 0)
        {
            Log.Message($"{MindsMod.Tag} whims skipped on this mod list: {string.Join(", ", skipped)}");
        }
    }

    private static string MissingData(WhimDef def)
    {
        if (def.Effect != null)
        {
            return null;
        }
        if (def.InteractionName != null && def.Interaction == null)
        {
            return $"interaction {def.InteractionName} is not loaded";
        }
        if (def.Job == null && def.FallbackJob == null && def.Joy == null)
        {
            return $"job {def.JobName ?? def.FallbackJobName ?? def.JoyName} is not loaded";
        }
        return null;
    }

    internal static bool Leisure(WhimDef def)
    {
        return def != null && (def.InteractionName != null || def.JoyName != null);
    }

    internal static string Schedule(Pawn pawn, PawnMind mind, WhimDef def, int target, string targetName, string targetDef, string reason, int now)
    {
        Resolve();
        string crisis = CrisisPlanner.Crisis(pawn.MapHeld);
        if (crisis != null && Leisure(def))
        {
            NarrativeComponent.Count("whim_held:" + def.Kind);
            return crisis;
        }
        WhimDef chosen = Preferred(pawn, mind, def, crisis != null, now);
        if (chosen != def)
        {
            NarrativeComponent.Count("whim_preferred");
            NarrativeComponent.Count("whim_preferred:" + chosen.Kind);
            reason = Preferences.Reason(mind, Preferences.Whim(chosen.Kind));
            def = chosen;
            target = -1;
            targetName = null;
            targetDef = null;
        }
        mind.whims.pending = new MindWhim
        {
            kind = def.Kind,
            target = target,
            targetName = targetName,
            targetDef = targetDef,
            reason = reason.NullOrEmpty() ? null : reason,
            createdTick = now,
            expiresTick = now + PendingTicks,
            nextTryTick = now,
        };
        NarrativeComponent.Count("whim_scheduled");
        NarrativeComponent.Count("whim_scheduled:" + def.Kind);
        return null;
    }

    private static WhimDef Preferred(Pawn pawn, PawnMind mind, WhimDef def, bool crisis, int now)
    {
        var candidates = new List<string> { Preferences.Whim(def.Kind) };
        int hour = GenLocalDate.HourOfDay(pawn);
        foreach (WhimDef other in All)
        {
            if (other == def || other.Missing != null || other.Target != TargetNone ||!other.HourFits(hour) || mind.whims.OnCooldown(other.Kind, now) || (other.Job == null && other.Joy == null) || (crisis && Leisure(other)))
            {
                continue;
            }
            candidates.Add(Preferences.Whim(other.Kind));
        }
        string best = Preferences.Pick(mind, candidates, Preferences.Whim(def.Kind));
        return best == Preferences.Whim(def.Kind) ? def : Get(best.Substring(Preferences.WhimPrefix.Length));
    }

    internal static Job TryGiveJob(Pawn pawn)
    {
        NarrativeComponent component = NarrativeComponent.Instance;
        if (component == null || !pawn.Spawned || !pawn.IsFreeColonist)
        {
            return null;
        }
        PawnMind mind = component.MindOf(pawn.thingIDNumber);
        MindWhim whim = mind?.whims.pending;
        int now = Find.TickManager.TicksGame;
        if (whim == null || now < whim.nextTryTick)
        {
            return null;
        }
        Resolve();
        WhimDef def = Get(whim.kind);
        if (def == null || now >= whim.expiresTick)
        {
            Drop(mind, whim, def == null ? "unknown" : "expired");
            return null;
        }
        if (def.Missing != null)
        {
            whim.lastFailure = def.Missing;
            Drop(mind, whim, "missing");
            return null;
        }
        if (Leisure(def) && CrisisPlanner.Crisis(pawn.Map) != null)
        {
            Drop(mind, whim, "held");
            return null;
        }
        if (!def.HourFits(GenLocalDate.HourOfDay(pawn)) || !Free(pawn))
        {
            return null;
        }
        whim.attempts++;
        whim.nextTryTick = now + (int)(retryHours * GenDate.TicksPerHour);
        Pawn target = whim.target >= 0 ? FindTarget(pawn, whim.target) : null;
        Job job = null;
        string item = null;
        string joy = null;
        string failure;
        if (def.PawnTarget && def.NeedsTarget && target == null)
        {
            failure = "the target is not here";
        }
        else if (def.Effect != null)
        {
            failure = ApplyEffect(pawn, mind, whim, def, target, now, out item);
        }
        else
        {
            job = MakeJob(pawn, mind, def, whim, ref target, out item, out joy, out string why, out failure);
            if (why != null)
            {
                whim.reason = why;
            }
        }
        if (failure != null || (def.Effect == null && job == null))
        {
            whim.lastFailure = failure ?? "no job";
            if (whim.attempts >= maxAttempts)
            {
                Drop(mind, whim, "failed");
            }
            return null;
        }
        Executed(pawn, mind, whim, def, target, job, item, joy, now);
        return job;
    }

    private static void Drop(PawnMind mind, MindWhim whim, string why)
    {
        mind.whims.pending = null;
        NarrativeComponent.Count($"whim_{why}:{whim.kind}");
    }

    private static bool Free(Pawn pawn)
    {
        if (pawn.Drafted || pawn.Downed || pawn.InMentalState || !pawn.Awake() || pawn.GetLord() != null || pawn.IsBurning())
        {
            return false;
        }
        if (pawn.needs?.food?.CurCategory >= HungerCategory.UrgentlyHungry || pawn.needs?.rest?.CurCategory >= RestCategory.VeryTired)
        {
            return false;
        }
        Job current = pawn.CurJob;
        if (current != null && (current.playerForced || criticalJobs.Contains(current.def)))
        {
            return false;
        }
        return !pawn.mindState.anyCloseHostilesRecently && pawn.Map.dangerWatcher.DangerRating != StoryDanger.High && !PawnUtility.EnemiesAreNearby(pawn, dangerRegions, passDoors: true);
    }

    private static Pawn FindTarget(Pawn pawn, int id)
    {
        foreach (Pawn other in pawn.Map.mapPawns.AllPawnsSpawned)
        {
            if (other.thingIDNumber == id)
            {
                return other != pawn && !other.Dead && other.RaceProps.Humanlike ? other : null;
            }
        }
        return null;
    }

    private static Job MakeJob(Pawn pawn, PawnMind mind, WhimDef def, MindWhim whim, ref Pawn target, out string item, out string joy, out string reason, out string failure)
    {
        item = null;
        joy = null;
        reason = null;
        failure = null;
        switch (def.Kind)
        {
            case "feast":
                return FeastJob(pawn, def, out item, out failure);
            case "steal":
                return StealJob(pawn, def, ref target, out item, out failure);
        }
        if (def.Interaction != null)
        {
            return SocialJob(pawn, def, target, out item, out failure);
        }
        Job job = def.Joy == null ? null : JoyJob(pawn, mind, def, whim, out joy, out reason);
        JobDef cellJob = def.Job ?? def.FallbackJob;
        if (job == null && cellJob != null)
        {
            IntVec3 cell = RCellFinder.RandomWanderDestFor(pawn, pawn.Position, wanderRadius, (p, c, root) => !c.IsForbidden(p), Danger.None);
            if (cell.IsValid && cell != pawn.Position)
            {
                job = JobMaker.MakeJob(cellJob, cell);
            }
        }
        failure = job == null ? "no place to go" : null;
        return job;
    }

    private static Job JoyJob(Pawn pawn, PawnMind mind, WhimDef def, MindWhim whim, out string joy, out string reason)
    {
        joy = null;
        reason = null;
        List<JoyGiverDef> givers = JoyGivers(pawn, whim);
        if (givers.Count == 0)
        {
            return null;
        }
        List<string> options = givers.Select(g => Preferences.Joy(g)).ToList();
        string own = Preferences.Joy(def.Joy);
        string fallback = own != null && options.Contains(own) ? own : options[0];
        string best = Preferences.Pick(mind, options, fallback);
        IEnumerable<string> order = new[] { best }.Concat(options.Where(o => o != best)).Take(NarrativeConfig.Current.PreferenceJoyTries);
        foreach (string option in order)
        {
            JoyGiverDef giver = givers.FirstOrDefault(g => Preferences.Joy(g) == option);
            if (giver == null || !CanGive(giver, pawn))
            {
                continue;
            }
            Job job = giver.Worker.TryGiveJob(pawn);
            if (job == null)
            {
                continue;
            }
            joy = option;
            reason = option == fallback ? null : Preferences.Reason(mind, option);
            NarrativeComponent.Count("preference_joy:" + giver.defName);
            return job;
        }
        return null;
    }

    private static List<JoyGiverDef> JoyGivers(Pawn pawn, MindWhim whim)
    {
        if (whim.joyGivers != null)
        {
            return whim.joyGivers;
        }
        var givers = new List<JoyGiverDef>();
        whim.joyGivers = givers;
        if (pawn.needs?.joy == null)
        {
            return givers;
        }
        foreach (JoyGiverDef giver in DefDatabase<JoyGiverDef>.AllDefsListForReading)
        {
            if (giver.joyKind != null && !pawn.needs.joy.tolerances.BoredOf(giver.joyKind) && CanGive(giver, pawn))
            {
                givers.Add(giver);
            }
        }
        return givers;
    }

    private static bool CanGive(JoyGiverDef giver, Pawn pawn)
    {
        try
        {
            return giver.Worker.CanBeGivenTo(pawn);
        }
        catch (Exception)
        {
            NarrativeComponent.Count("preference_giver_failed:" + giver.defName);
            return false;
        }
    }

    private static Job SocialJob(Pawn pawn, WhimDef def, Pawn target, out string item, out string failure)
    {
        item = null;
        failure = !target.Awake() ? "the target is asleep"
            : !pawn.CanReach(target, PathEndMode.Touch, Danger.Some) ? "the target is out of reach"
            : def.Kind == "court" ? RomanceBlock(pawn, target)
            : def.Kind == "propose" && !pawn.relations.DirectRelationExists(PawnRelationDefOf.Lover, target) ? "not lovers"
            : null;
        JobDef jobDef = def.Job ?? def.FallbackJob;
        if (failure != null || jobDef == null)
        {
            failure ??= $"no job {def.JobName}";
            return null;
        }
        Job job = JobMaker.MakeJob(jobDef, target);
        job.interaction = def.Interaction;
        if (jobDef.defName == SocialJobName && def.ItemDefs.Count > 0 && target.inventory != null)
        {
            Thing thing = ClosestItem(pawn, def.ItemDefs);
            if (thing != null)
            {
                job.targetB = thing;
                job.count = Math.Min(def.Count, thing.stackCount);
                item = Label(thing.def, job.count);
            }
        }
        item ??= "kind words";
        return job;
    }

    private static string RomanceBlock(Pawn pawn, Pawn target)
    {
        AcceptanceReport report = RelationsUtility.RomanceEligiblePair(pawn, target, true);
        return report.Accepted ? null : $"not a fitting partner: {report.Reason}";
    }

    private static Job FeastJob(Pawn pawn, WhimDef def, out string item, out string failure)
    {
        item = null;
        failure = "no fine meal";
        if (!FoodUtility.TryFindBestFoodSourceFor(pawn, pawn, false, out Thing food, out ThingDef foodDef, canRefillDispenser: false, canUseInventory: true, allowCorpse: false))
        {
            return null;
        }
        Pawn holder = (food.ParentHolder as Pawn_InventoryTracker)?.pawn;
        if (food is Building || foodDef?.ingestible == null || foodDef.ingestible.preferability < FoodPreferability.MealSimple || (holder != null && holder != pawn))
        {
            return null;
        }
        Job job = JobMaker.MakeJob(def.Job ?? JobDefOf.Ingest, food);
        job.count = FoodUtility.WillIngestStackCountOf(pawn, foodDef, FoodUtility.GetNutrition(pawn, food, foodDef));
        item = Find.ActiveLanguageWorker.WithIndefiniteArticle(foodDef.label);
        failure = null;
        return job;
    }

    private static Job StealJob(Pawn pawn, WhimDef def, ref Pawn target, out string item, out string failure)
    {
        item = null;
        failure = null;
        Thing loot = target?.inventory?.innerContainer.Where(t => t.def.EverHaulable).OrderByDescending(t => t.MarketValue * t.stackCount).FirstOrDefault();
        if (loot != null && def.Job != null && pawn.CanReach(target, PathEndMode.Touch, Danger.Some))
        {
            Job job = JobMaker.MakeJob(def.Job, loot, target);
            job.count = Math.Min(def.Count, loot.stackCount);
            item = Label(loot.def, job.count) + " from " + target.LabelShort;
            return job;
        }
        target = null;
        Thing stores = ClosestItem(pawn, def.ItemDefs);
        if (stores == null || def.FallbackJob == null)
        {
            failure = "nothing worth taking";
            return null;
        }
        Job take = JobMaker.MakeJob(def.FallbackJob, stores);
        take.count = Math.Min(def.Count, stores.stackCount);
        item = Label(stores.def, take.count) + " from the stores";
        return take;
    }

    private static Thing ClosestItem(Pawn pawn, List<ThingDef> wanted)
    {
        foreach (ThingDef def in wanted)
        {
            Thing thing = GenClosest.ClosestThingReachable(pawn.Position, pawn.Map, ThingRequest.ForDef(def), PathEndMode.ClosestTouch, TraverseParms.For(pawn, Danger.Some),
                validator: t => !t.IsForbidden(pawn) && pawn.CanReserve(t));
            if (thing != null)
            {
                return thing;
            }
        }
        return null;
    }

    private static string Label(ThingDef def, int count)
    {
        return count == 1 ? Find.ActiveLanguageWorker.WithIndefiniteArticle(def.label) : $"{count} {def.label}";
    }

    private static string ApplyEffect(Pawn pawn, PawnMind mind, MindWhim whim, WhimDef def, Pawn target, int now, out string item)
    {
        item = null;
        WhimScheduler state = mind.whims;
        switch (def.Effect)
        {
            case EffectAvoid:
                state.avoidPawn = target.thingIDNumber;
                state.avoidUntil = now + Ticks(def.EffectDays);
                return null;
            case EffectQuitWork:
                return QuitWork(pawn, state, whim, def, now, out item);
            case EffectBuildWish:
                item = whim.targetDef;
                return BuildWish(mind, whim, def, now);
            case EffectLeave:
                return InnerLife.Grieve(pawn, mind, whim, now);
            default:
                return null;
        }
    }

    private static string QuitWork(Pawn pawn, WhimScheduler state, MindWhim whim, WhimDef def, int now, out string item)
    {
        item = null;
        if (pawn.workSettings == null || !pawn.workSettings.EverWork)
        {
            return "does no work";
        }
        bool crisis = CrisisPlanner.Crisis(pawn.Map) != null;
        bool Quittable(WorkTypeDef w)
        {
            return !def.ProtectedWork.Contains(w.defName) && !pawn.WorkTypeIsDisabled(w) && pawn.workSettings.GetPriority(w) > 0 && !(crisis && WorkPlanner.Survival(w));
        }
        WorkTypeDef work = whim.targetDef == null ? null : DefDatabase<WorkTypeDef>.GetNamedSilentFail(whim.targetDef);
        if (work == null || !Quittable(work))
        {
            work = DefDatabase<WorkTypeDef>.AllDefsListForReading.Where(Quittable).OrderBy(w => pawn.workSettings.GetPriority(w)).ThenByDescending(w => w.naturalPriority).FirstOrDefault();
        }
        if (work == null)
        {
            return "no work to drop";
        }
        RestoreWork(pawn, state);
        int was = pawn.workSettings.GetPriority(work);
        int set = Find.PlaySettings.useWorkPriorities && was < Pawn_WorkSettings.LowestPriority ? was + 1 : 0;
        pawn.workSettings.SetPriority(work, set);
        state.quitWork = work.defName;
        state.quitSet = set;
        state.quitRestore = was;
        state.quitUntil = now + Ticks(def.EffectDays);
        item = work.gerundLabel.NullOrEmpty() ? work.labelShort : work.gerundLabel;
        whim.targetName = $"{was} -> {set}";
        return null;
    }

    private static string BuildWish(PawnMind mind, MindWhim whim, WhimDef def, int now)
    {
        if (!BuildPlanner.WishTargets.Contains(whim.targetDef))
        {
            return "unknown build target";
        }
        MindGoal goal = mind.goals.FirstOrDefault(g => g.kind == "build" && g.target == whim.targetDef && !g.fulfilled);
        if (goal == null)
        {
            goal = new MindGoal { kind = "build", target = whim.targetDef, source = whim.reason };
            mind.goals.Add(goal);
        }
        goal.weight = Math.Max(goal.weight, def.WishWeight);
        goal.expires = Math.Max(goal.expires, now + IntentApplier.GoalDays * GenDate.TicksPerDay);
        return null;
    }

    private static void Executed(Pawn pawn, PawnMind mind, MindWhim whim, WhimDef def, Pawn target, Job job, string item, string joy, int now)
    {
        WhimScheduler state = mind.whims;
        state.pending = null;
        state.cooldowns[def.Kind] = now + Ticks(def.CooldownDays);
        NarrativeComponent.Count("whim_executed");
        NarrativeComponent.Count("whim_executed:" + def.Kind);
        if (job != null)
        {
            state.activeJob = job.loadID;
            state.activeKind = def.Kind;
            NarrativeComponent.Count("whim_jobs");
            NarrativeComponent.Count("whim_job:" + job.def.defName);
        }
        string targetLabel = target?.LabelShort ?? whim.targetName ?? "";
        string line = joy != null && joy != Preferences.Joy(def.Joy)
            ? "Minds_WhimRecreate".Translate(PreferenceLabel.Of(joy)).Resolve()
            : ("Minds_Whim_" + def.Kind).Translate(targetLabel, item ?? "").Resolve();
        Chronicle.Add(ChronicleKind, pawn, line, whim.reason);
        NarrativeComponent.Count("whim_chronicle");
        NarrativeComponent.Remember(pawn, MemoryKind, Fill(def.Memory, pawn, targetLabel, item, whim.reason), def.Importance, target);
        if (target != null && !def.TargetMemory.NullOrEmpty())
        {
            NarrativeComponent.Remember(target, MemoryKind, Fill(def.TargetMemory, pawn, targetLabel, item, null), def.Importance, pawn);
        }
        if (target != null && def.Interaction != null && def.Effect == null)
        {
            InnerLife.Answered(pawn, target, now);
        }
        var ran = new List<string> { Preferences.Whim(def.Kind) };
        if (joy != null && PreferenceJobs.OptionOf(job) == null)
        {
            ran.Add(joy);
        }
        mind.preferences.Start(pawn, ran, now);
        state.lastKind = def.Kind;
        state.lastTarget = target?.thingIDNumber ?? -1;
        state.lastTick = now;
        state.lastText = line;
    }

    private static string Fill(string template, Pawn actor, string target, string item, string reason)
    {
        string text = template.Replace("{actor}", actor.LabelShort).Replace("{target}", target).Replace("{item}", item ?? "");
        text = reason.NullOrEmpty() ? text.Replace(": {reason}", ".").Replace("{reason}", "") : text.Replace("{reason}", reason.TrimEnd('.') + ".");
        return text.Trim();
    }

    internal static void Maintain(Pawn pawn, PawnMind mind, int now)
    {
        WhimScheduler state = mind.whims;
        mind.preferences.Settle(pawn, now);
        if (state.quitWork != null && now >= state.quitUntil)
        {
            RestoreWork(pawn, state);
        }
        if (state.avoidPawn >= 0 && now >= state.avoidUntil)
        {
            state.avoidPawn = -1;
        }
        if (state.activeJob >= 0 && pawn.CurJob?.loadID != state.activeJob)
        {
            state.activeJob = -1;
            state.activeKind = null;
        }
    }

    private static void RestoreWork(Pawn pawn, WhimScheduler state)
    {
        WorkTypeDef work = state.quitWork == null ? null : DefDatabase<WorkTypeDef>.GetNamedSilentFail(state.quitWork);
        if (work != null && pawn.workSettings != null && pawn.workSettings.EverWork && pawn.workSettings.GetPriority(work) == state.quitSet && !pawn.WorkTypeIsDisabled(work))
        {
            pawn.workSettings.SetPriority(work, state.quitRestore);
        }
        state.quitWork = null;
        state.quitUntil = -1;
    }

    internal static string ActiveKind(Pawn pawn)
    {
        PawnMind mind = NarrativeComponent.Instance?.MindOf(pawn.thingIDNumber);
        Job job = pawn.CurJob;
        return mind != null && job != null && mind.whims.activeJob == job.loadID ? mind.whims.activeKind : null;
    }

    internal static float FightChanceFactor(Pawn initiator)
    {
        return Get(ActiveKind(initiator))?.FightChanceFactor ?? 1f;
    }

    internal static bool Shuns(Pawn pawn, Pawn other)
    {
        PawnMind mind = NarrativeComponent.Instance?.MindOf(pawn.thingIDNumber);
        int now = Find.TickManager.TicksGame;
        if (mind == null || (!mind.whims.Avoids(other.thingIDNumber, now) && InnerLife.GoalOn(mind, InnerLife.Avoid, other.thingIDNumber, now) == null))
        {
            return false;
        }
        float chance = Get("avoid")?.InteractionChance ?? 0f;
        if (Rand.ChanceSeeded(chance, Gen.HashCombineInt(Gen.HashCombineInt(pawn.thingIDNumber, other.thingIDNumber), now)))
        {
            return false;
        }
        NarrativeComponent.Count("avoid_skipped");
        return true;
    }

    internal static string KindLabel(string kind)
    {
        return (kind ?? "").Replace('_', ' ').CapitalizeFirst();
    }
}

public class JobDriver_MindsWhimSocial : JobDriver
{
    private Pawn Other => (Pawn)job.GetTarget(TargetIndex.A).Thing;

    public override bool TryMakePreToilReservations(bool errorOnFailed)
    {
        return !job.targetB.IsValid || pawn.Reserve(job.targetB, job, 1, job.count, null, errorOnFailed);
    }

    protected override IEnumerable<Toil> MakeNewToils()
    {
        this.FailOnDespawnedOrNull(TargetIndex.A);
        AddFinishAction(_ =>
        {
            if (pawn.carryTracker?.CarriedThing != null)
            {
                pawn.carryTracker.TryDropCarriedThing(pawn.Position, ThingPlaceMode.Near, out Thing _);
            }
        });
        Toil approach = Toils_Interpersonal.GotoInteractablePosition(TargetIndex.A);
        yield return Toils_Jump.JumpIf(approach, () => !job.targetB.IsValid);
        yield return Toils_Goto.GotoThing(TargetIndex.B, PathEndMode.ClosestTouch).FailOnDespawnedNullOrForbidden(TargetIndex.B);
        yield return Toils_Haul.StartCarryThing(TargetIndex.B);
        yield return approach;
        yield return Toils_Interpersonal.WaitToBeAbleToInteract(pawn);
        Toil close = Toils_Interpersonal.GotoInteractablePosition(TargetIndex.A);
        close.socialMode = RandomSocialMode.Off;
        yield return close;
        yield return Toils_General.Do(delegate
        {
            pawn.interactions.TryInteractWith(Other, job.interaction);
            Thing carried = pawn.carryTracker.CarriedThing;
            if (carried != null && Other.inventory != null)
            {
                pawn.carryTracker.innerContainer.TryTransferToContainer(carried, Other.inventory.innerContainer);
            }
        });
    }
}
