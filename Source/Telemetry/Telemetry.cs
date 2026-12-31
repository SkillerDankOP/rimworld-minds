using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;
using WaylithMinds.Gym;
using WaylithMinds.Minds;
using WaylithMinds.Narrative;

namespace WaylithMinds;

internal static class Telemetry
{
    internal const string Folder = "Telemetry";
    private const int PollMs = 250;
    private const int CloseLimitMs = 3000;
    private const int BufferBytes = 1 << 16;
    private const int ProbDigits = 4;
    private const int AmountDigits = 4;
    private const int LatencyDigits = 1;
    private const int DeathLimit = 10;

    private const int ColonistDeathLimit = 256;
    private const int ThoughtLimit = 6;

    private static readonly ConcurrentQueue<Event> queue = new();
    private static readonly List<DeathRecord> deaths = new();
    private static readonly List<DeathRecord> colonistDeaths = new();
    private static readonly Dictionary<int, (string kind, int tick)> lastHarm = new();
    private static readonly HashSet<int> revenge = new();
    private static readonly Dictionary<string, int> mentalStates = new();
    private static readonly Dictionary<string, int> eats = new();
    private static int deathCount;
    private static int hostileDeaths;
    private static int mentalBreaks;
    private static readonly AutoResetEvent wake = new(false);
    private static readonly Event flushMarker = new Marker();
    private static readonly JsonWriterOptions jsonOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, SkipValidation = true };
    private static Thread writer;
    private static volatile bool closing;
    private static volatile string failure;
    private static bool failureLogged;
    private static bool enabled;
    private static volatile bool text;

    internal static string FilePath { get; private set; }

    internal static IReadOnlyList<DeathRecord> RecentDeaths
    {
        get
        {
            lock (deaths)
            {
                return deaths.ToArray();
            }
        }
    }

    internal static int DeathCount
    {
        get
        {
            lock (deaths)
            {
                return deathCount;
            }
        }
    }

    internal static int HostileDeaths
    {
        get
        {
            lock (deaths)
            {
                return hostileDeaths;
            }
        }
    }

    internal static IReadOnlyList<DeathRecord> ColonistDeaths
    {
        get
        {
            lock (deaths)
            {
                return colonistDeaths.ToArray();
            }
        }
    }

    internal static int MentalBreaks => mentalBreaks;

    internal static IReadOnlyDictionary<string, int> MentalStates => new SortedDictionary<string, int>(mentalStates, StringComparer.Ordinal);

    internal static IReadOnlyDictionary<string, int> Eats => new SortedDictionary<string, int>(eats, StringComparer.Ordinal);

    internal static string KillerOf(Thing instigator)
    {
        if (instigator == null)
        {
            return null;
        }
        if (instigator is Pawn pawn && pawn.RaceProps?.Animal == true)
        {
            return AnimalKind(pawn);
        }
        if (instigator.Faction != null && instigator.Faction == Faction.OfPlayer)
        {
            return instigator is Pawn { InMentalState: true } ? "ally_mental" : "friendly_fire";
        }
        return instigator.HostileTo(Faction.OfPlayer) ? "raider" : "other_pawn";
    }

    internal static string AnimalKind(Pawn animal)
    {
        if (animal.Faction != null && animal.Faction == Faction.OfPlayer)
        {
            return "animal_tame";
        }
        if (animal.InAggroMentalState)
        {
            return revenge.Contains(animal.thingIDNumber) ? "animal_revenge" : "animal_manhunter";
        }
        return animal.CurJobDef == JobDefOf.PredatorHunt ? "animal_predator" : "animal_other";
    }

    internal static void NoteAnimalState(Pawn pawn, MentalStateDef def, bool start, bool causedByDamage)
    {
        if (pawn?.RaceProps?.Animal != true)
        {
            return;
        }
        if (start && def?.category == MentalStateCategory.Aggro && (causedByDamage || pawn.mindState?.lastHarmTick == Now))
        {
            revenge.Add(pawn.thingIDNumber);
        }
        else
        {
            revenge.Remove(pawn.thingIDNumber);
        }
    }

    internal static void NoteHarm(Pawn victim, Pawn instigator)
    {
        string kind = KillerOf(instigator);
        if (victim != null && kind != null)
        {
            lastHarm[victim.thingIDNumber] = (kind, Now);
        }
    }

    private static string KillerOf(Pawn pawn, DamageInfo? dinfo, Hediff culprit, int now)
    {
        if (culprit?.def == HediffDefOf.Malnutrition)
        {
            return "starvation";
        }
        string direct = KillerOf(dinfo?.Instigator);
        if (direct != null)
        {
            return direct;
        }
        return lastHarm.TryGetValue(pawn.thingIDNumber, out (string kind, int tick) harm) && now - harm.tick <= GenDate.TicksPerDay ? harm.kind : "environment";
    }

    internal static List<(string def, float offset)> LowThoughts(Pawn pawn)
    {
        ThoughtHandler handler = pawn.needs?.mood?.thoughts;
        if (handler == null)
        {
            return new List<(string, float)>();
        }
        var groups = new List<Thought>();
        handler.GetDistinctMoodThoughtGroups(groups);
        return groups.Select(group => (group.def.defName, offset: handler.MoodOffsetOfGroup(group)))
            .Where(pair => pair.offset < 0f)
            .OrderBy(pair => pair.offset)
            .Take(ThoughtLimit)
            .ToList();
    }

    internal static void RecordMentalState(Pawn pawn, MentalStateDef def, bool start, bool causedByMood, string reason)
    {
        if (pawn?.RaceProps?.Humanlike != true || def == null)
        {
            return;
        }
        bool colonist = pawn.Faction != null && pawn.Faction == Faction.OfPlayer;
        if (start && colonist)
        {
            mentalStates[def.defName] = mentalStates.GetValueOrDefault(def.defName) + 1;
            if (causedByMood)
            {
                mentalBreaks++;
            }
        }
        if (!Ready())
        {
            return;
        }
        long started = HookTimer.Start(Hook.Telemetry);
        try
        {
            Enqueue(new MentalStateEvent
            {
                Tick = Now, Id = pawn.thingIDNumber, Pawn = pawn.LabelShort, Def = def.defName, Start = start, Colonist = colonist,
                CausedByMood = causedByMood, Mood = pawn.needs?.mood?.CurLevel ?? float.NaN, Reason = reason?.StripTags(),
                Thoughts = start ? LowThoughts(pawn) : null,
            });
        }
        catch (Exception e)
        {
            Fail("mental state", e);
        }
        finally
        {
            HookTimer.Stop(Hook.Telemetry, started);
        }
    }

    internal static void RecordEat(Pawn pawn, Job job, ThinkNode giver)
    {
        Thing food = job.targetA.Thing;
        string def = food?.def.defName ?? "-";
        eats[def] = eats.GetValueOrDefault(def) + 1;
        if (!Ready())
        {
            return;
        }
        long started = HookTimer.Start(Hook.Telemetry);
        try
        {
            Enqueue(new EatEvent
            {
                Tick = Now, Id = pawn.thingIDNumber, Food = def, Meal = food?.def.ingestible?.IsMeal == true,
                Held = food != null && !food.Spawned, Hunger = pawn.needs?.food?.CurLevelPercentage ?? float.NaN,
                Giver = giver?.GetType().Name,
            });
        }
        catch (Exception e)
        {
            Fail("eat", e);
        }
        finally
        {
            HookTimer.Stop(Hook.Telemetry, started);
        }
    }

    internal static void RecordMoodStatus()
    {
        if (!Ready())
        {
            return;
        }
        long started = HookTimer.Start(Hook.Telemetry);
        try
        {
            foreach (Map map in Find.Maps)
            {
                if (!map.IsPlayerHome)
                {
                    continue;
                }
                foreach (Pawn pawn in Colony.ColonyNeeds.ColonistsOf(map))
                {
                    Enqueue(new MoodStatusEvent
                    {
                        Tick = Now, Map = map.uniqueID, Id = pawn.thingIDNumber, Pawn = pawn.LabelShort,
                        Mood = pawn.needs?.mood?.CurLevel ?? float.NaN, Mental = pawn.MentalStateDef?.defName, Thoughts = LowThoughts(pawn),
                    });
                }
            }
        }
        catch (Exception e)
        {
            Fail("mood status", e);
        }
        finally
        {
            HookTimer.Stop(Hook.Telemetry, started);
        }
    }

    internal static void Refresh()
    {
        enabled = GymBoot.Active ? GymBoot.Request.Telemetry : MindsMod.Settings?.telemetryEnabled == true;
        text = GymBoot.Active && GymBoot.Request.TelemetryText;
    }

    internal static void RecordDecision(Pawn pawn, PostureContext ctx, int action, float[] weights, float total)
    {
        if (!Ready())
        {
            return;
        }
        long started = HookTimer.Start(Hook.Telemetry);
        try
        {
            Enqueue(new DecisionEvent { Tick = Now, Id = pawn.thingIDNumber, Role = (int)ctx.Obs[ObsIndex.Role], Obs = ctx.Obs, Action = action, Weights = weights, Total = total });
        }
        catch (Exception e)
        {
            Fail("decision", e);
        }
        finally
        {
            HookTimer.Stop(Hook.Telemetry, started);
        }
    }

    internal static void RecordDamage(Pawn victim, Pawn instigator, float amount)
    {
        if (!Ready())
        {
            return;
        }
        long started = HookTimer.Start(Hook.Telemetry);
        try
        {
            int role = victim.Faction != null && victim.Faction == Faction.OfPlayer ? 0 : PostureObservation.IsHostileSide(victim) ? 1 : -1;
            Enqueue(new DamageEvent { Tick = Now, Victim = victim.thingIDNumber, Instigator = instigator?.thingIDNumber ?? -1, Role = role, Amount = amount });
        }
        catch (Exception e)
        {
            Fail("damage", e);
        }
        finally
        {
            HookTimer.Stop(Hook.Telemetry, started);
        }
    }

    internal static void RecordColonyDecision(int map, string journal, Colony.ColonyDecision decision, int now)
    {
        if (Ready())
        {
            Enqueue(new ColonyDecisionEvent
            {
                Tick = now, Map = map, Journal = journal,
                Payload = JsonSerializer.Serialize(decision, Colony.ColonyDecisionContract.Json),
            });
        }
    }

    internal static void RecordEngagement(int map, Dictionary<string, object> record)
    {
        if (!Ready())
        {
            return;
        }
        try
        {
            Enqueue(new EngagementEvent { Tick = Now, Map = map, Payload = JsonSerializer.Serialize(record, Gym.GymServer.Json) });
        }
        catch (Exception e)
        {
            Fail("engagement", e);
        }
    }

    internal static void RecordCapabilityNeed(int map, Colony.NeedObservation need, Dictionary<string, float> observed, int now)
    {
        if (Ready()) Enqueue(new CapabilityNeedEvent
        {
            Tick = now, Map = map,
            Payload = JsonSerializer.Serialize(new { need, observed }, Colony.ColonyDecisionContract.Json),
        });
    }

    internal static void RecordWorkOpportunity(int map, Colony.WorkAssignment assignment, int now)
    {
        if (Ready()) Enqueue(new WorkOpportunityEvent
        {
            Tick = now, Map = map, Payload = JsonSerializer.Serialize(assignment, Colony.ColonyDecisionContract.Json),
        });
    }

    internal static void RecordWorkAllocation(int map, Colony.WorkAllocationPass pass, int now)
    {
        if (Ready()) Enqueue(new WorkAllocationEvent
        {
            Tick = now, Map = map, Payload = JsonSerializer.Serialize(pass, Colony.ColonyDecisionContract.Json),
        });
    }

    internal static void RecordDeath(Pawn pawn, DamageInfo? dinfo, Hediff culprit, DeathSite site)
    {
        var death = new DeathRecord
        {
            Tick = Now,
            Id = pawn.thingIDNumber,
            Name = pawn.LabelShortCap,
            Faction = site?.Faction ?? pawn.Faction?.def.defName,
            Role = pawn.Faction != null && pawn.Faction == Faction.OfPlayer ? 0 : PostureObservation.IsHostileSide(pawn) ? 1 : -1,
            Cause = culprit != null ? culprit.def.defName : dinfo.HasValue && dinfo.Value.Def != null ? dinfo.Value.Def.defName : "Unknown",
            Instigator = dinfo.HasValue && dinfo.Value.Instigator is Pawn instigator ? instigator.thingIDNumber : -1,
            Pos = site?.Pos ?? IntVec3.Invalid,
            Mental = site?.Mental,
        };
        death.Killer = KillerOf(pawn, dinfo, culprit, death.Tick);
        lastHarm.Remove(pawn.thingIDNumber);
        lock (deaths)
        {
            deathCount++;
            hostileDeaths += death.Role == 1 ? 1 : 0;
            deaths.Add(death);
            if (deaths.Count > DeathLimit)
            {
                deaths.RemoveAt(0);
            }
            if (death.Role == 0 && colonistDeaths.Count < ColonistDeathLimit)
            {
                colonistDeaths.Add(death);
            }
        }
        if (!Ready())
        {
            return;
        }
        long started = HookTimer.Start(Hook.Telemetry);
        try
        {
            Enqueue(new DeathEvent { Tick = death.Tick, Id = death.Id, Pawn = death.Name, Faction = death.Faction, Role = death.Role, Cause = death.Cause, Instigator = death.Instigator, Pos = death.Pos, Mental = death.Mental, Killer = death.Killer });
        }
        catch (Exception e)
        {
            Fail("death", e);
        }
        finally
        {
            HookTimer.Stop(Hook.Telemetry, started);
        }
    }

    internal static void RecordPopulation(PopulationEvent record)
    {
        if (Ready())
        {
            Enqueue(new PopulationTransition(record) { Tick = record.tick });
        }
    }

    internal static void RecordChronicle(ChronicleEntry entry)
    {
        if (!Ready())
        {
            return;
        }
        long started = HookTimer.Start(Hook.Telemetry);
        try
        {
            Enqueue(new ChronicleEvent { Tick = entry.tick, Kind = entry.kind, PawnId = entry.pawnId, Text = entry.text.StripTags(), Reason = entry.reason?.StripTags() });
        }
        catch (Exception e)
        {
            Fail("chronicle", e);
        }
        finally
        {
            HookTimer.Stop(Hook.Telemetry, started);
        }
    }

    internal static void RecordReflection(LlmResponse response)
    {
        if (!Ready())
        {
            return;
        }
        long started = HookTimer.Start(Hook.Telemetry);
        try
        {
            LlmRequest request = response.Request;
            if (request.Kind == LlmRequest.KindConversation)
            {
                Enqueue(new ConversationEvent { Tick = Now, Id = request.PawnId, Other = request.Other, Prompt = request.Prompt, Answer = response.Content, LatencyMs = response.ElapsedMs, Ok = response.Error == null });
                return;
            }
            Enqueue(new ReflectionEvent { Tick = Now, Id = request.PawnId, Prompt = request.Prompt, Answer = response.Content, Model = request.Model, Endpoint = request.Endpoint, LatencyMs = response.ElapsedMs, Ok = response.Error == null, Text = text });
        }
        catch (Exception e)
        {
            Fail("reflection", e);
        }
        finally
        {
            HookTimer.Stop(Hook.Telemetry, started);
        }
    }

    internal static void RecordLetter(Letter letter, int delayTicks)
    {
        if (!Ready() || delayTicks > 0 || letter?.def == null)
        {
            return;
        }
        long started = HookTimer.Start(Hook.Telemetry);
        try
        {
            if (Find.LetterStack.LettersListForReading.Contains(letter))
            {
                Enqueue(new LetterEvent { Tick = Now, Def = letter.def.defName, Label = letter.Label.Resolve().StripTags() });
            }
        }
        catch (Exception e)
        {
            Fail("letter", e);
        }
        finally
        {
            HookTimer.Stop(Hook.Telemetry, started);
        }
    }

    internal static void Flush()
    {
        if (writer != null)
        {
            queue.Enqueue(flushMarker);
            wake.Set();
        }
    }

    internal static void Close()
    {
        Thread thread = writer;
        if (thread == null || closing)
        {
            return;
        }
        closing = true;
        wake.Set();
        thread.Join(CloseLimitMs);
    }

    private static int Now => Current.Game?.tickManager?.TicksGame ?? -1;

    private static bool Ready()
    {
        if (!enabled || closing)
        {
            return false;
        }
        if (failure == null)
        {
            return true;
        }
        if (!failureLogged)
        {
            failureLogged = true;
            Log.Error($"{MindsMod.Tag} {failure}; telemetry stops for this session.");
        }
        return false;
    }

    private static void Fail(string kind, Exception e)
    {
        Log.ErrorOnce($"{MindsMod.Tag} telemetry {kind} event failed: {e}", Gen.HashCombineInt(kind.GetHashCode(), 0x7e1e));
    }

    private static void Enqueue(Event e)
    {
        if (writer == null)
        {
            Start();
        }
        queue.Enqueue(e);
    }

    private static void Start()
    {
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        FilePath = Path.Combine(GenFilePaths.SaveDataFolderPath, Folder, stamp + ".jsonl");
        writer = new Thread(Run) { IsBackground = true, Name = "MindsTelemetry" };
        writer.Start();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Close();
        Log.Message($"{MindsMod.Tag} telemetry writes to {FilePath}");
    }

    private static void Run()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            using var stream = new FileStream(FilePath, FileMode.Append, FileAccess.Write, FileShare.Read, BufferBytes);
            var buffer = new ArrayBufferWriter<byte>();
            using var json = new Utf8JsonWriter(buffer, jsonOptions);
            while (true)
            {
                bool last = closing;
                while (queue.TryDequeue(out Event e))
                {
                    if (e == flushMarker)
                    {
                        stream.Flush();
                        continue;
                    }
                    buffer.ResetWrittenCount();
                    json.Reset();
                    json.WriteStartObject();
                    json.WriteString("event", e.Name);
                    json.WriteNumber("tick", e.Tick);
                    e.Write(json);
                    json.WriteEndObject();
                    json.Flush();
                    stream.Write(buffer.WrittenSpan);
                    stream.WriteByte((byte)'\n');
                }
                if (last)
                {
                    stream.Flush();
                    return;
                }
                wake.WaitOne(PollMs);
            }
        }
        catch (Exception e)
        {
            failure = $"telemetry write to {FilePath} failed: {e.Message}";
        }
    }

    private static void Number(Utf8JsonWriter json, float value)
    {
        if (float.IsFinite(value))
        {
            json.WriteNumberValue(value);
        }
        else
        {
            json.WriteNullValue();
        }
    }

    internal sealed class DeathRecord
    {
        internal int Tick;
        internal int Id;
        internal string Name;
        internal string Faction;
        internal int Role;
        internal string Cause;
        internal int Instigator;
        internal IntVec3 Pos;
        internal string Mental;
        internal string Killer;
    }

    internal sealed class DeathSite
    {
        internal IntVec3 Pos;
        internal string Faction;
        internal string Mental;
    }

    private abstract class Event
    {
        internal int Tick;

        internal abstract string Name { get; }

        internal abstract void Write(Utf8JsonWriter json);
    }

    private sealed class Marker : Event
    {
        internal override string Name => null;

        internal override void Write(Utf8JsonWriter json)
        {
        }
    }

    private sealed class PopulationTransition(PopulationEvent record) : Event
    {
        internal override string Name => "population";

        internal override void Write(Utf8JsonWriter json)
        {
            json.WriteNumber("seq", record.seq);
            json.WriteNumber("id", record.id);
            json.WriteString("name", record.name);
            json.WriteNumber("map", record.map);
            json.WriteString("kind", record.kind);
            json.WriteNumber("actor", record.actor);
            json.WriteString("detail", record.detail);
            json.WriteString("presence", record.presence);
            json.WriteBoolean("player_faction", record.playerFaction);
            if (record.downAt >= 0)
            {
                json.WriteNumber("down_at", record.downAt);
                json.WriteBoolean("carried", record.carried);
                json.WriteBoolean("rescued", record.rescued);
                json.WriteBoolean("tended", record.tended);
            }
        }
    }

    private sealed class DecisionEvent : Event
    {
        internal int Id;
        internal int Role;
        internal float[] Obs;
        internal int Action;
        internal float[] Weights;
        internal float Total;

        internal override string Name => "decision";

        internal override void Write(Utf8JsonWriter json)
        {
            json.WriteNumber("id", Id);
            json.WriteNumber("role", Role);
            json.WriteStartArray("obs");
            foreach (float value in Obs)
            {
                Number(json, value);
            }
            json.WriteEndArray();
            json.WriteNumber("action", Action);
            if (Weights == null || !(Total > 0f))
            {
                json.WriteNull("probs");
                return;
            }
            json.WriteStartArray("probs");
            foreach (float weight in Weights)
            {
                json.WriteNumberValue(Math.Round(weight / (double)Total, ProbDigits));
            }
            json.WriteEndArray();
        }
    }

    private sealed class CapabilityNeedEvent : Event
    {
        internal int Map;
        internal string Payload;
        internal override string Name => "capability_need";
        internal override void Write(Utf8JsonWriter json)
        {
            json.WriteNumber("map", Map);
            json.WritePropertyName("observation");
            json.WriteRawValue(Payload);
        }
    }

    private sealed class WorkOpportunityEvent : Event
    {
        internal int Map;
        internal string Payload;
        internal override string Name => "work_opportunity";
        internal override void Write(Utf8JsonWriter json)
        {
            json.WriteNumber("map", Map);
            json.WritePropertyName("assignment");
            json.WriteRawValue(Payload);
        }
    }

    private sealed class WorkAllocationEvent : Event
    {
        internal int Map;
        internal string Payload;
        internal override string Name => "work_allocation";
        internal override void Write(Utf8JsonWriter json)
        {
            json.WriteNumber("map", Map);
            json.WritePropertyName("allocation");
            json.WriteRawValue(Payload);
        }
    }

    private sealed class ColonyDecisionEvent : Event
    {
        internal int Map;
        internal string Journal;
        internal string Payload;
        internal override string Name => "colony_decision";

        internal override void Write(Utf8JsonWriter json)
        {
            json.WriteNumber("map", Map);
            json.WriteString("journal", Journal);
            json.WritePropertyName("decision");
            json.WriteRawValue(Payload);
        }
    }

    private sealed class EngagementEvent : Event
    {
        internal int Map;
        internal string Payload;
        internal override string Name => "engagement";

        internal override void Write(Utf8JsonWriter json)
        {
            json.WriteNumber("map", Map);
            json.WritePropertyName("record");
            json.WriteRawValue(Payload);
        }
    }

    private sealed class DamageEvent : Event
    {
        internal int Victim;
        internal int Instigator;
        internal int Role;
        internal float Amount;

        internal override string Name => "damage";

        internal override void Write(Utf8JsonWriter json)
        {
            json.WriteNumber("victim", Victim);
            json.WriteNumber("instigator", Instigator);
            json.WriteNumber("role", Role);
            json.WriteNumber("amount", Math.Round(Amount, AmountDigits));
        }
    }

    private sealed class DeathEvent : Event
    {
        internal int Id;
        internal string Pawn;
        internal string Faction;
        internal int Role;
        internal string Cause;
        internal int Instigator;
        internal IntVec3 Pos;
        internal string Mental;
        internal string Killer;

        internal override string Name => "death";

        internal override void Write(Utf8JsonWriter json)
        {
            json.WriteNumber("id", Id);
            json.WriteString("name", Pawn);
            json.WriteString("faction", Faction);
            json.WriteNumber("role", Role);
            json.WriteString("cause", Cause);
            json.WriteNumber("instigator", Instigator);
            if (Pos.IsValid)
            {
                json.WriteStartArray("pos");
                json.WriteNumberValue(Pos.x);
                json.WriteNumberValue(Pos.z);
                json.WriteEndArray();
            }
            else
            {
                json.WriteNull("pos");
            }
            json.WriteString("mental", Mental);
            json.WriteString("killer", Killer);
        }
    }

    private static void Thoughts(Utf8JsonWriter json, List<(string def, float offset)> thoughts)
    {
        json.WriteStartArray("thoughts");
        foreach ((string def, float offset) in thoughts)
        {
            json.WriteStartObject();
            json.WriteString("def", def);
            json.WriteNumber("offset", Math.Round(offset, 1));
            json.WriteEndObject();
        }
        json.WriteEndArray();
    }

    private sealed class MentalStateEvent : Event
    {
        internal int Id;
        internal string Pawn;
        internal string Def;
        internal bool Start;
        internal bool Colonist;
        internal bool CausedByMood;
        internal float Mood;
        internal string Reason;
        internal List<(string def, float offset)> Thoughts;

        internal override string Name => Start ? "mental_state_start" : "mental_state_end";

        internal override void Write(Utf8JsonWriter json)
        {
            json.WriteNumber("id", Id);
            json.WriteString("name", Pawn);
            json.WriteString("def", Def);
            json.WriteBoolean("colonist", Colonist);
            json.WriteBoolean("caused_by_mood", CausedByMood);
            json.WritePropertyName("mood");
            Number(json, Mood);
            json.WriteString("reason", Reason);
            if (Thoughts != null)
            {
                Telemetry.Thoughts(json, Thoughts);
            }
        }
    }

    private sealed class MoodStatusEvent : Event
    {
        internal int Map;
        internal int Id;
        internal string Pawn;
        internal float Mood;
        internal string Mental;
        internal List<(string def, float offset)> Thoughts;

        internal override string Name => "mood_status";

        internal override void Write(Utf8JsonWriter json)
        {
            json.WriteNumber("map", Map);
            json.WriteNumber("id", Id);
            json.WriteString("name", Pawn);
            json.WritePropertyName("mood");
            Number(json, Mood);
            json.WriteString("mental", Mental);
            Telemetry.Thoughts(json, Thoughts);
        }
    }

    private sealed class EatEvent : Event
    {
        internal int Id;
        internal string Food;
        internal bool Meal;
        internal bool Held;
        internal float Hunger;
        internal string Giver;

        internal override string Name => "eat_start";

        internal override void Write(Utf8JsonWriter json)
        {
            json.WriteNumber("id", Id);
            json.WriteString("food", Food);
            json.WriteBoolean("meal", Meal);
            json.WriteBoolean("held", Held);
            json.WritePropertyName("hunger");
            Number(json, Hunger);
            json.WriteString("giver", Giver);
        }
    }

    private sealed class ChronicleEvent : Event
    {
        internal string Kind;
        internal int PawnId;
        internal string Text;
        internal string Reason;

        internal override string Name => "chronicle";

        internal override void Write(Utf8JsonWriter json)
        {
            json.WriteString("kind", Kind);
            json.WriteNumber("pawn", PawnId);
            json.WriteString("text", Text);
            json.WriteString("reason", Reason);
        }
    }

    private sealed class ReflectionEvent : Event
    {
        internal int Id;
        internal string Prompt;
        internal string Answer;
        internal string Model;
        internal string Endpoint;
        internal double LatencyMs;
        internal bool Ok;
        internal bool Text;

        internal override string Name => "reflection";

        internal override void Write(Utf8JsonWriter json)
        {
            json.WriteNumber("id", Id);
            json.WriteNumber("prompt_bytes", Prompt == null ? 0 : Encoding.UTF8.GetByteCount(Prompt));
            json.WriteNumber("answer_bytes", Answer == null ? 0 : Encoding.UTF8.GetByteCount(Answer));
            json.WriteNumber("latency_ms", Math.Round(LatencyMs, LatencyDigits));
            json.WriteBoolean("ok", Ok);
            if (!Text)
            {
                return;
            }
            json.WriteString("prompt", Prompt);
            json.WriteString("answer", Answer);
            json.WriteString("model", Model);
            json.WriteString("endpoint", Endpoint);
        }
    }

    private sealed class ConversationEvent : Event
    {
        internal int Id;
        internal int Other;
        internal string Prompt;
        internal string Answer;
        internal double LatencyMs;
        internal bool Ok;

        internal override string Name => "conversation";

        internal override void Write(Utf8JsonWriter json)
        {
            json.WriteNumber("id", Id);
            json.WriteNumber("other", Other);
            json.WriteNumber("prompt_bytes", Prompt == null ? 0 : Encoding.UTF8.GetByteCount(Prompt));
            json.WriteNumber("answer_bytes", Answer == null ? 0 : Encoding.UTF8.GetByteCount(Answer));
            json.WriteNumber("latency_ms", Math.Round(LatencyMs, LatencyDigits));
            json.WriteBoolean("ok", Ok);
        }
    }

    private sealed class LetterEvent : Event
    {
        internal string Def;
        internal string Label;

        internal override string Name => "letter";

        internal override void Write(Utf8JsonWriter json)
        {
            json.WriteString("def", Def);
            json.WriteString("label", Label);
        }
    }
}

