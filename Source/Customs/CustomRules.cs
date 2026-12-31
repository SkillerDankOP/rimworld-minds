using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace WaylithMinds.Customs;

internal struct OptionFacts
{
    internal float PreyPower;
    internal float WeaponRange;
    internal int Party;
    internal bool Cold;
    internal float FoodDays;
    internal float WoodPerColonist;
    internal string Concern;
    internal int Untreated;
    internal bool CanDoctor;
    internal float HomeDistance;
    internal float DangerDistance;
    internal bool Manhunter;
    internal bool Predator;
    internal bool Raid;
}

internal struct EventFacts
{
    internal string Kind;
    internal float PreyPower;
    internal float HunterReach;
    internal int Party;
    internal float Distance;
    internal float HungryDays;
    internal int Untreated;
    internal int Deaths;
}

internal readonly struct Ruling
{
    internal readonly bool Applies;
    internal readonly bool Forbids;
    internal readonly float Weight;
    internal readonly string Why;

    internal Ruling(bool applies, bool forbids, float weight, string why)
    {
        Applies = applies;
        Forbids = forbids;
        Weight = weight;
        Why = why;
    }
}

internal static class CustomRules
{
    private static string N(float value) => value.ToString("0.#", CultureInfo.InvariantCulture);

    internal static float P(IReadOnlyDictionary<string, float> parameters, string name) => parameters != null && parameters.TryGetValue(name, out float value) ? value : 0f;

    internal static Ruling Judge(CustomTemplate template, IReadOnlyDictionary<string, float> p, OptionFacts f)
    {
        switch (template.Id)
        {
            case "hunt":
            {
                float danger = P(p, "danger");
                if (f.PreyPower < danger)
                {
                    return new Ruling(false, false, 0f, $"prey {N(f.PreyPower)} under {N(danger)}");
                }
                bool shortReach = f.WeaponRange < P(p, "reach");
                bool smallParty = f.Party < P(p, "party");
                string why = $"prey {N(f.PreyPower)} at or above {N(danger)}"
                    + (shortReach ? $", reach {N(f.WeaponRange)} under {N(P(p, "reach"))}" : "")
                    + (smallParty ? $", party {f.Party} under {N(P(p, "party"))}" : "");
                return new Ruling(true, shortReach || smallParty, 0f, why);
            }
            case "stores":
            {
                bool shortFood = f.FoodDays < P(p, "food_days");
                bool shortWood = f.WoodPerColonist < P(p, "wood");
                if (!f.Cold || !shortFood && !shortWood)
                {
                    return new Ruling(false, false, 0f, f.Cold ? "stores full" : "not the cold season");
                }
                string why = (shortFood ? $"food {N(f.FoodDays)} of {N(P(p, "food_days"))} days" : "")
                    + (shortFood && shortWood ? ", " : "") + (shortWood ? $"wood {N(f.WoodPerColonist)} of {N(P(p, "wood"))} each" : "");
                return Deferral(template, f.Concern, why);
            }
            case "wounded_first":
            {
                if (f.Untreated < P(p, "untreated") || !f.CanDoctor)
                {
                    return new Ruling(false, false, 0f, f.CanDoctor ? $"{f.Untreated} untreated" : "cannot doctor");
                }
                return Deferral(template, f.Concern, $"{f.Untreated} wounded untreated");
            }
            case "curfew":
            {
                bool named = f.Manhunter && P(p, "manhunter") >= 0.5f || f.Predator && P(p, "predator") >= 0.5f || f.Raid && P(p, "raid") >= 0.5f;
                bool near = f.DangerDistance <= P(p, "radius");
                return named && near ? new Ruling(true, true, 0f, $"danger {N(f.DangerDistance)} cells from home") : new Ruling(false, false, 0f, named ? "danger far" : "no named danger");
            }
            case "watch":
                return new Ruling(true, false, P(p, "watchers"), $"{N(P(p, "watchers"))} on watch");
            case "trees":
            {
                bool near = f.HomeDistance <= P(p, "radius");
                return new Ruling(near, near, 0f, $"tree {N(f.HomeDistance)} cells from home, limit {N(P(p, "radius"))}");
            }
            default:
                return new Ruling(false, false, 0f, "unbound template");
        }
    }

