using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Verse;

namespace WaylithMinds.Narrative;

internal sealed class LlmRequest
{
    internal const string KindReflection = "reflection";
    internal const string KindConversation = "conversation";

    internal object Owner;
    internal Pawn Pawn;
    internal int PawnId;
    internal int Other = -1;
    internal string Kind = KindReflection;
    internal string Prompt;
    internal int MaxSeq;
    internal int Tick;
    internal string Endpoint;
    internal string Model;
    internal string ApiKey;
    internal LlmPriority Priority = LlmPriority.Manual;
    internal int StaleTicks;
    internal int[] Pawns;
    internal volatile bool Cancelled;
    internal long QueuedAt;
    internal readonly List<Action<ReflectionOutcome>> Waiters = new();
}

internal sealed class LlmResponse
{
    internal LlmRequest Request;
    internal string Content;
    internal ParsedReflection Parsed;
    internal string Error;
    internal double ElapsedMs;
    internal double WaitedMs;
    internal bool Paused;
    internal bool Stale;
}

internal static class LlmClient
{
    internal const float Temperature = 0.7f;
    internal const int MaxWorkers = 8;
    internal const double RateWindowSeconds = 0.5;
    internal static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    private static readonly LlmScheduler scheduler = new();
    private static readonly object gate = new();
    private static readonly ConcurrentQueue<LlmResponse> done = new();
    private static readonly ConcurrentDictionary<string, byte> noSchema = new();
    private static readonly ConcurrentDictionary<string, long> counters = new();
    private static readonly HttpClient http = new() { Timeout = Timeout };
    private static readonly object healthLock = new();
    private static readonly List<Thread> workers = new();
    private static readonly Stopwatch clock = Stopwatch.StartNew();
    private static int outstanding;
    private static int quietLogged;
    private static int failures;
    private static int skippedTotal;
    private static int skippedSinceDown;
    private static DateTime retryAtUtc = DateTime.MinValue;
    private static string downEndpoint;
    private static volatile bool answeredOnce;
    private static volatile int gameTick;
    private static int rateTick = -1;
    private static double rateAt;
    private static long promptTokens;
    private static long completionTokens;
    private static long costMicros;

    internal static int Outstanding => Volatile.Read(ref outstanding);

    internal static int Skipped => Volatile.Read(ref skippedTotal);

    internal static bool Answered => answeredOnce;

    internal static double CostUsd => Interlocked.Read(ref costMicros) / 1_000_000.0;

    internal static bool IsDown
    {
        get
        {
            lock (healthLock)
            {
                return DateTime.UtcNow < retryAtUtc;
            }
        }
    }

    internal static TimeSpan RetryIn
    {
        get
        {
            lock (healthLock)
            {
                TimeSpan wait = retryAtUtc - DateTime.UtcNow;
                return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
            }
        }
    }

    internal static string DownEndpoint
    {
        get
        {
            lock (healthLock)
            {
                return downEndpoint;
            }
        }
    }

    internal static bool IsOpenRouter(string endpoint) => endpoint != null && endpoint.IndexOf("openrouter.ai", StringComparison.OrdinalIgnoreCase) >= 0;

    internal static void Count(string key, long by = 1)
    {
        counters.AddOrUpdate(key, by, (_, old) => old + by);
    }

    internal static bool Ready(string endpoint, bool count)
    {
        if (Gym.GymBoot.LlmOff)
        {
            return false;
        }
        lock (healthLock)
        {
            if (DateTime.UtcNow >= retryAtUtc)
            {
                return true;
            }
            if (count)
            {
                Interlocked.Increment(ref skippedTotal);
                skippedSinceDown++;
            }
            return false;
        }
    }

    private static void Fail(string endpoint, string reason)
    {
        NarrativeConfig config = NarrativeConfig.Current;
        bool first;
        bool everAnswered;
        int seconds;
        DateTime next;
        lock (healthLock)
        {
            if (downEndpoint != endpoint)
            {
                downEndpoint = endpoint;
                failures = 0;
                skippedSinceDown = 0;
            }
            failures++;
            first = failures == 1;
            everAnswered = answeredOnce;
            seconds = (int)Math.Min(config.EndpointBackoffCapSeconds, config.EndpointBackoffStartSeconds * Math.Pow(2, failures - 1));
            next = DateTime.UtcNow.AddSeconds(seconds);
            retryAtUtc = next;
        }
        string line = $"{MindsMod.Tag} {endpoint} is unreachable ({reason}); model requests pause for {seconds} s, the next retry is at {next.ToLocalTime():HH:mm:ss} and requests skipped meanwhile are only counted";
        if (everAnswered && first)
        {
            Log.Warning(line);
        }
        else if (!everAnswered && Interlocked.Exchange(ref quietLogged, 1) == 0)
        {
            Log.Message(line + "; the game plays on without model text, and this is said once per session");
        }
    }

