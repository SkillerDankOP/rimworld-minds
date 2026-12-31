using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
using WaylithMinds.Minds;

namespace WaylithMinds.Narrative;

public class ITab_PawnMind : ITab
{
    private const float Width = 480f;
    private const float Height = 540f;
    private const float Pad = 10f;
    private const float AxisLabelWidth = 130f;
    private const float AxisValueWidth = 90f;
    private const float RowHeight = 22f;
    private const int ShownMemories = 20;
    private const int ShownOpinions = 5;
    private const float ChronicleButtonWidth = 120f;

    private static readonly Color SourceColor = new(0.68f, 0.68f, 0.68f);
    private static readonly Color BarBack = new(0.15f, 0.15f, 0.15f);
    private static readonly Color BarPositive = new(0.35f, 0.65f, 0.35f);
    private static readonly Color BarNegative = new(0.75f, 0.35f, 0.3f);

    private Vector2 scroll;
    private float viewHeight = Height;

    public ITab_PawnMind()
    {
        size = new Vector2(Width, Height);
        labelKey = "Minds_TabMind";
    }

    public override bool IsVisible => MindPawn?.RaceProps.Humanlike == true;

    private Pawn MindPawn => SelPawn ?? (SelThing as Corpse)?.InnerPawn;

    protected override void FillTab()
    {
        Pawn pawn = MindPawn;
        if (pawn == null)
        {
            return;
        }
        PawnMind mind = NarrativeComponent.Instance?.MindOf(pawn.thingIDNumber);
        int now = Find.TickManager.TicksGame;
        Rect outer = new Rect(0f, 0f, size.x, size.y).ContractedBy(Pad);
        outer.yMin += Pad;
        var view = new Rect(0f, 0f, outer.width - 16f, viewHeight);
        Widgets.BeginScrollView(outer, ref scroll, view);
        float width = view.width;
        float y = 0f;
        if (Widgets.ButtonText(new Rect(width - ChronicleButtonWidth, y, ChronicleButtonWidth, RowHeight + 6f), "Minds_TabChronicle".Translate()))
        {
            Find.WindowStack.Add(new ChronicleWindow(pawn.thingIDNumber));
        }
        FollowCamera.DoToggle(new Rect(width - ChronicleButtonWidth * 2f - Pad, y, ChronicleButtonWidth, RowHeight + 6f), pawn);
        Text.Font = GameFont.Medium;
        y = Line(pawn.LabelShortCap, y, width - ChronicleButtonWidth * 2f - Pad * 2f);
        Text.Font = GameFont.Small;
        y = Endpoint(y, width);
        if (mind == null)
        {
            y = Line("Minds_TabNoMind".Translate(), y, width);
        }
        y = Section("Minds_TabTemperament".Translate(), y, width);
        y = Axes(pawn, mind, y, width);
        y = Section("Minds_TabValues".Translate(), y, width);
        y = ValueLines(pawn, mind, y, width);
        y = Section("Minds_TabCustoms".Translate(), y, width);
        y = Customs.Teaching.Lines(pawn).Aggregate(Line("Minds_TabCustomsLegend".Translate(), y, width), (at, held) => Caused(held.text, held.source, at, width));
        var (handoffs, moreHandoffs) = Customs.Teaching.PastHandoffs(pawn);
        if (handoffs.Count > 0)
        {
            y = Section("Minds_TabCustomHistory".Translate(), y, width);
            foreach (var (text, note) in handoffs)
            {
                y = Line(text, y, width);
                if (note != null)
                {
                    GUI.color = SourceColor;
                    y = Line(note, y, width);
                    GUI.color = Color.white;
                }
            }
            if (moreHandoffs > 0)
            {
                y = Line("Minds_TabCustomHistoryMore".Translate(moreHandoffs), y, width);
            }
        }
        string voice = Voice.Describe(pawn, mind);
        if (!voice.NullOrEmpty())
        {
            y = Section("Minds_TabVoice".Translate(), y, width);
            y = Line(voice.CapitalizeFirst(), y, width);
        }
        y = Section("Minds_TabAmbitions".Translate(), y, width);
        List<MindAmbition> ambitions = mind?.ambitions.OrderBy(a => a.state == MindAmbition.Active ? 0 : 1).ThenByDescending(a => a.settled).ToList() ?? new List<MindAmbition>();
        y = ambitions.Count == 0 ? Line("Minds_TabNone".Translate(), y, width) : ambitions.Aggregate(y, (current, ambition) => Caused(
            ambition.state == MindAmbition.Active
                ? "Minds_TabAmbitionLine".Translate(Ambitions.Describe(ambition).CapitalizeFirst(), (ambition.progress * 100f).ToString("0"), Ago(now, ambition.formed)).Resolve()
                : "Minds_TabAmbitionPast".Translate(Ambitions.Describe(ambition).CapitalizeFirst(), ambition.state).Resolve(),
            ("Minds_AmbitionWhy_" + (ambition.why ?? "none")).Translate().Resolve(), current, width));
        y = Section("Minds_TabReflection".Translate(), y, width);
        y = mind != null && mind.reflectionTick >= 0
            ? Line("Minds_TabReflectionLine".Translate(Chronicle.When(mind.reflectionTick), Ago(now, mind.reflectionTick), mind.moodNote ?? "", mind.reflectionText ?? ""), y, width)
            : Line("Minds_TabNone".Translate(), y, width);
        y = Section("Minds_TabWish".Translate(), y, width);
        y = mind == null || mind.wish.NullOrEmpty() ? Line("Minds_TabNone".Translate(), y, width) : Caused(mind.wish, mind.wishSource, y, width);
        y = Section("Minds_TabGoals".Translate(), y, width);
        List<MindGoal> goals = mind?.goals.Where(g => g.Active(now)).ToList() ?? new List<MindGoal>();
        y = goals.Count == 0 ? Line("Minds_TabNone".Translate(), y, width) : goals.Aggregate(y, (current, goal) => Caused(GoalLine(goal, now), goal.source, current, width));
        y = Section("Minds_TabWhim".Translate(), y, width);
        MindWhim whim = mind?.whims.pending;
        y = whim == null ? Line("Minds_TabNone".Translate(), y, width) : WhimLines(whim, now, y, width);
        y = Section("Minds_TabConcerns".Translate(), y, width);
        y = ConcernLines(mind, now, y, width);
        y = Section("Minds_TabTasks".Translate(), y, width);
        List<MindTask> tasks = mind?.tasks.Where(t => t.Open(now)).ToList() ?? new List<MindTask>();
        y = tasks.Count == 0 ? Line("Minds_TabNone".Translate(), y, width) : tasks.Aggregate(y, (current, task) => Caused(
            "Minds_TabTaskLine".Translate(Colony.Delegation.What(task.kind, task.target).CapitalizeFirst(), task.fromName ?? "-", Ago(task.until, now)).Resolve(), task.reason, current, width));
        y = Section("Minds_TabDecisions".Translate(), y, width);
        List<MindDecision> decisions = mind == null ? new List<MindDecision>() : Enumerable.Reverse(mind.decisions).ToList();
        y = decisions.Count == 0 ? Line("Minds_TabNone".Translate(), y, width) : decisions.Aggregate(y, (current, decision) => Caused(
            "Minds_TabDecisionLine".Translate(Chronicle.When(decision.tick), decision.text.CapitalizeFirst()).Resolve(), decision.reason, current, width));
        y = Section("Minds_TabLikes".Translate(), y, width);
        y = Rated(mind, true, y, width);
        y = Section("Minds_TabDislikes".Translate(), y, width);
        y = Rated(mind, false, y, width);
        y = Section("Minds_TabSocial".Translate(), y, width);
        y = Social(mind, y, width);
        if (mind?.opinions.Count > 0)
        {
            y = Section("Minds_TabOpinions".Translate(), y, width);
            foreach (MindOpinion opinion in Enumerable.Reverse(mind.opinions).Take(ShownOpinions))
            {
                y = Line("Minds_TabOpinionLine".Translate(opinion.name ?? "", opinion.delta.ToStringWithSign(), opinion.reason ?? ""), y, width);
            }
        }
        y = Section("Minds_TabBeliefs".Translate(), y, width);
        float shown = NarrativeConfig.Current.ShownConfidence;
        List<MindBelief> beliefs = mind?.beliefs.Where(b => b.confidence >= shown).OrderBy(b => b.name).ThenByDescending(b => b.confidence).ToList() ?? new List<MindBelief>();
        y = beliefs.Count == 0 ? Line("Minds_TabNone".Translate(), y, width) : beliefs.Aggregate(y, (current, belief) => Caused(
            "Minds_TabBeliefLine".Translate(belief.name ?? "", belief.word ?? "", belief.confidence.ToString("0.00", CultureInfo.InvariantCulture)).Resolve(), belief.source, current, width));
        y = Section("Minds_TabMemories".Translate(), y, width);
        List<MindMemory> memories = mind == null ? new List<MindMemory>() : Enumerable.Reverse(mind.memories).Take(ShownMemories).ToList();
        y = memories.Count == 0 ? Line("Minds_TabNoMemories".Translate(), y, width) : memories.Aggregate(y, (current, memory) => Line(
            "Minds_TabMemoryLine".Translate(Chronicle.When(memory.tick), memory.importance, memory.text ?? ""), current, width));
        viewHeight = y + Pad;
        Widgets.EndScrollView();
    }

