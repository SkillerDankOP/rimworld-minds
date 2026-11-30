using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using RimWorld;
using Verse;
using WaylithMinds.Gym;

namespace WaylithMinds.Narrative;

internal sealed class Conversation
{
    internal NarrativeComponent Owner;
    internal Pawn A;
    internal Pawn B;
    internal InteractionDef Def;
    internal string Whim;
    internal int Importance;
    internal MindMemory Rumour;
}

internal static class Conversations
{
    internal const string FileName = "conversation_prompt.json";
    internal const string Format = "minds-conversation-prompt-v1";
    internal const string MemoryKind = "talk";
    internal const string ChronicleKind = "talk";
    internal const string HearsayKind = "hearsay";
    internal const int LatestMemories = 2;
    internal const int MaxLineWords = 30;
    internal const int MaxLineChars = 240;
    internal const int TraitChars = 90;

    private static readonly List<Conversation> pending = new();
    private static string template;
    private static Dictionary<string, string> kinds;
    private static Dictionary<string, string> texts;

    private static string Template => template ??= Load();

    private static string Load()
    {
        string path = Path.Combine(MindsMod.RootDir, "Minds", FileName);
        JsonObject root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new InvalidDataException($"{path} is not a JSON object");
        if ((string)root["format"] != Format || root["template"] is not JsonArray lines || root["kinds"] is not JsonObject known || root["texts"] is not JsonObject phrases)
        {
            throw new InvalidDataException($"{path} is not a {Format} file");
        }
        kinds = known.ToDictionary(pair => pair.Key, pair => (string)pair.Value);
        texts = phrases.ToDictionary(pair => pair.Key, pair => (string)pair.Value);
        return string.Join("\n", lines.Select(line => (string)line));
    }

    internal static void Notice(Pawn a, Pawn b, InteractionDef def, string whim, string record)
    {
        NarrativeComponent component = NarrativeComponent.Instance;
        if (component == null || !NarrativeComponent.TalksOn || !a.RaceProps.Humanlike || !b.RaceProps.Humanlike || a.Dead || b.Dead)
        {
            return;
        }
        NarrativeConfig config = NarrativeConfig.Current;
        WhimDef whimDef = Whims.Get(whim);
        bool byWhim = whimDef != null && whimDef.InteractionName == def.defName;
        if (!config.Talk.TryGetValue(def.defName, out int importance))
        {
            if (!byWhim)
            {
                return;
            }
            importance = config.TalkWhim;
        }
        int now = Find.TickManager.TicksGame;
        pending.RemoveAll(talk => talk.Owner != component);
        var talk = new Conversation { Owner = component, A = a, B = b, Def = def, Whim = byWhim ? whimDef.Kind : null, Importance = importance };
        LlmRequest request = NarrativeComponent.NewRequest(talk, a, null, now);
        request.Kind = LlmRequest.KindConversation;
        request.Other = b.thingIDNumber;
        request.Priority = LlmPriority.Conversation;
        request.StaleTicks = config.TalkStaleTicks;
        request.Pawns = new[] { a.thingIDNumber, b.thingIDNumber };
        LlmAdmit admit = LlmAdmit.Admitted;
        string skip = pending.Any(other => (other.A == a && other.B == b) || (other.A == b && other.B == a)) || TalkedSince(component, a, b, now - config.PairTalkTicks) ? "pair"
            : (admit = LlmClient.Check(request)) == LlmAdmit.Shed ? "behind"
            : admit == LlmAdmit.Coalesced ? "coalesced"
            : !component.SpendTalk(config.TalksPerDay) ? "budget"
            : null;
        if (skip != null)
        {
            NarrativeComponent.Count("talk_skipped:" + skip);
            return;
        }
        PawnMind speaker = component.MindOf(a, true);
        PawnMind listener = component.MindOf(b, true);
        talk.Rumour = RumourFor(speaker, listener, b, now, config);
        long started = HookTimer.Start(Hook.Narrative);
        try
        {
            request.Prompt = Build(talk, speaker, listener, record, now);
        }
        catch (Exception e)
        {
            NarrativeComponent.LogOnce("talk_prompt", $"building the conversation prompt for {a.LabelShort} and {b.LabelShort} failed: {e.Message}");
            return;
        }
        finally
        {
            HookTimer.Stop(Hook.Narrative, started);
        }
        if (LlmClient.Enqueue(request) != LlmAdmit.Admitted)
        {
            NarrativeComponent.Count("talk_skipped:behind");
            return;
        }
        pending.Add(talk);
        NarrativeComponent.Count("talk_requested");
        NarrativeComponent.Count("talk_requested:" + def.defName);
    }