public class TelemetryClock : GameComponent
{
    public TelemetryClock(Game game)
    {
    }

    public override void GameComponentTick()
    {
        int now = Find.TickManager.TicksGame;
        if (now % GenDate.TicksPerDay == 0)
        {
            Telemetry.RecordMoodStatus();
        }
        if (now % GenDate.TicksPerHour == 0)
        {
            Telemetry.Flush();
        }
    }

    public override void ExposeData()
    {
        if (Scribe.mode == LoadSaveMode.Saving)
        {
            Telemetry.Flush();
        }
    }
}

[HarmonyPatch(typeof(CombatState), "Record")]
internal static class TelemetryDamagePatch
{
    private static void Postfix(Pawn victim, Pawn instigator, float drop)
    {
        if (drop > 0f)
        {
            Telemetry.NoteHarm(victim, instigator);
            Telemetry.RecordDamage(victim, instigator, drop);
        }
    }
}

[HarmonyPatch(typeof(Pawn), nameof(Pawn.Kill))]
internal static class TelemetryDeathPatch
{
    private static readonly Dictionary<int, Telemetry.DeathSite> sites = new();

    private static void Prefix(Pawn __instance)
    {
        if (__instance.RaceProps?.Humanlike != true)
        {
            return;
        }
        sites[__instance.thingIDNumber] = new Telemetry.DeathSite
        {
            Pos = __instance.Spawned ? __instance.Position : IntVec3.Invalid,
            Faction = __instance.Faction?.def.defName,
            Mental = __instance.MentalStateDef?.defName,
        };
    }

