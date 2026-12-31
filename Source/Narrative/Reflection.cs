using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using RimWorld;
using Verse;
using WaylithMinds.Colony;
using WaylithMinds.Minds;

namespace WaylithMinds.Narrative;

internal sealed class ParsedReflection
{
    internal string Text;
    internal readonly List<(string name, int delta, string reason)> Relationships = new();
    internal readonly List<(string axis, float delta)> Temperament = new();
    internal readonly List<(string kind, string target, float weight)> Goals = new();
    internal string Wish;
    internal string WhimKind;
    internal string WhimTarget;
    internal string WhimReason;
    internal readonly List<(string name, string word, float delta, string memory)> Beliefs = new();
    internal readonly List<(string field, string reason, string detail)> Rejected = new();
    internal readonly List<string> Clamped = new();

    internal int Dropped => Rejected.Count;

    internal void Reject(string field, string reason, string detail)
    {
        Rejected.Add((field, reason, detail ?? ""));
    }

    internal double Clamp(string field, double value, double min, double max)
    {
        if (value >= min && value <= max)
        {
            return value;
        }
        Clamped.Add(field);
        return Math.Clamp(value, min, max);
    }
}

internal sealed class ReflectionOutcome
{
    internal int PawnId;
    internal bool Ok;
    internal string Error;
    internal string Reflection;
    internal readonly List<(string name, int delta, string reason)> Relationships = new();
    internal readonly List<(string axis, float delta)> Temperament = new();
    internal readonly List<(string kind, string target, float weight)> Goals = new();
    internal readonly List<(string name, string word, float delta, float confidence)> Beliefs = new();
    internal readonly List<(string field, string reason, string detail)> Rejected = new();
    internal readonly List<string> Clamped = new();
    internal string Wish;
    internal string WhimKind;
    internal string WhimTarget;
    internal string WhimStatus;
    internal double ElapsedMs;
}

internal static class ReflectionParser
{
    internal const int MaxWords = 60;
    internal const int MaxOpinionDelta = 20;
    internal const float MaxAxisDelta = 0.3f;
    internal const float MaxGoalWeight = 1f;
    internal const float MaxBeliefDelta = 0.5f;
    internal const int MaxReasonChars = 160;
    internal const int MaxWishChars = 200;
    internal const int MaxDetailChars = 80;
    internal static readonly string[] GoalKinds = { "work", "build", "avoid", "social" };

