using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading;
using Verse;

namespace WaylithMinds.Gym;

internal sealed class GymCall
{
    public string Op;
    public JsonObject Args;
    public string Reply;
    public bool Started;
    public int Remaining;
    public Stopwatch Clock;
    public Game From;
    public readonly ManualResetEventSlim Done = new();
}

internal static class GymServer
{
    private const double FrameBudgetMs = 50;
    private const double QuitFlushLimitMs = 3000;

    internal static readonly JsonSerializerOptions Json = new() { NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };
    internal static volatile string LoadFailure;
    internal static long TicksStepped;
    internal static double StepWallMs;

    private static readonly ConcurrentQueue<GymCall> queue = new();
    private static readonly HashSet<string> loggedOps = new();
    private static TcpListener listener;
    private static GymCall current;
    private static string deferredLoad;
    private static bool quitting;
    private static Stopwatch quitClock;
    private static volatile bool quitFlushed;

    internal static bool ShutdownDue => quitting && (quitFlushed || quitClock.Elapsed.TotalMilliseconds > QuitFlushLimitMs);

    internal static int Seed = 0;

    internal static void Start(int port)
    {
        listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        GymOps.ResetStats();
        new Thread(AcceptLoop) { IsBackground = true, Name = "MindsGym" }.Start();
    }

    private static void AcceptLoop()
    {
        while (true)
        {
            TcpClient client;
            try
            {
                client = listener.AcceptTcpClient();
            }
            catch (Exception)
            {
                return;
            }
            using (client)
            {
                Serve(client);
            }
        }
    }

    private static void Serve(TcpClient client)
    {
        try
        {
            client.NoDelay = true;
            NetworkStream stream = client.GetStream();
            var reader = new StreamReader(stream, new UTF8Encoding(false));
            var writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\n", AutoFlush = true };
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }
                GymCall call = Parse(line);
                if (call.Reply == null)
                {
                    queue.Enqueue(call);
                    call.Done.Wait();
                }
                writer.WriteLine(call.Reply);
                if (call.Op == "quit")
                {
                    quitFlushed = true;
                    return;
                }
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException)
        {
        }
    }

    private static GymCall Parse(string line)
    {
        var call = new GymCall();
        try
        {
            call.Args = JsonNode.Parse(line) as JsonObject ?? throw new FormatException("request is not a json object");
            call.Op = (string)call.Args["op"] ?? throw new FormatException("request has no op");
        }
        catch (Exception e)
        {
            call.Op = null;
            call.Reply = Error($"bad request: {e.Message}");
        }
        return call;
    }

    internal static void Frame()
    {
        if (listener == null || quitting || (current == null && !queue.TryDequeue(out current)))
        {
            return;
        }
        GymCall call = current;
        Dictionary<string, object> result;
        try
        {
            result = call.Op switch
            {
                "step" => Step(call),
                "load" => Load(call),
                "quit" => Quit(),
                _ => GymOps.Run(call.Op, call.Args),
            };
        }
        catch (Exception e)
        {
            if (loggedOps.Add(call.Op))
            {
                Log.Warning($"{MindsMod.Tag} gym op {call.Op} failed: {e}");
            }
            Finish(call, Error($"{e.GetType().Name}: {e.Message}"));
            return;
        }
        if (result == null)
        {
            return;
        }
        var reply = new Dictionary<string, object> { ["ok"] = true, ["tick"] = Current.Game?.tickManager?.TicksGame };
        foreach (KeyValuePair<string, object> pair in result)
        {
            reply[pair.Key] = pair.Value;
        }
        Finish(call, JsonSerializer.Serialize(reply, Json));
    }

    internal static void AfterFrame()
    {
        if (deferredLoad != null)
        {
            string name = deferredLoad;
            deferredLoad = null;
            GameDataSaveLoader.LoadGame(name);
            return;
        }
        if (Current.ProgramState == ProgramState.Entry && !LongEventHandler.AnyEventNowOrWaiting)
        {
            Frame();
        }
    }

    private static void Finish(GymCall call, string reply)
    {
        call.Reply = reply;
        current = null;
        call.Done.Set();
    }

    private static string Error(string message)
    {
        return JsonSerializer.Serialize(new Dictionary<string, object> { ["ok"] = false, ["error"] = message }, Json);
    }

    private static Dictionary<string, object> Step(GymCall call)
    {
        if (!call.Started)
        {
            GymOps.RequireMap();
            call.Remaining = GymOps.Int(call.Args, "ticks");
            if (call.Remaining < 0)
            {
                throw new ArgumentException("ticks must not be negative");
            }
            call.Clock = Stopwatch.StartNew();
            call.Started = true;
        }
        TickManager tickManager = Find.TickManager;
        var frame = Stopwatch.StartNew();
        while (call.Remaining > 0 && frame.Elapsed.TotalMilliseconds < FrameBudgetMs)
        {
            Rand.PushState(Gen.HashCombineInt(Seed, tickManager.TicksGame));
            try
            {
                tickManager.DoSingleTick();
            }
            finally
            {
                Rand.PopState();
            }
            call.Remaining--;
            TicksStepped++;
        }
        if (call.Remaining > 0)
        {
            return null;
        }
        double ms = call.Clock.Elapsed.TotalMilliseconds;
        StepWallMs += ms;
        return new Dictionary<string, object> { ["elapsed_ms"] = Math.Round(ms, 3) };
    }

    private static Dictionary<string, object> Load(GymCall call)
    {
        if (!call.Started)
        {
            string name = GymOps.Str(call.Args, "name");
            if (name.NullOrEmpty() || !File.Exists(GenFilePaths.FilePathForSavedGame(name)))
            {
                throw new ArgumentException($"no save named {name} in {GenFilePaths.SavedGamesFolderPath}");
            }
            LoadFailure = null;
            call.From = Current.Game;
            call.Started = true;
            deferredLoad = name;
            return null;
        }
        if (deferredLoad != null)
        {
            return null;
        }
        if (LoadFailure != null)
        {
            throw new InvalidOperationException($"load failed: {LoadFailure}");
        }
        if (Current.ProgramState == ProgramState.Entry && !LongEventHandler.AnyEventNowOrWaiting)
        {
            throw new InvalidOperationException("load failed: the game returned to the main menu");
        }
        return GymBoot.GameReady && Current.Game != call.From ? new Dictionary<string, object>() : null;
    }

    private static Dictionary<string, object> Quit()
    {
        WriteResult(null);
        quitting = true;
        quitClock = Stopwatch.StartNew();
        return new Dictionary<string, object>();
    }

    internal static void WriteResult(string error)
    {
        var result = new Dictionary<string, object>
        {
            ["ticks"] = TicksStepped,
            ["wall_ms"] = Math.Round(StepWallMs, 1),
            ["tps"] = StepWallMs > 0 ? Math.Round(TicksStepped / (StepWallMs / 1000.0), 1) : 0.0,
            ["tick"] = Current.Game?.tickManager?.TicksGame,
            ["uptime_ms"] = Math.Round(GymBoot.Clock.Elapsed.TotalMilliseconds),
        };
        if (error != null)
        {
            result["error"] = error;
        }
        try
        {
            File.WriteAllText(GymBoot.Request.Out, JsonSerializer.Serialize(result, new JsonSerializerOptions(Json) { WriteIndented = true }));
        }
        catch (Exception e)
        {
            Log.Error($"{MindsMod.Tag} gym result write to {GymBoot.Request.Out} failed: {e.Message}");
        }
    }
}
