using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using RimWorld;
using UnityEngine;
using Verse;
using WaylithMinds.Colony;
using WaylithMinds.Gym;

namespace WaylithMinds.Narrative;

internal sealed class BeliefRule
{
    internal string Word;
    internal float Delta;
    internal string Memory;
}

internal sealed class NarrativeConfig
{
    internal const string FileName = "narrative.json";
    internal const string Format = "minds-narrative-v1";
    private static readonly object loadLock = new();
    private static NarrativeConfig current;

    internal int TalksPerDay;
    internal int BeliefsPerPawn;
    internal int EndpointBackoffStartSeconds;
    internal int EndpointBackoffCapSeconds;
    internal int ReflectionStaleTicks;
    internal int TalkStaleTicks;
    internal int ReflectionMaxTokens;
    internal int TalkMaxTokens;
    internal int SpeechStaggerTicks;
    internal int SpeechGapTicks;
    internal int SpeechPerDay;
    internal int SpeechChars;
    internal float SpeechMoteSeconds;
    internal int SpeechWakeTicks;
    internal int SpeechFreshTicks;
    internal int ScheduleTicks;
    internal float PromptMsPerSchedule;
    internal int ReflectionHour;
    internal int MinNewMemories;
    internal int MaxDaysWithoutReflection;
    internal int PairTalkTicks;
    internal int RumourTicks;
    internal int BeliefEventTicks;
    internal int NightFrom;
    internal int NightTo;
    internal int NightWorkTicks;
    internal int FightSamples;
    internal int SocialDefault;
    internal Dictionary<string, int> Social;
    internal int LetterDefault;
    internal Dictionary<string, int> Letter;
    internal int Death;
    internal int Quest;
    internal int QuestAccepter;
    internal Dictionary<string, int> Talk;
    internal int TalkWhim;
    internal int Witness;
    internal int RumourMin;
    internal int RumourDrop;
    internal int Precept;
    internal int PreceptWitness;
    internal int MemoryCap;
    internal float MemoryFold;
    internal int BiographyChars;
    internal float PreferenceOptimism;
    internal int PreferenceWindowTicks;
    internal float PreferenceMoodScale;
    internal float PreferenceThreshold;
    internal int PreferenceMinSamples;
    internal int PreferenceShown;
    internal int PreferenceJoyTries;
    internal string PreceptMemory;
    internal string PreceptWitnessMemory;
    internal Dictionary<string, List<string>> ConductIssues;
    internal int MaxGenes;
    internal int PreceptChars;
    internal string TalkMemory;
    internal string HearsayMemory;
    internal Dictionary<string, string> Terms;
    internal readonly Dictionary<string, string> Opposites = new();
    internal readonly List<string> Words = new();
    internal float WitnessRadius;
    internal int ThreatRegions;
    internal float ShownConfidence;
    internal List<string> FleeJobs;
    internal List<string> FightJobs;
    internal Dictionary<string, BeliefRule> Events;
    internal Dictionary<string, BeliefRule> Interactions;
    internal Dictionary<string, string> JobEvents;
    internal int RescuedImportance;
    internal string RescuedMemory;
    internal List<string> IdleJobs;
    internal int IdleSamples;
    internal float BetrayalOpinion;
    internal int BetrayalImportance;
    internal string BetrayalMemory;
    internal List<string> BetrayalWords;
    internal Dictionary<string, Dictionary<string, float>> Regard;
    internal Dictionary<string, Dictionary<string, float>> KindBeliefs;
    internal int SenseRepeatTicks;
    internal List<HardshipRule> Hardships;
    internal string DownedMemory;
    internal int DownedImportance;

    internal static NarrativeConfig Current => Volatile.Read(ref current) ?? LoadOnce();

    private static NarrativeConfig LoadOnce()
    {
        lock (loadLock)
        {
            if (current == null)
            {
                Volatile.Write(ref current, Load(Path.Combine(MindsMod.RootDir, "Minds", FileName)));
            }
            return current;
        }
    }

