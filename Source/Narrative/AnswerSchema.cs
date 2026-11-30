using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using WaylithMinds.Minds;

namespace WaylithMinds.Narrative;

internal static class AnswerSchema
{
    internal const string ReflectionName = "minds_reflection";
    internal const string ConversationName = "minds_conversation";

    private const int ReflectionChars = 400;

    internal static JsonObject ResponseFormat(string kind)
    {
        return kind switch
        {
            LlmRequest.KindReflection => Wrap(ReflectionName, Reflection()),
            LlmRequest.KindConversation => Wrap(ConversationName, Conversation()),
            _ => null,
        };
    }

    private static JsonObject Wrap(string name, JsonObject schema)
    {
        return new JsonObject
        {
            ["type"] = "json_schema",
            ["json_schema"] = new JsonObject { ["name"] = name, ["schema"] = schema },
        };
    }

    private static JsonObject Reflection()
    {
        var temperament = new JsonObject { ["type"] = "object" };
        if (PostureContract.Axes is { Length: > 0 } axes)
        {
            var properties = new JsonObject();
            foreach (string axis in axes)
            {
                properties[axis] = Number(-ReflectionParser.MaxAxisDelta, ReflectionParser.MaxAxisDelta);
            }
            temperament["properties"] = properties;
            temperament["additionalProperties"] = false;
        }
        string[] whims = Whims.All.Select(def => def.Kind).ToArray();
        return Object(
            ("reflection", Text(1, ReflectionChars)),
            ("relationships", Items(3, Object(
                ("name", Text(1, ReflectionParser.MaxReasonChars)),
                ("delta", Integer(-ReflectionParser.MaxOpinionDelta, ReflectionParser.MaxOpinionDelta)),
                ("reason", Text(0, ReflectionParser.MaxReasonChars))))),
            ("temperament", temperament),
            ("goals", Items(3, Object(
                ("kind", Enum(ReflectionParser.GoalKinds)),
                ("target", Text(1, ReflectionParser.MaxReasonChars)),
                ("weight", Number(0, ReflectionParser.MaxGoalWeight))))),
            ("wish", Text(0, ReflectionParser.MaxWishChars)),
            ("whim", new JsonObject
            {
                ["anyOf"] = new JsonArray(
                    Object(
                        ("kind", Enum(whims)),
                        ("target", Text(0, ReflectionParser.MaxReasonChars)),
                        ("reason", Text(0, ReflectionParser.MaxReasonChars))),
                    new JsonObject { ["type"] = "null" }),
            }),
            ("beliefs", Items(2, Object(
                ("name", Text(1, ReflectionParser.MaxReasonChars)),
                ("word", Enum(NarrativeConfig.Current.Words.ToArray())),
                ("delta", Number(-ReflectionParser.MaxBeliefDelta, ReflectionParser.MaxBeliefDelta)),
                ("memory", Text(1, ReflectionParser.MaxReasonChars))))));
    }

    private static JsonObject Conversation()
    {
        return Object(
            ("a", Text(1, Conversations.MaxLineChars)),
            ("b", Text(1, Conversations.MaxLineChars)));
    }

    private static JsonObject Object(params (string name, JsonNode value)[] properties)
    {
        var values = new JsonObject();
        var required = new JsonArray();
        foreach ((string name, JsonNode value) in properties)
        {
            values[name] = value;
            required.Add(name);
        }
        return new JsonObject
        {
            ["type"] = "object",
            ["properties"] = values,
            ["required"] = required,
            ["additionalProperties"] = false,
        };
    }

    private static JsonObject Items(int max, JsonObject item)
    {
        return new JsonObject { ["type"] = "array", ["items"] = item, ["maxItems"] = max };
    }

    private static JsonObject Text(int min, int max)
    {
        var node = new JsonObject { ["type"] = "string" };
        if (min > 0)
        {
            node["minLength"] = min;
        }
        if (max > 0)
        {
            node["maxLength"] = max;
        }
        return node;
    }

    private static JsonObject Enum(IReadOnlyList<string> values)
    {
        return values.Count == 0
            ? Text(0, ReflectionParser.MaxReasonChars)
            : new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(values.Select(value => (JsonNode)value).ToArray()) };
    }

    private static JsonObject Number(float min, float max)
    {
        return new JsonObject { ["type"] = "number", ["minimum"] = min, ["maximum"] = max };
    }

    private static JsonObject Integer(int min, int max)
    {
        return new JsonObject { ["type"] = "integer", ["minimum"] = min, ["maximum"] = max };
    }
}
