using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace WaylithMinds.Narrative;

public class PlayLogEntry_MindsSpeech : LogEntry
{
    public Pawn speaker;
    public Pawn listener;
    public string said;
    public string replied;

    public PlayLogEntry_MindsSpeech()
    {
    }

    internal PlayLogEntry_MindsSpeech(Pawn speaker, string said, Pawn listener, string replied)
    {
        this.speaker = speaker;
        this.said = said;
        this.listener = listener;
        this.replied = replied;
    }

    public override bool Concerns(Thing t)
    {
        return t != null && (t == speaker || t == listener);
    }

    public override IEnumerable<Thing> GetConcerns()
    {
        if (speaker != null)
        {
            yield return speaker;
        }
        if (listener != null)
        {
            yield return listener;
        }
    }

    protected override string ToGameStringFromPOV_Worker(Thing pov, bool forceLog)
    {
        return "Minds_PlayLogSpeech".Translate(speaker?.LabelShort ?? "?", listener?.LabelShort ?? "?", said ?? "", replied ?? "").Resolve();
    }

    public override void ExposeData()
    {
        base.ExposeData();
        Scribe_References.Look(ref speaker, "speaker", saveDestroyedThings: true);
        Scribe_References.Look(ref listener, "listener", saveDestroyedThings: true);
        Scribe_Values.Look(ref said, "said");
        Scribe_Values.Look(ref replied, "replied");
    }
}

internal static class Speech
{
    private sealed class Line
    {
        internal Pawn Pawn;
        internal string Text;
        internal int At;
    }

    private sealed class Wake
    {
        internal Pawn Pawn;
        internal string Text;
        internal int Until;
    }

    private static readonly List<Line> queued = new();
    private static readonly Dictionary<int, Wake> waking = new();
    private static readonly Dictionary<int, Shown> shown = new();
    private static int day = -1;
    private static int usedToday;
    private static int lastThrown = int.MinValue / 2;

    internal sealed class Shown
    {
        internal Pawn Pawn;
        internal string Text;
        internal float Expires;
        internal float Seconds;
    }

    private const float FadeSeconds = 0.5f;
    private const float LabelGap = 3f;
    private const float Pad = 4f;
    private const float MinWidth = 90f;
    private const float MaxWidth = 260f;
    private static readonly Color LineColor = new(1f, 1f, 0.92f);

    private static bool Floating => MindsMod.Settings?.floatSpeech == true;

    internal static bool Logged(Pawn a, string lineA, Pawn b, string lineB)
    {
        if (a == null || b == null || lineA.NullOrEmpty() || lineB.NullOrEmpty())
        {
            return false;
        }
        if (Find.PlayLog != null)
        {
            Find.PlayLog.Add(new PlayLogEntry_MindsSpeech(a, lineA, b, lineB));
            NarrativeComponent.Count("speech_log");
        }
        return true;
    }

    internal static void Conversation(Pawn a, string lineA, Pawn b, string lineB)
    {
        if (!Logged(a, lineA, b, lineB) || !Floating)
        {
            return;
        }
        int now = Find.TickManager.TicksGame;
        Queue(a, lineA, now);
        Queue(b, lineB, now + NarrativeConfig.Current.SpeechStaggerTicks);
    }

    internal static List<Shown> Live(Map map)
    {
        Prune();
        var found = new List<Shown>();
        foreach (Shown line in shown.Values)
        {
            if (line.Pawn != null && line.Pawn.Spawned && line.Pawn.Map == map)
            {
                found.Add(line);
            }
        }
        return found;
    }

    private static void Prune()
    {
        if (shown.Count == 0)
        {
            return;
        }
        float now = Time.realtimeSinceStartup;
        var stale = new List<int>();
        foreach (KeyValuePair<int, Shown> pair in shown)
        {
            Pawn pawn = pair.Value.Pawn;
            if (pair.Value.Expires <= now || pawn == null || pawn.Dead || pawn.Discarded || !pawn.Spawned || pawn.MapHeld == null)
            {
                stale.Add(pair.Key);
            }
        }
        foreach (int id in stale)
        {
            shown.Remove(id);
        }
    }

