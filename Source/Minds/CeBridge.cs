using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace WaylithMinds.Minds;

[StaticConstructorOnStartup]
internal static class CeBridge
{
    private const string AssemblyName = "CombatExtended";

    private const int SpareMagazines = 4;

    private static readonly Func<Verb, int> shotsPerBurst = AccessTools.MethodDelegate<Func<Verb, int>>(AccessTools.PropertyGetter(typeof(Verb), "ShotsPerBurst"));

    private static Type verbType;
    private static Type ammoType;
    private static Type suppressableType;
    private static Func<Verb, ThingDef> projectile;
    private static Func<ProjectileProperties, int> pellets;
    private static Func<ThingComp, bool> hasAmmo;
    private static Func<ThingComp, bool> canFireNow;
    private static Func<ThingComp, ThingDef> currentAmmo;
    private static Func<ThingComp, int> magazineSize;
    private static Action<ThingComp> refillMagazine;
    private static Func<ThingComp, bool> suppressed;
    private static Func<ThingComp, bool> canReact;
    private static Type projectilePropsType;

    internal static bool Active { get; private set; }

    static CeBridge()
    {
        Assembly assembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == AssemblyName);
        if (assembly == null)
        {
            return;
        }
        try
        {
            verbType = Require(assembly, "CombatExtended.Verb_LaunchProjectileCE");
            ammoType = Require(assembly, "CombatExtended.CompAmmoUser");
            suppressableType = Require(assembly, "CombatExtended.CompSuppressable");
            projectilePropsType = Require(assembly, "CombatExtended.ProjectilePropertiesCE");
            projectile = Read<Verb, ThingDef>(verbType, "Projectile");
            pellets = Read<ProjectileProperties, int>(projectilePropsType, "pelletCount");
            hasAmmo = Read<ThingComp, bool>(ammoType, "HasAndUsesAmmoOrMagazine");
            canFireNow = Read<ThingComp, bool>(ammoType, "CanBeFiredNow");
            currentAmmo = Read<ThingComp, ThingDef>(ammoType, "CurrentAmmo");
            magazineSize = Read<ThingComp, int>(ammoType, "MagSize");
            refillMagazine = Refill(ammoType);
            suppressed = Read<ThingComp, bool>(suppressableType, "isSuppressed");
            canReact = Read<ThingComp, bool>(suppressableType, "CanReactToSuppression");
            Active = true;
            Log.Message($"{MindsMod.Tag} Combat Extended bridged: weapon, ammo and suppression read from its verbs and comps");
        }
        catch (Exception e)
        {
            Active = false;
            Log.Error($"{MindsMod.Tag} Combat Extended is loaded but the bridge failed to bind, observations use the vanilla path: {e}");
        }
    }

    internal static bool CannotFire(ThingWithComps weapon)
    {
        ThingComp ammo = Active ? CompOf(weapon, ammoType) : null;
        return ammo != null && !hasAmmo(ammo) && !canFireNow(ammo);
    }

    internal static bool Weapon(Verb verb, Pawn pawn, out float range, out float dps)
    {
        range = 0f;
        dps = 0f;
        if (!Active || !verbType.IsInstanceOfType(verb))
        {
            return false;
        }
        range = verb.EffectiveRange;
        ThingDef shot = projectile(verb);
        ProjectileProperties props = shot?.projectile;
        if (props == null)
        {
            return true;
        }
        float damage = props.GetDamageAmount(verb.EquipmentSource) * (projectilePropsType.IsInstanceOfType(props) ? pellets(props) : 1);
        float seconds = verb.WarmupTime + verb.verbProps.AdjustedCooldown(verb, pawn);
        dps = seconds > 0f ? damage * Math.Max(1, shotsPerBurst(verb)) / seconds : 0f;
        return true;
    }

    internal static bool Suppressed(Pawn pawn)
    {
        ThingComp comp = Active ? CompOf(pawn, suppressableType) : null;
        return comp != null && suppressed(comp) && canReact(comp);
    }

    internal static void Supply(Pawn pawn, ThingWithComps weapon)
    {
        ThingComp ammo = Active ? CompOf(weapon, ammoType) : null;
        if (ammo == null)
        {
            return;
        }
        refillMagazine(ammo);
        ThingDef def = currentAmmo(ammo);
        if (def == null || pawn.inventory == null)
        {
            return;
        }
        Thing spare = ThingMaker.MakeThing(def);
        spare.stackCount = Math.Max(1, magazineSize(ammo)) * SpareMagazines;
        pawn.inventory.innerContainer.TryAdd(spare);
    }

    private static ThingComp CompOf(Thing thing, Type type)
    {
        if (thing is not ThingWithComps owner)
        {
            return null;
        }
        List<ThingComp> comps = owner.AllComps;
        for (int i = 0; i < comps.Count; i++)
        {
            if (type.IsInstanceOfType(comps[i]))
            {
                return comps[i];
            }
        }
        return null;
    }

    private static Type Require(Assembly assembly, string name)
    {
        return assembly.GetType(name, true);
    }

    private static Func<TOwner, TValue> Read<TOwner, TValue>(Type type, string member)
    {
        ParameterExpression owner = Expression.Parameter(typeof(TOwner));
        Expression value = Expression.PropertyOrField(Expression.Convert(owner, type), member);
        if (value.Type != typeof(TValue))
        {
            value = Expression.Convert(value, typeof(TValue));
        }
        return Expression.Lambda<Func<TOwner, TValue>>(value, owner).Compile();
    }

    private static Action<ThingComp> Refill(Type type)
    {
        MethodInfo reset = AccessTools.Method(type, "ResetAmmoCount") ?? throw new MissingMethodException(type.FullName, "ResetAmmoCount");
        ParameterExpression comp = Expression.Parameter(typeof(ThingComp));
        ParameterInfo[] parameters = reset.GetParameters();
        Expression[] args = parameters.Select(p => (Expression)Expression.Constant(p.HasDefaultValue ? p.DefaultValue : null, p.ParameterType)).ToArray();
        return Expression.Lambda<Action<ThingComp>>(Expression.Call(Expression.Convert(comp, type), reset, args), comp).Compile();
    }
}