    private static float Endpoint(float y, float width)
    {
        string endpoint = MindsMod.Settings?.llmEndpoint ?? "";
        if (LlmClient.IsDown)
        {
            GUI.color = BarNegative;
            string wait = LlmClient.RetryIn.TotalSeconds >= 90 ? $"{LlmClient.RetryIn.TotalMinutes:0} min" : $"{LlmClient.RetryIn.TotalSeconds:0} s";
            y = Line("Minds_TabEndpointDown".Translate(endpoint, wait, LlmClient.Skipped).Resolve(), y, width);
            GUI.color = Color.white;
            return y;
        }
        GUI.color = SourceColor;
        y = Line((LlmClient.Answered ? "Minds_TabEndpointOk" : "Minds_TabEndpointUntried").Translate(endpoint).Resolve(), y, width);
        GUI.color = Color.white;
        return y;
    }

    private static string GoalLine(MindGoal goal, int now)
    {
        string line = "Minds_TabGoalLine".Translate(goal.KindLabel.CapitalizeFirst(), goal.TargetLabel ?? "", goal.weight.ToString("0.00", CultureInfo.InvariantCulture), Ago(goal.expires, now)).Resolve();
        return goal.fulfilled ? "Minds_TabGoalDone".Translate(line).Resolve() : line;
    }

