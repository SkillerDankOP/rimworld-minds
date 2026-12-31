using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;

namespace WaylithMinds.Colony;

internal static class StoresOpen
{
    private static readonly Dictionary<ThingDef, int> refused = new();

    static StoresOpen() => GameReset.Register(refused.Clear);

    internal static void Pass(ColonyMindComponent state, List<Pawn> colonists, int now)
    {
        Map map = state.map;
        StoresConfig config = StoresConfig.Current;
        StoreSurvey survey = StoreSurveys.Of(map, now);
        Pawn probe = colonists.Where(Authority.Able).OrderBy(p => p.thingIDNumber).FirstOrDefault();
        if (probe == null) return;
        List<Thing> owned = survey.Goods.Where(t => t.Spawned && !t.IsForbidden(Faction.OfPlayer) && (!refused.TryGetValue(t.def, out int since) || now - since >= config.Open.RetryTicks)
            && map.designationManager.DesignationOn(t, DesignationDefOf.Open) == null && StoreKinds.Openable(t, probe)).ToList();
        var opened = new List<Thing>();
        Pawn actor = null;
        foreach (Thing thing in Pick(owned, map))
        {
            if (opened.Count >= config.Open.PerPass) break;
            if (thing is IOpenable)
            {
                map.designationManager.AddDesignation(new Designation(thing, DesignationDefOf.Open));
                actor ??= PawnPick.Best(colonists, WorkTypeDefOf.Hauling, thing.Position);
                opened.Add(thing);
                continue;
            }
            Pawn opener = PawnPick.Ranked(colonists, WorkTypeDefOf.Hauling, thing.Position).FirstOrDefault(p => p.Spawned && p.Awake() && StoresHaul.Outdoors(p, map) && p.jobs.jobQueue.Count == 0
                && p.CanReserveAndReach(thing, PathEndMode.ClosestTouch, Danger.Some));
            if (opener == null) break;
            if (!Use(thing, opener, now))
            {
                refused[thing.def] = now;
                continue;
            }
            actor ??= opener;
            opened.Add(thing);
        }
        if (opened.Count == 0 || actor == null) return;
        StoresLedger.Fire(map, "open", opened.Count);
        DecisionRecord.Write(actor, "stores", "Minds_DoStoresOpen".Translate(string.Join(", ", opened.Select(t => t.LabelShort))).Resolve(),
            "Minds_StoresOpenWhy".Translate(opened[0].LabelShort).Resolve());
    }

    private static bool Use(Thing thing, Pawn opener, int now)
    {
        FloatMenuOption option = StoreKinds.OpenOption(thing, opener);
        if (option == null) return false;
        int windows = Find.WindowStack?.Count ?? 0;
        try { option.action(); }
        catch (Exception error)
        {
            Log.WarningOnce($"{MindsMod.Tag} opening {thing.def.defName} failed: {error.Message}", Gen.HashCombineInt(thing.def.shortHash, 0x5e03));
            return false;
        }
        while (Find.WindowStack != null && Find.WindowStack.Count > windows) Find.WindowStack.TryRemove(Find.WindowStack.Windows[Find.WindowStack.Count - 1], false);
        Job job = opener.CurJob?.targetA.Thing == thing ? opener.CurJob : opener.jobs.jobQueue.Select(q => q.job).FirstOrDefault(j => j.targetA.Thing == thing);
        if (job == null) return false;
        job.playerForced = false;
        StoresLedger.For(opener.Map).OpenJobs.Add(job.loadID);
        return true;
    }

    internal static IEnumerable<Thing> Pick(List<Thing> owned, Map map) => owned
        .OrderByDescending(t => Shelter.Row(t, map)?.Loss ?? 0f).ThenByDescending(StoresLedger.Worth).ThenBy(t => t.thingIDNumber);
}
