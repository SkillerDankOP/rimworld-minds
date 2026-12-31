using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using WaylithMinds.Colony;
using WaylithMinds.Narrative;

namespace WaylithMinds.Customs;

internal static class CustomsGate
{
    internal const string Blocker = "custom_hunt";
    internal const string Forbid = "forbid";
    internal const string Favour = "favour";
    internal const string Apply = "apply";
    internal const string Breach = "breach";

    internal sealed class HeldCustom
    {
        internal Custom Custom;
        internal PreceptCustom Precept;
        internal string PreceptLabel;
        internal CustomTemplate Template;
        internal IReadOnlyDictionary<string, float> Params;
        internal float Strength;

        internal string Label => CustomsText.Name(Template.Id, Params);
    }

    internal sealed class Verdict
    {
        internal bool Allowed = true;
        internal float Weight;
        internal HeldCustom Held;
        internal string Why;
    }

    internal static List<HeldCustom> Held(Pawn pawn, string point)
    {
        var held = new List<HeldCustom>();
        CustomsContract contract = CustomsContract.Current;
        if (contract == null || pawn?.Faction == null)
        {
            return held;
        }
        Society society = CustomsComponent.SocietyOf(pawn.Faction, false);
        if (society != null)
        {
            float bind = contract.Teaching["bind_hold"];
            foreach (Custom custom in society.Active)
            {
                if (contract.Templates.TryGetValue(custom.template, out CustomTemplate template) && template.Point == point
                    && society.HoldingOf(pawn.thingIDNumber, custom.id) is { } holding && holding.hold >= bind)
                {
                    held.Add(new HeldCustom { Custom = custom, Template = template, Params = custom.parameters, Strength = custom.strength });
                }
            }
        }
        foreach (Precept precept in pawn.Ideo?.PreceptsListForReading ?? new List<Precept>())
        {
            if (precept?.def != null && contract.Precepts.TryGetValue(precept.def.defName, out PreceptCustom inherited)
                && contract.Templates.TryGetValue(inherited.Template, out CustomTemplate template) && template.Point == point
                && held.All(h => h.Template.Id != template.Id))
            {
                held.Add(new HeldCustom { Precept = inherited, PreceptLabel = precept.def.LabelCap, Template = template, Params = inherited.Params, Strength = inherited.Strength });
            }
        }
        return held;
    }

    internal static Verdict Ask(Pawn pawn, string point, OptionFacts facts, bool acting, int now)
    {
        var verdict = new Verdict();
        foreach (HeldCustom held in Held(pawn, point))
        {
            Ruling ruling = CustomRules.Judge(held.Template, held.Params, facts);
            if (!ruling.Applies)
            {
                continue;
            }
            if (ruling.Forbids)
            {
                if (verdict.Allowed || held.Strength > verdict.Held.Strength)
                {
                    verdict.Allowed = false;
                    verdict.Held = held;
                    verdict.Why = ruling.Why;
                }
                continue;
            }
            verdict.Weight += ruling.Weight * held.Strength;
            if (verdict.Allowed && (ruling.Weight > 0f || verdict.Held == null))
            {
                verdict.Held = held;
                verdict.Why = ruling.Why;
            }
        }
        return verdict;
    }

    internal static float Reach(Pawn pawn)
    {
        Verb verb = pawn?.equipment?.Primary?.def.IsRangedWeapon == true ? pawn.equipment.PrimaryEq?.PrimaryVerb : null;
        return verb?.verbProps == null ? 0f : verb.verbProps.range;
    }

    internal static Verdict HuntVerdict(Pawn hunter, Pawn prey, bool acting)
    {
        int now = Find.TickManager.TicksGame;
        List<HeldCustom> held = Held(hunter, CustomsContract.PointHunt);
        if (held.Count == 0)
        {
            return new Verdict();
        }
        float power = prey.kindDef?.combatPower ?? 0f;
        float reach = held.Select(h => CustomRules.P(h.Params, "reach")).DefaultIfEmpty(0f).Max();
        int party = power < held.Min(h => CustomRules.P(h.Params, "danger")) ? 1 : 1 + CustomsHandlers.EscortCandidates(hunter, prey, reach).Count;
        Verdict verdict = Ask(hunter, CustomsContract.PointHunt, new OptionFacts { PreyPower = power, WeaponRange = Reach(hunter), Party = party }, acting, now);
        if (verdict.Held != null && acting)
        {
            CustomsComponent.Instance?.Bound(verdict.Held, hunter, verdict.Allowed ? Apply : Forbid, $"{prey.LabelShort}: {verdict.Why}", now);
        }
        return verdict;
    }

