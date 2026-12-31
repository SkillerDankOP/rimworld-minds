using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using WaylithMinds.Colony;
using WaylithMinds.Gym;
using WaylithMinds.Minds;
using WaylithMinds.Narrative;
using WaylithMinds.Storytelling;

namespace WaylithMinds;

public class MindsSettings : ModSettings
{
    internal const string DefaultEndpoint = "http://127.0.0.1:9932/v1";
    internal const string DefaultModel = "";
    internal const string OpenRouterEndpoint = "https://openrouter.ai/api/v1";
    internal const string OpenRouterModel = "google/gemma-4-26b-a4b-it";
    internal const string OpenRouterKey = "OPENROUTER_API_KEY";
    internal const string DefaultKeyService = "minds-openrouter";
    internal const string ProviderLocal = "local";
    internal const string ProviderOpenRouter = "openrouter";
    internal const string ProviderCustom = "custom";
    internal static readonly string[] Providers = { ProviderLocal, ProviderOpenRouter, ProviderCustom };
    internal const int DefaultLocalParallel = 2;
    internal const int DefaultRemoteParallel = 4;
    internal const int DefaultReflectionBudget = 12;
    internal const int MaxReflectionBudget = 100;
    internal const float MinTemperature = 0.05f;
    internal const float MaxTemperature = 2f;
    internal const float MaxHandCooldownHours = 24f;
    internal const int MaxHandDailyBudget = 20;

    public PostureMode policyMode = PostureMode.Mlp;
    public float temperature = 0.7f;
    public bool colonyPlanner = true;
    public bool storytellerMode;
    public bool handsOffMode;
    public bool lockGizmos = true;
    public bool lockBills = true;
    public bool inspectTabsReadOnly = true;
    public Dictionary<string, string> buttonStates = new();
    public float handCooldownHours;
    public int handDailyBudget;
    public bool narrativeEnabled = true;
    public bool floatSpeech = true;
    public bool traitClassification = true;
    public bool llmReflections = true;
    public bool llmConversations = true;
    public string llmProvider = ProviderLocal;
    public string llmEndpoint = DefaultEndpoint;
    public string llmModel = DefaultModel;
    public string llmApiKeyEnv = "";
    public string llmKeyService = DefaultKeyService;
    public int llmParallel = DefaultLocalParallel;
    public int reflectionBudget = DefaultReflectionBudget;
    public bool telemetryEnabled;

    public override void ExposeData()
    {
        Scribe_Values.Look(ref policyMode, "policyMode", PostureMode.Mlp);
        Scribe_Values.Look(ref temperature, "temperature", 0.7f);
        Scribe_Values.Look(ref colonyPlanner, "colonyPlanner", true);
        Scribe_Values.Look(ref storytellerMode, "storytellerMode");
        Scribe_Values.Look(ref handsOffMode, "handsOffMode");
        Scribe_Values.Look(ref lockGizmos, "lockGizmos", true);
        Scribe_Values.Look(ref lockBills, "lockBills", true);
        Scribe_Values.Look(ref inspectTabsReadOnly, "inspectTabsReadOnly", true);
        Scribe_Collections.Look(ref buttonStates, "buttonStates", LookMode.Value, LookMode.Value);
        if (buttonStates == null)
        {
            buttonStates = new Dictionary<string, string>();
        }
        Scribe_Values.Look(ref handCooldownHours, "handCooldownHours");
        Scribe_Values.Look(ref handDailyBudget, "handDailyBudget");
        Scribe_Values.Look(ref narrativeEnabled, "narrativeEnabled", true);
        Scribe_Values.Look(ref floatSpeech, "floatSpeech", true);
        Scribe_Values.Look(ref traitClassification, "traitClassification", true);
        Scribe_Values.Look(ref llmReflections, "llmReflections", true);
        Scribe_Values.Look(ref llmConversations, "llmConversations", true);
        Scribe_Values.Look(ref llmProvider, "llmProvider", ProviderLocal);
        Scribe_Values.Look(ref llmEndpoint, "llmEndpoint", DefaultEndpoint);
        Scribe_Values.Look(ref llmModel, "llmModel", DefaultModel);
        Scribe_Values.Look(ref llmApiKeyEnv, "llmApiKeyEnv", "");
        Scribe_Values.Look(ref llmKeyService, "llmKeyService", DefaultKeyService);
        Scribe_Values.Look(ref llmParallel, "llmParallel", DefaultLocalParallel);
        Scribe_Values.Look(ref reflectionBudget, "reflectionBudget", DefaultReflectionBudget);
        Scribe_Values.Look(ref telemetryEnabled, "telemetryEnabled");
        if (Scribe.mode == LoadSaveMode.LoadingVars)
        {
            Sanitize();
        }
    }