    private static float WhimLines(MindWhim whim, int now, float y, float width)
    {
        string target = whim.targetName ?? whim.targetDef;
        y = Caused("Minds_TabWhimLine".Translate(Whims.KindLabel(whim.kind), target.NullOrEmpty() ? "" : " " + target, Ago(whim.expiresTick, now)).Resolve(), whim.reason, y, width);
        if (whim.attempts == 0 || whim.lastFailure.NullOrEmpty())
        {
            return y;
        }
        GUI.color = SourceColor;
        y = Line("Minds_TabWhimTried".Translate(whim.attempts, whim.lastFailure), y, width);
        GUI.color = Color.white;
        return y;
    }

    private static float ConcernLines(PawnMind mind, int now, float y, float width)
    {
        if (mind == null || mind.concernTick < 0 || mind.concerns.Count == 0)
        {
            return Line("Minds_TabNone".Translate(), y, width);
        }
        GUI.color = SourceColor;
        y = Line("Minds_TabConcernsAt".Translate(Chronicle.When(mind.concernTick), Ago(now, mind.concernTick)), y, width);
        GUI.color = Color.white;
        foreach (MindConcern concern in mind.concerns)
        {
            string label = Colony.ConcernEvaluator.Label(concern.kind).CapitalizeFirst();
            string acts = concern.utility < concern.threshold ? ""
                : concern.authority.NullOrEmpty() || concern.authority == mind.name ? "Minds_TabConcernFires".Translate().Resolve()
                : "Minds_TabConcernAsks".Translate(concern.authority).Resolve();
            string line = "Minds_TabConcernLine".Translate(label, concern.utility.ToString("0.00", CultureInfo.InvariantCulture), concern.threshold.ToString("0.00", CultureInfo.InvariantCulture), acts).Resolve();
            y = Caused(line, concern.reason, y, width);
        }
        return y;
    }

