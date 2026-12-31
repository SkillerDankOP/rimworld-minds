using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
using WaylithMinds.Narrative;

namespace WaylithMinds.Customs;

public class CustomsWindow : Window
{
    private const float TitleHeight = 36f;
    private const float ScrollbarWidth = 16f;
    private static readonly Color Dim = new(0.68f, 0.68f, 0.68f);

    private Vector2 scroll;
    private float height;

    public CustomsWindow()
    {
        layer = WindowLayer.GameUI;
        doCloseX = true;
        draggable = true;
        resizeable = true;
        preventCameraMotion = false;
        closeOnClickedOutside = false;
        absorbInputAroundWindow = false;
    }

    public override Vector2 InitialSize => new(760f, 600f);

    public override void DoWindowContents(Rect inRect)
    {
        Text.Font = GameFont.Medium;
        Widgets.Label(new Rect(inRect.x, inRect.y, inRect.width, TitleHeight), "Minds_CustomsTitle".Translate());
        Text.Font = GameFont.Small;
        var outer = new Rect(inRect.x, inRect.y + TitleHeight, inRect.width, inRect.height - TitleHeight);
        var view = new Rect(0f, 0f, outer.width - ScrollbarWidth, Math.Max(height, outer.height));
        Widgets.BeginScrollView(outer, ref scroll, view);
        float y = 0f;
        foreach ((string text, bool dim) in Lines())
        {
            float h = Text.CalcHeight(text, view.width);
            GUI.color = dim ? Dim : Color.white;
            Widgets.Label(new Rect(0f, y, view.width, h), text);
            y += h;
        }
        GUI.color = Color.white;
        height = y;
        Widgets.EndScrollView();
    }

    internal static IEnumerable<(string, bool)> Lines()
    {
        Society society = CustomsComponent.SocietyOf(Faction.OfPlayer, false);
        CustomsContract contract = CustomsContract.Current;
        if (society == null || contract == null || society.customs.Count == 0 && society.proposals.Count == 0)
        {
            yield return ("Minds_CustomsNone".Translate().Resolve(), true);
            yield break;
        }
        float bind = contract.Teaching["bind_hold"];
        foreach (Custom custom in society.customs.OrderBy(c => c.Active ? 0 : 1).ThenByDescending(c => c.strength))
        {
            string name = CustomsText.Name(custom.template, custom.parameters).CapitalizeFirst();
            string state = custom.Active ? "Minds_CustomsActive".Translate().Resolve() : "Minds_CustomsLapsedState".Translate(custom.ended >= 0 ? Chronicle.When(custom.ended) : "-").Resolve();
            yield return ("", false);
            yield return ("Minds_CustomsLine".Translate(name, state, custom.strength.ToString("0.00")).Resolve(), false);
            yield return (CustomsText.Origin(custom), true);
            if ((custom.origin != "staged" || custom.proposer >= 0) && CustomsText.OriginReason(custom) is string reason)
            {
                yield return (reason, true);
            }
            if (!custom.Active)
            {
                yield return (CustomsText.Lapse(custom), true);
            }
            foreach (CustomStance stance in custom.stances)
            {
                yield return ("Minds_CustomsStance".Translate(stance.name, (stance.forIt ? "Minds_CustomsFor" : "Minds_CustomsAgainst").Translate(), stance.reason ?? "-").Resolve(), true);
            }
            int holders = society.holdings.Count(h => h.custom == custom.id && h.hold >= bind);
            yield return ("Minds_CustomsKept".Translate(holders, custom.bound, custom.breaches, custom.costs).Resolve(), true);
            if (custom.teachings.Count > 0)
            {
                yield return ("Minds_CustomsTeachingHistory".Translate().Resolve(), true);
                yield return (CustomsText.Teaching(custom.teachings[0]), false);
                if (custom.omittedTeachings > 0)
                {
                    yield return ("Minds_CustomsTeachingsOmitted".Translate(custom.omittedTeachings).Resolve(), true);
                }
                foreach (CustomTeaching record in custom.teachings.Skip(1))
                {
                    yield return (CustomsText.Teaching(record), false);
                }
            }
        }
        foreach (Proposal proposal in society.proposals.OrderByDescending(p => p.tick).Take(12))
        {
            yield return ("", false);
            yield return ("Minds_CustomsProposal".Translate(proposal.proposerName ?? "-", CustomsText.ProposalPhrase(proposal, society.customs.FirstOrDefault(c => c.id == proposal.custom)),
                ("Minds_CustomsProposalState_" + proposal.state).Translate(), proposal.decidedBy ?? "-").Resolve(), false);
            yield return (proposal.reason ?? "-", true);
        }
    }
}