    internal static void Draw(Map map)
    {
        if (shown.Count == 0 || Event.current.type != EventType.repaint)
        {
            return;
        }
        Prune();
        if (shown.Count == 0)
        {
            return;
        }
        CellRect view = Find.CameraDriver.CurrentViewRect;
        float now = Time.realtimeSinceStartup;
        Text.Font = GameFont.Small;
        Text.WordWrap = true;
        Text.Anchor = TextAnchor.UpperLeft;
        foreach (Shown line in shown.Values)
        {
            Pawn pawn = line.Pawn;
            if (pawn == null || pawn.Dead || pawn.Discarded || !pawn.Spawned || pawn.Map != map || !view.Contains(pawn.Position) || map.fogGrid.IsFogged(pawn.Position))
            {
                continue;
            }
            float alpha = Mathf.Clamp01((line.Expires - now) / FadeSeconds);
            if (alpha <= 0f)
            {
                continue;
            }
            Vector2 label = GenMapUI.LabelDrawPosFor(pawn, -0.4f);
            float width = Mathf.Clamp(Text.CalcSize(line.Text).x, MinWidth, MaxWidth);
            float height = Text.CalcHeight(line.Text, width);
            var text = new Rect(label.x - width / 2f, label.y - LabelGap - height, width, height);
            GUI.color = new Color(1f, 1f, 1f, alpha);
            GUI.DrawTexture(text.ExpandedBy(Pad), TexUI.GrayTextBG);
            GUI.color = new Color(LineColor.r, LineColor.g, LineColor.b, alpha);
            Widgets.Label(text, line.Text);
            NarrativeComponent.Count("speech_draw");
        }
        GUI.color = Color.white;
        Text.WordWrap = false;
        Text.Anchor = TextAnchor.UpperLeft;
    }

    internal static void Speak(Pawn pawn, string text)
    {
        if (!Floating || pawn == null || text.NullOrEmpty())
        {
            return;
        }
        int now = Find.TickManager.TicksGame;
        Queue(pawn, text, now);
        Tick(now);
    }

    internal static void Reflect(Pawn pawn, string text)
    {
        if (!Floating || pawn == null || text.NullOrEmpty())
        {
            return;
        }
        waking[pawn.thingIDNumber] = new Wake { Pawn = pawn, Text = text, Until = Find.TickManager.TicksGame + NarrativeConfig.Current.SpeechWakeTicks };
        NarrativeComponent.Count("speech_wake");
    }

    internal static void Tick(int now)
    {
        int today = GenDate.DaysPassed;
        if (today != day)
        {
            day = today;
            usedToday = 0;
        }
        if (queued.Count > 0)
        {
            NarrativeConfig config = NarrativeConfig.Current;
            for (int i = 0; i < queued.Count;)
            {
                Line line = queued[i];
                if (line.At > now)
                {
                    i++;
                    continue;
                }
                queued.RemoveAt(i);
                Throw(line.Pawn, line.Text, config, now);
            }
        }
        if (waking.Count == 0)
        {
            return;
        }
        foreach (int id in new List<int>(waking.Keys))
        {
            Wake wake = waking[id];
            if (wake.Pawn == null || wake.Pawn.Dead || wake.Pawn.Discarded || !wake.Pawn.Spawned || wake.Pawn.MapHeld == null || now > wake.Until)
            {
                waking.Remove(id);
                continue;
            }
            if (wake.Pawn.Awake())
            {
                waking.Remove(id);
                Throw(wake.Pawn, wake.Text, NarrativeConfig.Current, now);
            }
        }
    }

    private static void Queue(Pawn pawn, string text, int at)
    {
        if (pawn != null && !pawn.Dead && pawn.Spawned && pawn.MapHeld != null)
        {
            queued.Add(new Line { Pawn = pawn, Text = text, At = at });
        }
    }

    private static void Throw(Pawn pawn, string text, NarrativeConfig config, int now)
    {
        if (pawn == null || pawn.Dead || pawn.Discarded || !pawn.Spawned || pawn.MapHeld == null)
        {
            return;
        }
        if (usedToday >= config.SpeechPerDay || now - lastThrown < config.SpeechGapTicks)
        {
            NarrativeComponent.Count("speech_throttled");
            return;
        }
        usedToday++;
        lastThrown = now;
        shown[pawn.thingIDNumber] = new Shown
        {
            Pawn = pawn,
            Text = LlmClient.Clip(text, config.SpeechChars),
            Expires = Time.realtimeSinceStartup + config.SpeechMoteSeconds,
            Seconds = config.SpeechMoteSeconds,
        };
        NarrativeComponent.Count("speech_mote");
    }
}

public class SpeechOverlay : MapComponent
{
    public SpeechOverlay(Map map) : base(map)
    {
    }

    public override void MapComponentOnGUI()
    {
        Speech.Draw(map);
    }
}
