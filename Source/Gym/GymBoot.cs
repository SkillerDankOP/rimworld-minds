using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace WaylithMinds.Gym;

internal static class GymBoot
{
    private enum Stage
    {
        Boot,
        Loading,
        Serving,
        Done,
    }

    private const double MenuReturnGraceMs = 5000;

    internal static GymRequest Request;
    internal static volatile bool Generating;
    internal static readonly Stopwatch Clock = new();
    private static Stage stage;
    private static double stageStart;
    private static volatile string pendingFailure;

    internal static bool Active => Request != null;

    internal static bool StorytellerNamed => !(Request?.Storyteller).NullOrEmpty();

    internal static bool ScenarioNamed => !(Request?.Scenario).NullOrEmpty();

    internal static bool BiomeNamed => !(Request?.Biome).NullOrEmpty();

    internal static bool GameReady => Current.ProgramState == ProgramState.Playing && !LongEventHandler.AnyEventNowOrWaiting && Current.Game?.Maps.Count > 0;

    internal static void TryLoad()
    {
        if (!GenCommandLine.TryGetCommandLineArg("mindsgym", out string path))
        {
            return;
        }
        Clock.Start();
        try
        {
            Request = JsonSerializer.Deserialize<GymRequest>(File.ReadAllText(path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            Request.Out ??= Path.ChangeExtension(path, ".result.json");
            if (Request.Port <= 0)
            {
                pendingFailure = $"gym request {path} has no port";
            }
            if (Request.StorytellerMode is bool storytellerMode && MindsMod.Settings != null)
            {
                MindsMod.Settings.storytellerMode = storytellerMode;
            }
        }
        catch (Exception e)
        {
            Request = new GymRequest { Out = Path.ChangeExtension(path, ".result.json") };
            pendingFailure = $"gym request {path} unreadable: {e.Message}";
        }
        Log.Message($"{MindsMod.Tag} gym mode {Request.Mode} on port {Request.Port}, storyteller mode {(Request.StorytellerMode?.ToString() ?? "from settings")}, result to {Request.Out}");
    }

    internal static void OnInitException(Exception e)
    {
        if (stage == Stage.Serving)
        {
            GymServer.LoadFailure ??= e.Message;
            return;
        }
        pendingFailure ??= $"game init failed in {stage}: {e}";
    }

    internal static void AfterFrame()
    {
        if (stage == Stage.Done)
        {
            return;
        }
        try
        {
            if (pendingFailure != null)
            {
                Fail(pendingFailure);
                return;
            }
            switch (stage)
            {
                case Stage.Boot:
                    Boot();
                    return;
                case Stage.Loading:
                    Loading();
                    return;
                case Stage.Serving:
                    if (GymServer.ShutdownDue)
                    {
                        stage = Stage.Done;
                        Root.Shutdown();
                        return;
                    }
                    GymServer.AfterFrame();
                    return;
            }
        }
        catch (Exception e)
        {
            Fail($"gym failed in {stage}: {e}");
        }
    }

    private static void Boot()
    {
        if (!PlayDataLoader.Loaded || LongEventHandler.AnyEventNowOrWaiting || Current.ProgramState != ProgramState.Entry)
        {
            return;
        }
        stage = Stage.Loading;
        stageStart = Clock.Elapsed.TotalMilliseconds;
        if (Request.Mode == "load")
        {
            if (Request.Save.NullOrEmpty() || !File.Exists(GenFilePaths.FilePathForSavedGame(Request.Save)))
            {
                Fail($"no save named {Request.Save} in {GenFilePaths.SavedGamesFolderPath}");
                return;
            }
            GameDataSaveLoader.LoadGame(Request.Save);
        }
        else if (Request.Mode == "generate")
        {
            if (StorytellerNamed && DefDatabase<StorytellerDef>.GetNamedSilentFail(Request.Storyteller) == null)
            {
                Fail($"no storyteller named {Request.Storyteller}");
                return;
            }
            if (ScenarioNamed && DefDatabase<ScenarioDef>.GetNamedSilentFail(Request.Scenario) == null)
            {
                Fail($"no scenario named {Request.Scenario}");
                return;
            }
            if (BiomeNamed && DefDatabase<BiomeDef>.GetNamedSilentFail(Request.Biome) == null)
            {
                Fail($"no biome named {Request.Biome}");
                return;
            }
            LongEventHandler.QueueLongEvent(Generate, "GeneratingMap", true, GameAndMapInitExceptionHandlers.ErrorWhileGeneratingMap);
        }
        else
        {
            Fail($"unknown gym mode {Request.Mode}");
        }
    }

    private static void Generate()
    {
        string seed = Request.Seed.NullOrEmpty() ? GenText.RandomSeedString() : Request.Seed;
        bool started;
        RandAudit.Window = true;
        Rand.PushState(GenText.StableStringHash(seed));
        Generating = true;
        try
        {
            started = SetupGame(seed);
        }
        finally
        {
            Generating = false;
            Rand.PopState();
        }
        if (started)
        {
            PageUtility.InitGameStart();
        }
    }

    private static bool SetupGame(string seed)
    {
        Current.ProgramState = ProgramState.Entry;
        Game.ClearCaches();
        Current.Game = new Game();
        Current.Game.InitData = new GameInitData();
        Current.Game.Scenario = ScenarioNamed ? DefDatabase<ScenarioDef>.GetNamed(Request.Scenario).scenario : ScenarioDefOf.Crashlanded.scenario;
        Find.Scenario.PreConfigure();
        StorytellerDef storyteller = StorytellerNamed ? DefDatabase<StorytellerDef>.GetNamed(Request.Storyteller) : StorytellerDefOf.Cassandra;
        Current.Game.storyteller = new Storyteller(storyteller, DifficultyDefOf.Rough);
        Current.Game.World = WorldGenerator.GenerateWorld(0.3f, seed, OverallRainfall.Normal, OverallTemperature.Normal, OverallPopulation.Normal, LandmarkDensity.Normal);
        if (!ChooseStartingTile())
        {
            return false;
        }
        Find.GameInitData.mapSize = Request.MapSize > 0 ? Request.MapSize : GameInitData.DefaultMapSize;
        if (ModsConfig.IdeologyActive)
        {
            Find.Scenario.PostIdeoChosen();
        }
        if (Request.Colonists > 0)
        {
            while (Find.GameInitData.startingAndOptionalPawns.Count < Request.Colonists)
            {
                StartingPawnUtility.AddNewPawn();
            }
            Find.GameInitData.startingPawnCount = Request.Colonists;
        }
        return true;
    }

    private static bool ChooseStartingTile()
    {
        if (!BiomeNamed)
        {
            Find.GameInitData.ChooseRandomStartingTile();
            return true;
        }
        BiomeDef biome = DefDatabase<BiomeDef>.GetNamedSilentFail(Request.Biome);
        PlanetLayer layer = Find.WorldGrid.Surface;
        List<PlanetTile> candidates = new();
        for (int i = 0; i < layer.TilesCount; i++)
        {
            Tile tile = layer[i];
            if (tile?.PrimaryBiome == biome && TileFinder.IsValidTileForNewSettlement(tile.tile))
            {
                candidates.Add(tile.tile);
            }
        }
        if (candidates.Count == 0)
        {
            pendingFailure = $"no settleable {biome.defName} tile on this planet for seed {Request.Seed}";
            return false;
        }
        Find.GameInitData.startingTile = candidates.RandomElement();
        return true;
    }

    private static void Loading()
    {
        if (!GameReady)
        {
            if (Current.ProgramState == ProgramState.Entry && !LongEventHandler.AnyEventNowOrWaiting && Clock.Elapsed.TotalMilliseconds - stageStart > MenuReturnGraceMs)
            {
                Fail("game returned to the main menu instead of starting");
            }
            return;
        }
        RandAudit.Window = false;
        WorldFingerprint.Take();
        GymServer.Seed = GenText.StableStringHash(Request.Seed.NullOrEmpty() ? "minds-gym" : Request.Seed);
        GymServer.Start(Request.Port);
        stage = Stage.Serving;
        Log.Message($"{MindsMod.Tag} gym listening on 127.0.0.1:{Request.Port} after {Clock.Elapsed.TotalSeconds:0.0} s, map {Find.Maps[0].Size.x}, {Find.Maps[0].mapPawns.FreeColonistsSpawnedCount} colonists");
    }

    private static void Fail(string reason)
    {
        stage = Stage.Done;
        Log.Error($"{MindsMod.Tag} {reason}");
        GymServer.WriteResult(reason);
        Root.Shutdown();
    }
}

[HarmonyPatch(typeof(WorldGenStep_Factions), nameof(WorldGenStep_Factions.GenerateFresh))]
internal static class GymPlayerFactionFirstPatch
{
    private static bool Prepare() => GymBoot.Active;

    private static void Prefix()
    {
        if (!GymBoot.Generating || Find.GameInitData.playerFaction != null)
        {
            return;
        }
        foreach (ScenPart part in Find.Scenario.AllParts)
        {
            if (part is ScenPart_PlayerFaction)
            {
                part.PostWorldGenerate();
                return;
            }
        }
    }
}

[HarmonyPatch(typeof(ScenPart_PlayerFaction), nameof(ScenPart_PlayerFaction.PostWorldGenerate))]
internal static class GymPlayerFactionOncePatch
{
    private static bool Prepare() => GymBoot.Active;

    private static bool Prefix() => !GymBoot.Generating || Find.GameInitData.playerFaction == null;
}

[HarmonyPatch(typeof(Storyteller), nameof(Storyteller.StorytellerTick))]
internal static class GymNamedStorytellerPatch
{
    private static bool Prepare() => GymBoot.Active;

    private static void Postfix(Storyteller __instance)
    {
        if (!GymBoot.Active || !GymBoot.StorytellerNamed)
        {
            return;
        }
        __instance.incidentQueue.IncidentQueueTick();
        if (Find.TickManager.TicksGame % Storyteller.CheckInterval != 0 || !DebugSettings.enableStoryteller)
        {
            return;
        }
        foreach (FiringIncident incident in __instance.MakeIncidentsForInterval())
        {
            __instance.TryFire(incident);
        }
    }
}
