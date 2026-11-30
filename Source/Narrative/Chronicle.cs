using System;
using System.Collections.Generic;
using RimWorld;
using Verse;

namespace WaylithMinds.Narrative;

public class ChronicleEntry : IExposable
{
    public int tick;
    public string kind;
    public int pawnId = -1;
    public string pawnName;
    public string text;
    public string reason;
    public IntVec3? cell;

    public void ExposeData()
    {
        Scribe_Values.Look(ref tick, "tick");
        Scribe_Values.Look(ref kind, "kind");
        Scribe_Values.Look(ref pawnId, "pawnId", -1);
        Scribe_Values.Look(ref pawnName, "pawnName");
        Scribe_Values.Look(ref text, "text");
        Scribe_Values.Look(ref reason, "reason");
        string savedCell = cell?.ToString();
        Scribe_Values.Look(ref savedCell, "cell");
        if (Scribe.mode == LoadSaveMode.LoadingVars)
        {
            cell = savedCell.NullOrEmpty() ? null : IntVec3.FromString(savedCell);
        }
    }
}

public class Chronicle : GameComponent
{
    internal const int Cap = 2000;
    internal const int TrimDivisor = 10;
    internal const string Reflection = "reflection";
    internal const string Opinion = "opinion";
    internal const string Goal = "goal";
    internal const string Wish = "wish";
    internal const string Decision = "decision";
    internal const string Request = "request";
    internal const string Hand = "hand";
    internal const string Ambition = "ambition";
    internal const string Belief = "belief";
    internal const string Values = "values";
    internal static readonly string[] Kinds = { Reflection, Opinion, Goal, Wish, Decision, Request, Hand, Ambition, Belief, Values };

    private static Chronicle instance;

    private readonly Game game;
    private List<ChronicleEntry> entries = new();

    public Chronicle(Game game)
    {
        this.game = game;
        instance = this;
    }

    internal static Chronicle Instance => instance != null && instance.game == Current.Game ? instance : null;

    internal List<ChronicleEntry> Entries => entries;

    internal int Trims { get; private set; }

    internal static void Add(string kind, Pawn pawn, string text, string reason, IntVec3? cell = null, int? tick = null)
    {
        Add(kind, pawn?.thingIDNumber ?? -1, pawn?.LabelShort, text, reason, cell, tick);
    }

    internal static void Add(string kind, int pawnId, string pawnName, string text, string reason, IntVec3? cell = null, int? tick = null)
    {
        long started = HookTimer.Start(Hook.Chronicle);
        try
        {
            Chronicle chronicle = Instance;
            if (chronicle == null || text.NullOrEmpty())
            {
                return;
            }
            int now = Find.TickManager.TicksGame;
            var entry = new ChronicleEntry
            {
                tick = Math.Min(tick ?? now, now),
                kind = kind,
                pawnId = pawnId,
                pawnName = pawnName,
                text = text,
                reason = reason.NullOrEmpty() ? null : reason,
                cell = cell,
            };
            int at = chronicle.entries.Count;
            while (at > 0 && chronicle.entries[at - 1].tick > entry.tick)
            {
                at--;
            }
            chronicle.entries.Insert(at, entry);
            if (chronicle.entries.Count > Cap)
            {
                chronicle.entries.RemoveRange(0, chronicle.entries.Count - Cap + Cap / TrimDivisor);
                chronicle.Trims++;
            }
            Telemetry.RecordChronicle(entry);
        }
        finally
        {
            HookTimer.Stop(Hook.Chronicle, started);
        }
    }

    internal static string KindLabel(string kind)
    {
        return ("Minds_ChronicleKind_" + kind).TryTranslate(out TaggedString label) ? label.Resolve() : kind;
    }

    internal static string PawnLabel(ChronicleEntry entry)
    {
        return entry.pawnId < 0 ? "Minds_ChronicleColony".Translate().Resolve() : entry.pawnName ?? $"#{entry.pawnId}";
    }

    internal static string When(int tick)
    {
        Map map = Find.CurrentMap ?? Find.AnyPlayerHomeMap;
        float longitude = map != null ? Find.WorldGrid.LongLatOf(map.Tile).x : 0f;
        long offset = GenDate.LocalTicksOffsetFromLongitude(longitude);
        long abs = GenDate.TickGameToAbs(tick);
        long day = (abs + offset) / GenDate.TicksPerDay - (Find.TickManager.gameStartAbsTick + offset) / GenDate.TicksPerDay + 1;
        return "Minds_DayHour".Translate(Math.Max(1L, day), GenDate.HourOfDay(abs, longitude)).Resolve();
    }

    public override void ExposeData()
    {
        Scribe_Collections.Look(ref entries, "entries", LookMode.Deep);
        if (Scribe.mode == LoadSaveMode.PostLoadInit)
        {
            entries ??= new List<ChronicleEntry>();
            entries.RemoveAll(entry => entry == null);
        }
    }
}