    internal void Sanitize()
    {
        llmEndpoint ??= "";
        llmModel ??= "";
        llmApiKeyEnv ??= "";
        llmKeyService ??= DefaultKeyService;
        if (!Providers.Contains(llmProvider))
        {
            llmProvider = ProviderCustom;
        }
        llmParallel = Mathf.Clamp(llmParallel, 1, LlmClient.MaxWorkers);
        reflectionBudget = Mathf.Clamp(reflectionBudget, 0, MaxReflectionBudget);
        temperature = Mathf.Clamp(temperature, MinTemperature, MaxTemperature);
        handCooldownHours = Mathf.Clamp(handCooldownHours, 0f, MaxHandCooldownHours);
        handDailyBudget = Mathf.Clamp(handDailyBudget, 0, MaxHandDailyBudget);
    }

    internal void UseProvider(string provider)
    {
        llmProvider = provider;
        if (provider == ProviderLocal)
        {
            llmEndpoint = DefaultEndpoint;
            llmModel = DefaultModel;
            llmApiKeyEnv = "";
            llmParallel = DefaultLocalParallel;
        }
        else if (provider == ProviderOpenRouter)
        {
            llmEndpoint = OpenRouterEndpoint;
            llmModel = OpenRouterModel;
            llmApiKeyEnv = OpenRouterKey;
            llmParallel = DefaultRemoteParallel;
        }
    }
}

public class MindsMod : Mod
{
    internal const string Tag = "[Minds]";
    private const float TextRowPad = 4f;
    private const float ScrollbarWidth = 16f;
    private static Vector2 settingsScroll;
    private static float settingsHeight = 1400f;
    internal static readonly Harmony Harmony = new("skillerdankop.minds");
    internal static MindsSettings Settings;
    internal static string RootDir;
    private static float playerControlsY;

    public MindsMod(ModContentPack content) : base(content)
    {
        RootDir = content.RootDir;
        try
        {
            ColonyDecisionContract.Load(RootDir);
            OutcomeLearning.Load(RootDir);
        }
        catch (Exception e)
        {
            Log.Error($"{Tag} colony decision contract failed to load; colonist decisions are disabled: {e}");
        }
        Settings = GetSettings<MindsSettings>();
        try { Colony.Economy.EconomyConfig.Load(RootDir); }
        catch (Exception error) { Log.Error($"{Tag} economy config failed to load; bills are not held to a need: {error}"); }
        try { CapacityContract.Load(RootDir); }
        catch (Exception error) { Log.Error($"{Tag} capacity planning is disabled: {error}"); }
        try { SettlementConfig.Load(RootDir); }
        catch (Exception error) { Log.Error($"{Tag} settlement planning is disabled: {error}"); }
        StoresConfig.TryLoad(RootDir);
        try { Narrative.ValuesConfig.Load(RootDir); }
        catch (Exception error) { Log.Error($"{Tag} values contract failed to load; people hold no values: {error}"); }
        try { Society.SocietyConfig.Load(RootDir, Narrative.ValuesConfig.Current?.Axes ?? throw new InvalidOperationException("values did not load")); }
        catch (Exception error) { Log.Error($"{Tag} society contract failed to load; outsiders are thought about on the colonist cadence and act on no agenda: {error}"); }
        Instance = this;
        bool refused = Compat.Refusal.Evaluate(RootDir, LoadedModManager.RunningModsListForReading.Select(mod => mod.PackageId));
        if (refused)
        {
            Log.Error($"{Tag} disabled beside {Compat.Refusal.Named}: its pawns decide on their own, and multiplayer needs every client to agree, so no decision of this mod runs; remove it or this mod from the list");
        }
        PosturePolicies.Apply(Settings);
        try
        {
            PostureContract.Load(content.RootDir);
            PostureObservation.Bind();
            PostureActions.Bind();
        }
        catch (Exception e)
        {
            Log.Error($"{Tag} posture contract failed to load, combat posture stays vanilla: {e}");
        }
        GymBoot.TryLoad();
        Telemetry.Refresh();
        if (!refused)
        {
            PatchClasses();
        }
    }

