using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using WaylithMinds.Narrative;

namespace WaylithMinds.Colony;

internal sealed class HospitalConcern : IConcernHandler
{
    public IReadOnlyList<string> Kinds { get; } = new[] { Concerns.Hospital };

    public string Decide(string kind, Pawn pawn, PawnMind mind, ColonyView view, MindTask task, int now)
    {
        ColonyNeeds needs = view.Needs;
        ConcernInputs c = view.Inputs;
        var parts = new List<string>();
        if (c.Patients > 0 && WorkPlanner.Raise(view.State, pawn, WorkTypeDefOf.Doctor, now, Concerns.Hospital))
        {
            parts.Add("Minds_DoDoctorFirst".Translate(c.Patients).Resolve());
        }
        if (!c.MedicalBed && (c.Patients > 0 || c.Sheltered))
        {
            string where = CrisisPlanner.PlaceMedicalSpot(view.Map, view.Anchor, view.State, now, pawn.thingIDNumber);
            if (where != null)
            {
                parts.Add("Minds_DoMedicalSpot".Translate(where).Resolve());
            }
        }
        List<Pawn> unreachable = CrisisPlanner.Unreachable(view.Map, view.State, needs.Colonists);
        if (unreachable.Count > 0)
        {
            parts.Add("Minds_DoOpenRescue".Translate(CrisisPlanner.OpenRescue(view.Map, view.State, unreachable), string.Join(", ", unreachable.Select(p => p.LabelShort))).Resolve());
        }
        List<Pawn> untreated = CrisisPlanner.Untreated(needs.Colonists);
        int doctors = needs.Colonists.Count(p => Authority.Able(p) && !CrisisPlanner.Incapacitated(p) && p.workSettings?.GetPriority(WorkTypeDefOf.Doctor) == 1);
        Pawn helper = untreated.Count <= doctors ? null
            : PawnPick.Best(needs.Colonists.Where(p => p != pawn && !CrisisPlanner.Incapacitated(p) && p.workSettings?.GetPriority(WorkTypeDefOf.Doctor) != 1), WorkTypeDefOf.Doctor);
        if (helper != null && Delegation.Ask(pawn, mind, helper, Concerns.Hospital, null, "Minds_ConcernCare".Translate(untreated.Count, doctors).Resolve(), view, now))
        {
            parts.Add("Minds_DoAskDoctor".Translate(helper.LabelShort).Resolve());
        }
        if (c.IncapacitatedWards > 0 && WorkPlanner.Raise(view.State, pawn, WorkTypeDefOf.Warden, now, Concerns.Hospital))
        {
            parts.Add("Minds_DoWardenFirst".Translate(c.IncapacitatedWards).Resolve());
        }
        if (c.PatientsUnrested > 0)
        {
            int asked = 0;
            foreach (Pawn patient in CrisisPlanner.Unrested(view.Patients, needs.Colonists))
            {
                if (patient == pawn)
                {
                    asked += WorkPlanner.Raise(view.State, pawn, CrisisPlanner.BedRest(), now, Concerns.Rest) ? 1 : 0;
                    continue;
                }
                asked += Delegation.Ask(pawn, mind, patient, Concerns.Rest, null, "Minds_ConcernRest".Translate(patient.LabelShort).Resolve(), view, now) ? 1 : 0;
            }
            if (asked > 0)
            {
                parts.Add("Minds_DoRest".Translate(asked).Resolve());
            }
        }
        if (c.Diseased > 0 && c.Medicine <= 0 && !c.HerbalBilled)
        {
            (string bench, int healroot) = CrisisPlanner.Medicine(view.Map, needs, pawn, view.State, now);
            if (bench != null)
            {
                parts.Add("Minds_DoHerbal".Translate(bench).Resolve());
            }
            else if (healroot > 0)
            {
                parts.Add("Minds_DoHealroot".Translate(healroot).Resolve());
            }
        }
        int marked = RoomPlanner.MarkMedical(view.Map, view.State, now);
        if (marked > 0)
        {
            parts.Add("Minds_DoMedicalBeds".Translate(marked).Resolve());
        }
        if (Concerns.MedicalRoomPull(c, PlannerWeights.Concern) >= Concerns.Threshold(Concerns.Hospital, PlannerWeights.Concern, view.Map))
        {
            int beds = RoomPlanner.ServeMedicalBeds(view.Map, needs, view.State, c.Patients, c.CanStartRoom, now, pawn.thingIDNumber);
            if (beds > 0)
            {
                parts.Add("Minds_DoMedicalRoomBeds".Translate(beds).Resolve());
            }
        }
        return ConcernHandlers.Join(parts);
    }
}