    private static void Recovered(string endpoint)
    {
        int skipped;
        lock (healthLock)
        {
            answeredOnce = true;
            if (failures == 0)
            {
                return;
            }
            skipped = skippedSinceDown;
            failures = 0;
            retryAtUtc = DateTime.MinValue;
            downEndpoint = null;
            skippedSinceDown = 0;
        }
        Log.Message($"{MindsMod.Tag} {endpoint} answers again; {skipped} requests were skipped while it was unreachable");
    }

    internal static void Clock(int tick)
    {
        gameTick = tick;
        double now = clock.Elapsed.TotalSeconds;
        if (rateTick < 0 || tick < rateTick)
        {
            rateTick = tick;
            rateAt = now;
            return;
        }
        double span = now - rateAt;
        if (span < RateWindowSeconds)
        {
            return;
        }
        double rate = (tick - rateTick) / span;
        lock (gate)
        {
            double old = scheduler.TicksPerSecond;
            scheduler.TicksPerSecond = rate <= 0 || old <= 0 ? rate : old + LlmScheduler.Smoothing * (rate - old);
        }
        rateTick = tick;
        rateAt = now;
    }

    internal static int Workers => Math.Clamp(MindsMod.Settings?.llmParallel ?? 1, 1, MaxWorkers);

    internal static LlmAdmit Check(LlmRequest request)
    {
        lock (gate)
        {
            scheduler.Workers = Workers;
            return scheduler.Admit(request);
        }
    }

    internal static LlmAdmit Enqueue(LlmRequest request)
    {
        if (Gym.GymBoot.LlmOff)
        {
            Count("gym_llm_off:" + request.Kind);
            return LlmAdmit.Shed;
        }
        LlmAdmit admit;
        lock (gate)
        {
            scheduler.Workers = Workers;
            admit = scheduler.Admit(request);
            if (admit != LlmAdmit.Admitted)
            {
                Count($"{(admit == LlmAdmit.Shed ? "shed" : "coalesced")}:{request.Kind}");
                return admit;
            }
            while (workers.Count < scheduler.Workers)
            {
                int index = workers.Count;
                var thread = new Thread(() => Run(index)) { IsBackground = true, Name = $"MindsLlm{index}" };
                workers.Add(thread);
                thread.Start();
            }
            request.QueuedAt = clock.ElapsedTicks;
            Interlocked.Increment(ref outstanding);
            scheduler.Add(request);
            Count("queued:" + request.Kind);
            Monitor.PulseAll(gate);
        }
        return LlmAdmit.Admitted;
    }

    internal static void Cancel(Func<LlmRequest, bool> test)
    {
        lock (gate)
        {
            foreach (LlmRequest request in scheduler.Queued)
            {
                if (!request.Cancelled && test(request))
                {
                    request.Cancelled = true;
                }
            }
            Monitor.PulseAll(gate);
        }
    }

    internal static bool TryTake(out LlmResponse response)
    {
        if (!done.TryDequeue(out response))
        {
            return false;
        }
        Interlocked.Decrement(ref outstanding);
        Telemetry.RecordReflection(response);
        return true;
    }

    internal static void DropPending()
    {
        List<LlmRequest> dropped;
        lock (gate)
        {
            dropped = scheduler.RemoveWhere(_ => true);
        }
        foreach (LlmRequest request in dropped)
        {
            done.Enqueue(TurnedOff(request));
        }
    }

    private static LlmResponse TurnedOff(LlmRequest request)
    {
        return new LlmResponse { Request = request, Error = "reflections are turned off in the mod settings" };
    }

    private static LlmResponse Paused(LlmRequest request)
    {
        return new LlmResponse { Request = request, Paused = true, Error = $"{request.Endpoint} is unreachable, the next retry is in {RetryIn.TotalSeconds:0} s" };
    }

    private static LlmResponse Dropped(LlmRequest request)
    {
        Count("stale_dropped:" + request.Kind);
        return new LlmResponse { Request = request, Stale = true, Error = request.Cancelled ? "the request was cancelled because its pawn left" : "the answer would arrive after the moment passed" };
    }

