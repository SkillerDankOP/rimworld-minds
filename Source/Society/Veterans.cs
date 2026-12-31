using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using WaylithMinds.Narrative;

namespace WaylithMinds.Society;

public class VeteranRecord : IExposable
{
    public Pawn pawn;
    public int id = -1;
    public string name;
    public int faction = -1;
    public int left = -1;
    public int returns;
    public int returned = -1;

    public void ExposeData()
    {
        Scribe_References.Look(ref pawn, "pawn", true);
        Scribe_Values.Look(ref id, "id", -1);
        Scribe_Values.Look(ref name, "name");
        Scribe_Values.Look(ref faction, "faction", -1);
        Scribe_Values.Look(ref left, "left", -1);
        Scribe_Values.Look(ref returns, "returns");
        Scribe_Values.Look(ref returned, "returned", -1);
    }
}

internal static class VeteranMath
{
    internal static float Weight(int memories, int regard, int returns) => memories + regard + returns;

    internal static List<int> Trim(IReadOnlyList<(int id, float weight, int left)> kept, int cap)
    {
        return kept.Count <= cap ? new List<int>()
            : kept.OrderBy(k => k.weight).ThenBy(k => k.left).ThenBy(k => k.id).Take(kept.Count - cap).Select(k => k.id).ToList();
    }
}

internal static class Veterans
{
    internal const string VeteranKind = "veteran";

    private sealed class Group
    {
        internal Faction Faction;
        internal bool Home;
        internal int Chosen;
        internal readonly Dictionary<int, int> Offered = new();
    }

    private static readonly List<Group> groups = new();
    private static readonly Func<Pawn, PawnGenerationRequest, bool> Fits =
        AccessTools.MethodDelegate<Func<Pawn, PawnGenerationRequest, bool>>(AccessTools.Method(typeof(PawnGenerator), "IsValidCandidateToRedress"));

    internal static void Reset() => groups.Clear();

    internal static void Left(Pawn pawn)
    {
        SocietyConfig config = SocietyConfig.Current;
        SocietyComponent state = SocietyComponent.Instance;
        PawnMind mind = pawn == null ? null : NarrativeComponent.Instance?.MindOf(pawn.thingIDNumber);
        if (config == null || state == null || mind == null || pawn.Dead || pawn.Faction == null || pawn.Faction.IsPlayer || !pawn.RaceProps.Humanlike
            || mind.memories.Count < config.VeteranMinMemories || !Find.WorldPawns.Contains(pawn) || Find.WorldPawns.GetSituation(pawn) != WorldPawnSituation.Free)
        {
            return;
        }
        Find.WorldPawns.ForcefullyKeptPawns.Add(pawn);
        VeteranRecord record = state.VeteranOf(pawn.thingIDNumber);
        if (record == null)
        {
            record = new VeteranRecord { pawn = pawn, id = pawn.thingIDNumber };
            state.AddVeteran(record);
        }
        record.pawn = pawn;
        record.name = pawn.LabelShort;
        record.faction = pawn.Faction.loadID;
        record.left = Find.TickManager.TicksGame;
        NarrativeComponent.Count("veteran_kept");
        Trim(state, config.VeteranCap);
    }

    internal static void Trim(SocietyComponent state, int cap)
    {
        NarrativeComponent component = NarrativeComponent.Instance;
        foreach (VeteranRecord gone in state.AllVeterans.Where(v => v.pawn == null || v.pawn.Dead || v.pawn.Discarded).ToList())
        {
            if (gone.pawn != null)
            {
                Find.WorldPawns.ForcefullyKeptPawns.Remove(gone.pawn);
            }
            state.RemoveVeteran(gone);
        }
        var kept = state.AllVeterans.Where(v => Find.WorldPawns.Contains(v.pawn)).Select(v =>
        {
            PawnMind mind = component?.MindOf(v.id);
            return (v.id, VeteranMath.Weight(mind?.memories.Count ?? 0, mind?.regard.Count ?? 0, v.returns), v.left);
        }).ToList();
        foreach (int id in VeteranMath.Trim(kept, cap))
        {
            VeteranRecord record = state.VeteranOf(id);
            Find.WorldPawns.ForcefullyKeptPawns.Remove(record.pawn);
            state.RemoveVeteran(record);
            NarrativeComponent.Count("veteran_let_go");
        }
    }

    internal static void Begin(PawnGroupMakerParms parms)
    {
        Map map = parms?.tile.Valid == true ? Find.WorldObjects.MapParentAt(parms.tile)?.Map : null;
        groups.Add(new Group { Faction = parms?.faction, Home = map?.IsPlayerHome == true });
    }

    internal static void End()
    {
        if (groups.Count > 0)
        {
            groups.RemoveAt(groups.Count - 1);
        }
    }

