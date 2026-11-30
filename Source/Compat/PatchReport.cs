using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace WaylithMinds.Compat;

internal static class PatchReport
{
    private const string Prefix = "prefix";
    private const string Postfix = "postfix";
    private const string Transpiler = "transpiler";
    private const string Finalizer = "finalizer";

    private static readonly string[] TargetNames =
    {
        "JobGiver_AIFightEnemies.TryGiveJob",
        "Pawn_JobTracker.DetermineNextJob",
        "Pawn_HealthTracker.PreApplyDamage",
        "Pawn_HealthTracker.PostApplyDamage",
        "Pawn_InteractionsTracker.TryInteractWith",
        "LetterStack.ReceiveLetter",
        "TaleRecorder.RecordTale",
        "MainTabsRoot.ToggleTab",
        "Storyteller.StorytellerTick",
        "TickManager.TickManagerUpdate",
    };

    internal static Dictionary<string, object> Build()
    {
        string id = MindsMod.Harmony.Id;
        var ours = new List<Dictionary<string, object>>();
        var atRisk = new List<string>();
        foreach (MethodBase method in Harmony.GetAllPatchedMethods())
        {
            Patches info = Harmony.GetPatchInfo(method);
            List<string> mine = info == null ? new List<string>() : Kinds(info, id);
            if (mine.Count == 0)
            {
                continue;
            }
            ours.Add(new Dictionary<string, object>
            {
                ["method"] = Label(method),
                ["kinds"] = mine,
                ["patches"] = Describe(info, id),
                ["others"] = Owners(info, id),
            });
            if (AtRisk(info, id))
            {
                atRisk.Add(Label(method));
            }
        }
        var targets = new List<Dictionary<string, object>>();
        foreach (string name in TargetNames)
        {
            List<MethodBase> resolved = Resolve(name);
            if (resolved.Count == 0)
            {
                targets.Add(new Dictionary<string, object> { ["method"] = name, ["resolved"] = false, ["owners"] = new List<Dictionary<string, object>>() });
                continue;
            }
            foreach (MethodBase method in resolved)
            {
                Patches info = Harmony.GetPatchInfo(method);
                targets.Add(new Dictionary<string, object>
                {
                    ["method"] = Label(method),
                    ["resolved"] = true,
                    ["owners"] = info == null ? new List<Dictionary<string, object>>() : Owners(info, null),
                });
            }
        }
        return new Dictionary<string, object>
        {
            ["ours"] = ours.OrderBy(entry => (string)entry["method"], StringComparer.Ordinal).ToList(),
            ["targets"] = targets,
            ["at_risk"] = atRisk.OrderBy(name => name, StringComparer.Ordinal).ToList(),
        };
    }

    private static List<Dictionary<string, object>> Owners(Patches info, string skip)
    {
        return info.Owners.Where(owner => owner != skip).OrderBy(owner => owner, StringComparer.Ordinal)
            .Select(owner => new Dictionary<string, object>
            {
                ["owner"] = owner,
                ["kinds"] = Kinds(info, owner),
                ["patches"] = Describe(info, owner),
            }).ToList();
    }

    private static List<Dictionary<string, object>> Describe(Patches info, string owner)
    {
        var entries = new List<Dictionary<string, object>>();
        Describe(entries, info.Prefixes, Prefix, owner);
        Describe(entries, info.Postfixes, Postfix, owner);
        Describe(entries, info.Transpilers, Transpiler, owner);
        Describe(entries, info.Finalizers, Finalizer, owner);
        return entries;
    }

    private static void Describe(List<Dictionary<string, object>> entries, IEnumerable<Patch> patches, string kind, string owner)
    {
        foreach (Patch patch in patches.Where(patch => patch.owner == owner))
        {
            var entry = new Dictionary<string, object> { ["kind"] = kind, ["priority"] = patch.priority };
            if (patch.before != null && patch.before.Length > 0)
            {
                entry["before"] = patch.before.ToList();
            }
            if (patch.after != null && patch.after.Length > 0)
            {
                entry["after"] = patch.after.ToList();
            }
            entries.Add(entry);
        }
    }

    private static List<string> Kinds(Patches info, string owner)
    {
        var kinds = new List<string>();
        if (info.Prefixes.Any(patch => patch.owner == owner))
        {
            kinds.Add(Prefix);
        }
        if (info.Postfixes.Any(patch => patch.owner == owner))
        {
            kinds.Add(Postfix);
        }
        if (info.Transpilers.Any(patch => patch.owner == owner))
        {
            kinds.Add(Transpiler);
        }
        if (info.Finalizers.Any(patch => patch.owner == owner))
        {
            kinds.Add(Finalizer);
        }
        return kinds;
    }

    private static bool AtRisk(Patches info, string id)
    {
        var mine = info.Prefixes.Where(patch => patch.owner == id).ToList();
        bool skipped = mine.Count > 0 && info.Prefixes.Any(patch => patch.owner != id && ReturnsBool(patch) && RunsBefore(patch, mine, id));
        bool rewritten = info.Transpilers.Any(patch => patch.owner != id)
            && (info.Postfixes.Any(patch => patch.owner == id) || info.Finalizers.Any(patch => patch.owner == id));
        return skipped || rewritten;
    }

    private static bool RunsBefore(Patch foreign, List<Patch> mine, string id)
    {
        if (foreign.before != null && foreign.before.Contains(id))
        {
            return true;
        }
        if (mine.Any(patch => patch.before != null && patch.before.Contains(foreign.owner)))
        {
            return false;
        }
        return foreign.priority >= mine.Max(patch => patch.priority);
    }

    private static bool ReturnsBool(Patch patch)
    {
        Type result = patch.PatchMethod?.ReturnType;
        return result == typeof(bool) || result == typeof(bool).MakeByRefType();
    }

    private static List<MethodBase> Resolve(string name)
    {
        int dot = name.LastIndexOf('.');
        Type type = dot <= 0 ? null : TypeNamed(name.Substring(0, dot));
        string method = dot <= 0 ? null : name.Substring(dot + 1);
        if (type == null)
        {
            return new List<MethodBase>();
        }
        for (Type current = type; current != null; current = current.BaseType)
        {
            List<MethodBase> found = current.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Where(candidate => candidate.Name == method && !candidate.IsGenericMethodDefinition).Cast<MethodBase>().ToList();
            if (found.Count > 0)
            {
                return found;
            }
        }
        return new List<MethodBase>();
    }

    private static Type TypeNamed(string name)
    {
        return AccessTools.TypeByName(name) ?? AccessTools.TypeByName("Verse." + name) ?? AccessTools.TypeByName("RimWorld." + name);
    }

    private static string Label(MethodBase method)
    {
        string type = method.DeclaringType == null ? "" : method.DeclaringType.Name + ".";
        return type + method.Name + "(" + string.Join(", ", method.GetParameters().Select(parameter => parameter.ParameterType.Name)) + ")";
    }
}
