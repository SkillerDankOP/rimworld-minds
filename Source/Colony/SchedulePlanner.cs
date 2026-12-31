using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RimWorld;
using Verse;
using WaylithMinds.Narrative;

namespace WaylithMinds.Colony;

internal static class SchedulePlanner
{
    private static TraitDef nightOwl;
    private static bool bound;

    private static bool NightOwl(Pawn pawn)
    {
        if (!bound)
        {
            nightOwl = DefDatabase<TraitDef>.GetNamedSilentFail("NightOwl");
            bound = true;
        }
        return nightOwl != null && pawn.story?.traits?.HasTrait(nightOwl) == true;
    }

    private static bool Ready(Pawn pawn)
    {
        return pawn.timetable?.times != null && pawn.timetable.times.Count >= GenDate.HoursPerDay;
    }

    internal static bool Mine(Pawn pawn, PawnMind mind, int hour)
    {
        if (!Ready(pawn))
        {
            return false;
        }
        Baseline(pawn, mind);
        string current = pawn.timetable.times[hour].defName;
        string owned = mind.ownedHours[hour];
        if (!owned.NullOrEmpty())
        {
            return current == owned;
        }
        return mind.hourBaseline[hour] == Default(hour).defName && current == mind.hourBaseline[hour];
    }

    private static void Baseline(Pawn pawn, PawnMind mind)
    {
        if (mind.hourBaseline.Count == GenDate.HoursPerDay)
        {
            return;
        }
        mind.hourBaseline.Clear();
        mind.ownedHours.Clear();
        for (int hour = 0; hour < GenDate.HoursPerDay; hour++)
        {
            mind.hourBaseline.Add(pawn.timetable.times[hour].defName);
            mind.ownedHours.Add("");
        }
    }

    private static TimeAssignmentDef Default(int hour)
    {
        return hour > 5 && hour <= 21 ? TimeAssignmentDefOf.Anything : TimeAssignmentDefOf.Sleep;
    }

    private static string Set(Pawn pawn, PawnMind mind, int hour, TimeAssignmentDef def)
    {
        if (!Mine(pawn, mind, hour))
        {
            return null;
        }
        string was = pawn.timetable.times[hour].defName;
        if (was != def.defName)
        {
            pawn.timetable.SetAssignment(hour, def);
        }
        mind.ownedHours[hour] = def.defName;
        return was;
    }

    internal static bool Lend(Pawn pawn, PawnMind mind, int hour, TimeAssignmentDef def)
    {
        return Ready(pawn) && !pawn.timetable.times.Contains(def) && Set(pawn, mind, hour, def) != null;
    }

    internal static bool NightOwlUnset(Pawn pawn, PawnMind mind)
    {
        if (!Ready(pawn) || !NightOwl(pawn))
        {
            return false;
        }
        int start = PlannerWeights.Schedule.NightOwlSleepStart;
        return pawn.timetable.times[start % GenDate.HoursPerDay] != TimeAssignmentDefOf.Sleep && Mine(pawn, mind, start % GenDate.HoursPerDay);
    }

    internal static int OwnSleep(Pawn pawn, PawnMind mind)
    {
        if (!Ready(pawn) || !NightOwl(pawn))
        {
            return 0;
        }
        ScheduleWeights weights = PlannerWeights.Schedule;
        int changed = 0;
        for (int hour = 0; hour < GenDate.HoursPerDay; hour++)
        {
            int after = (hour - weights.NightOwlSleepStart + GenDate.HoursPerDay) % GenDate.HoursPerDay;
            TimeAssignmentDef def = after < weights.SleepHours ? TimeAssignmentDefOf.Sleep : TimeAssignmentDefOf.Anything;
            string was = Set(pawn, mind, hour, def);
            changed += was != null && was != def.defName ? 1 : 0;
        }
        return changed;
    }

    internal static int HotHours(Pawn pawn, float[] forecast)
    {
        float ceiling = pawn.SafeTemperatureRange().max + PlannerWeights.Schedule.SiestaMarginCelsius;
        return forecast.Count(temperature => temperature > ceiling);
    }

    internal static int HottestStart(float[] forecast)
    {
        int hours = PlannerWeights.Schedule.SleepHours;
        int best = 0;
        float bestSum = float.MinValue;
        for (int start = 0; start < GenDate.HoursPerDay; start++)
        {
            float sum = 0f;
            for (int i = 0; i < hours; i++)
            {
                sum += forecast[(start + i) % GenDate.HoursPerDay];
            }
            if (sum > bestSum)
            {
                bestSum = sum;
                best = start;
            }
        }
        return best;
    }

    internal static bool SleepsAt(Pawn pawn, int hour)
    {
        return Ready(pawn) && pawn.timetable.times[hour] == TimeAssignmentDefOf.Sleep;
    }

    private static bool InSleepBlock(int hour, int start, int hours) => (hour - start + GenDate.HoursPerDay) % GenDate.HoursPerDay < hours;