    internal static Dictionary<string, float> Derive(CustomTemplate template, EventFacts f, IReadOnlyDictionary<string, float> x)
    {
        var p = new Dictionary<string, float>();
        switch (template.Id)
        {
            case "hunt":
                p["danger"] = (float)System.Math.Round(f.PreyPower * P(x, "danger_share"));
                p["party"] = System.Math.Max(2, f.Party + 1);
                p["reach"] = f.HunterReach < P(x, "ranged_reach") ? P(x, "ranged_reach") : 0f;
                break;
            case "curfew":
                p["radius"] = (float)System.Math.Round(f.Distance + P(x, "radius_margin"));
                p["manhunter"] = f.Kind == "manhunter_death" ? 1f : 0f;
                p["predator"] = f.Kind == "predator_death" ? 1f : 0f;
                p["raid"] = f.Kind == "raid_death" ? 1f : 0f;
                break;
            case "watch":
                p["watchers"] = f.Deaths;
                break;
            case "stores":
                p["food_days"] = P(x, "food_days_base") + P(x, "food_days_per_hungry_day") * f.HungryDays;
                p["wood"] = f.Kind == "freezing" ? P(x, "wood_freezing") : P(x, "wood_base");
                break;
            case "wounded_first":
                p["untreated"] = f.Untreated;
                break;
            case "trees":
                p["radius"] = f.Distance;
                break;
        }
        return template.Clamp(p);
    }

    internal static Dictionary<string, float> Stricter(CustomTemplate template, IReadOnlyDictionary<string, float> held, IReadOnlyDictionary<string, float> proposed)
    {
        return template.Params.ToDictionary(r => r.Key, r => r.Value.Stricter(P(held, r.Key), P(proposed, r.Key)));
    }

    internal static bool Tightens(CustomTemplate template, IReadOnlyDictionary<string, float> held, IReadOnlyDictionary<string, float> proposed)
    {
        return template.Params.Any(r => r.Value.Stricter(P(held, r.Key), P(proposed, r.Key)) != P(held, r.Key));
    }

    internal static Dictionary<string, float> Loosened(CustomTemplate template, IReadOnlyDictionary<string, float> held)
    {
        return template.Params.ToDictionary(r => r.Key, r => r.Value.Loosen(P(held, r.Key)));
    }

    internal const string LeaderLed = "leader";
    internal const string MajorityLed = "majority";
    internal const string ConsensusLed = "consensus";

    internal static string Mode(float order, float freedom, IReadOnlyDictionary<string, float> decide)
    {
        float character = order - freedom;
        return character > P(decide, "leader_above") ? LeaderLed : character < P(decide, "consensus_below") ? ConsensusLed : MajorityLed;
    }

    internal static bool Carried(string mode, int forIt, int against, bool? leaderFor, IReadOnlyDictionary<string, float> decide)
    {
        int total = forIt + against;
        if (mode == LeaderLed && leaderFor.HasValue)
        {
            return leaderFor.Value;
        }
        if (total == 0)
        {
            return false;
        }
        float share = forIt / (float)total;
        return mode == ConsensusLed ? share >= P(decide, "consensus") : share > P(decide, "majority");
    }

    internal static float AdoptedStrength(float share, IReadOnlyDictionary<string, float> decide)
    {
        return System.Math.Clamp(P(decide, "adopt_strength") + P(decide, "support_strength") * (share - 0.5f), 0f, 1f);
    }

    internal static float BreachChance(float alignment, bool overruled, float strength, float hold, IReadOnlyDictionary<string, float> breach)
    {
        float pull = -alignment + (overruled ? P(breach, "overruled_pull") : 0f);
        float resist = strength * hold;
        return pull > P(breach, "pull_above") && pull > resist ? System.Math.Min(1f, P(breach, "base") * (pull - resist)) : 0f;
    }

    internal static float Strengthen(float strength, bool kept, bool proven, int unanswered, int proofs, bool costly, bool failed, IReadOnlyDictionary<string, float> s)
    {
        float next = strength + (kept ? P(s, "keep_gain") : 0f) + (proven ? P(s, "prove_gain") : 0f) - unanswered * P(s, "breach_loss") + proofs * P(s, "breach_proof")
            - (costly ? P(s, "cost_loss") : 0f) - (failed ? P(s, "cost_loss") : 0f);
        return System.Math.Clamp(next, 0f, 1f);
    }

    internal static bool Lapses(float strength, IReadOnlyDictionary<string, float> s) => strength < P(s, "lapse_below");

    internal static float Learn(float hold, float exposure, bool child, float hours, IReadOnlyDictionary<string, float> t)
    {
        float rate = P(t, "rate") * System.Math.Max(0f, exposure) * (child ? P(t, "child_factor") : 1f);
        return System.Math.Clamp(hold + (1f - hold) * (1f - (float)System.Math.Exp(-rate * hours)), 0f, 1f);
    }

    private static Ruling Deferral(CustomTemplate template, string concern, string why)
    {
        if (concern != null && template.Defer.Contains(concern))
        {
            return new Ruling(true, true, 0f, why);
        }
        return new Ruling(true, false, concern != null && template.Favour.Contains(concern) ? template.FavourBonus : 0f, why);
    }
}