    internal static void Offer(ref PawnGenerationRequest request)
    {
        SocietyConfig config = SocietyConfig.Current;
        SocietyComponent state = SocietyComponent.Instance;
        Group group = groups.Count == 0 ? null : groups[groups.Count - 1];
        if (config == null || state == null || group == null || !group.Home || group.Faction == null || request.Faction != group.Faction
            || group.Chosen >= config.VeteransPerGroup || request.ForceGenerateNewPawn || !request.KindDef.RaceProps.Humanlike)
        {
            return;
        }
        Faction faction = group.Faction;
        PawnGenerationRequest slot = request;
        VeteranRecord veteran = state.AllVeterans.Where(v => v.faction == faction.loadID && v.pawn != null && !v.pawn.Dead
                && Find.WorldPawns.Contains(v.pawn) && Find.WorldPawns.GetSituation(v.pawn) == WorldPawnSituation.Free && Fits(v.pawn, slot))
            .OrderBy(v => group.Offered.GetValueOrDefault(v.id)).ThenByDescending(v => NarrativeComponent.Instance?.MindOf(v.id)?.memories.Count ?? 0)
            .ThenByDescending(v => v.left).ThenBy(v => v.id).FirstOrDefault();
        if (veteran == null)
        {
            return;
        }
        group.Offered[veteran.id] = group.Offered.GetValueOrDefault(veteran.id) + 1;
        NarrativeComponent.Count("veteran_offered");
        Pawn chosen = veteran.pawn;
        Predicate<Pawn> before = request.RedressValidator;
        request.RedressValidator = p => p == chosen && (before == null || before(p));
        request.MinChanceToRedressWorldPawn = 1f;
    }

    internal static void Generated(Pawn pawn)
    {
        SocietyComponent state = SocietyComponent.Instance;
        Group group = groups.Count == 0 ? null : groups[groups.Count - 1];
        VeteranRecord veteran = pawn == null || state == null || group == null ? null : state.VeteranOf(pawn.thingIDNumber);
        if (veteran == null || !group.Offered.ContainsKey(veteran.id))
        {
            return;
        }
        group.Chosen++;
        veteran.returns++;
        veteran.returned = Find.TickManager.TicksGame;
        NarrativeComponent.Count("veteran_returned");
        PawnMind mind = NarrativeComponent.Instance?.MindOf(pawn.thingIDNumber);
        string grudge = mind == null ? null : Regard.Text(mind);
        Record.Write(pawn, VeteranKind, "Minds_DoVeteranReturn".Translate(veteran.returns).Resolve(),
            "Minds_VeteranWhy".Translate(mind?.memories.Count ?? 0, grudge.NullOrEmpty() ? "-" : grudge).Resolve(), true);
    }
}

[HarmonyPatch(typeof(PawnGroupKindWorker), nameof(PawnGroupKindWorker.GeneratePawns), typeof(PawnGroupMakerParms), typeof(PawnGroupMaker), typeof(bool))]
internal static class VeteranGroupPatch
{
    private static void Prefix(PawnGroupMakerParms parms)
    {
        try
        {
            Veterans.Begin(parms);
        }
        catch (Exception e)
        {
            Log.ErrorOnce($"{MindsMod.Tag} veteran group hook failed: {e}", 0x50c401);
        }
    }

    private static void Finalizer()
    {
        Veterans.End();
    }
}

[HarmonyPatch(typeof(PawnGenerator), "GenerateOrRedressPawnInternal")]
internal static class VeteranRedressPatch
{
    private static void Prefix(ref PawnGenerationRequest request)
    {
        try
        {
            Veterans.Offer(ref request);
        }
        catch (Exception e)
        {
            Log.ErrorOnce($"{MindsMod.Tag} veteran redress hook failed: {e}", 0x50c402);
        }
    }

    private static void Postfix(Pawn __result)
    {
        try
        {
            Veterans.Generated(__result);
        }
        catch (Exception e)
        {
            Log.ErrorOnce($"{MindsMod.Tag} veteran return record failed: {e}", 0x50c403);
        }
    }
}

[HarmonyPatch(typeof(Pawn), nameof(Pawn.ExitMap))]
internal static class OutsiderExitPatch
{
    private static void Prefix(Pawn __instance)
    {
        try
        {
            Departures.Leaving(__instance);
        }
        catch (Exception e)
        {
            Log.ErrorOnce($"{MindsMod.Tag} departure record failed: {e}", 0x50c404);
        }
    }

    private static void Postfix(Pawn __instance)
    {
        try
        {
            Veterans.Left(__instance);
        }
        catch (Exception e)
        {
            Log.ErrorOnce($"{MindsMod.Tag} veteran keep failed: {e}", 0x50c405);
        }
    }
}
