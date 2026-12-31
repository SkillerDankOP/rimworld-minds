using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;
using WaylithMinds.Colony;

namespace WaylithMinds.Storytelling;

[HarmonyPatch]
internal static class ApproachingGroups
{
    [ThreadStatic] private static Request opening;

    internal sealed class Request(IncidentWorker_NeutralGroup worker, IncidentParms original)
    {
        private bool attempted;

        internal string Incident => worker.def.defName;

        internal bool TryAdmit()
        {
            if (attempted || original.target is not Map { IsPlayerHome: true } home || !Find.Maps.Contains(home)
                || home.mapPawns.FreeColonistsSpawnedCount == 0 || GenHostility.AnyHostileActiveThreatToPlayer(home)
                || ThreatResponse.For(home)?.Sleepers.Count > 0
                || home.attackTargetsCache.TargetsHostileToColony.Any(t => t.Thing is ThingWithComps hostile
                    && hostile.Spawned && !hostile.Position.Fogged(home)
                    && hostile.GetComp<CompCanBeDormant>() is { Awake: false }
                    && hostile.GetComp<CompWakeUpDormant>()?.props is CompProperties_WakeUpDormant { wakeUpCheckRadius: > 0 }))
                return false;

            var parms = original.ShallowCopy();
            if ((parms.faction != null && !worker.FactionCanBeGroupSource(parms.faction, parms))
                || !worker.CanFireNow(parms))
                return false;

            attempted = true;
            parms.forced = true;
            return worker.TryExecute(parms);
        }
    }

    internal static Request Take(Window window)
    {
        if (window.GetType() != typeof(Dialog_NodeTree))
            return null;

        Request request = opening;
        opening = null;
        return request;
    }

    private static MethodInfo AskDialog()
    {
        if (!ModsConfig.IsActive("mlie.askbeforeenter"))
            return null;
        Type main = AccessTools.TypeByName("AskBeforeEnter.Main");
        return main?.Assembly.GetName().Name == "AskBeforeEnter"
            ? AccessTools.DeclaredMethod(main, "AskDialog", new[] { typeof(IncidentParms), typeof(IncidentWorker) })
            : null;
    }

    private static bool Prepare() => AskDialog() != null;

    private static MethodBase TargetMethod() => AskDialog();

    private static void Prefix(IncidentParms parms, IncidentWorker incident, out Request __state)
    {
        __state = opening;
        opening = null;
        if (!SpectatorPacing.Active || SpectatorPacing.PlayerOpens || Compat.Refusal.Blocked
            || parms is not { forced: false, target: Map { IsPlayerHome: true } }
            || parms.quest != null || parms.questScriptDef != null || !parms.questTag.NullOrEmpty()
            || incident is not IncidentWorker_NeutralGroup neutral || incident.def.modContentPack?.IsOfficialMod != true)
            return;

        Type type = incident.GetType();
        if ((type == typeof(IncidentWorker_TraderCaravanArrival) && incident.def.defName == "TraderCaravanArrival")
            || (type == typeof(IncidentWorker_TravelerGroup) && incident.def.defName == "TravelerGroup")
            || (type == typeof(IncidentWorker_VisitorGroup) && incident.def.defName == "VisitorGroup"))
            opening = new Request(neutral, parms.ShallowCopy());
    }

    private static void Finalizer(Request __state) => opening = __state;
}
