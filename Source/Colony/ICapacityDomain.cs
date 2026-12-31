using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace WaylithMinds.Colony;

internal interface ICapacityDomain
{
    string Key { get; }
    CapacityObservation Observe(ColonyMindComponent state, int now);
    List<CapacityProposal> Propose(ColonyMindComponent state, Pawn actor, CapacityObservation observed);
    bool Step(ColonyMindComponent state, CapacityExecution run, CapacityNode node, int now);
    bool Used(ColonyMindComponent state, CapacityExecution run, CapacityObservation observed);
    void Cancel(ColonyMindComponent state, CapacityExecution run);
    IEnumerable<WorkTypeDef> WorkNeeded(CapacityExecution run);
    int BaselineUnits(ColonyMindComponent state, CapacityProposal proposal);
    int Timeout => CapacityContract.Current.TimeoutTicks;
    bool Urgent(CapacityExecution run) => false;
    IEnumerable<int[]> Occupies(CapacityProposal proposal) => Enumerable.Empty<int[]>();
    IEnumerable<int> Binds(CapacityProposal proposal) => CapacityPlanner.Bound(proposal, true);
    IEnumerable<string> Measures(CapacityProposal proposal) => CapacityPlanner.Measured(proposal);
}