    private static NarrativeConfig Load(string path)
    {
        JsonObject root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new InvalidDataException($"{path} is not a JSON object");
        if ((string)root["format"] != Format)
        {
            throw new InvalidDataException($"{path} is not a {Format} file");
        }
        JsonNode Need(JsonObject group, string key)
        {
            return group?[key] ?? throw new InvalidDataException($"{path}: missing {key}");
        }
        JsonObject Group(string key)
        {
            return Need(root, key) as JsonObject ?? throw new InvalidDataException($"{path}: {key} is not an object");
        }
        Dictionary<string, int> Table(JsonObject group, string key)
        {
            return (Need(group, key) as JsonObject ?? throw new InvalidDataException($"{path}: {key} is not an object")).ToDictionary(p => p.Key, p => (int)p.Value);
        }
        Dictionary<string, BeliefRule> Rules(JsonObject group, string key)
        {
            return (Need(group, key) as JsonObject ?? throw new InvalidDataException($"{path}: {key} is not an object")).ToDictionary(p => p.Key, p => new BeliefRule
            {
                Word = (string)Need(p.Value as JsonObject, "word"),
                Delta = (float)Need(p.Value as JsonObject, "delta"),
                Memory = (string)(p.Value as JsonObject)?["memory"],
            });
        }
        Dictionary<string, Dictionary<string, float>> Nested(JsonObject group, string key)
        {
            return (Need(group, key) as JsonObject ?? throw new InvalidDataException($"{path}: {key} is not an object")).ToDictionary(p => p.Key,
                p => (p.Value as JsonObject ?? throw new InvalidDataException($"{path}: {key}.{p.Key} is not an object")).ToDictionary(q => q.Key, q => (float)q.Value));
        }
        int Ticks(JsonObject group, string key, int unit)
        {
            return (int)((float)Need(group, key) * unit);
        }
        JsonObject budgets = Group("budgets");
        JsonObject endpoint = Group("endpoint");
        JsonObject speech = Group("speech");
        JsonObject cadences = Group("cadences");
        JsonObject importance = Group("importance");
        JsonObject memories = Group("memories");
        JsonObject identity = Group("identity");
        JsonObject beliefs = Group("beliefs");
        JsonObject preferences = Group("preferences");
        JsonObject senses = Group("senses");
        JsonObject downed = Need(senses, "downed") as JsonObject;
        JsonArray night = Need(cadences, "night_hours") as JsonArray;
        var config = new NarrativeConfig
        {
            TalksPerDay = (int)Need(budgets, "conversations_per_day"),
            BeliefsPerPawn = (int)Need(budgets, "beliefs_per_pawn"),
            EndpointBackoffStartSeconds = (int)Need(endpoint, "backoff_start_seconds"),
            EndpointBackoffCapSeconds = (int)Need(endpoint, "backoff_cap_seconds"),
            ReflectionStaleTicks = Ticks(Need(endpoint, "stale_hours") as JsonObject, LlmRequest.KindReflection, GenDate.TicksPerHour),
            TalkStaleTicks = Ticks(Need(endpoint, "stale_hours") as JsonObject, LlmRequest.KindConversation, GenDate.TicksPerHour),
            ReflectionMaxTokens = (int)Need(Need(endpoint, "max_tokens") as JsonObject, LlmRequest.KindReflection),
            TalkMaxTokens = (int)Need(Need(endpoint, "max_tokens") as JsonObject, LlmRequest.KindConversation),
            SpeechStaggerTicks = (int)Need(speech, "stagger_ticks"),
            SpeechGapTicks = (int)Need(speech, "gap_ticks"),
            SpeechPerDay = (int)Need(speech, "lines_per_day"),
            SpeechChars = (int)Need(speech, "chars"),
            SpeechMoteSeconds = (float)Need(speech, "mote_seconds"),
            SpeechWakeTicks = (int)Need(speech, "wake_ticks"),
            SpeechFreshTicks = Ticks(speech, "fresh_hours", GenDate.TicksPerHour),
            ScheduleTicks = (int)Need(cadences, "schedule_ticks"),
            PromptMsPerSchedule = (float)Need(cadences, "prompt_ms_per_schedule"),
            ReflectionHour = (int)Need(cadences, "reflection_hour"),
            MinNewMemories = (int)Need(cadences, "min_new_memories"),
            MaxDaysWithoutReflection = (int)Need(cadences, "max_days_without_reflection"),
            PairTalkTicks = Ticks(cadences, "pair_talk_hours", GenDate.TicksPerHour),
            RumourTicks = Ticks(cadences, "rumour_days", GenDate.TicksPerDay),
            BeliefEventTicks = Ticks(cadences, "belief_event_hours", GenDate.TicksPerHour),
            NightFrom = night?.Count == 2 ? (int)night[0] : throw new InvalidDataException($"{path}: night_hours is not [from, to]"),
            NightTo = (int)night[1],
            NightWorkTicks = Ticks(cadences, "night_work_hours", GenDate.TicksPerHour),
            FightSamples = (int)Need(cadences, "fight_samples"),
            SocialDefault = (int)Need(importance, "social_default"),
            Social = Table(importance, "social"),
            LetterDefault = (int)Need(importance, "letter_default"),
            Letter = Table(importance, "letter"),
            Death = (int)Need(importance, "death"),
            Quest = (int)Need(importance, "quest"),
            QuestAccepter = (int)Need(importance, "quest_accepter"),
            Talk = Table(importance, "talk"),
            TalkWhim = (int)Need(importance, "talk_whim"),
            Witness = (int)Need(importance, "witness"),
            RumourMin = (int)Need(importance, "rumour_min"),
            RumourDrop = (int)Need(importance, "rumour_drop"),
            Precept = (int)Need(importance, "precept"),
            PreceptWitness = (int)Need(importance, "precept_witness"),
            TalkMemory = (string)Need(memories, "talk"),
            HearsayMemory = (string)Need(memories, "hearsay"),
            Terms = (Need(memories, "terms") as JsonObject ?? throw new InvalidDataException($"{path}: terms is not an object")).ToDictionary(p => p.Key, p => (string)p.Value),
            PreceptMemory = (string)Need(memories, "precept"),
            PreceptWitnessMemory = (string)Need(memories, "precept_witness"),
            MemoryCap = (int)Need(memories, "cap"),
            MemoryFold = (float)Need(memories, "fold"),
            BiographyChars = (int)Need(memories, "biography_chars"),
            PreferenceOptimism = (float)Need(preferences, "optimism"),
            PreferenceWindowTicks = Ticks(preferences, "window_hours", GenDate.TicksPerHour),
            PreferenceMoodScale = (float)Need(preferences, "mood_scale"),
            PreferenceThreshold = (float)Need(preferences, "threshold"),
            PreferenceMinSamples = (int)Need(preferences, "min_samples"),
            PreferenceShown = (int)Need(preferences, "shown"),
            PreferenceJoyTries = (int)Need(preferences, "joy_tries"),
            MaxGenes = (int)Need(identity, "max_genes"),
            PreceptChars = (int)Need(identity, "precept_chars"),
            ConductIssues = (Need(identity, "conduct") as JsonObject ?? throw new InvalidDataException($"{path}: conduct is not an object"))
                .ToDictionary(p => p.Key, p => (p.Value as JsonArray ?? throw new InvalidDataException($"{path}: conduct {p.Key} is not a list")).Select(n => (string)n).ToList()),
            WitnessRadius = (float)Need(beliefs, "witness_radius"),
            ThreatRegions = (int)Need(beliefs, "threat_regions"),
            ShownConfidence = (float)Need(beliefs, "shown_confidence"),
            FleeJobs = (Need(beliefs, "flee_jobs") as JsonArray)?.Select(n => (string)n).ToList(),
            FightJobs = (Need(beliefs, "fight_jobs") as JsonArray)?.Select(n => (string)n).ToList(),
            Events = Rules(beliefs, "events"),
            Interactions = Rules(beliefs, "interactions"),
            JobEvents = (Need(beliefs, "job_events") as JsonObject ?? throw new InvalidDataException($"{path}: job_events is not an object")).ToDictionary(p => p.Key, p => (string)p.Value),
            RescuedImportance = (int)Need(Need(beliefs, "rescued_memory") as JsonObject, "importance"),
            RescuedMemory = (string)Need(Need(beliefs, "rescued_memory") as JsonObject, "memory"),
            IdleJobs = (Need(beliefs, "idle_jobs") as JsonArray)?.Select(n => (string)n).ToList(),
            IdleSamples = (int)Need(beliefs, "idle_samples"),
            BetrayalOpinion = (float)Need(Need(beliefs, "betrayal") as JsonObject, "opinion"),
            BetrayalImportance = (int)Need(Need(beliefs, "betrayal") as JsonObject, "importance"),
            BetrayalMemory = (string)Need(Need(beliefs, "betrayal") as JsonObject, "memory"),
            BetrayalWords = (Need(Need(beliefs, "betrayal") as JsonObject, "words") as JsonArray)?.Select(n => (string)n).ToList() ?? new List<string>(),
            Regard = Nested(beliefs, "regard"),
            KindBeliefs = Nested(beliefs, "kinds"),
            SenseRepeatTicks = Ticks(senses, "repeat_hours", GenDate.TicksPerHour),
            Hardships = (Need(senses, "hardship") as JsonObject ?? throw new InvalidDataException($"{path}: hardship is not an object")).Select(p => new HardshipRule
            {
                Hediff = p.Key,
                Severity = (float)Need(p.Value as JsonObject, "severity"),
                Importance = (int)Need(p.Value as JsonObject, "importance"),
                Memory = (string)Need(p.Value as JsonObject, "memory"),
            }).ToList(),
            DownedMemory = (string)Need(downed, "memory"),
            DownedImportance = (int)Need(downed, "importance"),
        };
        foreach ((string word, JsonNode node) in Need(beliefs, "opposites") as JsonObject ?? new JsonObject())
        {
            string opposite = (string)node;
            if (!config.Opposites.TryAdd(word, opposite) || !config.Opposites.TryAdd(opposite, word))
            {
                throw new InvalidDataException($"{path}: belief word {word} or {opposite} appears twice");
            }
            config.Words.Add(word);
            config.Words.Add(opposite);
        }
        string unknown = config.Events.Values.Concat(config.Interactions.Values).Select(r => r.Word)
            .Concat(config.Regard.Values.SelectMany(r => r.Keys)).Concat(config.KindBeliefs.Keys).FirstOrDefault(w => !config.Opposites.ContainsKey(w))
            ?? config.JobEvents.Values.FirstOrDefault(e => !config.Events.ContainsKey(e));
        if (config.IdleJobs == null || config.IdleSamples < 1 || config.RescuedMemory.NullOrEmpty() || config.BetrayalMemory.NullOrEmpty()
            || !config.Events.ContainsKey(Beliefs.EventIdled) || !new[] { Beliefs.Request, Beliefs.Authority, Beliefs.Social }.All(config.Regard.ContainsKey))
        {
            throw new InvalidDataException($"{path}: beliefs needs idle_jobs, idle_samples of 1 or more, rescued and betrayal memories, an {Beliefs.EventIdled} event and regard for request, authority and social");
        }
        if (config.NightFrom >= config.NightTo || config.FleeJobs == null || config.FightJobs == null || unknown != null || config.Events.Values.Any(r => r.Memory.NullOrEmpty()))
        {
            throw new InvalidDataException($"{path}: night_hours must run forward, job lists must be lists and every belief rule needs a known word{(unknown == null ? "" : $" ({unknown})")} and an event memory");
        }
        if (config.PreferenceOptimism < 0f || config.PreferenceWindowTicks <= 0 || config.PreferenceMoodScale <= 0f || config.PreferenceMinSamples < 1 || config.PreferenceShown < 1 || config.PreferenceJoyTries < 1)
        {
            throw new InvalidDataException($"{path}: preferences needs an optimism of 0 or more, a window and mood scale above 0 and counts of 1 or more");
        }
        if (config.EndpointBackoffStartSeconds < 1 || config.EndpointBackoffCapSeconds < config.EndpointBackoffStartSeconds || config.ReflectionStaleTicks <= 0 || config.TalkStaleTicks <= 0
            || config.ReflectionMaxTokens < 64 || config.TalkMaxTokens < 32)
        {
            throw new InvalidDataException($"{path}: endpoint needs a backoff start of 1 s or more, a cap at or above it, stale hours above 0 and max tokens of 64 or more for reflection and 32 for conversation");
        }
        if (config.SpeechStaggerTicks < 1 || config.SpeechGapTicks < 0 || config.SpeechPerDay < 1 || config.SpeechChars < 20 || config.SpeechMoteSeconds <= 0f || config.SpeechWakeTicks < 1 || config.SpeechFreshTicks <= 0)
        {
            throw new InvalidDataException($"{path}: speech needs a stagger, a wake window and fresh hours above 0, a gap of 0 or more, a daily count of 1 or more, at least 20 characters and a mote time above 0");
        }
        if (config.MemoryCap < 3 || config.MemoryFold <= 0f || config.MemoryFold >= 1f || config.BiographyChars < 40 || config.PreceptMemory.NullOrEmpty() || config.PreceptWitnessMemory.NullOrEmpty()
            || new[] { "standing", "mood", "traits", "unsure" }.Any(term => config.Terms.GetValueOrDefault(term).NullOrEmpty()))
        {
            throw new InvalidDataException($"{path}: memories needs a cap of 3 or more, a fold between 0 and 1, biography_chars of 40 or more, both precept templates and terms standing, mood, traits and unsure");
        }
        if (config.SenseRepeatTicks <= 0 || config.DownedMemory.NullOrEmpty() || config.Hardships.Any(h => h.Memory.NullOrEmpty() || h.Severity <= 0f))
        {
            throw new InvalidDataException($"{path}: senses needs repeat_hours above 0, a downed memory and a memory and a severity above 0 for every hardship");
        }
        return config;
    }

