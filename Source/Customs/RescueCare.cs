using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using WaylithMinds.Colony;

namespace WaylithMinds.Customs;

public class RescueCareRecord : IExposable
{
    public int patient;
    public int rescuer;
    public string rescuerName;
    public int map;
    public int tick;
    public bool tended;
    public List<int> wounds = new();

    internal bool InWindow(int now, int window) => now >= tick && now - tick <= window;

    public void ExposeData()
    {
        Scribe_Values.Look(ref patient, "patient");
        Scribe_Values.Look(ref rescuer, "rescuer");
        Scribe_Values.Look(ref rescuerName, "rescuerName");
        Scribe_Values.Look(ref map, "map");
        Scribe_Values.Look(ref tick, "tick");
        Scribe_Values.Look(ref tended, "tended");
        Scribe_Collections.Look(ref wounds, "wounds", LookMode.Value);
        if (Scribe.mode == LoadSaveMode.PostLoadInit)
        {
            wounds ??= new List<int>();
        }
    }
}

internal sealed class RescueTend
{
    internal RescueCareRecord Record;
    internal float Bleed;
    internal List<(Hediff_Injury Injury, float Bleed)> Wounds;
}

internal static class RescueCare
{
    internal const string TendedEvent = "rescue_tended";
    private const int Kept = 48;

    private static int Window(CustomsContract contract) => (int)(contract.Experience["rescue_tend_hours"] * GenDate.TicksPerHour);

    private static List<RescueCareRecord> Records => CustomsComponent.Instance?.rescues;

    internal static bool AcuteBleeding(int deathInTicks, float hours) =>
        deathInTicks >= 0 && deathInTicks <= hours * GenDate.TicksPerHour;

    internal static bool MaterialTend(float before, float stopped, float share) =>
        before > 0f && stopped > 0f && stopped >= before * share;

    internal static void Prune(CustomsContract contract, int now)
    {
        int window = Window(contract);
        Records?.RemoveAll(r => !r.InWindow(now, window));
    }

    internal static void Delivered(Pawn rescuer, Pawn patient, int now)
    {
        CustomsContract contract = CustomsContract.Current;
        List<RescueCareRecord> records = Records;
        Map map = patient.Map;
        if (contract == null || records == null || !ColonyMindComponent.Enabled || map?.IsPlayerHome != true
            || !rescuer.IsFreeColonist || !patient.IsFreeColonist
            || !AcuteBleeding(HealthUtility.TicksUntilDeathDueToBloodLoss(patient), contract.Experience["rescue_bleed_hours"]))
        {
            return;
        }
        var wounds = patient.health.hediffSet.hediffs.OfType<Hediff_Injury>()
            .Where(w => w.BleedRate > 0f && w.TendableNow() && !w.IsTended()).Select(w => w.loadID).ToList();
        if (wounds.Count == 0)
        {
            return;
        }
        Prune(contract, now);
        RescueCareRecord previous = records.LastOrDefault(r => r.patient == patient.thingIDNumber);
        if (previous != null && previous.map == map.uniqueID && previous.wounds.Any(wounds.Contains))
        {
            return;
        }
        if (previous != null)
        {
            records.Remove(previous);
        }
        records.Add(new RescueCareRecord
        {
            patient = patient.thingIDNumber, rescuer = rescuer.thingIDNumber, rescuerName = rescuer.LabelShort, map = map.uniqueID, tick = now, wounds = wounds,
        });
        if (records.Count > Kept)
        {
            records.RemoveAt(0);
        }
    }

    internal static RescueTend BeforeTend(Pawn doctor, Pawn patient)
    {
        if (doctor == null || patient == null || doctor == patient || doctor.Dead || patient.Dead
            || !doctor.IsFreeColonist || !patient.IsFreeColonist || patient.Map?.IsPlayerHome != true || doctor.Map != patient.Map)
        {
            return null;
        }
        RescueCareRecord record = Records?.LastOrDefault(r => r.patient == patient.thingIDNumber && r.map == patient.Map.uniqueID);
        CustomsContract contract = CustomsContract.Current;
        if (record == null || record.tended || contract == null || !record.InWindow(Find.TickManager.TicksGame, Window(contract)))
        {
            return null;
        }
        return new RescueTend
        {
            Record = record,
            Bleed = patient.health.hediffSet.BleedRateTotal,
            Wounds = patient.health.hediffSet.hediffs.OfType<Hediff_Injury>()
                .Where(w => record.wounds.Contains(w.loadID) && w.BleedRate > 0f && w.TendableNow() && !w.IsTended())
                .Select(w => (w, w.BleedRate)).ToList(),
        };
    }

    internal static void AfterTend(RescueTend tend, Pawn doctor, Pawn patient)
    {
        CustomsContract contract = CustomsContract.Current;
        if (tend == null || contract == null || !ColonyMindComponent.Enabled || patient.Dead || tend.Record.tended)
        {
            return;
        }
        float stopped = tend.Wounds.Where(w => w.Injury.IsTended() && w.Injury.BleedRate <= 0f).Sum(w => w.Bleed);
        if (MaterialTend(tend.Bleed, stopped, contract.Experience["rescue_tended_bleed_share"]))
        {
            tend.Record.tended = true;
            Experience.RescueTended(CustomsComponent.Instance, contract, tend.Record, doctor, patient, Find.TickManager.TicksGame);
        }
    }
}
