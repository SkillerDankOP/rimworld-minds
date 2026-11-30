using System.Collections.Generic;
using RimWorld;
using Verse;

namespace WaylithMinds.Storytelling;

public class StorytellerCompProperties_PlayerHand : StorytellerCompProperties_OnOffCycle
{
    public StorytellerCompProperties_PlayerHand()
    {
        compClass = typeof(StorytellerComp_PlayerHand);
    }

    public override IEnumerable<string> ConfigErrors(StorytellerDef parentDef)
    {
        yield break;
    }
}

public class StorytellerComp_PlayerHand : StorytellerComp_OnOffCycle
{
    public override IEnumerable<FiringIncident> MakeIntervalIncidents(IIncidentTarget target)
    {
        yield break;
    }
}