    internal List<string> DefMisses()
    {
        IEnumerable<string> interactions = Social.Keys.Concat(Talk.Keys).Concat(Interactions.Keys).Where(n => DefDatabase<InteractionDef>.GetNamedSilentFail(n) == null);
        IEnumerable<string> letters = Letter.Keys.Where(n => DefDatabase<LetterDef>.GetNamedSilentFail(n) == null);
        IEnumerable<string> jobs = FleeJobs.Concat(FightJobs).Where(n => DefDatabase<JobDef>.GetNamedSilentFail(n) == null);
        return interactions.Concat(letters).Concat(jobs).Distinct().ToList();
    }
}

public class NarrativeComponent : GameComponent
{
    internal const int PruneOffset = 137;
    internal const string StatusColonist = "colonist";
    internal const string StatusPrisoner = "prisoner";
    internal const string StatusGuest = "guest";
    internal const string StatusReleased = "released";
    internal const string StatusSlave = "slave";
    internal const string StatusRaider = "raider";
    internal const string StatusVisitor = "visitor";
    internal const string ReasonNightly = "nightly";
    internal const string ReasonArrival = "arrival";
    internal const string ReasonRelease = "release";
    internal const string ReasonManual = "manual";
    private static readonly TimeSpan FailureLogInterval = TimeSpan.FromHours(1);

