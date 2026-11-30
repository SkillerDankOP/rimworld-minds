using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using HarmonyLib;
using RimWorld;
using Verse;
using WaylithMinds.Colony;
using WaylithMinds.Storytelling;

namespace WaylithMinds.Gym;

internal static class PacingProbe
{
    private static readonly AccessTools.FieldRef<TickManager, TimeSpeed> Speed = AccessTools.FieldRefAccess<TickManager, TimeSpeed>("curTimeSpeed");
    private static readonly AccessTools.FieldRef<ScenPart_GameStartDialog, string> StartText = AccessTools.FieldRefAccess<ScenPart_GameStartDialog, string>("text");

    internal static Dictionary<string, object> Op(JsonObject args)
    {
        Map map = GymOps.RequireMap();
        if (args["reset"]?.GetValue<bool>() == true)
        {
            SpectatorPacing.Reset();
        }
        var closed = new List<string>();
        if (args["close"]?.GetValue<bool>() == true)
        {
            foreach (Window window in Find.WindowStack.Windows.Where(w => w.layer == WindowLayer.Dialog).ToList())
            {
                closed.Add(window.GetType().Name);
                window.Close(doCloseSound: false);
            }
        }
        if (args["speed"] != null)
        {
            var speed = (TimeSpeed)GymOps.Int(args, "speed");
            SpectatorPacing.AsPlayer(() => Find.TickManager.CurTimeSpeed = speed);
        }
        string trigger = GymOps.OptionalStr(args, "trigger");
        int letters = Find.LetterStack.LettersListForReading.Count;
        object fired = trigger == null ? null : Fire(trigger, map);
        Dictionary<string, object> state = State();
        state["closed"] = closed;
        state["trigger"] = trigger;
        state["fired"] = fired;
        state["letters_added"] = Find.LetterStack.LettersListForReading.Skip(letters).Select(l => l.GetType().Name + ": " + l.Label.Resolve()).ToList();
        return state;
    }

    private static object Fire(string trigger, Map map)
    {
        float points = StorytellerUtility.DefaultThreatPointsNow(map);
        switch (trigger)
        {
            case "quest":
                QuestScriptDef root = NaturalRandomQuestChooser.ChooseNaturalRandomQuest(points, map) ?? throw new InvalidOperationException("no natural quest can run now");
                Quest quest = QuestUtility.GenerateQuestAndMakeAvailable(root, points);
                QuestUtility.SendLetterQuestAvailable(quest);
                return root.defName;
            case "choice":
                IncidentDef joiner = DefDatabase<IncidentDef>.GetNamed("WandererJoin");
                IncidentParms parms = StorytellerUtility.DefaultParmsNow(joiner.category, map);
                return joiner.Worker.TryExecute(parms);
            case "start":
                var part = (ScenPart_GameStartDialog)ScenarioMaker.MakeScenPart(DefDatabase<ScenPartDef>.GetNamed("GameStartDialog"));
                StartText(part) = "Minds pacing probe: the scenario start letter.";
                GameInitData saved = Current.Game.InitData;
                Current.Game.InitData = new GameInitData { startedFromEntry = true };
                try
                {
                    part.PostGameStart();
                }
                finally
                {
                    Current.Game.InitData = saved;
                }
                return part.def.defName;
            case "message":
                Find.WindowStack.Add(new Dialog_MessageBox("Minds pacing probe: a message box that forces a pause."));
                return "Dialog_MessageBox";
            case "decision":
                var node = new DiaNode("Minds pacing probe: a decision dialog.");
                node.options.Add(new DiaOption("Accept") { resolveTree = true });
                node.options.Add(new DiaOption("Reject") { resolveTree = true });
                Find.WindowStack.Add(new Dialog_NodeTree(node, title: "Minds pacing decision"));
                return "Dialog_NodeTree";
            case "pause":
                Find.TickManager.Pause();
                return "TickManager.Pause";
            case "toggle":
                Find.TickManager.TogglePaused();
                return "TickManager.TogglePaused";
            case "drop":
                Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                return "CurTimeSpeed";
            case "slowdown":
                Find.TickManager.slower.SignalForceNormalSpeed();
                Find.TickManager.slower.SignalForceNormalSpeedShort();
                return "TimeSlower";
            case "field":
                Speed(Find.TickManager) = TimeSpeed.Paused;
                return "curTimeSpeed";
            default:
                throw new ArgumentException($"unknown pacing trigger {trigger}, expected quest, choice, start, message, decision, pause, toggle, drop, slowdown or field");
        }
    }

    internal static Dictionary<string, object> State()
    {
        TickManager manager = Find.TickManager;
        return new Dictionary<string, object>
        {
            ["storyteller_mode"] = StorytellerMode.Active,
            ["time_speed"] = manager.CurTimeSpeed.ToString(),
            ["baseline"] = SpectatorPacing.Baseline.ToString(),
            ["paused"] = manager.Paused,
            ["force_paused"] = manager.ForcePaused,
            ["forced_normal"] = manager.slower.ForcedNormalSpeed,
            ["tick_rate"] = manager.TickRateMultiplier,
            ["auto_pause"] = Prefs.AutomaticPauseMode.ToString(),
            ["pause_on_load"] = Prefs.PauseOnLoad,
            ["counters"] = SpectatorPacing.Counters.ToDictionary(pair => pair.Key, pair => pair.Value),
            ["deferred"] = SpectatorPacing.Deferred.ToList(),
            ["letters"] = Find.LetterStack.LettersListForReading.Count,
            ["windows"] = Find.WindowStack.Windows.Select(window => window.GetType().Name + (window.forcePause ? "*" : "")).ToList(),
        };
    }
}
