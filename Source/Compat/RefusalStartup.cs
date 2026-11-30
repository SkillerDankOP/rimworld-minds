using RimWorld;
using Verse;

namespace WaylithMinds.Compat;

[StaticConstructorOnStartup]
internal static class RefusalStartup
{
    private const string StorytellerDefName = "Minds_Player";
    private const string HandButtonDefName = "Minds_Hand";
    private const int MaxQueueAttempts = 10;
    private static int attempts;
    private static bool shown;

    static RefusalStartup()
    {
        if (!Refusal.Blocked)
        {
            return;
        }
        StorytellerDef storyteller = DefDatabase<StorytellerDef>.GetNamedSilentFail(StorytellerDefName);
        if (storyteller != null)
        {
            storyteller.listVisible = false;
        }
        MainButtonDef hand = DefDatabase<MainButtonDef>.GetNamedSilentFail(HandButtonDefName);
        if (hand != null)
        {
            hand.buttonVisible = false;
        }
        LongEventHandler.QueueLongEvent(Show, null, false, null);
    }

    private static void Show()
    {
        if (shown || attempts >= MaxQueueAttempts || Current.ProgramState != ProgramState.Entry)
        {
            return;
        }
        if (Find.WindowStack == null)
        {
            attempts++;
            LongEventHandler.QueueLongEvent(Show, null, false, null);
            return;
        }
        shown = true;
        Find.WindowStack.Add(new Dialog_MessageBox("Minds_MultiplayerRefused".Translate(Refusal.Named), title: "Minds_MultiplayerRefusedTitle".Translate()));
    }
}