    private static void PatchClasses()
    {
        int patched = 0;
        int failed = 0;
        foreach (Type type in typeof(MindsMod).Assembly.GetTypes().OrderBy(type => type.FullName, StringComparer.Ordinal))
        {
            if (!IsPatchClass(type))
            {
                continue;
            }
            try
            {
                Harmony.CreateClassProcessor(type).Patch();
                patched++;
            }
            catch (Exception e)
            {
                failed++;
                Log.Error($"{Tag} patch class {type.FullName} failed, the classes after it still apply: {e}");
            }
        }
        Log.Message($"{Tag} patched {patched} patch classes, {failed} failed");
    }

    private static bool IsPatchClass(Type type)
    {
        if (type.IsInterface || type.ContainsGenericParameters)
        {
            return false;
        }
        if (type.GetCustomAttributes(typeof(HarmonyPatch), true).Length > 0)
        {
            return true;
        }
        const BindingFlags all = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        foreach (MethodInfo method in type.GetMethods(all))
        {
            if (method.GetCustomAttributes(typeof(HarmonyPatch), true).Length > 0)
            {
                return true;
            }
        }
        return false;
    }

    public override string SettingsCategory()
    {
        return Content.Name;
    }

    internal static MindsMod Instance { get; private set; }

    internal static void OpenPlayerControls()
    {
        if (Instance == null)
        {
            throw new InvalidOperationException("the mod settings are not loaded");
        }
        settingsScroll.y = Mathf.Max(0f, playerControlsY - 90f);
        Find.WindowStack.Add(new Dialog_ModSettings(Instance));
    }

    public override void DoSettingsWindowContents(Rect inRect)
    {
        PostureMode oldMode = Settings.policyMode;
        float oldTemperature = Settings.temperature;
        bool oldStoryteller = Settings.storytellerMode;
        bool oldHandsOff = Settings.handsOffMode;
        bool oldNarrative = Settings.narrativeEnabled;
        var listing = new Listing_Standard { maxOneColumn = true };
        var view = new Rect(0f, 0f, inRect.width - ScrollbarWidth, Mathf.Max(settingsHeight, inRect.height));
        Widgets.BeginScrollView(inRect, ref settingsScroll, view);
        listing.Begin(view);
        Section(listing, "policy", DrawPolicy);
        Section(listing, "player_controls", DrawPlayerControls);
        Section(listing, "hand", DrawHand);
        Section(listing, "narrative", DrawNarrative);
        Section(listing, "provider", DrawProvider);
        Section(listing, "model_list", DrawModelPicker);
        Section(listing, "key", DrawKey);
        Section(listing, "requests", DrawRequests);
        Section(listing, "telemetry", l => l.CheckboxLabeled("Minds_SettingsTelemetry".Translate(), ref Settings.telemetryEnabled, "Minds_SettingsTelemetry_Tip".Translate()));
        listing.End();
        settingsHeight = listing.CurHeight + 24f;
        Widgets.EndScrollView();
        try
        {
            Telemetry.Refresh();
            if (Settings.policyMode != oldMode || !Mathf.Approximately(Settings.temperature, oldTemperature))
            {
                PosturePolicies.Apply(Settings);
            }
            if (Settings.storytellerMode != oldStoryteller || Settings.handsOffMode != oldHandsOff)
            {
                StorytellerMode.Apply();
            }
            if (oldNarrative && !Settings.narrativeEnabled)
            {
                LlmClient.DropPending();
            }
        }
        catch (Exception e) when (e is not ExitGUIException)
        {
            Log.ErrorOnce($"{Tag} applying a settings change failed: {e}", "minds-settings-apply".GetHashCode());
        }
    }

