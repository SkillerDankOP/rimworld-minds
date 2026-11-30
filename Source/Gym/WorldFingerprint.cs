using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using HarmonyLib;
using RimWorld;
using Verse;

namespace WaylithMinds.Gym;

internal static class WorldFingerprint
{
    internal const int MaxListed = 256;
    private static Dictionary<string, object> taken;

    internal static Dictionary<string, object> Current => taken ?? throw new InvalidOperationException("no world fingerprint: the gym has not begun serving a game");

    internal static void Take()
    {
        Map map = Find.Maps[0];
        List<Pawn> colonists = map.mapPawns.FreeColonists.OrderBy(p => p.thingIDNumber).ToList();
        List<Thing> things = map.listerThings.AllThings.Where(t => t.Spawned && t is not Pawn && t.def.category is not (ThingCategory.Mote or ThingCategory.Ethereal or ThingCategory.Projectile)).ToList();
        List<Pawn> pawns = map.mapPawns.AllPawnsSpawned.ToList();
        taken = new Dictionary<string, object>
        {
            ["format"] = "minds-world-fingerprint-v1",
            ["tick"] = Find.TickManager.TicksGame,
            ["seed"] = Find.World.info.seedString,
            ["tile"] = map.Tile.tileId,
            ["biome"] = map.Biome.defName,
            ["size"] = new[] { map.Size.x, map.Size.z },
            ["colonists"] = colonists.Select(p => new Dictionary<string, object>
            {
                ["name"] = p.Name?.ToStringFull,
                ["childhood"] = p.story?.Childhood?.defName,
                ["adulthood"] = p.story?.Adulthood?.defName,
                ["traits"] = p.story?.traits?.allTraits.Select(t => t.def.defName + ":" + t.Degree).ToList(),
                ["age"] = p.ageTracker.AgeBiologicalYears,
            }).ToList(),
            ["terrain"] = Digest(map.AllCells.Select(c => c.GetTerrain(map).defName + "/" + (c.GetRoof(map)?.defName ?? "-"))),
            ["things"] = Digest(things.Select(Line).OrderBy(s => s, StringComparer.Ordinal)),
            ["things_by_def"] = things.GroupBy(t => t.def.defName).OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count()),
            ["pawns"] = Digest(pawns.Select(Line).OrderBy(s => s, StringComparer.Ordinal)),
            ["pawn_kinds"] = pawns.GroupBy(p => p.kindDef.defName + "/" + (p.Faction?.def.defName ?? "-")).OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count()),
            ["structures"] = things.Where(Structure).OrderBy(Line, StringComparer.Ordinal).Take(MaxListed).Select(t => new Dictionary<string, object>
            {
                ["def"] = t.def.defName,
                ["faction"] = t.Faction?.def.defName,
                ["pos"] = new[] { t.Position.x, t.Position.z },
            }).ToList(),
            ["mod_draws"] = RandAudit.Enabled ? RandAudit.Sites.OrderByDescending(p => p.Value).Select(p => new Dictionary<string, object> { ["site"] = p.Key, ["draws"] = p.Value }).ToList() : null,
        };
    }

    private static bool Structure(Thing thing) => thing.def.category == ThingCategory.Building && thing.Faction != Faction.OfPlayer
        && (thing.Faction != null || thing.def.defName.StartsWith("Ancient", StringComparison.Ordinal));

    private static string Line(Thing thing) => string.Join("|", thing.def.defName, thing.Stuff?.defName ?? "-", thing.Position.x, thing.Position.z, thing.stackCount, thing.Faction?.def.defName ?? "-",
        thing is Pawn pawn ? pawn.kindDef.defName : "-");

    private static string Digest(IEnumerable<string> lines)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (string line in lines)
        {
            sha.AppendData(Encoding.UTF8.GetBytes(line));
            sha.AppendData(new byte[] { 10 });
        }
        return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
    }
}

[HarmonyPatch(typeof(MurmurHash), nameof(MurmurHash.GetInt))]
internal static class RandAudit
{
    internal static readonly bool Enabled = Environment.GetEnvironmentVariable("MINDS_RAND_AUDIT") == "1";
    internal static readonly Dictionary<string, int> Sites = new();
    private static HashSet<System.Reflection.Assembly> modAssemblies;

    private static HashSet<System.Reflection.Assembly> ModAssemblies => modAssemblies ??= LoadedModManager.RunningMods
        .Where(m => !m.IsOfficialMod && m.PackageId != "brrainz.harmony").SelectMany(m => m.assemblies.loadedAssemblies).ToHashSet();
    internal static volatile bool Window;
    private static readonly AccessTools.FieldRef<uint> Seed = AccessTools.StaticFieldRefAccess<uint>(AccessTools.Field(typeof(Rand), "seed"));
    private static readonly AccessTools.FieldRef<uint> Iterations = AccessTools.StaticFieldRefAccess<uint>(AccessTools.Field(typeof(Rand), "iterations"));

    private static bool Prepare() => GymBoot.Active && Enabled;

    private static void Prefix(uint seed, uint input)
    {
        if (!Window || seed != Seed() || input + 1 != Iterations())
        {
            return;
        }
        foreach (StackFrame frame in new StackTrace(1, false).GetFrames())
        {
            Type type = frame.GetMethod()?.DeclaringType;
            if (type == null || !ModAssemblies.Contains(type.Assembly))
            {
                continue;
            }
            if (type.Namespace == typeof(GymBoot).Namespace)
            {
                return;
            }
            string site = type.FullName + "." + frame.GetMethod().Name;
            lock (Sites)
            {
                Sites[site] = Sites.GetValueOrDefault(site) + 1;
            }
            return;
        }
    }
}