    internal static ParsedReflection Parse(string content, out string error)
    {
        string json = FirstObject(StripFences(content));
        if (json == null)
        {
            error = $"no complete JSON object in the answer: {LlmClient.Clip(content, 160)}";
            return null;
        }
        JsonObject root;
        try
        {
            root = JsonNode.Parse(json) as JsonObject;
        }
        catch (JsonException e)
        {
            error = $"invalid JSON in the answer: {e.Message}";
            return null;
        }
        string text = Words(Clean(Str(root?["reflection"]), int.MaxValue), MaxWords);
        if (string.IsNullOrWhiteSpace(text))
        {
            error = "the answer has no reflection text";
            return null;
        }
        var parsed = new ParsedReflection { Text = text };
        foreach (JsonNode node in root["relationships"] as JsonArray ?? new JsonArray())
        {
            string name = Clean(Str(node?["name"]), MaxReasonChars).Trim();
            double? delta = Num(node?["delta"]);
            if (name.Length == 0)
            {
                parsed.Reject("relationship", "no name", Detail(node));
            }
            else if (delta == null)
            {
                parsed.Reject("relationship", "delta is not a number", name);
            }
            else
            {
                double clamped = parsed.Clamp("relationship", delta.Value, -MaxOpinionDelta, MaxOpinionDelta);
                parsed.Relationships.Add((name, (int)Math.Round(clamped), Clean(Str(node["reason"]), MaxReasonChars)));
            }
        }
        if (root["temperament"] is JsonObject temperament)
        {
            foreach (KeyValuePair<string, JsonNode> pair in temperament)
            {
                string axis = Axis(pair.Key);
                double? delta = Num(pair.Value);
                if (axis == null)
                {
                    parsed.Reject("temperament", "unknown axis", Clean(pair.Key, MaxDetailChars));
                }
                else if (delta == null)
                {
                    parsed.Reject("temperament", "delta is not a number", axis);
                }
                else
                {
                    parsed.Temperament.Add((axis, (float)parsed.Clamp("temperament", delta.Value, -MaxAxisDelta, MaxAxisDelta)));
                }
            }
        }
        foreach (JsonNode node in root["goals"] as JsonArray ?? new JsonArray())
        {
            string kind = Str(node?["kind"])?.Trim().ToLowerInvariant();
            string target = Str(node?["target"])?.Trim();
            double? weight = Num(node?["weight"]);
            if (!GoalKinds.Contains(kind))
            {
                parsed.Reject("goal", "unknown kind", Detail(node));
            }
            else if (string.IsNullOrEmpty(target))
            {
                parsed.Reject("goal", "no target", kind);
            }
            else if (weight == null)
            {
                parsed.Reject("goal", "weight is not a number", Clean(target, MaxDetailChars));
            }
            else
            {
                parsed.Goals.Add((kind, Clean(target, MaxReasonChars).Trim(), (float)parsed.Clamp("goal", weight.Value, 0, MaxGoalWeight)));
            }
        }
        foreach (JsonNode node in root["beliefs"] as JsonArray ?? new JsonArray())
        {
            string name = Clean(Str(node?["name"]), MaxReasonChars).Trim();
            string word = Beliefs.Normalize(Str(node?["word"]));
            double? delta = Num(node?["delta"]);
            string memory = Clean(Str(node?["memory"]), MaxReasonChars).Trim();
            if (name.Length == 0)
            {
                parsed.Reject("belief", "no name", Detail(node));
            }
            else if (!Beliefs.Known(word))
            {
                parsed.Reject("belief", "unknown word", Clean(word, MaxDetailChars));
            }
            else if (delta == null)
            {
                parsed.Reject("belief", "delta is not a number", name);
            }
            else if (memory.Length == 0)
            {
                parsed.Reject("belief", "no memory", name);
            }
            else
            {
                parsed.Beliefs.Add((name, word, (float)parsed.Clamp("belief", delta.Value, -MaxBeliefDelta, MaxBeliefDelta), memory));
            }
        }
        parsed.Wish = Clean(Str(root["wish"])?.Trim(), MaxWishChars).Trim();
        if (root["whim"] is JsonObject whim)
        {
            string kind = Whims.Normalize(Str(whim["kind"]));
            if (Whims.Get(kind) != null)
            {
                parsed.WhimKind = kind;
                parsed.WhimTarget = Clean(Str(whim["target"]), MaxReasonChars).Trim();
                parsed.WhimReason = Clean(Str(whim["reason"]), MaxReasonChars).Trim();
            }
            else if (!string.IsNullOrEmpty(kind) && kind != "none")
            {
                parsed.Reject("whim", "unknown kind", Clean(kind, MaxDetailChars));
            }
        }
        error = null;
        return parsed;
    }

    private static string Detail(JsonNode node)
    {
        return Clean(LlmClient.Clip(node?.ToJsonString() ?? "null", MaxDetailChars), MaxDetailChars + 3);
    }

    internal static string Axis(string name)
    {
        string[] axes = PostureContract.Axes;
        if (axes == null || name == null)
        {
            return null;
        }
        string key = name.Trim().ToLowerInvariant().Replace(' ', '_').Replace('-', '_');
        return axes.FirstOrDefault(axis => axis == key);
    }

    internal static string StripFences(string content)
    {
        IEnumerable<string> lines = (content ?? "").Split('\n').Where(line => !line.TrimStart().StartsWith("```"));
        return string.Join("\n", lines);
    }

    internal static string FirstObject(string text)
    {
        int start = text.IndexOf('{');
        if (start < 0)
        {
            return null;
        }
        int depth = 0;
        bool inString = false;
        for (int i = start; i < text.Length; i++)
        {
            char c = text[i];
            if (inString)
            {
                if (c == '\\')
                {
                    i++;
                }
                else if (c == '"')
                {
                    inString = false;
                }
                continue;
            }
            if (c == '"')
            {
                inString = true;
            }
            else if (c == '{')
            {
                depth++;
            }
            else if (c == '}' && --depth == 0)
            {
                return text.Substring(start, i - start + 1);
            }
        }
        return null;
    }