    private static float Rated(PawnMind mind, bool likes, float y, float width)
    {
        List<MindPreferenceOption> rated = mind?.preferences.Rated(likes, NarrativeConfig.Current.PreferenceShown).ToList() ?? new List<MindPreferenceOption>();
        if (rated.Count == 0)
        {
            return Line("Minds_TabNone".Translate(), y, width);
        }
        foreach (MindPreferenceOption option in rated)
        {
            y = Line("Minds_TabPreferenceLine".Translate(PreferenceLabel.Of(option.option), option.count), y, width);
        }
        return y;
    }

    private static float Social(PawnMind mind, float y, float width)
    {
        int shown = SocialLearning.Config.Shown;
        List<MindSocialEntry> good = mind?.social.Rated(true, shown).ToList() ?? new List<MindSocialEntry>();
        List<MindSocialEntry> bad = mind?.social.Rated(false, shown).ToList() ?? new List<MindSocialEntry>();
        if (good.Count == 0 && bad.Count == 0)
        {
            return Line("Minds_TabNone".Translate(), y, width);
        }
        foreach ((string key, List<MindSocialEntry> rows) in new[] { ("Minds_TabSocialGood", good), ("Minds_TabSocialBad", bad) })
        {
            if (rows.Count == 0)
            {
                continue;
            }
            GUI.color = SourceColor;
            y = Line(key.Translate(), y, width);
            GUI.color = Color.white;
            foreach (MindSocialEntry entry in rows)
            {
                y = Line("Minds_TabSocialLine".Translate(entry.name ?? "", entry.count, entry.mean.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture)), y, width);
            }
        }
        return y;
    }

    private static float Caused(string text, string source, float y, float width)
    {
        y = Line(text, y, width);
        if (source.NullOrEmpty())
        {
            return y;
        }
        GUI.color = SourceColor;
        y = Line("Minds_TabBecause".Translate(source), y, width);
        GUI.color = Color.white;
        return y;
    }

    private static float Axes(Pawn pawn, PawnMind mind, float y, float width)
    {
        if (!PostureContract.Loaded)
        {
            return Line("Minds_TabNoContract".Translate(), y, width);
        }
        GUI.color = SourceColor;
        y = Line("Minds_TabBiasLegend".Translate(), y, width);
        GUI.color = Color.white;
        float[] axes = Temperament.Compute(pawn);
        float[] bias = mind?.Bias(axes.Length) ?? new float[axes.Length];
        float span = PostureContract.AxisMax - PostureContract.AxisMin;
        for (int a = 0; a < axes.Length; a++)
        {
            Widgets.Label(new Rect(0f, y, AxisLabelWidth, RowHeight), PostureContract.Axes[a].Replace('_', ' ').CapitalizeFirst());
            var bar = new Rect(AxisLabelWidth, y + 4f, width - AxisLabelWidth - AxisValueWidth, RowHeight - 8f);
            Widgets.DrawBoxSolid(bar, BarBack);
            float zero = bar.x + bar.width * (0f - PostureContract.AxisMin) / span;
            float tip = bar.x + bar.width * (axes[a] - PostureContract.AxisMin) / span;
            Widgets.DrawBoxSolid(new Rect(Math.Min(zero, tip), bar.y, Math.Abs(tip - zero), bar.height), axes[a] >= 0f ? BarPositive : BarNegative);
            Widgets.DrawLineVertical(zero, bar.y, bar.height);
            string value = axes[a].ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture);
            if (Math.Abs(bias[a]) >= 0.005f)
            {
                value += $" ({bias[a].ToString("+0.00;-0.00", CultureInfo.InvariantCulture)})";
            }
            Widgets.Label(new Rect(width - AxisValueWidth + 6f, y, AxisValueWidth - 6f, RowHeight), value);
            y += RowHeight;
        }
        return y;
    }

    private static float ValueLines(Pawn pawn, PawnMind mind, float y, float width)
    {
        ValuesConfig config = Values.Config;
        float[] total = config == null ? null : Values.Of(pawn, mind);
        if (total == null)
        {
            return Line("Minds_TabNone".Translate(), y, width);
        }
        GUI.color = SourceColor;
        y = Line("Minds_TabValuesLegend".Translate(), y, width);
        GUI.color = Color.white;
        MindValues values = mind.values;
        for (int a = 0; a < config.Axes.Length; a++)
        {
            string axis = config.Axes[a];
            y = Line("Minds_TabValueLine".Translate(Values.Label(axis).CapitalizeFirst(), Values.Signed(total[a]), Values.Signed(values.culture[a]), Values.Signed(values.upbringing[a]),
                Values.Signed(values.experience[a])).Resolve(), y, width);
            IEnumerable<string> causes = values.notes.Where(n => n.axis == axis).OrderByDescending(n => Math.Abs(n.delta)).Take(3).Select(n => $"{n.label} {Values.Signed(n.delta)}")
                .Concat(Enumerable.Reverse(mind.shifts).Where(s => s.what == MindShift.Value && s.axis == axis).Take(2).Select(s => $"\"{s.memory}\" {Values.Signed(s.delta)}"));
            string because = string.Join("; ", causes);
            if (because.Length > 0)
            {
                GUI.color = SourceColor;
                y = Line("Minds_TabBecause".Translate(because), y, width);
                GUI.color = Color.white;
            }
        }
        MindGrievance grievance = mind.grievance;
        if (grievance != null)
        {
            int left = Math.Max(0, grievance.deadline - Find.TickManager.TicksGame);
            y = Line("Minds_TabGrievance".Translate(grievance.state, grievance.cause, left.ToStringTicksToPeriod(), grievance.answeredBy.Count == 0 ? "-" : string.Join(", ", grievance.answeredBy)).Resolve(), y, width);
        }
        if (mind.captive?.reason != null)
        {
            y = Line("Minds_TabCaptive".Translate(mind.captive.stance, mind.captive.reason).Resolve(), y, width);
        }
        if (mind.regard.Count > 0)
        {
            y = Line("Minds_TabRegard".Translate(Society.Regard.Text(mind)).Resolve(), y, width);
        }
        foreach (MindShift shift in Enumerable.Reverse(mind.shifts).Where(s => s.what == MindShift.Temperament).Take(3))
        {
            y = Line("Minds_TabTemperamentShift".Translate(shift.axis.Replace('_', ' '), Values.Signed(shift.delta), shift.memory).Resolve(), y, width);
        }
        return y;
    }

    private static float Section(string title, float y, float width)
    {
        y += 6f;
        Widgets.ListSeparator(ref y, width, title);
        return y;
    }

    private static float Line(string text, float y, float width)
    {
        float height = Text.CalcHeight(text, width);
        Widgets.Label(new Rect(0f, y, width, height), text);
        return y + height;
    }

    private static string Ago(int later, int earlier)
    {
        return Math.Max(0, later - earlier).ToStringTicksToPeriod(allowSeconds: false, shortForm: true);
    }
}

[StaticConstructorOnStartup]
internal static class MindTabRegistration
{
    static MindTabRegistration()
    {
        InspectTabBase tab = InspectTabManager.GetSharedInstance(typeof(ITab_PawnMind));
        foreach (ThingDef def in DefDatabase<ThingDef>.AllDefsListForReading)
        {
            if (def.race?.Humanlike != true)
            {
                continue;
            }
            def.inspectorTabs ??= new List<Type>();
            if (!def.inspectorTabs.Contains(typeof(ITab_PawnMind)))
            {
                def.inspectorTabs.Add(typeof(ITab_PawnMind));
            }
            def.inspectorTabsResolved ??= new List<InspectTabBase>();
            if (!def.inspectorTabsResolved.Contains(tab))
            {
                def.inspectorTabsResolved.Add(tab);
            }
        }
    }
}
