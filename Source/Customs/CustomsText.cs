using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Verse;
using WaylithMinds.Narrative;

namespace WaylithMinds.Customs;

internal static class CustomsText
{
    private static string N(float value) => value.ToString("0.#", CultureInfo.InvariantCulture);

    internal static string Name(string template, IReadOnlyDictionary<string, float> p)
    {
        float V(string name) => CustomRules.P(p, name);
        return template switch
        {
            "hunt" => "Minds_CustomName_hunt".Translate(N(V("danger")), N(V("party")), N(V("reach"))).Resolve(),
            "stores" => "Minds_CustomName_stores".Translate(N(V("food_days")), N(V("wood"))).Resolve(),
            "curfew" => "Minds_CustomName_curfew".Translate(string.Join(", ", new[] { "manhunter", "predator", "raid" }.Where(d => V(d) >= 0.5f).Select(Danger)), N(V("radius"))).Resolve(),
            "watch" when V("watchers") == 1 => "Minds_CustomName_watch_one".Translate().Resolve(),
            "watch" => "Minds_CustomName_watch".Translate(N(V("watchers"))).Resolve(),
            "wounded_first" when V("untreated") == 1 => "Minds_CustomName_wounded_first_one".Translate().Resolve(),
            "wounded_first" => "Minds_CustomName_wounded_first".Translate(N(V("untreated"))).Resolve(),
            "trees" => "Minds_CustomName_trees".Translate(N(V("radius"))).Resolve(),
            _ => template,
        };
    }

    internal const string ChronicleKind = "custom";
    internal const string MemoryKind = "custom";

    internal static string ProposalReason(string grave, string memory, string value)
    {
        string why = "Minds_CustomReasonEvent".Translate(grave).Resolve();
        if (!memory.NullOrEmpty())
        {
            why += "; " + "Minds_CustomReasonMemory".Translate(memory.TrimEnd('.')).Resolve();
        }
        if (!value.NullOrEmpty())
        {
            why += "; " + "Minds_CustomReasonValue".Translate(value).Resolve();
        }
        return why.StripTags();
    }

    internal static string ProposalPhrase(Proposal proposal, Custom target)
    {
        string name = Name(proposal.template, proposal.parameters);
        return proposal.kind switch
        {
            Proposal.Tighten => "Minds_CustomProposeTighten".Translate(Name(proposal.template, target?.parameters), name).Resolve(),
            Proposal.Loosen => "Minds_CustomProposeLoosen".Translate(Name(proposal.template, target?.parameters), name).Resolve(),
            Proposal.Drop => "Minds_CustomProposeDrop".Translate(Name(proposal.template, target?.parameters)).Resolve(),
            Proposal.Upbringing => "Minds_CustomProposeUpbringing".Translate(name).Resolve(),
            _ => "Minds_CustomProposeAdopt".Translate(name).Resolve(),
        };
    }

    internal static string Verdict(string kind, string name)
    {
        return (kind switch
        {
            Proposal.Tighten => "Minds_CustomTightened",
            Proposal.Loosen => "Minds_CustomLoosened",
            Proposal.Drop => "Minds_CustomDropped",
            _ => "Minds_CustomAdopted",
        }).Translate(name).Resolve();
    }

    internal static string Danger(string kind) => ("Minds_CustomDanger_" + kind).TryTranslate(out TaggedString label) ? label.Resolve() : kind;

    internal static string Origin(Custom custom)
    {
        string date = custom.adopted >= 0 ? Chronicle.When(custom.adopted) : "-";
        if (custom.origin == "staged" && custom.proposer < 0)
        {
            return "Minds_CustomsStaged".Translate(date).Resolve();
        }
        return "Minds_CustomsOrigin".Translate(date, custom.proposerName ?? "-", custom.originDecision ?? custom.decidedBy ?? "-").Resolve();
    }

    internal static string OriginReason(Custom custom)
    {
        string reason = custom.originReason;
        if (reason.NullOrEmpty() && !custom.originText.NullOrEmpty())
        {
            reason = "Minds_CustomReasonEvent".Translate(custom.originText).Resolve();
        }
        if (reason.NullOrEmpty())
        {
            return null;
        }
        string line = "Minds_CustomsOriginReason".Translate(reason.TrimEnd('.')).Resolve();
        return custom.originTick >= 0 ? "Minds_CustomsDated".Translate(Chronicle.When(custom.originTick), line).Resolve() : line;
    }

    internal static string Lapse(Custom custom) => (custom.lapse switch
    {
        Custom.Forgotten => "Minds_CustomsLapseForgotten",
        Custom.Weakened => "Minds_CustomsLapseWeakened",
        Custom.Dropped => "Minds_CustomsLapseDropped",
        _ => "Minds_CustomsLapseUnknown",
    }).Translate().Resolve();

    internal static string Teaching(CustomTeaching record)
    {
        string unknown = "Minds_CustomsUnknownPerson".Translate().Resolve();
        string line = "Minds_CustomsTaught".Translate(record.learnerName ?? unknown, record.teacherName ?? unknown).Resolve();
        return record.tick < 0 ? line : "Minds_CustomsDated".Translate(Chronicle.When(record.tick), line).Resolve();
    }

    internal static string Why(Custom custom)
    {
        string since = custom.adopted >= 0 ? Chronicle.When(custom.adopted) : "-";
        return "Minds_CustomWhy".Translate(Name(custom.template, custom.parameters), since, custom.originText ?? custom.origin ?? "-").Resolve();
    }
}
