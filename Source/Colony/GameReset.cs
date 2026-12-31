using System;
using System.Collections.Generic;
using Verse;

namespace WaylithMinds.Colony;

internal static class GameReset
{
    private static readonly List<Action> clears = new();

    internal static void Register(Action clear)
    {
        clears.Add(clear);
    }

    internal static void Run()
    {
        foreach (Action clear in clears)
        {
            try
            {
                clear();
            }
            catch (Exception error)
            {
                Log.Error($"{MindsMod.Tag} a per-game cache did not clear for the new game: {error}");
            }
        }
    }
}

public class GameResetComponent : GameComponent
{
    public GameResetComponent(Game game)
    {
    }

    public override void FinalizeInit()
    {
        GameReset.Run();
    }
}