    internal static string Str(JsonNode node)
    {
        return node is JsonValue value && value.TryGetValue(out string text) ? text : null;
    }

    private static double? Num(JsonNode node)
    {
        if (node is not JsonValue value)
        {
            return null;
        }
        if (value.TryGetValue(out double number))
        {
            return double.IsFinite(number) ? number : null;
        }
        return value.TryGetValue(out string text) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number) && double.IsFinite(number) ? number : null;
    }

    internal static string Words(string text, int max)
    {
        if (text == null)
        {
            return null;
        }
        string[] words = text.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
        return words.Length <= max ? string.Join(" ", words) : string.Join(" ", words.Take(max)) + "...";
    }

    internal static string Clean(string text, int max)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? "";
        }
        var clean = new StringBuilder(Math.Min(text.Length, max));
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (i + 1 < text.Length && XmlConvert.IsXmlSurrogatePair(text[i + 1], c))
            {
                if (clean.Length + 2 > max)
                {
                    break;
                }
                clean.Append(c).Append(text[++i]);
            }
            else if (XmlConvert.IsXmlChar(c) && (!char.IsControl(c) || char.IsWhiteSpace(c)))
            {
                if (clean.Length + 1 > max)
                {
                    break;
                }
                clean.Append(c);
            }
        }
        return clean.ToString();
    }
}

internal static class ReflectionPrompt
{
    internal const string FileName = "reflection_prompt.json";
    internal const string Format = "minds-reflection-prompt-v1";
    internal const int MaxMemories = 40;
    internal const int TopSkills = 3;
    internal const int TopFeelings = 5;

    private static string template;
    private static Dictionary<string, string> situations;

    internal static string Template => template ??= LoadTemplate();

    private static string LoadTemplate()
    {
        string path = Path.Combine(MindsMod.RootDir, "Minds", FileName);
        JsonObject root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new InvalidDataException($"{path} is not a JSON object");
        if ((string)root["format"] != Format || root["template"] is not JsonArray lines || root["situations"] is not JsonObject known)
        {
            throw new InvalidDataException($"{path} is not a {Format} file");
        }
        situations = known.ToDictionary(pair => pair.Key, pair => (string)pair.Value);
        quoteChars = (int?)root["quote_chars"] ?? throw new InvalidDataException($"{path} needs quote_chars");
        nameChars = (int?)root["name_chars"] ?? throw new InvalidDataException($"{path} needs name_chars");
        return string.Join("\n", lines.Select(line => (string)line));
    }