    private static void Section(Listing_Standard listing, string name, Action<Listing_Standard> draw)
    {
        try
        {
            draw(listing);
        }
        catch (Exception e) when (e is not ExitGUIException)
        {
            Text.Anchor = TextAnchor.UpperLeft;
            Text.Font = GameFont.Small;
            GUI.color = Color.white;
            listing.Label("Minds_SettingsSectionFailed".Translate(name, e.GetType().Name + ": " + e.Message).Colorize(ColoredText.WarningColor));
            Log.ErrorOnce($"{Tag} settings section {name} failed to draw, the rest still draws: {e}", ("minds-settings-" + name).GetHashCode());
        }
    }

    private static void DrawPolicy(Listing_Standard listing)
    {
        listing.Label("Minds_SettingsPolicy".Translate());
        foreach (PostureMode mode in new[] { PostureMode.Vanilla, PostureMode.Utility, PostureMode.Mlp })
        {
            string key = "Minds_SettingsPolicy_" + PosturePolicies.Name(mode);
            if (listing.RadioButton(key.Translate(), Settings.policyMode == mode, 12f, (key + "_Tip").Translate()))
            {
                Settings.policyMode = mode;
            }
        }
        if (!PostureContract.Loaded)
        {
            listing.Label("Minds_SettingsContractMissing".Translate().Colorize(ColoredText.WarningColor));
        }
        else if (Settings.policyMode == PostureMode.Mlp && PosturePolicies.Mode != PostureMode.Mlp)
        {
            listing.Label("Minds_SettingsMlpMissing".Translate().Colorize(ColoredText.WarningColor));
        }
        float temperature = listing.SliderLabeled("Minds_SettingsTemperature".Translate(Settings.temperature.ToString("0.00", CultureInfo.InvariantCulture)),
            Settings.temperature, MindsSettings.MinTemperature, MindsSettings.MaxTemperature, tooltip: "Minds_SettingsTemperature_Tip".Translate());
        Settings.temperature = Mathf.Round(temperature * 100f) / 100f;
        listing.GapLine();
        listing.CheckboxLabeled("Minds_SettingsPlanner".Translate(), ref Settings.colonyPlanner, "Minds_SettingsPlanner_Tip".Translate());
        listing.CheckboxLabeled("Minds_SettingsStoryteller".Translate(), ref Settings.storytellerMode, "Minds_SettingsStoryteller_Tip".Translate());
        listing.GapLine();
    }

    private static void DrawPlayerControls(Listing_Standard listing)
    {
        playerControlsY = listing.CurHeight;
        listing.Label("Minds_SettingsPlayerControls".Translate());
        listing.CheckboxLabeled("Minds_SettingsGizmos".Translate(), ref Settings.lockGizmos, "Minds_SettingsGizmos_Tip".Translate());
        listing.CheckboxLabeled("Minds_SettingsInspectTabs".Translate(), ref Settings.inspectTabsReadOnly, "Minds_SettingsInspectTabs_Tip".Translate());
        listing.CheckboxLabeled("Minds_SettingsBills".Translate(), ref Settings.lockBills, "Minds_SettingsBills_Tip".Translate());
        listing.Label("Minds_SettingsTabs".Translate(), tooltip: "Minds_SettingsTabs_Tip".Translate().Resolve());
        PlayerControls.DrawSettings(listing.GetRect(PlayerControls.ListHeight));
        if (listing.ButtonText("Minds_SettingsPlayerControlsReset".Translate()))
        {
            PlayerControls.Reset();
        }
        listing.GapLine();
    }

    private static void DrawHand(Listing_Standard listing)
    {
        listing.CheckboxLabeled("Minds_SettingsHandsOff".Translate(), ref Settings.handsOffMode, "Minds_SettingsHandsOff_Tip".Translate());
        Settings.handCooldownHours = Mathf.Round(listing.SliderLabeled("Minds_SettingsHandCooldown".Translate(ValueText(Settings.handCooldownHours, hours: true)), Settings.handCooldownHours, 0f,
            MindsSettings.MaxHandCooldownHours, tooltip: "Minds_SettingsHandCooldown_Tip".Translate()) * 2f) / 2f;
        Settings.handDailyBudget = Mathf.RoundToInt(listing.SliderLabeled("Minds_SettingsHandBudget".Translate(ValueText(Settings.handDailyBudget, hours: false)), Settings.handDailyBudget, 0f,
            MindsSettings.MaxHandDailyBudget, tooltip: "Minds_SettingsHandBudget_Tip".Translate()));
        listing.GapLine();
    }

