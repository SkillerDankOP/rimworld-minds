using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;

namespace WaylithMinds.Colony;

internal sealed class StoreSurvey
{
    internal int Tick = -1;
    internal int Count;
    internal float Value;
    internal int RoofedCount;
    internal float RoofedValue;
    internal int StoredCount;
    internal float StoredValue;
    internal int OpenCount;
    internal float OpenValue;
    internal int Forbidden;
    internal int Unreachable;
    internal int Waiting;
    internal float WaitingValue;
    internal float WaitingLoss;
    internal float Loss;
    internal readonly Dictionary<string, int> Slots = new();
    internal readonly List<Thing> Goods = new();
    internal readonly List<Thing> ForbiddenGoods = new();
    internal readonly List<(Thing thing, float loss)> WaitingGoods = new();
}

internal static class StoreSurveys
{
    private static readonly Dictionary<int, StoreSurvey> surveys = new();

    static StoreSurveys() => GameReset.Register(surveys.Clear);

    internal static StoreSurvey Of(Map map, int now)
    {
        if (surveys.TryGetValue(map.uniqueID, out StoreSurvey known) && known.Tick >= 0 && now >= known.Tick && now - known.Tick < GenTicks.TickRareInterval) return known;
        var survey = new StoreSurvey { Tick = now };
        int limit = CapacityContract.Current?.MaxMapThings ?? 4096;
        List<Pawn> haulers = ColonyNeeds.ColonistsOf(map).Where(p => !p.Downed && !p.Dead && p.Spawned).ToList();
        foreach (Thing thing in map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver).Take(limit))
        {
            if (!thing.Spawned || !StoresLedger.Ours(thing)) continue;
            float value = StoresLedger.Worth(thing);
            bool roofed = thing.Position.Roofed(map);
            bool stored = StoreUtility.IsInValidStorage(thing);
            survey.Goods.Add(thing);
            survey.Count++;
            survey.Value += value;
            if (roofed) { survey.RoofedCount++; survey.RoofedValue += value; }
            if (stored) { survey.StoredCount++; survey.StoredValue += value; }
            if (!roofed && !stored) { survey.OpenCount++; survey.OpenValue += value; }
            string kind = StoreKinds.Of(thing.def);
            if (kind != null) survey.Slots[kind] = survey.Slots.GetValueOrDefault(kind) + (int)Math.Ceiling(thing.stackCount / (double)Math.Max(1, thing.def.stackLimit));
            float loss = Shelter.Row(thing, map)?.Loss ?? 0f;
            survey.Loss += loss;
            if (thing.IsForbidden(Faction.OfPlayer)) { survey.Forbidden++; survey.ForbiddenGoods.Add(thing); continue; }
            if (!haulers.Any(p => p.CanReach(thing, PathEndMode.ClosestTouch, Danger.Some))) { survey.Unreachable++; continue; }
            if (kind == StoreKinds.Chunks) continue;
            StoragePriority current = StoreUtility.CurrentStoragePriorityOf(thing);
            if (!StoreUtility.TryFindBestBetterStorageFor(thing, null, map, current, Faction.OfPlayer, out _, out _, false)) continue;
            survey.Waiting++;
            survey.WaitingGoods.Add((thing, loss));
            survey.WaitingValue += value;
            survey.WaitingLoss += loss;
        }
        surveys[map.uniqueID] = survey;
        return survey;
    }
}