    private static void Postfix(Pawn __instance, DamageInfo? dinfo, Hediff exactCulprit)
    {
        if (__instance.RaceProps?.Humanlike != true || !sites.TryGetValue(__instance.thingIDNumber, out Telemetry.DeathSite site))
        {
            return;
        }
        sites.Remove(__instance.thingIDNumber);
        Telemetry.RecordDeath(__instance, dinfo, exactCulprit, site);
    }
}

[HarmonyPatch(typeof(MentalStateHandler), nameof(MentalStateHandler.TryStartMentalState))]
internal static class TelemetryMentalStartPatch
{
    private static void Prefix(MentalStateHandler __instance, out MentalState __state)
    {
        __state = __instance.CurState;
    }

    private static void Postfix(MentalState __state, MentalStateDef stateDef, string reason, bool causedByMood, bool transitionSilently, bool causedByDamage, bool __result, Pawn ___pawn)
    {
        if (!__result)
        {
            return;
        }
        Telemetry.NoteAnimalState(___pawn, stateDef, true, causedByDamage);
        if (__state != null && transitionSilently)
        {
            Telemetry.RecordMentalState(___pawn, __state.def, false, __state.causedByMood, "transition");
        }
        Telemetry.RecordMentalState(___pawn, stateDef, true, causedByMood, reason);
    }
}

