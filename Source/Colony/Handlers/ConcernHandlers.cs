using System;
using System.Collections.Generic;
using System.Linq;
using Verse;
using WaylithMinds.Narrative;

namespace WaylithMinds.Colony;

internal interface IConcernHandler
{
    IReadOnlyList<string> Kinds { get; }

    string Decide(string kind, Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now);
}

internal sealed class NoActionConcerns : IConcernHandler
{
    public IReadOnlyList<string> Kinds { get; } = new[] { Concerns.Bed, Concerns.Idle, Concerns.Craft };

    public string Decide(string kind, Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now) => null;
}

[StaticConstructorOnStartup]
internal static class ConcernHandlers
{
    private static readonly Dictionary<string, IConcernHandler> handlers = Build();

    static ConcernHandlers()
    {
        List<string> missing = Concerns.Kinds.Where(kind => !handlers.ContainsKey(kind)).ToList();
        if (missing.Count > 0)
        {
            Log.Error($"{MindsMod.Tag} concern kinds without a handler or a no-action entry: {string.Join(", ", missing)}");
        }
    }

    internal static bool Delegated(string kind)
    {
        return handlers.TryGetValue(kind, out IConcernHandler handler) && handler is NoActionConcerns;
    }

    internal static string Decide(string kind, Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now)
    {
        return handlers.TryGetValue(kind, out IConcernHandler handler) ? handler.Decide(kind, pawn, mind, view, task, now) : null;
    }

    internal static string Join(List<string> parts)
    {
        return parts.Count == 0 ? null : string.Join("; ", parts);
    }

    private static Dictionary<string, IConcernHandler> Build()
    {
        var built = new Dictionary<string, IConcernHandler>();
        IEnumerable<Type> types = typeof(IConcernHandler).Assembly.GetTypes()
            .Where(type => typeof(IConcernHandler).IsAssignableFrom(type) && type.IsClass && !type.IsAbstract && type.GetConstructor(Type.EmptyTypes) != null)
            .OrderBy(type => type.FullName, StringComparer.Ordinal);
        foreach (Type type in types)
        {
            var handler = (IConcernHandler)Activator.CreateInstance(type);
            foreach (string kind in handler.Kinds)
            {
                if (built.TryGetValue(kind, out IConcernHandler other))
                {
                    Log.Error($"{MindsMod.Tag} concern kind {kind} is served by both {other.GetType().Name} and {type.Name}; {other.GetType().Name} keeps it");
                    continue;
                }
                built[kind] = handler;
            }
        }
        return built;
    }
}