    private static bool TalkedSince(NarrativeComponent component, Pawn a, Pawn b, int since)
    {
        bool Talked(Pawn me, Pawn other)
        {
            return component.MindOf(me.thingIDNumber)?.memories.Any(m => m.kind == MemoryKind && m.other == other.thingIDNumber && m.tick >= since) == true;
        }
        return Talked(a, b) || Talked(b, a);
    }

    private static bool Lacks(PawnMind listener, MindMemory memory)
    {
        return !listener.memories.Any(m => m.text == memory.text || (m.kind == HearsayKind && m.text.Contains(memory.text)));
    }

    private static MindMemory RumourFor(PawnMind speaker, PawnMind listener, Pawn b, int now, NarrativeConfig config)
    {
        MindMemory best = null;
        for (int i = speaker.memories.Count - 1; i >= 0 && speaker.memories[i].tick >= now - config.RumourTicks; i--)
        {
            MindMemory memory = speaker.memories[i];
            if (memory.kind == MemoryKind || memory.kind == HearsayKind || memory.importance < config.RumourMin || memory.other == b.thingIDNumber || (best != null && memory.importance <= best.importance))
            {
                continue;
            }
            if (Lacks(listener, memory))
            {
                best = memory;
            }
        }
        return best;
    }

    private static string Build(Conversation talk, PawnMind speaker, PawnMind listener, string record, int now)
    {
        return ReflectionPrompt.Render(Template, Parts(talk, speaker, listener, record, now));
    }

    internal static List<(string name, string value)> Parts(Conversation talk, PawnMind speaker, PawnMind listener, string record, int now)
    {
        _ = Template;
        Pawn a = talk.A;
        Pawn b = talk.B;
        string what = kinds.TryGetValue(talk.Def.defName, out string kind) ? kind : texts["default_kind"].Replace("{kind}", talk.Def.label);
        if (talk.Whim != null)
        {
            what += texts["occasion"].Replace("{whim}", Whims.Get(talk.Whim).Description);
        }
        List<string> labels = ReflectionPrompt.RelationLabelList(a, b);
        string relationship = labels.Count == 0 ? texts["no_relation"] : texts["relation"].Replace("{labels}", string.Join(", ", labels));
        string rumour = talk.Rumour == null ? texts["no_rumour"] : texts["rumour"].Replace("{text}", talk.Rumour.text);
        return new List<(string name, string value)>
        {
            ("what", what),
            ("record", record.NullOrEmpty() ? talk.Def.label : record),
            ("relationship", relationship),
            ("rumour", rumour),
            ("a_identity", Identity(a, speaker)),
            ("b_identity", Identity(b, listener)),
            ("a_mood", ReflectionPrompt.MoodNote(a)),
            ("b_mood", ReflectionPrompt.MoodNote(b)),
            ("a_opinion", Opinion(a, b)),
            ("b_opinion", Opinion(b, a)),
            ("a_memories", Latest(speaker, b, now)),
            ("b_memories", Latest(listener, a, now)),
            ("a", a.LabelShort),
            ("b", b.LabelShort),
        };
    }

