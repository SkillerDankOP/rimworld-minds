using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace WaylithMinds.Colony;

public class StoresComponent : MapComponent
{
    internal Dictionary<string, int> zones = new();
    internal List<string> declined = new();
    internal int seen = -1;
    internal int askTick = -1;
    internal string askWhat;
    internal float askLoss;
    internal int wildSeen = -1;
    internal List<int> askZones = new();

    public StoresComponent(Map map) : base(map)
    {
    }

    internal static StoresComponent For(Map map) => map?.GetComponent<StoresComponent>();

    internal Zone_Stockpile Zone(string kind)
    {
        if (!zones.TryGetValue(kind, out int id)) return null;
        if (map.zoneManager.AllZones.FirstOrDefault(z => z.ID == id) is Zone_Stockpile zone) return zone;
        zones.Remove(kind);
        if (!declined.Contains(kind)) declined.Add(kind);
        return null;
    }

    internal bool Mine(Zone zone) => zone != null && zones.ContainsValue(zone.ID);

    public override void MapComponentTick()
    {
        int now = Find.TickManager.TicksGame;
        if ((now + map.uniqueID) % GenTicks.TickRareInterval != 0) return;
        StoresConfig config = StoresConfig.Current;
        if (config == null || !ColonyMindComponent.Enabled || !map.IsPlayerHome || Gym.CapabilityExecutionProbe.Isolated(map) || Gym.CapacityProbe.Enabled) return;
        ColonyMindComponent state = ColonyMindComponent.For(map);
        List<Pawn> colonists = ColonyNeeds.ColonistsOf(map);
        if (state == null || colonists.Count == 0) return;
        if (seen < 0) seen = now;
        try
        {
            if (state.cooldowns.Ready(Cooldowns.Stores, now, config.Pass.CadenceTicks))
            {
                state.cooldowns.Mark(Cooldowns.Stores, now);
                StoresLayout.Pass(this, state, colonists, now);
                StoresFollow.Pass(this, state, colonists, now);
                StoresHaul.Pass(state, colonists, now);
                StoresOpen.Pass(state, colonists, now);
                StoresWild.Pass(this, state, colonists, now);
            }
        }
        catch (Exception error)
        {
            Log.ErrorOnce($"{MindsMod.Tag} stores pass failed: {error}", Gen.HashCombineInt(map.uniqueID, 0x5e02));
        }
    }

    public override void ExposeData()
    {
        Scribe_Collections.Look(ref zones, "zones", LookMode.Value, LookMode.Value);
        Scribe_Collections.Look(ref declined, "declined", LookMode.Value);
        Scribe_Values.Look(ref seen, "seen", -1);
        Scribe_Values.Look(ref askTick, "askTick", -1);
        Scribe_Values.Look(ref askWhat, "askWhat");
        Scribe_Values.Look(ref askLoss, "askLoss");
        Scribe_Values.Look(ref wildSeen, "wildSeen", -1);
        Scribe_Collections.Look(ref askZones, "askZones", LookMode.Value);
        if (Scribe.mode == LoadSaveMode.PostLoadInit)
        {
            zones ??= new Dictionary<string, int>();
            declined ??= new List<string>();
            askZones ??= new List<int>();
        }
    }
}