    internal static bool MayHunt(Pawn hunter, Pawn prey)
    {
        if (hunter?.Faction == null || prey == null)
        {
            return true;
        }
        int now = Find.TickManager.TicksGame;
        Verdict verdict = HuntVerdict(hunter, prey, true);
        if (verdict.Allowed || Living.Breaks(hunter, verdict.Held, now, out _))
        {
            return true;
        }
        float days = ColonyMindComponent.For(hunter.Map)?.View(now)?.Inputs.NutritionDays ?? float.MaxValue;
        if (days < CustomsContract.Current.Experience["cost_food_days"] || hunter.Map.mapPawns.FreeColonists.Any(p => p.needs?.food?.Starving == true))
        {
            CustomsComponent.Instance?.Cost(verdict.Held, hunter.Map, now);
        }
        return false;
    }

    internal static string HuntBlocker(Pawn hunter, Pawn prey)
    {
        if (hunter?.Faction == null || prey == null)
        {
            return null;
        }
        Verdict verdict = HuntVerdict(hunter, prey, false);
        if (verdict.Allowed)
        {
            return null;
        }
        CustomsComponent.Instance?.Bound(verdict.Held, hunter, Forbid, $"plan {prey.def.label}: {verdict.Why}", Find.TickManager.TicksGame);
        CustomsComponent.Instance?.Cost(verdict.Held, hunter.Map, Find.TickManager.TicksGame);
        return Blocker;
    }

    internal static bool MayFell(Pawn cutter, Plant tree, IntVec3 anchor)
    {
        if (cutter == null || tree == null)
        {
            return true;
        }
        int now = Find.TickManager.TicksGame;
        Verdict verdict = Ask(cutter, CustomsContract.PointFelling, new OptionFacts { HomeDistance = tree.Position.DistanceTo(anchor) }, false, now);
        if (!verdict.Allowed)
        {
            CustomsComponent.Instance?.Bound(verdict.Held, cutter, Forbid, $"spares trees near home: {verdict.Held.Label}", now);
        }
        return verdict.Allowed;
    }

    internal static bool Cold(Map map, CustomTemplate template)
    {
        Season season = GenLocalDate.Season(map);
        return season is Season.Fall or Season.Winter or Season.PermanentWinter || map.mapTemperature.OutdoorTemp < template.ColdBelow;
    }

    internal static void Deliberate(Pawn pawn, List<Concern> concerns, ColonyView view, int now)
    {
        List<HeldCustom> held = Held(pawn, CustomsContract.PointDeliberation);
        if (held.Count == 0)
        {
            return;
        }
        ConcernInputs c = view.Inputs;
        var facts = new OptionFacts
        {
            Cold = held.Any(h => Cold(view.Map, h.Template)),
            FoodDays = c.NutritionDays,
            WoodPerColonist = c.Wood / (float)Math.Max(1, c.Colonists),
            Untreated = c.Untreated,
            CanDoctor = pawn.workSettings?.EverWork == true && !pawn.WorkTypeIsDisabled(WorkTypeDefOf.Doctor),
        };
        bool changed = false;
        foreach (Concern concern in concerns)
        {
            facts.Concern = concern.Kind;
            Verdict verdict = Ask(pawn, CustomsContract.PointDeliberation, facts, true, now);
            if (verdict.Held == null)
            {
                continue;
            }
            if (!verdict.Allowed && concern.Utility >= concern.Threshold && Living.Breaks(pawn, verdict.Held, now, out float severity))
            {
                concern.BreachCustom = verdict.Held;
                concern.BreachSeverity = severity;
                continue;
            }
            if (!verdict.Allowed && concern.Utility > 0f)
            {
                concern.Utility = 0f;
                concern.Reason = "Minds_CustomDeferred".Translate(concern.Reason ?? concern.Kind, verdict.Held.Label, verdict.Why).Resolve();
                CustomsComponent.Instance?.Bound(verdict.Held, pawn, Forbid, $"{concern.Kind}: {verdict.Why}", now);
                changed = true;
            }
            else if (verdict.Allowed && verdict.Weight > 0f && concern.Utility > 0f)
            {
                concern.Utility += verdict.Weight;
                concern.Reason = "Minds_CustomFavoured".Translate(concern.Reason ?? concern.Kind, verdict.Held.Label).Resolve();
                CustomsComponent.Instance?.Bound(verdict.Held, pawn, Favour, $"{concern.Kind}: {verdict.Why}", now);
                changed = true;
            }
        }
        if (changed)
        {
            concerns.Sort((a, b) => b.Margin.CompareTo(a.Margin));
        }
    }
}