    private static string Identity(Pawn pawn, PawnMind mind)
    {
        var parts = new List<string> { NarrativeComponent.Status(pawn), $"{pawn.gender.GetLabel()}, age {pawn.ageTracker.AgeBiologicalYears}" };
        string backstory = string.Join(", then ", new[] { pawn.story?.Childhood?.TitleCapFor(pawn.gender), pawn.story?.Adulthood?.TitleCapFor(pawn.gender) }.Where(t => !t.NullOrEmpty()));
        if (!backstory.NullOrEmpty())
        {
            parts.Add(backstory);
        }
        List<string> traits = pawn.story?.traits?.allTraits.Where(t => !t.Suppressed)
            .Select(t => $"{t.LabelCap} ({ReflectionPrompt.Sentence(ReflectionPrompt.TraitDescription(pawn, t), TraitChars)})").ToList() ?? new List<string>();
        if (traits.Count > 0)
        {
            parts.Add("traits " + string.Join(", ", traits));
        }
        if (pawn.skills != null)
        {
            List<string> skills = pawn.skills.skills.Where(s => !s.TotallyDisabled).OrderByDescending(s => s.Level).Take(ReflectionPrompt.TopSkills)
                .Select(s => $"{s.def.skillLabel.CapitalizeFirst()} {s.Level}{ReflectionPrompt.PassionText(s.passion)}").ToList();
            if (skills.Count > 0)
            {
                parts.Add("best at " + string.Join(", ", skills));
            }
        }
        Precept_Role role = pawn.Ideo?.GetRole(pawn);
        if (role != null)
        {
            parts.Add("role " + role.LabelCap);
        }
        if (!(mind?.biography).NullOrEmpty())
        {
            parts.Add("biography " + mind.biography);
        }
        string manner = SocialStyle.Register(pawn);
        if (manner != null)
        {
            parts.Add("manner " + manner);
        }
        string voice = Voice.Describe(pawn, mind);
        if (voice != null)
        {
            parts.Add(voice);
        }
        return string.Join("; ", parts);
    }

    private static string Opinion(Pawn me, Pawn other)
    {
        string standing = GameTerms.Standing(me, other);
        string article = "aeiou".IndexOf(standing[0]) >= 0 ? "an" : "a";
        return $"as {article} {standing} ({(me.relations?.OpinionOf(other) ?? 0).ToString("+0;-0;0", CultureInfo.InvariantCulture)})";
    }

    private static string Latest(PawnMind mind, Pawn partner, int now)
    {
        if (mind == null)
        {
            return texts["no_memories"];
        }
        List<MindMemory> latest = Enumerable.Reverse(mind.memories)
            .Where(m => !(m.tick == now && m.kind == EventHooks.SocialKind && m.other == partner.thingIDNumber))
            .Take(LatestMemories)
            .Reverse()
            .ToList();
        return latest.Count == 0 ? texts["no_memories"] : string.Join("\n", latest.Select(m => $"- {Math.Max(0, now - m.tick).ToStringTicksToPeriod(allowSeconds: false, shortForm: true)} ago: {m.text}"));
    }

    internal static string PromptFor(Pawn a, Pawn b, InteractionDef def, string record)
    {
        return ReflectionPrompt.Render(Template, PartsFor(a, b, def, record));
    }

    internal static List<(string name, string value)> PartsFor(Pawn a, Pawn b, InteractionDef def, string record)
    {
        NarrativeComponent component = NarrativeComponent.Instance;
        var talk = new Conversation { Owner = component, A = a, B = b, Def = def, Importance = 1 };
        PawnMind speaker = component?.MindOf(a, true);
        PawnMind listener = component?.MindOf(b, true);
        int now = Find.TickManager.TicksGame;
        if (speaker != null && listener != null)
        {
            talk.Rumour = RumourFor(speaker, listener, b, now, NarrativeConfig.Current);
        }
        return Parts(talk, speaker, listener, record, now);
    }

    internal static bool Parse(string content, string a, string b, out string lineA, out string lineB, out string error)
    {
        lineA = null;
        lineB = null;
        string json = ReflectionParser.FirstObject(ReflectionParser.StripFences(content));
        if (json == null)
        {
            error = $"no complete JSON object in the answer: {LlmClient.Clip(content, 160)}";
            return false;
        }
        JsonObject root;
        try
        {
            root = JsonNode.Parse(json) as JsonObject;
        }
        catch (JsonException e)
        {
            error = $"invalid JSON in the answer: {e.Message}";
            return false;
        }
        lineA = Line(root?["a"], a);
        lineB = Line(root?["b"], b);
        error = lineA.NullOrEmpty() || lineB.NullOrEmpty() ? $"the answer lacks a line for each speaker: {LlmClient.Clip(json, 160)}" : null;
        return error == null;
    }