    private static int quoteChars;
    private static int nameChars;
    private static readonly System.Text.RegularExpressions.Regex Marker = new(@"^(\s*([-*#>+•]+|\d+[.)])\s*)+", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    internal static string Clean(string text, int max)
    {
        char[] chars = (text ?? "").Select(ch => char.IsControl(ch) || char.GetUnicodeCategory(ch) is UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator ? ' ' : ch).ToArray();
        string flat = string.Join(" ", new string(chars).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        flat = Marker.Replace(flat, "");
        return flat.Length > max ? flat.Substring(0, max).TrimEnd() + "..." : flat;
    }

    internal static string Quote(string text)
    {
        _ = Template;
        return "\"" + Clean(text, quoteChars).Replace('"', '\'') + "\"";
    }

    internal static string Name(string text)
    {
        _ = Template;
        return Clean(text, nameChars).Replace('"', '\'');
    }

    internal static string Build(Pawn pawn, PawnMind mind, int now)
    {
        return Render(Template, Parts(pawn, mind, now));
    }

    internal static string Render(string template, List<(string name, string value)> parts)
    {
        foreach ((string name, string value) in parts)
        {
            template = template.Replace("{" + name + "}", value);
        }
        return template;
    }

    internal static List<(string name, string value)> Parts(Pawn pawn, PawnMind mind, int now)
    {
        _ = Template;
        string status = NarrativeComponent.Status(pawn);
        return new List<(string name, string value)>
        {
            ("situation", situations.TryGetValue(status, out string situation) ? situation : situations[NarrativeComponent.StatusVisitor]),
            ("whims", Whims.PromptText()),
            ("name", Name(pawn.LabelShort)),
            ("identity", Identity(pawn, mind)),
            ("relations", Relations(pawn, mind)),
            ("temperament", TemperamentText(pawn)),
            ("mood", MoodText(pawn)),
            ("colony", ColonyText(pawn)),
            ("memories", MemoriesText(mind, now)),
            ("axes", string.Join(", ", PostureContract.Axes ?? Array.Empty<string>())),
            ("work_types", string.Join(", ", DefDatabase<WorkTypeDef>.AllDefsListForReading.Where(w => w.visible).Select(w => w.defName))),
            ("build_targets", string.Join(", ", BuildPlanner.WishTargets)),
            ("belief_words", string.Join(", ", NarrativeConfig.Current.Words)),
            ("opinion_delta", ReflectionParser.MaxOpinionDelta.ToString(CultureInfo.InvariantCulture)),
            ("axis_delta", ReflectionParser.MaxAxisDelta.ToString(CultureInfo.InvariantCulture)),
            ("belief_delta", ReflectionParser.MaxBeliefDelta.ToString(CultureInfo.InvariantCulture)),
            ("recent", RecentOpenings(pawn, now)),
            ("values", ValuesText(pawn, mind)),
            ("ambitions", Ambitions.Summary(mind) ?? "none yet"),
            ("goals", GoalsText(mind, now)),
            ("last_whim", LastWhimText(pawn, mind)),
            ("candidates", CandidatesText(mind)),
        };
    }

    private static string ValuesText(Pawn pawn, PawnMind mind)
    {
        float[] values = Values.Of(pawn, mind);
        string[] axes = ValuesConfig.Current?.Axes;
        return values == null || axes == null ? "unknown" : string.Join(", ", axes.Select((axis, a) => $"{Values.Label(axis)} {Values.Signed(values[a])}"));
    }

    private static string LastWhimText(Pawn pawn, PawnMind mind)
    {
        WhimScheduler state = mind.whims;
        if (state.lastKind == null)
        {
            return "none yet";
        }
        Pawn target = state.lastTarget < 0 ? null : pawn.MapHeld?.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == state.lastTarget);
        string days = (Find.TickManager.TicksGame - state.lastTick).ToStringTicksToPeriod(allowSeconds: false, shortForm: true);
        return $"{state.lastKind}{(target == null ? "" : " with " + Name(target.LabelShort))}, {days} ago";
    }

    private static string GoalsText(PawnMind mind, int now)
    {
        List<string> goals = mind.goals.Where(g => g.Active(now)).Select(g => $"{g.kind} {Quote(g.TargetLabel)}").ToList();
        return goals.Count == 0 ? "none yet" : string.Join("; ", goals);
    }

    private static string CandidatesText(PawnMind mind)
    {
        List<string> lines = mind.proposals.Select(p => $"- {p.what} {p.kind}{(p.target.NullOrEmpty() ? "" : " " + Quote(p.target))}, because {Quote(p.reason)}").ToList();
        return lines.Count == 0 ? "- nothing: give no goals and a null whim" : string.Join("\n", lines);
    }

    internal const int RecentLines = 4;
    internal const int OpeningWords = 6;

    internal static string RecentOpenings(Pawn pawn, int now)
    {
        List<ChronicleEntry> entries = Chronicle.Instance?.Entries;
        if (entries == null)
        {
            return RecentNone;
        }
        var openings = new List<string>();
        for (int i = entries.Count - 1; i >= 0 && openings.Count < RecentLines && entries[i].tick >= now - GenDate.TicksPerDay; i--)
        {
            ChronicleEntry entry = entries[i];
            if (entry.kind == Chronicle.Reflection && entry.pawnId != pawn.thingIDNumber && !entry.text.NullOrEmpty())
            {
                openings.Add("\"" + Opening(entry.text) + "\"");
            }
        }
        return openings.Count == 0 ? RecentNone : string.Join(", ", openings);
    }

    internal const string RecentNone = "nobody has reflected yet today";

    internal static string Opening(string text)
    {
        string[] words = text.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" ", words.Take(OpeningWords)) + (words.Length > OpeningWords ? "..." : "");
    }