    internal static bool FollowsSleepBlock(Pawn pawn, int start)
    {
        if (!Ready(pawn)) return false;
        int hours = PlannerWeights.Schedule.SleepHours;
        for (int hour = 0; hour < GenDate.HoursPerDay; hour++)
        {
            if ((pawn.timetable.times[hour] == TimeAssignmentDefOf.Sleep) != InSleepBlock(hour, start, hours)) return false;
        }
        return true;
    }

    internal static bool TryArrangeSleepBlock(Pawn pawn, PawnMind mind, int start)
    {
        if (!Ready(pawn)) return false;
        int hours = PlannerWeights.Schedule.SleepHours;
        for (int hour = 0; hour < GenDate.HoursPerDay; hour++)
        {
            if ((pawn.timetable.times[hour] == TimeAssignmentDefOf.Sleep) != InSleepBlock(hour, start, hours) && !Mine(pawn, mind, hour)) return false;
        }
        for (int hour = 0; hour < GenDate.HoursPerDay; hour++)
        {
            bool sleep = InSleepBlock(hour, start, hours);
            if ((pawn.timetable.times[hour] == TimeAssignmentDefOf.Sleep) != sleep)
            {
                Set(pawn, mind, hour, sleep ? TimeAssignmentDefOf.Sleep : TimeAssignmentDefOf.Anything);
            }
        }
        return FollowsSleepBlock(pawn, start);
    }

    internal static void RestoreOwnedSleepBlock(Pawn pawn, PawnMind mind, int start)
    {
        if (!Ready(pawn) || mind.ownedHours.Count != GenDate.HoursPerDay) return;
        int hours = PlannerWeights.Schedule.SleepHours;
        for (int hour = 0; hour < GenDate.HoursPerDay; hour++)
        {
            TimeAssignmentDef current = pawn.timetable.times[hour];
            bool sleep = InSleepBlock(hour, start, hours);
            if (mind.ownedHours[hour] == current.defName && (current == TimeAssignmentDefOf.Sleep) != sleep)
            {
                Set(pawn, mind, hour, sleep ? TimeAssignmentDefOf.Sleep : TimeAssignmentDefOf.Anything);
            }
        }
    }

    internal static int SleepFrom(Pawn pawn, PawnMind mind, int start)
    {
        if (!Ready(pawn))
        {
            return 0;
        }
        int hours = PlannerWeights.Schedule.SleepHours;
        int changed = 0;
        for (int hour = 0; hour < GenDate.HoursPerDay; hour++)
        {
            TimeAssignmentDef def = InSleepBlock(hour, start, hours) ? TimeAssignmentDefOf.Sleep : TimeAssignmentDefOf.Anything;
            string was = Set(pawn, mind, hour, def);
            changed += was != null && was != def.defName ? 1 : 0;
        }
        return changed;
    }

    internal static int NightStart(Pawn pawn)
    {
        ScheduleWeights weights = PlannerWeights.Schedule;
        return NightOwl(pawn) ? weights.NightOwlSleepStart : weights.SleepStart;
    }

    internal static List<string> Relieve(Pawn pawn, PawnMind mind, int joyHours, int sleepHours)
    {
        var changed = new List<string>();
        if (!Ready(pawn))
        {
            return changed;
        }
        int start = GenLocalDate.HourOfDay(pawn);
        for (int step = 0; step < GenDate.HoursPerDay && joyHours + sleepHours > 0; step++)
        {
            int hour = (start + step) % GenDate.HoursPerDay;
            TimeAssignmentDef current = pawn.timetable.times[hour];
            if (current != TimeAssignmentDefOf.Anything && current != TimeAssignmentDefOf.Work)
            {
                continue;
            }
            TimeAssignmentDef def = sleepHours > 0 ? TimeAssignmentDefOf.Sleep : TimeAssignmentDefOf.Joy;
            string was = Set(pawn, mind, hour, def);
            if (was == null)
            {
                continue;
            }
            changed.Add(string.Join("=", hour.ToString(CultureInfo.InvariantCulture), was, def.defName));
            if (def == TimeAssignmentDefOf.Sleep)
            {
                sleepHours--;
            }
            else
            {
                joyHours--;
            }
        }
        return changed;
    }

    internal static void Restore(Pawn pawn, PawnMind mind, List<string> hours)
    {
        if (!Ready(pawn))
        {
            return;
        }
        foreach (string entry in hours)
        {
            string[] parts = entry.Split('=');
            if (parts.Length != 3 || !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int hour) || hour < 0 || hour >= GenDate.HoursPerDay)
            {
                continue;
            }
            TimeAssignmentDef was = DefDatabase<TimeAssignmentDef>.GetNamedSilentFail(parts[1]);
            if (was != null && pawn.timetable.times[hour].defName == parts[2] && Mine(pawn, mind, hour))
            {
                Set(pawn, mind, hour, was);
            }
        }
    }
}