    private static NarrativeComponent instance;
    private static DateTime lastFailureLog = DateTime.MinValue;
    private static bool defsChecked;
    private static int lastSkipped;
    private static readonly Dictionary<string, int> loggedDay = new();

    internal static readonly SortedDictionary<string, int> Counters = new();

    private readonly Game game;
    private readonly Dictionary<int, PawnMind> byId = new();
    private readonly Dictionary<int, LlmRequest> inFlight = new();
    private readonly HashSet<LlmRequest> scheduled = new();
    private readonly Dictionary<LlmRequest, string> reasons = new();
    private readonly Dictionary<int, Pawn> eventPawns = new();
    private List<PawnMind> minds = new();
    private int budgetDay = -1;
    private int budgetUsed;
    private int talkDay = -1;
    private int talkUsed;
    private bool endpointLetterShown;

    public NarrativeComponent(Game game)
    {
        this.game = game;
        instance = this;
        Counters.Clear();
        loggedDay.Clear();
        Beliefs.Reset();
        Society.Captives.Reset();
        if (!defsChecked)
        {
            defsChecked = true;
            List<string> misses = NarrativeConfig.Current.DefMisses();
            if (misses.Count > 0)
            {
                Log.Warning($"{MindsMod.Tag} {NarrativeConfig.FileName} names defs that are not loaded: {string.Join(", ", misses)}");
            }
        }
    }

    internal static void Count(string key)
    {
        Counters[key] = Counters.GetValueOrDefault(key) + 1;
    }

