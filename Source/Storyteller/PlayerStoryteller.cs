using HarmonyLib;
using RimWorld;
using Verse;

namespace WaylithMinds.Storytelling;

[StaticConstructorOnStartup]
internal static class PlayerStoryteller
{
    internal const string DefName = "Minds_Player";
    internal const string DifficultyDefName = "Minds_Player";
    internal const string ButtonDefName = "Minds_Hand";

    internal static readonly StorytellerDef Def = DefDatabase<StorytellerDef>.GetNamed(DefName);
    internal static readonly DifficultyDef Difficulty = DefDatabase<DifficultyDef>.GetNamed(DifficultyDefName);

    static PlayerStoryteller()
    {
        Def.label = "Minds_PlayerStorytellerLabel".Translate().Resolve();
        Def.description = "Minds_PlayerStorytellerDescription".Translate().Resolve();
        Difficulty.label = "Minds_PlayerDifficultyLabel".Translate().Resolve();
        Difficulty.description = "Minds_PlayerDifficultyDescription".Translate().Resolve();
        MainButtonDef button = DefDatabase<MainButtonDef>.GetNamed(ButtonDefName);
        button.label = "Minds_HandButtonLabel".Translate().Resolve();
        button.description = "Minds_HandButtonDescription".Translate().Resolve();
    }

    internal static bool Selected => Current.Game?.storyteller?.def == Def;
}

[HarmonyPatch(typeof(Storyteller), MethodType.Constructor, typeof(StorytellerDef), typeof(DifficultyDef), typeof(Difficulty))]
internal static class PlayerStorytellerDifficultyPatch
{
    private static void Postfix(Storyteller __instance)
    {
        if (__instance.def == PlayerStoryteller.Def && __instance.difficultyDef != PlayerStoryteller.Difficulty)
        {
            __instance.difficultyDef = PlayerStoryteller.Difficulty;
            __instance.difficulty = new Difficulty(PlayerStoryteller.Difficulty);
        }
    }
}
