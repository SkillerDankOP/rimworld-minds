using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;

namespace WaylithMinds.Narrative;

internal enum ModelCatalogPhase
{
    Idle,
    Loading,
    Ready,
    Failed,
}

internal sealed class ModelCatalogSnapshot
{
    internal ModelCatalogPhase Phase;
    internal string Endpoint;
    internal string Error;
    internal IReadOnlyList<string> Models;
}

internal static class ModelCatalog
{
    internal const int MaxListed = 30;
    private const long DebounceMs = 400;
    private const long RetryMs = 60000;
    private static long failedAt;

    private static readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static readonly object gate = new();
    private static readonly List<string> models = new();
    private static readonly List<string> none = new();
    private static ModelCatalogPhase phase = ModelCatalogPhase.Idle;
    private static string endpoint;
    private static string wanted;
    private static long wantedAt;
    private static string error;
    private static int generation;

    internal static ModelCatalogSnapshot Read()
    {
        lock (gate)
        {
            return new ModelCatalogSnapshot
            {
                Phase = phase,
                Endpoint = endpoint,
                Error = error,
                Models = phase == ModelCatalogPhase.Ready ? new List<string>(models) : none,
            };
        }
    }

    internal static void Ensure(string url, string apiKey)
    {
        lock (gate)
        {
            if (wanted != url)
            {
                wanted = url;
                wantedAt = Environment.TickCount64;
            }
            if (phase == ModelCatalogPhase.Loading || (endpoint == url && phase != ModelCatalogPhase.Idle))
            {
                return;
            }
            if (Environment.TickCount64 - wantedAt < DebounceMs)
            {
                return;
            }
            Start(url, apiKey);
        }
    }

    internal static string Served(string url, string apiKey)
    {
        lock (gate)
        {
            if (endpoint == url && phase == ModelCatalogPhase.Ready && models.Count > 0)
            {
                return models[0];
            }
            bool retry = phase == ModelCatalogPhase.Failed && Environment.TickCount64 - failedAt > RetryMs;
            if (phase != ModelCatalogPhase.Loading && (endpoint != url || phase == ModelCatalogPhase.Idle || retry))
            {
                Start(url, apiKey);
            }
            return null;
        }
    }

    internal static void Refresh(string url, string apiKey)
    {
        lock (gate)
        {
            Start(url, apiKey);
        }
    }

    private static void Start(string url, string apiKey)
    {
        generation++;
        endpoint = url;
        wanted = url;
        error = null;
        models.Clear();
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out _))
        {
            phase = ModelCatalogPhase.Failed;
            error = "the endpoint is empty or not an absolute URL";
            return;
        }
        phase = ModelCatalogPhase.Loading;
        int mine = generation;
        var thread = new Thread(() => Fetch(url, apiKey, mine)) { IsBackground = true, Name = "MindsModels" };
        thread.Start();
    }

    private static void Fetch(string url, string apiKey, int mine)
    {
        List<string> found = null;
        string failure;
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Get, url.TrimEnd('/') + "/models");
            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
            }
            using HttpResponseMessage reply = http.Send(message);
            using var reader = new StreamReader(reply.Content.ReadAsStream(), Encoding.UTF8);
            string text = reader.ReadToEnd();
            failure = reply.IsSuccessStatusCode ? null : $"HTTP {(int)reply.StatusCode}";
            if (failure == null)
            {
                Parse(text, out found, out failure);
            }
        }
        catch (Exception e)
        {
            found = null;
            failure = e.GetBaseException().Message;
        }
        lock (gate)
        {
            if (mine != generation)
            {
                return;
            }
            models.Clear();
            if (found != null)
            {
                models.AddRange(found);
            }
            error = failure;
            phase = failure == null ? ModelCatalogPhase.Ready : ModelCatalogPhase.Failed;
            failedAt = Environment.TickCount64;
        }
    }

    internal static bool Parse(string text, out List<string> found, out string error)
    {
        found = new List<string>();
        error = null;
        try
        {
            JsonArray data = JsonNode.Parse(text)?["data"]?.AsArray();
            if (data == null)
            {
                error = "the reply has no data array";
                return false;
            }
            foreach (JsonNode node in data)
            {
                string id = node?["id"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(id) && !found.Contains(id))
                {
                    found.Add(id.Trim());
                }
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            error = $"the reply is not a model list: {e.GetBaseException().Message}";
            return false;
        }
        if (found.Count == 0)
        {
            error = "the endpoint lists no model";
            return false;
        }
        found.Sort(StringComparer.OrdinalIgnoreCase);
        return true;
    }
}