    internal static string MoodNote(Pawn pawn)
    {
        Need_Mood mood = pawn.needs?.mood;
        return mood == null ? "no mood" : GameTerms.Mood(pawn);
    }

    private static string Identity(Pawn pawn, PawnMind mind)
    {
        var text = new StringBuilder();
        text.AppendLine($"Name: {Name(pawn.LabelShort)} ({Name(pawn.Name?.ToStringFull ?? pawn.LabelShort)})");
        text.AppendLine($"Gender: {pawn.gender.GetLabel()}, age {pawn.ageTracker.AgeBiologicalYears}");
        text.AppendLine($"Faction: {(pawn.Faction == null ? "none" : pawn.Faction.IsPlayer ? "the colony" : pawn.Faction.Name)}");
        if (pawn.story != null)
        {
            string childhood = pawn.story.Childhood?.TitleCapFor(pawn.gender);
            string adulthood = pawn.story.Adulthood?.TitleCapFor(pawn.gender);
            text.AppendLine($"Backstory: {string.Join(", then ", new[] { childhood, adulthood }.Where(t => !t.NullOrEmpty()))}");
        }
        Lineage(pawn, text);
        Faith(pawn, text);
        if (pawn.story != null)
        {
            text.AppendLine("Traits:");
            foreach (Trait trait in pawn.story.traits?.allTraits ?? new List<Trait>())
            {
                if (!trait.Suppressed)
                {
                    text.AppendLine($"- {trait.LabelCap}: {TraitDescription(pawn, trait)}");
                }
            }
        }
        if (pawn.skills != null)
        {
            IEnumerable<string> skills = pawn.skills.skills.Where(s => !s.TotallyDisabled).OrderByDescending(s => s.Level).Take(TopSkills)
                .Select(s => $"{s.def.skillLabel.CapitalizeFirst()} {s.Level}{PassionText(s.passion)}");
            text.AppendLine($"Best skills: {string.Join(", ", skills)}");
        }
        if (!(mind?.biography).NullOrEmpty())
        {
            text.AppendLine($"Biography: \"{Clean(mind.biography, NarrativeConfig.Current.BiographyChars).Replace('"', '\'')}\"");
        }
        string manner = SocialStyle.Register(pawn);
        if (manner != null)
        {
            text.AppendLine($"Manner: {manner}");
        }
        string voice = Voice.Describe(pawn, mind);
        if (voice != null)
        {
            text.AppendLine($"Voice: {voice}");
        }
        return text.ToString().TrimEnd();
    }

    private static void Lineage(Pawn pawn, StringBuilder text)
    {
        if (!ModsConfig.BiotechActive || pawn.genes == null)
        {
            return;
        }
        List<string> genes = pawn.genes.GenesListForReading.Where(g => g.Active).Select(g => g.def.LabelCap.ToString()).ToList();
        int max = NarrativeConfig.Current.MaxGenes;
        string listed = genes.Count <= max ? string.Join(", ", genes) : string.Join(", ", genes.Take(max)) + $", and {genes.Count - max} more";
        text.AppendLine($"Xenotype: {pawn.genes.XenotypeLabelCap}" + (genes.Count == 0 ? "" : $", active genes: {listed}"));
    }

    private static void Faith(Pawn pawn, StringBuilder text)
    {
        Ideo ideo = pawn.Ideo;
        if (ideo == null)
        {
            return;
        }
        Precept_Role role = ideo.GetRole(pawn);
        text.AppendLine($"Ideology: {ideo.name}, role {(role == null ? "none" : role.LabelCap)}");
        NarrativeConfig config = NarrativeConfig.Current;
        var lines = new List<string>();
        foreach (KeyValuePair<string, List<string>> group in config.ConductIssues)
        {
            foreach (Precept precept in ideo.PreceptsListForReading)
            {
                if (precept.def?.issue != null && group.Value.Contains(precept.def.issue.defName))
                {
                    lines.Add($"- {group.Key}: {precept.def.LabelCap}, {Sentence(precept.Description, config.PreceptChars)}");
                }
            }
        }
        if (lines.Count == 0)
        {
            return;
        }
        text.AppendLine("Precepts that shape your conduct:");
        foreach (string line in lines)
        {
            text.AppendLine(line);
        }
    }

    internal static string Sentence(string text, int max)
    {
        if (text.NullOrEmpty())
        {
            return "";
        }
        text = text.Replace('\n', ' ').Replace('\r', ' ').Trim();
        int end = text.IndexOf(". ", StringComparison.Ordinal);
        if (end > 0)
        {
            text = text.Substring(0, end + 1);
        }
        return text.Length <= max ? text : text.Substring(0, max).TrimEnd() + "...";
    }

    internal static string TraitDescription(Pawn pawn, Trait trait)
    {
        try
        {
            return trait.CurrentData.description.Formatted(pawn.Named("PAWN")).AdjustedFor(pawn).Resolve().StripTags().Replace('\n', ' ').Trim();
        }
        catch (Exception)
        {
            return trait.CurrentData.description?.StripTags() ?? "";
        }
    }

    internal static string PassionText(Passion passion)
    {
        return passion switch
        {
            RimWorld.Passion.Major => " (burning passion)",
            RimWorld.Passion.Minor => " (interested)",
            _ => "",
        };
    }

    private static string Relations(Pawn pawn, PawnMind mind)
    {
        var lines = new List<string>();
        var seen = new HashSet<Pawn> { pawn };
        Map home = pawn.MapHeld ?? Find.AnyPlayerHomeMap;
        IEnumerable<Pawn> colonists = home == null ? Enumerable.Empty<Pawn>() : ColonyNeeds.ColonistsOf(home);
        foreach (Pawn other in colonists.Where(p => seen.Add(p)))
        {
            lines.Add($"- {Name(other.LabelShort)}: colonist, your {Standing(pawn, other)}{OpinionText(pawn, other)}{BeliefText(mind, other.thingIDNumber)}");
        }
        foreach (DirectPawnRelation relation in pawn.relations?.DirectRelations ?? new List<DirectPawnRelation>())
        {
            Pawn other = relation.otherPawn;
            if (other != null && seen.Add(other))
            {
                string state = other.Dead ? "dead" : other.Faction == pawn.Faction ? "same faction" : other.Faction?.Name ?? "no faction";
                string opinion = other.RaceProps.Humanlike && !other.Dead ? OpinionText(pawn, other) : "";
                lines.Add($"- {Name(other.LabelShort)}: {Name(state)}, your {Standing(pawn, other)}{opinion}{BeliefText(mind, other.thingIDNumber)}");
            }
        }
        return lines.Count == 0 ? "- nobody yet" : string.Join("\n", lines);
    }

    internal static string Standing(Pawn pawn, Pawn other)
    {
        List<string> labels = RelationLabelList(pawn, other);
        return labels.Count == 0 ? GameTerms.Standing(pawn, other) : string.Join(", ", labels);
    }

    private static string OpinionText(Pawn pawn, Pawn other)
    {
        return $" (opinion {pawn.relations.OpinionOf(other).ToString("+0;-0;0", CultureInfo.InvariantCulture)})";
    }

    private static string BeliefText(PawnMind mind, int other)
    {
        List<MindBelief> beliefs = Beliefs.About(mind, other);
        return beliefs.Count == 0 ? "" : $"; you think they are {string.Join(", ", beliefs.Select(GameTerms.Belief))}";
    }

    internal static List<string> RelationLabelList(Pawn pawn, Pawn other)
    {
        return pawn.GetRelations(other).Select(r => r.GetGenderSpecificLabel(other)).Distinct().ToList();
    }

    private static string TemperamentText(Pawn pawn)
    {
        if (!PostureContract.Loaded)
        {
            return "unknown";
        }
        float[] axes = Temperament.Compute(pawn);
        return string.Join(", ", PostureContract.Axes.Select((axis, i) => $"{axis} {axes[i].ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture)}"));
    }

    private static string MoodText(Pawn pawn)
    {
        if (pawn.needs == null)
        {
            return "no needs";
        }
        var text = new StringBuilder();
        text.AppendLine($"Mood: {MoodNote(pawn)}");
        IEnumerable<string> needs = pawn.needs.AllNeeds.Where(n => n is not Need_Mood && n.ShowOnNeedList).Select(n => $"{n.LabelCap} {n.CurLevelPercentage.ToStringPercent()}");
        text.AppendLine($"Needs: {string.Join(", ", needs)}");
        ThoughtHandler thoughts = pawn.needs.mood?.thoughts;
        if (thoughts != null)
        {
            var groups = new List<Thought>();
            thoughts.GetDistinctMoodThoughtGroups(groups);
            IEnumerable<string> feelings = groups.Select(t => (thought: t, offset: thoughts.MoodOffsetOfGroup(t)))
                .Where(t => t.offset != 0f)
                .OrderByDescending(t => Math.Abs(t.offset))
                .Take(TopFeelings)
                .Select(t => $"{t.thought.LabelCap.StripTags()} {t.offset.ToString("+0;-0", CultureInfo.InvariantCulture)}");
            text.AppendLine($"Strongest feelings: {string.Join(", ", feelings)}");
        }
        return text.ToString().TrimEnd();
    }

    private static string ColonyText(Pawn pawn)
    {
        Map map = pawn.MapHeld;
        if (map == null || !map.IsPlayerHome)
        {
            return "away from the colony";
        }
        ColonyNeeds needs = ColonyNeeds.Compute(map);
        string food = needs.NutritionDays >= ColonyNeeds.MaxNutritionDays ? "plenty" : $"{needs.NutritionDays:0.0} days";
        string text = $"{needs.Colonists.Count} colonists, food stock {food}, {needs.WithoutBed} without a bed, {needs.WithoutRoofedSleep} sleeping without a roof, "
            + $"stockpile {(needs.HasStockpile ? "yes" : "no")}, {needs.GrowingCells} growing cells, wood {needs.Wood}, steel {needs.Steel}, stone blocks {needs.Stone}, "
            + $"{needs.PendingBlueprints} construction jobs pending";
        string crisis = CrisisPlanner.Crisis(map);
        return crisis == null ? text : text + "\n" + CrisisText(crisis, needs);
    }

    private static string CrisisText(string crisis, ColonyNeeds needs)
    {
        string Named(Func<Pawn, bool> test)
        {
            List<string> names = needs.Colonists.Where(test).Select(pawn => pawn.LabelShort).ToList();
            return names.Count == 0 ? "" : $" ({string.Join(", ", names)})";
        }
        string what = crisis switch
        {
            CrisisPlanner.StarvingCrisis => "colonists are starving" + Named(pawn => pawn.needs?.food?.Starving == true),
            CrisisPlanner.FoodCrisis => $"food runs out in {needs.NutritionDays:0.0} days",
            CrisisPlanner.ColdCrisis => "the cold is dangerous" + Named(pawn => pawn.health.hediffSet.HasHediff(HediffDefOf.Hypothermia)),
            _ => "the heat is dangerous" + Named(pawn => pawn.health.hediffSet.HasHediff(HediffDefOf.Heatstroke)),
        };
        IEnumerable<string> survival = DefDatabase<WorkTypeDef>.AllDefsListForReading.Where(work => work.visible && WorkPlanner.Survival(work)).Select(work => work.labelShort);
        return $"CRISIS: {what}. Until it passes, goals other than survival work ({string.Join(", ", survival)}) wait, and walks, prayer and social visits are put off.";
    }

    private static string MemoriesText(PawnMind mind, int now)
    {
        List<MindMemory> fresh = mind.memories.Where(m => m.seq > mind.reflectedSeq).ToList();
        if (fresh.Count > MaxMemories)
        {
            var keep = new HashSet<MindMemory>(fresh.OrderByDescending(m => m.importance).ThenByDescending(m => m.seq).Take(MaxMemories));
            fresh = fresh.Where(keep.Contains).ToList();
        }
        if (fresh.Count == 0)
        {
            return "- nothing notable";
        }
        return string.Join("\n", fresh.Select(m => $"- {(now - m.tick).ToStringTicksToPeriod(allowSeconds: false, shortForm: true)} ago, {m.kind}, importance {m.importance}: {Quote(m.text)}"));
    }
}