    internal static void LogOnce(string key, string message)
    {
        int day = GenDate.DaysPassed;
        if (loggedDay.TryGetValue(key, out int last) && last == day)
        {
            return;
        }
        loggedDay[key] = day;
        Log.Warning($"{MindsMod.Tag} {message}");
    }

    internal bool SpendTalk(int budget)
    {
        int day = GenDate.DaysPassed;
        if (day != talkDay)
        {
            talkDay = day;
            talkUsed = 0;
        }
        if (talkUsed >= budget)
        {
            return false;
        }
        talkUsed++;
        return true;
    }

    internal static string Status(Pawn pawn)
    {
        if (pawn.IsFreeColonist)
        {
            return StatusColonist;
        }
        if (pawn.guest != null && pawn.guest.Released)
        {
            return StatusReleased;
        }
        if (pawn.IsPrisonerOfColony)
        {
            return StatusPrisoner;
        }
        if (pawn.IsSlaveOfColony)
        {
            return StatusSlave;
        }
        if (pawn.HostFaction == Faction.OfPlayer && pawn.guest?.GuestStatus == GuestStatus.Guest)
        {
            return StatusGuest;
        }
        return Faction.OfPlayer != null && pawn.HostileTo(Faction.OfPlayer) ? StatusRaider : StatusVisitor;
    }

    private static bool Held(string status)
    {
        return status == StatusPrisoner || status == StatusGuest;
    }

    internal static NarrativeComponent Instance => instance != null && instance.game == Current.Game ? instance : null;

    internal static bool AutoReflect => MindsMod.Settings?.narrativeEnabled == true;

    internal PawnMind MindOf(int id)
    {
        return byId.TryGetValue(id, out PawnMind mind) ? mind : null;
    }

    internal PawnMind MindOf(Pawn pawn, bool create)
    {
        if (byId.TryGetValue(pawn.thingIDNumber, out PawnMind mind) || !create || !pawn.RaceProps.Humanlike)
        {
            return mind;
        }
        mind = new PawnMind { pawnId = pawn.thingIDNumber, name = pawn.LabelShort, createdTick = Find.TickManager.TicksGame };
        minds.Add(mind);
        byId[mind.pawnId] = mind;
        return mind;
    }

    internal static MindMemory Remember(Pawn pawn, string kind, string text, int importance, Pawn other, Pawn by = null)
    {
        NarrativeComponent component = Instance;
        if (component == null || pawn == null || pawn.Dead || pawn.health?.isBeingKilled == true || !pawn.RaceProps.Humanlike || text.NullOrEmpty())
        {
            return null;
        }
        PawnMind mind = component.MindOf(pawn, true);
        mind.name = pawn.LabelShort;
        MindMemory memory = mind.Add(Find.TickManager.TicksGame, kind, text, Mathf.Clamp(importance, 1, 10), other?.thingIDNumber ?? -1);
        memory.by = by?.thingIDNumber ?? -1;
        Society.Regard.Notice(pawn, mind, memory, other, by);
        return memory;
    }

    public override void GameComponentTick()
    {
        if (Compat.Refusal.Blocked)
        {
            return;
        }
        Drain();
        int now = Find.TickManager.TicksGame;
        Speech.Tick(now);
        if (now % NarrativeConfig.Current.ScheduleTicks == 0)
        {
            Schedule(now);
        }
        if (now % GenDate.TicksPerDay == PruneOffset)
        {
            Prune(now);
        }
    }

    public override void GameComponentUpdate()
    {
        if (!Compat.Refusal.Blocked)
        {
            LlmClient.Clock(Find.TickManager.TicksGame);
            Drain();
        }
    }

    internal static bool Gone(Pawn pawn) => pawn == null || pawn.Dead || pawn.Discarded || pawn.MapHeld == null;

    private static bool Orphaned(LlmRequest request)
    {
        return request.Owner is Conversation talk ? Gone(talk.A) || Gone(talk.B) || !talk.A.Spawned || !talk.B.Spawned : Gone(request.Pawn);
    }