    private static void DrawNarrative(Listing_Standard listing)
    {
        listing.CheckboxLabeled("Minds_SettingsNarrative".Translate(), ref Settings.narrativeEnabled, "Minds_SettingsNarrative_Tip".Translate());
        if (Settings.narrativeEnabled)
        {
            listing.CheckboxLabeled("  " + "Minds_SettingsReflections".Translate(), ref Settings.llmReflections, "Minds_SettingsReflections_Tip".Translate());
            listing.CheckboxLabeled("  " + "Minds_SettingsConversations".Translate(), ref Settings.llmConversations, "Minds_SettingsConversations_Tip".Translate());
        }
        listing.CheckboxLabeled("Minds_SettingsFloatSpeech".Translate(), ref Settings.floatSpeech, "Minds_SettingsFloatSpeech_Tip".Translate());
        listing.CheckboxLabeled("Minds_SettingsTraitClassification".Translate(), ref Settings.traitClassification, "Minds_SettingsTraitClassification_Tip".Translate());
    }

    private static void DrawProvider(Listing_Standard listing)
    {
        listing.Label("Minds_SettingsProvider".Translate());
        foreach (string provider in MindsSettings.Providers)
        {
            string key = "Minds_SettingsProvider_" + provider;
            if (listing.RadioButton(key.Translate(), Settings.llmProvider == provider, 12f, (key + "_Tip").Translate()) && Settings.llmProvider != provider)
            {
                Settings.UseProvider(provider);
                ApiKeys.Forget();
            }
        }
        Settings.llmEndpoint = TextRow(listing, "Minds_SettingsEndpoint".Translate(), Settings.llmEndpoint);
        Settings.llmModel = TextRow(listing, "Minds_SettingsModel".Translate(), Settings.llmModel);
        listing.Label("Minds_SettingsModel_Tip".Translate().Colorize(ColoredText.SubtleGrayColor));
    }

    private static void DrawKey(Listing_Standard listing)
    {
        string reference = TextRow(listing, "Minds_SettingsKeyVariable".Translate(), Settings.llmApiKeyEnv);
        if (reference != Settings.llmApiKeyEnv)
        {
            Settings.llmApiKeyEnv = reference;
            ApiKeys.Forget();
        }
        string service = TextRow(listing, "Minds_SettingsKeyService".Translate(), Settings.llmKeyService);
        if (service != Settings.llmKeyService)
        {
            Settings.llmKeyService = service;
            ApiKeys.Forget();
        }
        listing.Label("Minds_SettingsKeyService_Tip".Translate((Settings.llmKeyService ?? "").Trim(), (Settings.llmApiKeyEnv ?? "").Trim()).Colorize(ColoredText.SubtleGrayColor));
        listing.Label(KeyStatus().Colorize(ColoredText.SubtleGrayColor));
    }

    private static void DrawRequests(Listing_Standard listing)
    {
        Settings.llmParallel = Mathf.RoundToInt(listing.SliderLabeled("Minds_SettingsParallel".Translate(Settings.llmParallel), Settings.llmParallel, 1f,
            LlmClient.MaxWorkers, tooltip: "Minds_SettingsParallel_Tip".Translate()));
        Settings.reflectionBudget = Mathf.RoundToInt(listing.SliderLabeled("Minds_SettingsBudget".Translate(Settings.reflectionBudget), Settings.reflectionBudget, 0f,
            MindsSettings.MaxReflectionBudget, tooltip: "Minds_SettingsBudget_Tip".Translate()));
        listing.Label(EndpointStatus());
        listing.GapLine();
    }

    private static string ValueText(float value, bool hours)
    {
        if (value <= 0f)
        {
            return "Minds_SettingsOff".Translate().Resolve();
        }
        string text = value.ToString("0.#", CultureInfo.InvariantCulture);
        return hours ? "Minds_SettingsHours".Translate(text).Resolve() : text;
    }

