using RimWorld;
using Verse;
using WaylithMinds.Colony;

namespace WaylithMinds.Storytelling;

public class ScenPart_StorytellerMode : ScenPart
{
    public const string DefName = "Minds_StorytellerMode";

    public override void PostGameStart()
    {
        MindsMod.Settings.storytellerMode = true;
        MindsMod.Settings.Write();
        StorytellerMode.Apply();
        Storyteller storyteller = Current.Game?.storyteller;
        if (storyteller != null && storyteller.def != PlayerStoryteller.Def)
        {
            storyteller.def = PlayerStoryteller.Def;
            storyteller.Notify_DefChanged();
        }
    }
}

[StaticConstructorOnStartup]
internal static class StorytellerScenarioText
{
    static StorytellerScenarioText()
    {
        ScenPartDef part = DefDatabase<ScenPartDef>.GetNamedSilentFail(ScenPart_StorytellerMode.DefName);
        if (part != null)
        {
            part.label = "Minds_ScenPartLabel".Translate().Resolve();
            part.description = "Minds_ScenPartDescription".Translate().Resolve();
        }
        ScenarioDef def = DefDatabase<ScenarioDef>.GetNamedSilentFail("Minds_Storyteller");
        if (def == null)
        {
            return;
        }
        def.label = "Minds_ScenarioLabel".Translate().Resolve();
        def.description = "Minds_ScenarioDescription".Translate().Resolve();
        def.scenario.name = def.label;
        def.scenario.description = def.description;
        def.scenario.summary = "Minds_ScenarioSummary".Translate().Resolve();
    }
}