    private void Schedule(int now)
    {
        NarrativeConfig config = NarrativeConfig.Current;
        int day = GenDate.DaysPassed;
        if (day != budgetDay)
        {
            budgetDay = day;
            budgetUsed = 0;
        }
        long tracking = HookTimer.Start(Hook.Narrative);
        try
        {
            foreach (Map map in Find.Maps)
            {
                foreach (Pawn pawn in map.mapPawns.AllPawnsSpawned.ToList())
                {
                    if (pawn.RaceProps.Humanlike && !pawn.Dead)
                    {
                        Track(pawn);
                    }
                }
                Beliefs.Sample(map, now);
            }
        }
        finally
        {
            HookTimer.Stop(Hook.Narrative, tracking);
        }
        if (LlmClient.Outstanding > 0)
        {
            LlmClient.Cancel(Orphaned);
        }
        if (!ReflectionsOn)
        {
            eventPawns.Clear();
            return;
        }
        var building = Stopwatch.StartNew();
        foreach ((int id, Pawn pawn) in eventPawns.ToList())
        {
            PawnMind mind = MindOf(id);
            if (mind?.pendingEvent == null || pawn.Dead || pawn.Discarded)
            {
                eventPawns.Remove(id);
                continue;
            }
            if (!Gym.GymBoot.Active && building.Elapsed.TotalMilliseconds >= config.PromptMsPerSchedule)
            {
                return;
            }
            if (budgetUsed >= MindsMod.Settings.reflectionBudget || inFlight.ContainsKey(id))
            {
                continue;
            }
            string reason = mind.pendingEvent;
            mind.pendingEvent = null;
            eventPawns.Remove(id);
            budgetUsed++;
            if (!Request(pawn, null, true, reason, out string error) && error != Shed)
            {
                LogFailure(pawn.LabelShort, error);
            }
        }
        foreach (Map map in Find.Maps)
        {
            foreach (Pawn pawn in ColonyNeeds.ColonistsOf(map))
            {
                if (budgetUsed >= MindsMod.Settings.reflectionBudget)
                {
                    break;
                }
                if (GenLocalDate.HourOfDay(pawn) != config.ReflectionHour || inFlight.ContainsKey(pawn.thingIDNumber))
                {
                    continue;
                }
                PawnMind mind = MindOf(pawn, true);
                if (mind.lastAttemptTick >= 0 && now - mind.lastAttemptTick < GenDate.TicksPerDay / 2)
                {
                    continue;
                }
                int since = mind.reflectionTick >= 0 ? mind.reflectionTick : mind.createdTick;
                if (mind.NewSinceReflection < config.MinNewMemories && now - since < config.MaxDaysWithoutReflection * GenDate.TicksPerDay)
                {
                    continue;
                }
                if (!Gym.GymBoot.Active && building.Elapsed.TotalMilliseconds >= config.PromptMsPerSchedule)
                {
                    return;
                }
                budgetUsed++;
                if (Request(pawn, null, true, ReasonNightly, out string error))
                {
                    continue;
                }
                if (error == Shed)
                {
                    budgetUsed--;
                    return;
                }
                LogFailure(pawn.LabelShort, error);
            }
        }
    }

    internal void Track(Pawn pawn)
    {
        string status = Status(pawn);
        int now = Find.TickManager.TicksGame;
        PawnMind mind = MindOf(pawn, true);
        if (mind == null)
        {
            return;
        }
        bool colonist = status == StatusColonist;
        if (!Society.Outsiders.Arrive(pawn, mind, status, now) && !colonist && !Society.Outsiders.Due(mind, status, now))
        {
            return;
        }
        Values.Sense(pawn, now);
        Values.Maintain(pawn, mind, now);
        if (colonist)
        {
            Whims.Maintain(pawn, mind, now);
            Ambitions.Maintain(pawn, mind, now);
        }
        else
        {
            Society.Visitors.Sense(pawn, mind, now);
        }
        InnerLife.Maintain(pawn, mind, now, colonist);
        if (Society.Captives.Held(pawn))
        {
            Society.Captives.Think(pawn, mind, now);
        }
        else
        {
            Society.Captives.Release(pawn, mind);
        }
        if (mind.status != status)
        {
            if (Held(status) && !Held(mind.status))
            {
                mind.pendingEvent = AutoReflect ? ReasonArrival : null;
            }
            else if (Held(mind.status) && !Held(status) && status != StatusColonist)
            {
                mind.pendingEvent = AutoReflect ? ReasonRelease : null;
            }
            else if (status == StatusColonist)
            {
                mind.pendingEvent = null;
            }
            mind.status = status;
        }
        if (mind.pendingEvent != null)
        {
            eventPawns[pawn.thingIDNumber] = pawn;
        }
    }

    internal bool Request(Pawn pawn, Action<ReflectionOutcome> waiter, out string error)
    {
        return Request(pawn, waiter, false, ReasonManual, out error);
    }

    private bool Request(Pawn pawn, Action<ReflectionOutcome> waiter, bool automatic, string reason, out string error)
    {
        error = null;
        if (reason != ReasonRelease && Status(pawn) == StatusRaider)
        {
            error = "raiders never reflect";
            Count("refused:raider");
            return false;
        }
        if (inFlight.TryGetValue(pawn.thingIDNumber, out LlmRequest running))
        {
            if (waiter != null)
            {
                running.Waiters.Add(waiter);
            }
            return true;
        }
        PawnMind mind = MindOf(pawn, true);
        int now = Find.TickManager.TicksGame;
        LlmRequest request = NewRequest(this, pawn, null, now);
        request.Priority = reason == ReasonManual ? LlmPriority.Manual : reason == ReasonNightly ? LlmPriority.Nightly : LlmPriority.Event;
        request.StaleTicks = NarrativeConfig.Current.ReflectionStaleTicks;
        request.Pawns = new[] { pawn.thingIDNumber };
        if (LlmClient.Check(request) != LlmAdmit.Admitted)
        {
            error = Shed;
            Count("shed:" + reason);
            return false;
        }
        mind.lastAttemptTick = now;
        long started = HookTimer.Start(Hook.Narrative);
        try
        {
            request.Prompt = ReflectionPrompt.Build(pawn, mind, now);
        }
        catch (Exception e)
        {
            error = $"building the prompt failed: {e.Message}";
            return false;
        }
        finally
        {
            HookTimer.Stop(Hook.Narrative, started);
        }
        request.MaxSeq = mind.LastSeq;
        if (LlmClient.Enqueue(request) != LlmAdmit.Admitted)
        {
            error = Shed;
            Count("shed:" + reason);
            return false;
        }
        if (waiter != null)
        {
            request.Waiters.Add(waiter);
        }
        inFlight[request.PawnId] = request;
        reasons[request] = reason;
        if (automatic)
        {
            scheduled.Add(request);
        }
        Count("requested:" + reason);
        return true;
    }