    private static void Run(int index)
    {
        var dropped = new List<LlmRequest>();
        while (true)
        {
            LlmRequest request;
            lock (gate)
            {
                while (true)
                {
                    request = index < scheduler.Workers ? scheduler.Take(gameTick, dropped) : null;
                    if (request != null || dropped.Count > 0)
                    {
                        break;
                    }
                    Monitor.Wait(gate, 1000);
                }
                if (request != null)
                {
                    scheduler.Busy++;
                }
            }
            foreach (LlmRequest stale in dropped)
            {
                done.Enqueue(Dropped(stale));
            }
            dropped.Clear();
            if (request == null)
            {
                continue;
            }
            double waited = (clock.ElapsedTicks - request.QueuedAt) * 1000.0 / Stopwatch.Frequency;
            LlmResponse response;
            bool measured = false;
            try
            {
                if (!NarrativeComponent.AutoReflect)
                {
                    response = TurnedOff(request);
                }
                else if (!Ready(request.Endpoint, true))
                {
                    response = Paused(request);
                }
                else
                {
                    response = Send(request);
                    measured = !IsDown;
                }
            }
            catch (Exception e)
            {
                response = new LlmResponse { Request = request, Error = $"the request failed: {e.GetBaseException().Message}" };
            }
            response.WaitedMs = waited;
            lock (gate)
            {
                scheduler.Busy--;
                if (measured)
                {
                    scheduler.Observe(request.Kind, response.ElapsedMs, waited);
                }
            }
            Count(response.Error == null ? "answered:" + request.Kind : response.Paused ? "paused:" + request.Kind : "failed:" + request.Kind);
            done.Enqueue(response);
        }
    }

    internal static Dictionary<string, object> Stats()
    {
        var result = new Dictionary<string, object>();
        lock (gate)
        {
            result["queued"] = scheduler.Count;
            result["queued_by_kind"] = scheduler.Queued.GroupBy(r => r.Kind).ToDictionary(g => g.Key, g => (object)g.Count());
            result["busy"] = scheduler.Busy;
            result["workers"] = scheduler.Workers;
            result["threads"] = workers.Count;
            result["ticks_per_second"] = Math.Round(scheduler.TicksPerSecond, 1);
            result["service_ms"] = scheduler.ServiceByKind.ToDictionary(p => p.Key, p => (object)Math.Round(p.Value, 1));
            result["latency_p50_ms"] = Math.Round(scheduler.LatencyPercentile(0.5), 1);
            result["latency_p95_ms"] = Math.Round(scheduler.LatencyPercentile(0.95), 1);
            result["wait_p50_ms"] = Math.Round(scheduler.WaitPercentile(0.5), 1);
            result["wait_p95_ms"] = Math.Round(scheduler.WaitPercentile(0.95), 1);
        }
        result["outstanding"] = Outstanding;
        result["counters"] = counters.OrderBy(p => p.Key, StringComparer.Ordinal).ToDictionary(p => p.Key, p => (object)p.Value);
        result["prompt_tokens"] = Interlocked.Read(ref promptTokens);
        result["completion_tokens"] = Interlocked.Read(ref completionTokens);
        result["cost_usd"] = Math.Round(CostUsd, 6);
        result["down"] = IsDown;
        result["answered_once"] = answeredOnce;
        result["skipped"] = Skipped;
        return result;
    }

    internal static void ResetStats()
    {
        lock (gate)
        {
            scheduler.ClearWindows();
        }
        counters.Clear();
        Interlocked.Exchange(ref promptTokens, 0);
        Interlocked.Exchange(ref completionTokens, 0);
        Interlocked.Exchange(ref costMicros, 0);
    }