    private static void DrawModelPicker(Listing_Standard listing)
    {
        ModelCatalog.Ensure(Settings.llmEndpoint, ApiKey());
        if (listing.ButtonText("Minds_SettingsModelRefresh".Translate()))
        {
            ModelCatalog.Refresh(Settings.llmEndpoint, ApiKey());
        }
        ModelCatalogSnapshot snapshot = ModelCatalog.Read();
        if (snapshot.Phase == ModelCatalogPhase.Loading)
        {
            listing.Label("Minds_SettingsModelLoading".Translate(snapshot.Endpoint).Colorize(ColoredText.SubtleGrayColor));
            return;
        }
        if (snapshot.Phase == ModelCatalogPhase.Failed)
        {
            listing.Label("Minds_SettingsModelFailed".Translate(snapshot.Endpoint, snapshot.Error).Colorize(ColoredText.WarningColor));
            return;
        }
        if (snapshot.Phase != ModelCatalogPhase.Ready)
        {
            return;
        }
        listing.Label("Minds_SettingsModelServed".Translate(snapshot.Models.Count).Colorize(ColoredText.SubtleGrayColor));
        int listed = 0;
        foreach (string model in snapshot.Models)
        {
            if (listed == ModelCatalog.MaxListed)
            {
                break;
            }
            if (listing.RadioButton(model, Settings.llmModel == model, 12f, "Minds_SettingsModelPick_Tip".Translate()))
            {
                Settings.llmModel = model;
            }
            listed++;
        }
        if (snapshot.Models.Count > listed)
        {
            listing.Label("Minds_SettingsModelMore".Translate(snapshot.Models.Count - listed).Colorize(ColoredText.SubtleGrayColor));
        }
    }

    private static string ApiKey() => ApiKeys.Resolve(Settings.llmApiKeyEnv);

    private static string KeyStatus()
    {
        if (string.IsNullOrWhiteSpace(Settings.llmApiKeyEnv))
        {
            return "Minds_SettingsKeyNone".Translate().Resolve();
        }
        return ("Minds_SettingsKey_" + ApiKeys.SourceOf(Settings.llmApiKeyEnv)).Translate(Settings.llmApiKeyEnv.Trim()).Resolve();
    }

    private static string EndpointStatus()
    {
        Dictionary<string, object> stats = LlmClient.Stats();
        var counters = (Dictionary<string, object>)stats["counters"];
        long Sum(string prefix) => counters.Where(p => p.Key.StartsWith(prefix, StringComparison.Ordinal)).Sum(p => Convert.ToInt64(p.Value));
        if (LlmClient.IsDown)
        {
            string wait = LlmClient.RetryIn.TotalSeconds.ToString("0", CultureInfo.InvariantCulture);
            return "Minds_SettingsStatusDown".Translate(LlmClient.DownEndpoint ?? Settings.llmEndpoint, wait).Resolve().Colorize(ColoredText.WarningColor);
        }
        if (!LlmClient.Answered)
        {
            return "Minds_SettingsStatusUntried".Translate().Resolve().Colorize(ColoredText.SubtleGrayColor);
        }
        double median = Convert.ToDouble(stats["latency_p50_ms"]) / 1000.0;
        NamedArgument[] values =
        {
            Sum("answered:").ToString(CultureInfo.InvariantCulture), median.ToString("0.0", CultureInfo.InvariantCulture), stats["queued"].ToString(),
            (Sum("shed:") + Sum("coalesced:")).ToString(CultureInfo.InvariantCulture), Sum("stale_dropped:").ToString(CultureInfo.InvariantCulture),
            LlmClient.CostUsd.ToString("0.0000", CultureInfo.InvariantCulture),
        };
        return "Minds_SettingsStatusOk".Translate(values).Resolve().Colorize(ColoredText.SubtleGrayColor);
    }

    private static string TextRow(Listing_Standard listing, string label, string text)
    {
        Rect row = listing.GetRect(Text.LineHeight + TextRowPad);
        Text.Anchor = TextAnchor.MiddleLeft;
        Widgets.Label(row.LeftHalf(), label);
        Text.Anchor = TextAnchor.UpperLeft;
        text = Widgets.TextField(row.RightHalf().ContractedBy(0f, TextRowPad / 2f), text);
        listing.Gap(listing.verticalSpacing);
        return text;
    }

    public override void WriteSettings()
    {
        base.WriteSettings();
        PosturePolicies.Apply(Settings);
        Telemetry.Refresh();
        StorytellerMode.ApplyButtons();
    }
}