    internal const string Shed = "the model queue is behind, so this request waits for a quieter moment";

    internal static bool ReflectionsOn => AutoReflect && MindsMod.Settings.llmReflections;

    internal static bool TalksOn => AutoReflect && MindsMod.Settings.llmConversations;

    internal static LlmRequest NewRequest(object owner, Pawn pawn, string prompt, int now)
    {
        MindsSettings settings = MindsMod.Settings;
        string key = ApiKeys.Resolve(settings.llmApiKeyEnv);
        return new LlmRequest
        {
            Owner = owner,
            Pawn = pawn,
            PawnId = pawn.thingIDNumber,
            Prompt = prompt,
            Tick = now,
            Endpoint = settings.llmEndpoint,
            Model = string.IsNullOrWhiteSpace(settings.llmModel) ? ModelCatalog.Served(settings.llmEndpoint, key) : settings.llmModel.Trim(),
            ApiKey = key,
        };
    }

    internal ReflectionOutcome ApplyAnswer(Pawn pawn, string content)
    {
        if (Status(pawn) == StatusRaider)
        {
            Count("refused:raider");
            return new ReflectionOutcome { PawnId = pawn.thingIDNumber, Error = "raiders never reflect" };
        }
        PawnMind mind = MindOf(pawn, true);
        var request = new LlmRequest { Owner = this, Pawn = pawn, PawnId = pawn.thingIDNumber, MaxSeq = mind.LastSeq, Tick = Find.TickManager.TicksGame };
        var response = new LlmResponse { Request = request, Content = content };
        response.Parsed = ReflectionParser.Parse(content, out response.Error);
        ReflectionOutcome outcome = IntentApplier.Apply(this, response);
        Count("injected:" + (outcome.Ok ? "ok" : "failed"));
        if (outcome.Ok)
        {
            Chronicle.Add(Chronicle.Reflection, pawn, outcome.Reflection, "Minds_ChronicleMood".Translate(mind.moodNote ?? "").Resolve());
            FoldAtCap(mind);
        }
        return outcome;
    }

    internal static void FoldAtCap(PawnMind mind)
    {
        NarrativeConfig config = NarrativeConfig.Current;
        if (mind != null && mind.memories.Count >= config.MemoryCap)
        {
            mind.Fold(Math.Max(1, (int)Math.Round(config.MemoryCap * config.MemoryFold)), config.BiographyChars);
        }
    }

    internal void Drain()
    {
        int skipped = LlmClient.Skipped;
        if (skipped != lastSkipped)
        {
            lastSkipped = skipped;
            Counters["llm_skipped"] = skipped;
        }
        if (LlmClient.Outstanding == 0)
        {
            return;
        }
        long started = HookTimer.Start(Hook.Narrative);
        try
        {
            DrainAnswers();
        }
        finally
        {
            HookTimer.Stop(Hook.Narrative, started);
        }
    }

    private void DrainAnswers()
    {
        while (LlmClient.TryTake(out LlmResponse response))
        {
            LlmRequest request = response.Request;
            if (request.Owner is Conversation talk)
            {
                try
                {
                    Conversations.Complete(this, talk, response);
                }
                catch (Exception e)
                {
                    Log.ErrorOnce($"{MindsMod.Tag} storing a conversation failed: {e}", 0x4d1e02);
                }
                continue;
            }
            ReflectionOutcome outcome;
            if (request.Owner != this)
            {
                outcome = new ReflectionOutcome { PawnId = request.PawnId, Error = "the game changed while the request was running", ElapsedMs = response.ElapsedMs };
            }
            else
            {
                if (inFlight.TryGetValue(request.PawnId, out LlmRequest current) && current == request)
                {
                    inFlight.Remove(request.PawnId);
                }
                reasons.Remove(request, out string reason);
                bool dead = request.Pawn != null && (request.Pawn.Dead || request.Pawn.Discarded);
                Count($"answered:{reason ?? ReasonManual}:{(response.Stale ? "stale" : dead ? "dead" : response.Parsed != null ? "ok" : "failed")}");
                if (scheduled.Remove(request) && !ReflectionsOn && request.Waiters.Count == 0)
                {
                    continue;
                }
                int age = Find.TickManager.TicksGame - request.Tick;
                bool late = request.Priority != LlmPriority.Manual && age > NarrativeConfig.Current.ReflectionStaleTicks;
                PawnMind mind = MindOf(request.PawnId);
                string wish = mind?.wish;
                string goals = GoalSignature(mind);
                if (response.Stale || dead)
                {
                    outcome = new ReflectionOutcome { PawnId = request.PawnId, Error = dead ? "the pawn died before the answer came" : response.Error, ElapsedMs = response.ElapsedMs };
                }
                else
                {
                    try
                    {
                        outcome = IntentApplier.Apply(this, response);
                    }
                    catch (Exception e)
                    {
                        outcome = new ReflectionOutcome { PawnId = request.PawnId, Error = $"applying the reflection failed: {e.Message}", ElapsedMs = response.ElapsedMs };
                        Log.ErrorOnce($"{MindsMod.Tag} applying a reflection failed: {e}", 0x4d1e01);
                    }
                }
                if (outcome.Ok)
                {
                    Chronicle.Add(Chronicle.Reflection, request.Pawn, outcome.Reflection, "Minds_ChronicleMood".Translate(MindOf(request.PawnId)?.moodNote ?? "").Resolve(), tick: request.Tick);
                    FoldAtCap(MindOf(request.PawnId));
                    if (late)
                    {
                        Count("late:reflection");
                    }
                    else if (reason == ReasonNightly && ChangedMind(wish, goals, mind, outcome))
                    {
                        Speech.Reflect(request.Pawn, outcome.Reflection);
                    }
                }
                if (reason == ReasonNightly && (response.Paused || LlmClient.IsDown))
                {
                    EndpointLetter();
                }
            }
            if (!outcome.Ok && !response.Paused && !response.Stale && !LlmClient.IsDown && outcome.Error != "the pawn died before the answer came")
            {
                LogFailure(request.Pawn?.LabelShort ?? request.PawnId.ToString(), outcome.Error);
            }
            if (GymBoot.Active)
            {
                Log.Message($"{MindsMod.Tag} reflection for {request.PawnId} in {response.ElapsedMs:0} ms, dropped {response.Parsed?.Dropped ?? 0}\n--- prompt ---\n{request.Prompt}\n--- answer ---\n{response.Content ?? response.Error}");
            }
            foreach (Action<ReflectionOutcome> waiter in request.Waiters)
            {
                waiter(outcome);
            }
        }
    }