[HarmonyPatch(typeof(MentalStateHandler), "ClearMentalStateDirect")]
internal static class TelemetryMentalEndPatch
{
    private static void Prefix(MentalStateHandler __instance, Pawn ___pawn)
    {
        MentalState state = __instance.CurState;
        Telemetry.NoteAnimalState(___pawn, state?.def, false, false);
        if (state != null)
        {
            Telemetry.RecordMentalState(___pawn, state.def, false, state.causedByMood, ___pawn?.Dead == true ? "died" : null);
        }
    }
}

[HarmonyPatch(typeof(Pawn_JobTracker), nameof(Pawn_JobTracker.StartJob))]
internal static class TelemetryEatPatch
{
    private static void Postfix(Pawn ___pawn, Job newJob, ThinkNode jobGiver)
    {
        if (newJob?.def == JobDefOf.Ingest && ___pawn?.RaceProps?.Humanlike == true && ___pawn.Faction != null && ___pawn.Faction == Faction.OfPlayer)
        {
            Telemetry.RecordEat(___pawn, newJob, jobGiver);
        }
    }
}

[HarmonyPatch(typeof(LetterStack), nameof(LetterStack.ReceiveLetter), typeof(Letter), typeof(string), typeof(int), typeof(bool))]
internal static class TelemetryLetterPatch
{
    private static void Postfix(Letter let, int delayTicks)
    {
        Telemetry.RecordLetter(let, delayTicks);
    }
}

[HarmonyPatch(typeof(Root), nameof(Root.Shutdown))]
internal static class TelemetryShutdownPatch
{
    private static void Prefix()
    {
        Telemetry.Close();
    }
}