    private static void Shape(JsonObject body, string endpoint)
    {
        if (string.IsNullOrWhiteSpace((string)body["model"]))
        {
            body.Remove("model");
        }
        if (IsOpenRouter(endpoint))
        {
            body["reasoning"] = new JsonObject { ["enabled"] = false };
            body["usage"] = new JsonObject { ["include"] = true };
        }
        else
        {
            body["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = false };
        }
    }

    internal static string Complete(string endpoint, string model, string apiKey, string system, string user, int maxTokens, float temperature)
    {
        var body = new JsonObject
        {
            ["model"] = model,
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = system },
                new JsonObject { ["role"] = "user", ["content"] = user }),
            ["temperature"] = temperature,
            ["max_tokens"] = maxTokens,
        };
        Shape(body, endpoint);
        string content = Post(endpoint, apiKey, body, out string error);
        if (error != null)
        {
            throw new InvalidOperationException(error);
        }
        return content;
    }

    private static string Post(string endpoint, string apiKey, JsonObject body, out string error)
    {
        string content = PostOnce(endpoint, apiKey, body, out int status, out error);
        if (error == null || !body.ContainsKey("response_format") || status is not (400 or 422) || !(error.Contains("response_format") || error.Contains("schema")))
        {
            return content;
        }
        string key = endpoint.TrimEnd('/');
        if (noSchema.TryAdd(key, 0))
        {
            Log.Warning($"{MindsMod.Tag} {key} rejected the answer schema with HTTP {status}; answers are retried without it until the game restarts");
        }
        body.Remove("response_format");
        error = null;
        return PostOnce(endpoint, apiKey, body, out _, out error);
    }

    private static string PostOnce(string endpoint, string apiKey, JsonObject body, out int status, out string error)
    {
        error = null;
        status = 0;
        using var message = new HttpRequestMessage(HttpMethod.Post, endpoint.TrimEnd('/') + "/chat/completions")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        if (!string.IsNullOrEmpty(apiKey))
        {
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }
        HttpResponseMessage reply;
        try
        {
            reply = http.Send(message);
        }
        catch (Exception e) when (e is TaskCanceledException or OperationCanceledException)
        {
            error = $"no answer from {endpoint} within {Timeout.TotalSeconds:0} s";
            Count("timeout");
            return null;
        }
        catch (HttpRequestException e)
        {
            string reason = e.GetBaseException().Message;
            Fail(endpoint, reason);
            error = $"{endpoint} did not answer: {reason}";
            return null;
        }
        using (reply)
        {
            Recovered(endpoint);
            status = (int)reply.StatusCode;
            string text;
            using (var reader = new StreamReader(reply.Content.ReadAsStream(), Encoding.UTF8))
            {
                text = reader.ReadToEnd();
            }
            if (!reply.IsSuccessStatusCode)
            {
                Count($"http_{status}");
                error = $"HTTP {status} from {endpoint}: {Clip(text, 200)}";
                return null;
            }
            JsonNode root = JsonNode.Parse(text);
            Usage(root?["usage"]);
            string content = root?["choices"]?[0]?["message"]?["content"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(content))
            {
                error = $"no message content in the reply: {Clip(text, 200)}";
                return null;
            }
            return content;
        }
    }

    private static void Usage(JsonNode usage)
    {
        if (usage is not JsonObject values)
        {
            return;
        }
        if (values["prompt_tokens"] is JsonValue p && p.TryGetValue(out long prompt))
        {
            Interlocked.Add(ref promptTokens, prompt);
        }
        if (values["completion_tokens"] is JsonValue c && c.TryGetValue(out long completion))
        {
            Interlocked.Add(ref completionTokens, completion);
        }
        if (values["cost"] is JsonValue cost && cost.TryGetValue(out double usd) && double.IsFinite(usd))
        {
            Interlocked.Add(ref costMicros, (long)Math.Round(usd * 1_000_000));
        }
    }

    private static LlmResponse Send(LlmRequest request)
    {
        var response = new LlmResponse { Request = request };
        var watch = Stopwatch.StartNew();
        try
        {
            var body = new JsonObject
            {
                ["model"] = request.Model,
                ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = request.Prompt }),
                ["temperature"] = Temperature,
                ["max_tokens"] = request.Kind == LlmRequest.KindConversation ? NarrativeConfig.Current.TalkMaxTokens : NarrativeConfig.Current.ReflectionMaxTokens,
            };
            Shape(body, request.Endpoint);
            JsonObject format = AnswerSchema.ResponseFormat(request.Kind);
            if (format != null && !noSchema.ContainsKey(request.Endpoint.TrimEnd('/')))
            {
                body["response_format"] = format;
            }
            response.Content = Post(request.Endpoint, request.ApiKey, body, out response.Error);
            if (response.Error == null && request.Kind == LlmRequest.KindReflection)
            {
                response.Parsed = ReflectionParser.Parse(response.Content, out response.Error);
            }
        }
        catch (Exception e)
        {
            response.Error = $"{request.Endpoint} failed: {e.GetBaseException().Message}";
        }
        response.ElapsedMs = watch.Elapsed.TotalMilliseconds;
        return response;
    }

    internal static string Clip(string text, int length)
    {
        if (text == null)
        {
            return "";
        }
        text = text.Replace('\n', ' ').Replace('\r', ' ');
        return text.Length <= length ? text : text.Substring(0, length) + "...";
    }
}