    private static string GoalSignature(PawnMind mind)
    {
        return mind == null ? "" : string.Join("|", mind.goals.Select(goal => $"{goal.kind}:{goal.target}:{goal.weight.ToString("0.00", CultureInfo.InvariantCulture)}"));
    }

    private static bool ChangedMind(string wish, string goals, PawnMind mind, ReflectionOutcome outcome)
    {
        return outcome.Relationships.Count > 0 || !string.Equals(mind?.wish, wish, StringComparison.Ordinal) || GoalSignature(mind) != goals;
    }

    private void EndpointLetter()
    {
        if (endpointLetterShown || !LlmClient.IsDown || !LlmClient.Answered || Find.LetterStack == null)
        {
            return;
        }
        endpointLetterShown = true;
        Count("endpoint_letter");
        string endpoint = LlmClient.DownEndpoint ?? MindsMod.Settings?.llmEndpoint ?? "";
        Find.LetterStack.ReceiveLetter("Minds_EndpointDownLabel".Translate(), "Minds_EndpointDownText".Translate(endpoint), LetterDefOf.NeutralEvent);
    }

    private static void LogFailure(string who, string error)
    {
        DateTime now = DateTime.UtcNow;
        if (now - lastFailureLog < FailureLogInterval)
        {
            return;
        }
        lastFailureLog = now;
        Log.Warning($"{MindsMod.Tag} reflection for {who} skipped for today: {error}");
    }

    private void Prune(int now)
    {
        var known = new HashSet<int>(PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead.Select(p => p.thingIDNumber));
        minds.RemoveAll(mind => !known.Contains(mind.pawnId) && !inFlight.ContainsKey(mind.pawnId));
        foreach (PawnMind mind in minds)
        {
            mind.goals.RemoveAll(goal => !goal.Active(now));
            mind.beliefs.RemoveAll(belief => !known.Contains(belief.other));
        }
        Reindex();
    }

    private void Reindex()
    {
        byId.Clear();
        foreach (PawnMind mind in minds)
        {
            byId[mind.pawnId] = mind;
        }
    }

    internal static void AddBias(Pawn pawn, float[] axes)
    {
        PawnMind mind = Instance?.MindOf(pawn.thingIDNumber);
        if (mind == null)
        {
            return;
        }
        for (int a = 0; a < axes.Length && a < mind.bias.Count; a++)
        {
            axes[a] += mind.bias[a];
        }
        for (int a = 0; a < axes.Length && a < mind.drift.Count; a++)
        {
            axes[a] += mind.drift[a];
        }
    }

    internal static float WorkGoalWeight(Pawn pawn, WorkTypeDef work)
    {
        PawnMind mind = Instance?.MindOf(pawn.thingIDNumber);
        if (mind == null)
        {
            return 0f;
        }
        int now = Find.TickManager.TicksGame;
        float total = mind.whims.Quits(work.defName, now) ? -1f : 0f;
        foreach (MindGoal goal in mind.goals)
        {
            if (goal.kind == "work" && goal.Active(now) && goal.target == work.defName)
            {
                total += goal.weight;
            }
        }
        return total;
    }

    public override void ExposeData()
    {
        Scribe_Collections.Look(ref minds, "minds", LookMode.Deep);
        Scribe_Values.Look(ref budgetDay, "budgetDay", -1);
        Scribe_Values.Look(ref budgetUsed, "budgetUsed");
        Scribe_Values.Look(ref talkDay, "talkDay", -1);
        Scribe_Values.Look(ref talkUsed, "talkUsed");
        if (Scribe.mode == LoadSaveMode.PostLoadInit)
        {
            minds ??= new List<PawnMind>();
            minds.RemoveAll(mind => mind == null);
            Reindex();
        }
    }
}
