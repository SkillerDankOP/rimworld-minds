using System.Collections.Generic;
using WaylithMinds.Colony;
using Xunit;

public sealed class CapacityAcuteTests
{
    [Fact]
    public void HungryColonyKeepsItsMealPlanWhileTheHungryPawnsOtherPlanIsCancelled()
    {
        const int hungry = 1, fed = 2;
        var needs = new List<NeedObservation>
        {
            new() { Actor = hungry, Goal = "hunger", Present = true, Demand = 0.9f },
            new() { Actor = fed, Goal = "comfort", Present = true, Demand = 0.95f },
        };
        HashSet<int> acute = CapacityPlanner.AcuteActors(needs, 0.8f, goal => goal == "hunger");
        var meal = new CapacityExecution { Proposal = new() { Domain = "production", Action = "produce",
            Targets = new() { new() { Def = "MealSimple", Count = 10, Reason = "meals" } } } };
        var shelf = new CapacityExecution { Proposal = new() { Domain = "storage", Action = "construct" } };
        ICapacityDomain production = new ProductionCapacity();
        ICapacityDomain storage = new StorageCapacity();

        Assert.False(CapacityPlanner.YieldsToAcute(production.Urgent(meal), hungry, acute));
        Assert.True(CapacityPlanner.YieldsToAcute(storage.Urgent(shelf), hungry, acute));
        Assert.False(CapacityPlanner.YieldsToAcute(storage.Urgent(shelf), fed, acute));
    }
}