    private static string Line(JsonNode node, string speaker)
    {
        string text = ReflectionParser.Words(ReflectionParser.Clean(ReflectionParser.Str(node), MaxLineChars), MaxLineWords)?.Trim();
        if (text.NullOrEmpty())
        {
            return null;
        }
        if (text.StartsWith(speaker + ":", StringComparison.OrdinalIgnoreCase))
        {
            text = text.Substring(speaker.Length + 1);
        }
        return text.Trim().Trim('"').Trim();
    }

    internal static void Complete(NarrativeComponent component, Conversation talk, LlmResponse response)
    {
        pending.Remove(talk);
        if (talk.Owner != component)
        {
            return;
        }
        Pawn a = talk.A;
        Pawn b = talk.B;
        if (GymBoot.Active)
        {
            Log.Message($"{MindsMod.Tag} conversation of {a.LabelShort} and {b.LabelShort} ({talk.Def.defName}) in {response.ElapsedMs:0} ms\n--- prompt ---\n{response.Request.Prompt}\n--- answer ---\n{response.Content ?? response.Error}");
        }
        if (response.Stale || response.Paused || (response.Content == null && LlmClient.IsDown))
        {
            NarrativeComponent.Count(response.Stale ? "talk_stale" : "talk_paused");
            return;
        }
        string lineA = null;
        string lineB = null;
        string error = response.Content == null ? response.Error ?? "no answer"
            : !Parse(response.Content, a.LabelShort, b.LabelShort, out lineA, out lineB, out string parseError) ? parseError
            : a.Dead || a.Discarded || b.Dead || b.Discarded ? "a speaker is gone"
            : null;
        if (error != null)
        {
            NarrativeComponent.Count("talk_failed");
            NarrativeComponent.LogOnce("talk_failed", $"the conversation of {a.LabelShort} and {b.LabelShort} was skipped: {error}");
            return;
        }
        NarrativeConfig config = NarrativeConfig.Current;
        string kind = talk.Def.label.CapitalizeFirst();
        string text = config.TalkMemory.Replace("{kind}", kind).Replace("{a}", a.LabelShort).Replace("{b}", b.LabelShort).Replace("{line_a}", lineA).Replace("{line_b}", lineB);
        NarrativeComponent.Remember(a, MemoryKind, text, talk.Importance, b);
        NarrativeComponent.Remember(b, MemoryKind, text, talk.Importance, a);
        int requested = response.Request.Tick;
        Chronicle.Add(ChronicleKind, a, "Minds_ChronicleTalk".Translate(a.LabelShort, lineA, b.LabelShort, lineB).Resolve(), "Minds_ChronicleTalkReason".Translate(kind, b.LabelShort).Resolve(), tick: requested);
        NarrativeComponent.Count("talk_stored");
        NarrativeComponent.Count("talk_stored:" + talk.Def.defName);
        bool together = a.Spawned && b.Spawned && a.Map == b.Map;
        if (Find.TickManager.TicksGame - requested <= config.SpeechFreshTicks && together)
        {
            Speech.Conversation(a, lineA, b, lineB);
        }
        else
        {
            NarrativeComponent.Count("talk_late");
            Speech.Logged(a, lineA, b, lineB);
        }
        PawnMind listener = component.MindOf(b.thingIDNumber);
        if (talk.Rumour == null || listener == null || !Lacks(listener, talk.Rumour))
        {
            return;
        }
        string heard = config.HearsayMemory.Replace("{speaker}", a.LabelShort).Replace("{text}", talk.Rumour.text);
        MindMemory memory = NarrativeComponent.Remember(b, HearsayKind, heard, Math.Max(1, talk.Rumour.importance - config.RumourDrop), a);
        if (memory != null)
        {
            memory.from = a.LabelShort;
            NarrativeComponent.Count("rumour_passed");
        }
    }
}
