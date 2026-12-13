using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace InvisibleGorillaXRay.Android.Views
{
    using InvisibleGorillaXRay.Android.Handlers.DeepLinks;
    using InvisibleGorillaXRay.Android.Managers;
    using InvisibleGorillaXRay.Android.Services;
    using InvisibleGorillaXRay.Core;
    using InvisibleGorillaXRay.Handlers;
    using InvisibleGorillaXRay.Handlers.SmartInput;
    using InvisibleGorillaXRay.Android.Platforms;
    using InvisibleGorillaXRay.Handlers.Tor;
    using InvisibleGorillaXRay.Models;
    using InvisibleGorillaXRay.Services;
    using InvisibleGorillaXRay.Services.Goida;
    using InvisibleGorillaXRay.Services.OpenFlux;
    using InvisibleGorillaXRay.Services.Tor;
    using InvisibleGorillaXRay.Utilities;
    using InvisibleGorillaXRay.Values;

    public partial class MainView : UserControl
    {
        private enum NavigationSection { Home, Servers, Goida, Settings }
        private enum ServerTab { Configurations, Subscriptions }
        private enum ConnectionState { Stopped, Starting, Running }
        private enum ServersViewMode { Browse, AddConfig, AddSubscription }
        private enum ConfigImportMode { File, Link }

        private sealed class TemplateComboItem
        {
            public string Id { get; init; } = string.Empty;
            public string Name { get; init; } = string.Empty;

            public override string ToString() => Name;
        }

        private static readonly IBrush StoppedBrush = new SolidColorBrush(Color.Parse("#D66A75"));
        private static readonly IBrush StartingBrush = new SolidColorBrush(Color.Parse("#C9A227"));
        private static readonly IBrush RunningBrush = new SolidColorBrush(Color.Parse("#56B870"));
        private static readonly IBrush SelectedConfigBrush = new SolidColorBrush(Color.Parse("#343434"));
        private static readonly IBrush IdleConfigBrush = new SolidColorBrush(Color.Parse("#252526"));
        private static readonly IBrush SelectedMarkerBrush = new SolidColorBrush(Color.Parse("#6DCC8E"));
        private static readonly IBrush IdleMarkerBrush = new SolidColorBrush(Color.Parse("#5A5A5A"));
        private static readonly IBrush AvailabilityPendingBrush = new SolidColorBrush(Color.Parse("#8C8C8C"));
        private static readonly IBrush AvailabilityErrorBrush = new SolidColorBrush(Color.Parse("#D95F5F"));
        private static readonly IBrush AvailabilitySuccessBrush = new SolidColorBrush(Color.Parse("#6DCC8E"));

        private readonly ConnectionInfoService connectionInfoService = new();
        private InvisibleGorillaXRay.Core.InvisibleGorillaXRayCore core = null!;
        private SettingsHandler settingsHandler = null!;
        private ConfigHandler configHandler = null!;
        private TemplateHandler templateHandler = null!;
        private UpdateHandler updateHandler = null!;
        private BroadcastHandler broadcastHandler = null!;
        private Android.Handlers.AndroidLocalizationHandler localizationHandler = null!;
        private GoidaProfileHandler goidaHandler = null!;

        private List<Config> generalConfigs = new();
        private List<Config> subscriptionConfigs = new();
        private List<Subscription> subscriptionGroups = new();
        private List<AndroidInstalledAppInfo> discoveredAndroidApps = new();
        private Subscription? selectedSubscription;
        private DateTime subscriptionProbeUtc = DateTime.MinValue;
        private int subscriptionFailoverSteps;
        private readonly HashSet<string> subscriptionFailoverTried = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> configAvailability = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, CheckBox> appRuleToggles = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<AppRuleTemplate> workingAppRuleTemplates = new();
        private readonly List<AppRuleTemplateBinding> workingAppRuleBindings = new();
        private AppRuleTemplate workingDefaultAppRuleTemplate = new();
        private string activeAppRulesTemplateId = AppRuleTemplate.DefaultTemplateId;
        private string appRulesBindingOverride = string.Empty;
        private bool isApplyingAppRulesEditor;
        private bool isCheckWorkerBusy;
        private bool torBridgeCheckBusy;
        private bool isRunWorkerBusy;
        private bool isStopWorkerBusy;
        private int connectionEpoch;
        private readonly SemaphoreSlim connectionOpLock = new(1, 1);
        private bool isInitialized;
        private bool pendingGoidaSectionOpen;
        private bool isShowingAdvancedImport;
        private bool isServersSectionInitialized;
        private bool isServersSectionRefreshing;
        private bool isSettingsSectionInitialized;
        private bool suppressAutoBestSync;
        private bool isSettingsLoadedIntoControls;
        private bool suppressSubscriptionSelectionChanged;
        private bool updateAvailable;
        private string latestRemoteVersion = string.Empty;
        private string? broadcastMessage;
        private Config? pendingConfigShare;
        private ServersViewMode currentServersViewMode;
        private ConfigImportMode currentConfigImportMode;
        private IStorageFile? pendingConfigImportFile;
        private bool isCheckingForUpdate;
        private bool isDownloadingUpdate;
        private UpdateInfo? pendingUpdateInfo;
        private ReleaseAsset? pendingUpdateAsset;
        private string? pendingUpdateLocalApkPath;
        private DispatcherTimer? connectionInfoTimer;
        private DispatcherTimer? heroWifiPulseTimer;
        private DispatcherTimer? homeTrafficTimer;
        private bool homeTrafficHooked;
        // OpenFlux over Volga can answer 429 and drop to a few KB/s while the tunnel still
        // looks healthy; track the session so a throttled transport falls back to a real node.
        private int openFluxSlowSamples;
        private bool openFluxFallbackTried;
        private long openFluxSessionStartMs;

        private const int HomeSpeedSlotCount = 24;
        private readonly long[] homeSpeedSamples = new long[HomeSpeedSlotCount];
        private readonly bool[] homeSpeedFaults = new bool[HomeSpeedSlotCount];
        private int homeSpeedWrite;
        private int homeSpeedFilled;
        private Border[]? homeSpeedDots;
        private bool homeTunSeen;
        private bool homeTunMissingLatched;
        private bool homeFaultPending;
        private string homeFaultLoggedReason = string.Empty;

        // A tunnel that stays "Running" while every probe fails is a dead path (the carrier
        // dropped the flow). Count it and restart the session, but never more than twice per
        // ten minutes so a genuinely blocked node does not spin.
        private int tunnelProbeFailures;
        private int generalFailoverSteps;
        private readonly HashSet<string> generalFailoverTried = new(StringComparer.OrdinalIgnoreCase);
        private long sessionStartedMs;
        private bool earlyRecoveryDone;
        private long lastTunnelRecoveryMs;
        private int tunnelRecoveriesInWindow;
        private DateTime homeFaultLoggedUtc = DateTime.MinValue;
        private int heroWifiPulseTick;
        private bool heroWifiPulseHooked;
        private CancellationTokenSource? connectionInfoLookupCancellation;
        private string baselineIp = string.Empty;
        private bool isConnectionInfoConnected;
        private int connectionInfoFailureRetries;
        private const int ConnectionInfoMaxFailureRetries = 1;
        private int connectionInfoProxyWaitRetries;
        private const int ConnectionInfoMaxProxyWaitRetries = 8;
        private bool isConnectionInfoTor;
        private int connectionInfoRefreshBusy;
        private int connectionInfoRefreshPending;
        private int connectionInfoGeneration;
        private ConnectionState? displayedConnectionState;
        private string lastOpenFluxGeoIp = string.Empty;
        private ConnectionInfo? lastOpenFluxGeo;
        private int openFluxExitIpProbeBusy;
        private bool resumeServerAfterNativeTest;

        public MainView()
        {
            DiagnosticLog.Write("MainView", "Constructor start");
            InitializeComponent();
            AttachedToVisualTree += (_, _) => TextSelectionAssist.Attach(this);
            DiagnosticLog.Write("MainView", "XAML loaded");
        }

        public MainView(AndroidAppManager appManager) : this()
        {
            Setup(appManager);
        }

        private static void TrySetupStep(string step, Action action)
        {
            try
            {
                action();
                DiagnosticLog.Write("MainView", $"Setup step OK: {step}");
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException($"MainView.Setup.{step}", ex);
            }
        }

        public void Setup(AndroidAppManager appManager)
        {
            if (isInitialized)
            {
                DiagnosticLog.Write("MainView", "Setup skipped because view is already initialized");
                return;
            }

            DiagnosticLog.Write("MainView", "Setup start");

            core = appManager.Core;
            settingsHandler = appManager.HandlersManager.GetHandler<SettingsHandler>();
            configHandler = appManager.HandlersManager.GetHandler<ConfigHandler>();
            templateHandler = appManager.HandlersManager.GetHandler<TemplateHandler>();
            updateHandler = appManager.HandlersManager.GetHandler<UpdateHandler>();
            broadcastHandler = appManager.HandlersManager.GetHandler<BroadcastHandler>();
            localizationHandler = appManager.HandlersManager.GetHandler<Android.Handlers.AndroidLocalizationHandler>();
            localizationHandler.MergeInto(this);
            goidaHandler = appManager.HandlersManager.GetHandler<GoidaProfileHandler>();
            DiagnosticLog.Write("MainView", "Handlers resolved");

            GoidaActiveNodeBridge.OnActiveNodeChanged = HandleGoidaActiveNodeChanged;
            GoidaNativeTestBridge.PauseForNativeTest = TryPauseForNativeTest;
            GoidaNativeTestBridge.ResumeAfterNativeTest = TryResumeAfterNativeTest;
            goidaHandler.Manager.NodesUpdated += OnGoidaNodesUpdated;
            TrySetupStep("InitializeGoidaControls", InitializeGoidaControls);
            TrySetupStep("InitializeOpenFluxControls", InitializeOpenFluxControls);
            TrySetupStep("ApplyTorEditorPanel", ApplyTorEditorPanel);

            InitializeControls();
            TrySetupStep("SubscriptionMaintenance", StartSubscriptionMaintenance);
            ApplyLocalizedText();
            AndroidDeepLinkDispatcher.Register(HandlePendingImport);
            AndroidDeepLinkDispatcher.OnDebugRunRequested = () =>
            {
                if (!isRunWorkerBusy && !AndroidVpnServiceController.IsRunning)
                    OnRunClick(null, new RoutedEventArgs());
            };
            AndroidDeepLinkDispatcher.OnDebugStopRequested = RequestStop;
            AndroidDeepLinkDispatcher.OnDebugSelectOpenFluxRequested = () =>
            {
                TrySelectConfigByPath(OpenFluxProfilePaths.MarkerPath, showStatus: true);
            };
            AndroidDeepLinkDispatcher.OnDebugSelectVlessRequested = () =>
            {
                Config? vless = configHandler.GetAllGeneralConfigs().Find(config =>
                    !OpenFluxProfilePaths.IsMarker(config.Path)
                    && !GoidaProfilePaths.IsMarker(config.Path));
                if (vless != null)
                    TrySelectConfigByPath(vless.Path, showStatus: true);
            };
            global::InvisibleGorillaXRay.Android.MainActivity.ForegroundChanged += OnAppForegroundChanged;
            DiagnosticLog.Write("MainView", "Controls initialized");

            // The remaining steps are non-essential for navigation. They must never prevent the
            // view from being marked initialized, otherwise nav buttons that depend on the ready
            // state (historically the Goida button) end up visible but dead.
            TrySetupStep("UpdateCurrentConfigSummary", UpdateCurrentConfigSummary);
            TrySetupStep("SetConnectionStateStopped", () => SetConnectionState(ConnectionState.Stopped));
            TrySetupStep("InitializeConnectionInfo", InitializeConnectionInfo);
            TrySetupStep("ClearStatus", () => SetStatus("Lang.Status.Stopped"));
            TrySetupStep("HookNetworkMonitoring", HookNetworkMonitoring);
        TrySetupStep("TryRunPendingAdbStart", TryRunPendingAdbStart);
        TrySetupStep("StartAdbRunPoller", StartAdbRunPoller);

            isInitialized = true;
            DiagnosticLog.Write("MainView", "Setup completed");

            if (pendingGoidaSectionOpen)
            {
                pendingGoidaSectionOpen = false;
                OpenGoidaSection();
            }
            _ = LoadRemoteInfoAsync();
            DiagnosticLog.Write("MainView", "Remote info background load started");
        }

        private StackPanel HomeSectionScroll => GetRequiredControl<StackPanel>("HomeSectionPanel");
        private StackPanel ServersSectionScroll => GetRequiredControl<StackPanel>("ServersSectionPanel");
        private StackPanel SettingsSectionScroll => GetRequiredControl<StackPanel>("SettingsSectionPanel");
        private Button HomeNavButton => GetRequiredControl<Button>("HomeSectionButton");
        private Button SettingsNavButton => GetRequiredControl<Button>("SettingsSectionButton");
        private Border HomeNavRingBorder => GetRequiredControl<Border>("HomeNavRing");
        private Border GoidaNavRingBorder => GetRequiredControl<Border>("GoidaNavRing");
        private Border SettingsNavRingBorder => GetRequiredControl<Border>("SettingsNavRing");
        private Ellipse UpdateNotificationIndicator => GetRequiredControl<Ellipse>("UpdateNotificationDot");
        private Button ConfigurationsTabNavButton => GetRequiredControl<Button>("ConfigurationsTabButton");
        private Button SubscriptionsTabNavButton => GetRequiredControl<Button>("SubscriptionsTabButton");
        private StackPanel ServersBrowseContainer => GetRequiredControl<StackPanel>("ServersBrowsePanel");
        private StackPanel ConfigurationsContentPanel => GetRequiredControl<StackPanel>("ConfigurationsPanel");
        private StackPanel SubscriptionsContentPanel => GetRequiredControl<StackPanel>("SubscriptionsPanel");
        private StackPanel AddConfigContainer => GetRequiredControl<StackPanel>("AddConfigPanel");
        private StackPanel AddSubscriptionContainer => GetRequiredControl<StackPanel>("AddSubscriptionPanel");
        private Border ConnectionHeroGlowBorder => GetRequiredControl<Border>("ConnectionHeroGlow");
        private Ellipse HeroPulseRingInnerShape => GetRequiredControl<Ellipse>("HeroPulseRingInner");
        private Ellipse HeroPulseRingMiddleShape => GetRequiredControl<Ellipse>("HeroPulseRingMiddle");
        private Ellipse HeroPulseRingOuterShape => GetRequiredControl<Ellipse>("HeroPulseRingOuter");
        private Grid StoppedHeroIconShape => GetRequiredControl<Grid>("StoppedHeroIcon");
        private Grid RunningHeroIconShape => GetRequiredControl<Grid>("RunningHeroIcon");
        private Border ConnectionStateIndicatorDot => GetRequiredControl<Border>("ConnectionStateIndicator");
        private TextBlock ConnectionStateTitleText => GetRequiredControl<TextBlock>("ConnectionStateTitleTextBlock");
        private TextBlock ConnectionStateSubtitleText => GetRequiredControl<TextBlock>("ConnectionStateSubtitleTextBlock");
        private TextBlock CurrentConfigNameText => GetRequiredControl<TextBlock>("CurrentConfigNameTextBlock");
        private TextBlock CurrentConfigAppRulesSummaryText => GetRequiredControl<TextBlock>("CurrentConfigAppRulesSummaryTextBlock");
        private TextBlock CurrentConfigAppRulesButtonText => GetRequiredControl<TextBlock>("CurrentConfigAppRulesButtonTextBlock");
        private TextBlock ManageServerConfigurationText => GetRequiredControl<TextBlock>("ManageServerConfigurationTextBlock");
        private Border HomeStatusPanelContainer => GetRequiredControl<Border>("HomeStatusPanel");
        private TextBlock HomeStatusText => GetRequiredControl<TextBlock>("HomeStatusTextBlock");
        private Border HomeInfoPanelContainer => GetRequiredControl<Border>("HomeInfoPanel");
        private TextBlock HomeInfoText => GetRequiredControl<TextBlock>("HomeInfoTextBlock");
        private Border ConnectionInfoDotControl => GetRequiredControl<Border>("ConnectionInfoDot");
        private TextBlock ConnectionInfoTitleText => GetRequiredControl<TextBlock>("ConnectionInfoTitleTextBlock");
        private TextBlock ConnectionInfoIpText => GetRequiredControl<TextBlock>("ConnectionInfoIpTextBlock");
        private TextBlock ConnectionInfoLocationText => GetRequiredControl<TextBlock>("ConnectionInfoLocationTextBlock");
        private TextBlock ConnectionInfoOrgText => GetRequiredControl<TextBlock>("ConnectionInfoOrgTextBlock");
        private TextBlock ConnectionInfoModeText => GetRequiredControl<TextBlock>("ConnectionInfoModeTextBlock");
        private TextBlock ConnectionInfoVerdictText => GetRequiredControl<TextBlock>("ConnectionInfoVerdictTextBlock");
        private Border ServersStatusPanelContainer => GetRequiredControl<Border>("ServersStatusPanel");
        private TextBlock ServersStatusText => GetRequiredControl<TextBlock>("ServersStatusTextBlock");
        private TextBlock ServersTitleText => GetRequiredControl<TextBlock>("ServersTitleTextBlock");
        private TextBlock ServersDescriptionText => GetRequiredControl<TextBlock>("ServersDescriptionTextBlock");
        private Border ConfigShareActionSheet => GetRequiredControl<Border>("ConfigShareActionSheetBorder");
        private TextBlock ConfigShareTitleText => GetRequiredControl<TextBlock>("ConfigShareTitleLabel");
        private Button CopyConfigLinkActionButton => GetRequiredControl<Button>("CopyConfigLinkSheetButton");
        private Button ExportConfigActionButton => GetRequiredControl<Button>("ExportConfigSheetButton");
        private Button CancelConfigShareActionButton => GetRequiredControl<Button>("CancelConfigShareSheetButton");
        private TextBlock AvailableConfigurationsText => GetRequiredControl<TextBlock>("AvailableConfigurationsTextBlock");
        private StackPanel GeneralConfigsItemsHost => GetRequiredControl<StackPanel>("GeneralConfigsListPanel");
        private TextBlock NoGeneralConfigsText => GetRequiredControl<TextBlock>("NoGeneralConfigsTextBlock");
        private TextBlock SubscriptionGroupsTitleText => GetRequiredControl<TextBlock>("SubscriptionGroupsTitleTextBlock");
        private ComboBox SubscriptionGroupSelector => GetRequiredControl<ComboBox>("SubscriptionGroupComboBox");
        private StackPanel SubscriptionConfigsItemsHost => GetRequiredControl<StackPanel>("SubscriptionConfigsListPanel");
        private TextBlock NoSubscriptionConfigsText => GetRequiredControl<TextBlock>("NoSubscriptionConfigsTextBlock");
        private TextBlock AddConfigTitleText => GetRequiredControl<TextBlock>("AddConfigTitleTextBlock");
        private TextBlock AddConfigDescriptionText => GetRequiredControl<TextBlock>("AddConfigDescriptionTextBlock");
        private Button ConfigImportFileModeActionButton => GetRequiredControl<Button>("ConfigImportFileModeButton");
        private Button ConfigImportLinkModeActionButton => GetRequiredControl<Button>("ConfigImportLinkModeButton");
        private Border ConfigFileImportContainer => GetRequiredControl<Border>("ConfigFileImportPanel");
        private Border ConfigLinkImportContainer => GetRequiredControl<Border>("ConfigLinkImportPanel");
        private TextBlock ConfigFileImportTitleText => GetRequiredControl<TextBlock>("ConfigFileImportTitleTextBlock");
        private Button ChooseConfigFileActionButton => GetRequiredControl<Button>("ChooseConfigFileButton");
        private TextBlock SelectedConfigFileText => GetRequiredControl<TextBlock>("SelectedConfigFileTextBlock");
        private TextBlock ImportConfigTitleText => GetRequiredControl<TextBlock>("ImportConfigTitleTextBlock");
        private Button PasteConfigLinkActionButton => GetRequiredControl<Button>("PasteConfigLinkButton");
        private Button ConfirmConfigImportActionButton => GetRequiredControl<Button>("ConfirmConfigImportButton");
        private Button CancelConfigImportActionButton => GetRequiredControl<Button>("CancelConfigImportButton");
        private TextBlock RuntimeText => GetRequiredControl<TextBlock>("RuntimeTextBlock");
        private Button RunActionButton => GetRequiredControl<Button>("RunButton");
        private Button StopActionButton => GetRequiredControl<Button>("StopButton");
        private Button AdvancedImportToggleActionButton => GetRequiredControl<Button>("AdvancedImportToggleButton");
        private Border AdvancedImportContainer => GetRequiredControl<Border>("AdvancedImportPanel");
        private TextBlock AdvancedImportTitleText => GetRequiredControl<TextBlock>("AdvancedImportTitleTextBlock");
        private TextBlock AdvancedImportDescriptionText => GetRequiredControl<TextBlock>("AdvancedImportDescriptionTextBlock");
        private Button SaveRawConfigActionButton => GetRequiredControl<Button>("SaveRawConfigButton");
        private TextBlock AddSubscriptionTitleText => GetRequiredControl<TextBlock>("AddSubscriptionTitleTextBlock");
        private TextBlock AddSubscriptionDescriptionText => GetRequiredControl<TextBlock>("AddSubscriptionDescriptionTextBlock");
        private Button CheckSubscriptionActionButton => GetRequiredControl<Button>("CheckSubscriptionButton");
        private Button RefreshSubscriptionActionButton => GetRequiredControl<Button>("RefreshSubscriptionButton");
        private Button ShareSubscriptionActionButton => GetRequiredControl<Button>("ShareSubscriptionButton");
        private Button SubscriptionAppRulesActionButton => GetRequiredControl<Button>("SubscriptionAppRulesButton");
        private Button DeleteSubscriptionActionButton => GetRequiredControl<Button>("DeleteSubscriptionButton");
        private Button CancelSubscriptionActionButton => GetRequiredControl<Button>("CancelSubscriptionButton");
        private Button SaveSubscriptionActionButton => GetRequiredControl<Button>("SaveSubscriptionButton");
        private Button PasteSubscriptionLinkActionButton => GetRequiredControl<Button>("PasteSubscriptionLinkButton");
        private Border SettingsStatusPanelContainer => GetRequiredControl<Border>("SettingsStatusPanel");
        private TextBlock SettingsStatusText => GetRequiredControl<TextBlock>("SettingsStatusTextBlock");
        private TextBlock SettingsTitleText => GetRequiredControl<TextBlock>("SettingsTitleTextBlock");
        private TextBlock SettingsDescriptionText => GetRequiredControl<TextBlock>("SettingsDescriptionTextBlock");
        private TextBlock BasicSettingsTitleText => GetRequiredControl<TextBlock>("BasicSettingsTitleTextBlock");
        private TextBlock ConnectionModeTitleText => GetRequiredControl<TextBlock>("ConnectionModeTitleTextBlock");
        private TextBlock ProxyModeBadgeText => GetRequiredControl<TextBlock>("ProxyModeBadgeTextBlock");
        private TextBlock VpnComingSoonBadgeText => GetRequiredControl<TextBlock>("VpnComingSoonBadgeTextBlock");
        private TextBlock ProtocolTitleText => GetRequiredControl<TextBlock>("ProtocolTitleTextBlock");
        private TextBlock NetworkTitleText => GetRequiredControl<TextBlock>("NetworkTitleTextBlock");
        private TextBlock ProxyPortTitleText => GetRequiredControl<TextBlock>("ProxyPortTitleTextBlock");
        private TextBlock DnsTitleText => GetRequiredControl<TextBlock>("DnsTitleTextBlock");
        private TextBlock AppRulesTitleText => GetRequiredControl<TextBlock>("AppRulesTitleTextBlock");
        private TextBlock AppRulesDescriptionText => GetRequiredControl<TextBlock>("AppRulesDescriptionTextBlock");
        private TextBlock AppRulesSummaryText => GetRequiredControl<TextBlock>("AppRulesSummaryTextBlock");
        private TextBlock AppRulesConfigHintText => GetRequiredControl<TextBlock>("AppRulesConfigHintTextBlock");
        private TextBlock OpenAppRulesEditorButtonText => GetRequiredControl<TextBlock>("OpenAppRulesEditorButtonTextBlock");
        private TextBlock NoDiscoveredAppsText => GetRequiredControl<TextBlock>("NoDiscoveredAppsTextBlock");
        private TextBlock TunTitleText => GetRequiredControl<TextBlock>("TunTitleTextBlock");
        private TextBlock TunDescriptionText => GetRequiredControl<TextBlock>("TunDescriptionTextBlock");
        private TextBlock LogsAndDiagnosticsTitleText => GetRequiredControl<TextBlock>("LogsAndDiagnosticsTitleTextBlock");
        private TextBlock LogsDescriptionText => GetRequiredControl<TextBlock>("LogsDescriptionTextBlock");
        private TextBlock LogsStatusText => GetRequiredControl<TextBlock>("LogsStatusTextBlock");
        private Button ShareLogActionButton => GetRequiredControl<Button>("ShareLogButton");
        private TextBlock ShareLogButtonText => GetRequiredControl<TextBlock>("ShareLogButtonTextBlock");
        private Button SaveLogActionButton => GetRequiredControl<Button>("SaveLogButton");
        private TextBlock SaveLogButtonText => GetRequiredControl<TextBlock>("SaveLogButtonTextBlock");
        private Button ClearLogActionButton => GetRequiredControl<Button>("ClearLogButton");
        private TextBlock ClearLogButtonText => GetRequiredControl<TextBlock>("ClearLogButtonTextBlock");
        private TextBlock UpdatesSectionTitleText => GetRequiredControl<TextBlock>("UpdatesSectionTitleTextBlock");
        private TextBlock UpdatesCurrentVersionText => GetRequiredControl<TextBlock>("UpdatesCurrentVersionTextBlock");
        private TextBlock UpdatesStatusText => GetRequiredControl<TextBlock>("UpdatesStatusTextBlock");
        private global::Avalonia.Controls.ProgressBar UpdatesProgressIndicator => GetRequiredControl<global::Avalonia.Controls.ProgressBar>("UpdatesProgressBar");
        private Button CheckForUpdateActionButton => GetRequiredControl<Button>("CheckForUpdateButton");
        private TextBlock CheckForUpdateActionButtonText => GetRequiredControl<TextBlock>("CheckForUpdateButtonTextBlock");
        private Button InstallUpdateActionButton => GetRequiredControl<Button>("InstallUpdateButton");
        private TextBlock InstallUpdateActionButtonText => GetRequiredControl<TextBlock>("InstallUpdateButtonTextBlock");
        private Button OpenReleasePageActionButton => GetRequiredControl<Button>("OpenReleasePageButton");
        private TextBlock OpenReleasePageActionButtonText => GetRequiredControl<TextBlock>("OpenReleasePageButtonTextBlock");
        private ComboBox ProtocolSelector => GetRequiredControl<ComboBox>("ProtocolComboBox");
        private TextBox ProxyPortInput => GetRequiredControl<TextBox>("ProxyPortTextBox");
        private TextBox DnsInput => GetRequiredControl<TextBox>("DnsTextBox");
        private CheckBox UdpEnabledToggle => GetRequiredControl<CheckBox>("UdpEnabledCheckBox");
        private CheckBox BlockQuicToggle => GetRequiredControl<CheckBox>("BlockQuicCheckBox");
        private Button AutoBestToggle => GetRequiredControl<Button>("AutoBestButton");
        private CheckBox AnalyticsToggle => GetRequiredControl<CheckBox>("AnalyticsCheckBox");
        private CheckBox AppRulesEnabledToggle => GetRequiredControl<CheckBox>("AppRulesEnabledCheckBox");
        private StackPanel AppRulesItemsHost => GetRequiredControl<StackPanel>("AppRulesItemsPanel");
        private Button RefreshInstalledAppsActionButton => GetRequiredControl<Button>("RefreshInstalledAppsButton");
        private Border AppRulesEditorOverlay => GetRequiredControl<Border>("AppRulesEditorOverlayBorder");
        private TextBlock AppRulesEditorTitleText => GetRequiredControl<TextBlock>("AppRulesEditorTitleTextBlock");
        private TextBlock AppRulesEditorDescriptionText => GetRequiredControl<TextBlock>("AppRulesEditorDescriptionTextBlock");
        private TextBlock AppRulesEditorCurrentConfigLabelText => GetRequiredControl<TextBlock>("AppRulesEditorCurrentConfigLabelTextBlock");
        private TextBlock AppRulesEditorCurrentConfigText => GetRequiredControl<TextBlock>("AppRulesEditorCurrentConfigTextBlock");
        private TextBlock AppRulesEditorTemplateTitleText => GetRequiredControl<TextBlock>("AppRulesEditorTemplateTitleTextBlock");
        private TextBlock AppRulesEditorTemplateNameLabelText => GetRequiredControl<TextBlock>("AppRulesEditorTemplateNameLabelTextBlock");
        private TextBlock AppRulesEditorModeTitleText => GetRequiredControl<TextBlock>("AppRulesEditorModeTitleTextBlock");
        private TextBlock AppRulesEditorModeDescriptionText => GetRequiredControl<TextBlock>("AppRulesEditorModeDescriptionTextBlock");
        private TextBlock AppRulesEditorSelectedCountText => GetRequiredControl<TextBlock>("AppRulesEditorSelectedCountTextBlock");
        private Button OpenAppPickerActionButton => GetRequiredControl<Button>("OpenAppPickerButton");
        private TextBlock OpenAppPickerButtonText => GetRequiredControl<TextBlock>("OpenAppPickerButtonTextBlock");
        private ComboBox AppRulesTemplateSelector => GetRequiredControl<ComboBox>("AppRulesTemplateComboBox");
        private Button NewAppRulesTemplateActionButton => GetRequiredControl<Button>("NewAppRulesTemplateButton");
        private Button DeleteAppRulesTemplateActionButton => GetRequiredControl<Button>("DeleteAppRulesTemplateButton");
        private TextBox AppRulesTemplateNameInput => GetRequiredControl<TextBox>("AppRulesTemplateNameTextBox");
        private RadioButton AppRulesModeAllAppsOption => GetRequiredControl<RadioButton>("AppRulesModeAllAppsRadioButton");
        private RadioButton AppRulesModeBypassOption => GetRequiredControl<RadioButton>("AppRulesModeBypassRadioButton");
        private RadioButton AppRulesModeOnlySelectedOption => GetRequiredControl<RadioButton>("AppRulesModeOnlySelectedRadioButton");
        private Button CancelAppRulesEditorActionButton => GetRequiredControl<Button>("CancelAppRulesEditorButton");
        private Button SaveAppRulesEditorActionButton => GetRequiredControl<Button>("SaveAppRulesEditorButton");
        private Border AppPickerOverlay => GetRequiredControl<Border>("AppPickerOverlayBorder");
        private TextBlock AppPickerTitleText => GetRequiredControl<TextBlock>("AppPickerTitleTextBlock");
        private TextBox AppPickerSearchInput => GetRequiredControl<TextBox>("AppPickerSearchTextBox");
        private StackPanel AppPickerItemsHost => GetRequiredControl<StackPanel>("AppPickerItemsPanel");
        private TextBlock AppPickerLoadingText => GetRequiredControl<TextBlock>("AppPickerLoadingTextBlock");
        private TextBlock AppPickerNoAppsText => GetRequiredControl<TextBlock>("AppPickerNoAppsTextBlock");
        private TextBlock AppPickerDoneButtonText => GetRequiredControl<TextBlock>("AppPickerDoneButtonTextBlock");
        private TextBox ConfigLinkInput => GetRequiredControl<TextBox>("ConfigLinkTextBox");
        private TextBox SubscriptionRemarkInput => GetRequiredControl<TextBox>("SubscriptionRemarkTextBox");
        private TextBox SubscriptionLinkInput => GetRequiredControl<TextBox>("SubscriptionLinkTextBox");
        private TextBox ConfigRemarkInput => GetRequiredControl<TextBox>("ConfigRemarkTextBox");
        private TextBox RawConfigInput => GetRequiredControl<TextBox>("RawConfigTextBox");
        private Button SaveSettingsActionButton => GetRequiredControl<Button>("SaveSettingsButton");

        private CheckBox TorEnabledToggle => GetRequiredControl<CheckBox>("TorEnabledCheckBox");
        private ComboBox TorModeSelector => GetRequiredControl<ComboBox>("TorModeComboBox");
        private ComboBox BridgeTypeSelector => GetRequiredControl<ComboBox>("BridgeTypeComboBox");
        private ComboBox BridgeSetsSelector => GetRequiredControl<ComboBox>("BridgeSetsComboBox");
        private ComboBox ExitCountrySelector => GetRequiredControl<ComboBox>("ExitCountryComboBox");
        private TextBox TorSocksPortInput => GetRequiredControl<TextBox>("TorSocksPortTextBox");
        private TextBox BridgesInput => GetRequiredControl<TextBox>("BridgesTextBox");
        private Button UseDefaultBridgesActionButton => GetRequiredControl<Button>("UseDefaultBridgesButton");
        private Button FetchMoatActionButton => GetRequiredControl<Button>("FetchMoatButton");
        private Button CheckBridgeActionButton => GetRequiredControl<Button>("CheckBridgeButton");
        private StackPanel CaptchaHost => GetRequiredControl<StackPanel>("CaptchaPanel");
        private global::Avalonia.Controls.Image CaptchaImageControl => GetRequiredControl<global::Avalonia.Controls.Image>("CaptchaImage");
        private TextBox CaptchaInput => GetRequiredControl<TextBox>("CaptchaTextBox");
        private Button SubmitCaptchaActionButton => GetRequiredControl<Button>("SubmitCaptchaButton");
        private TextBox TorStatusText => GetRequiredControl<TextBox>("TorStatusTextBlock");
        /// <summary>
        /// Tor status is updated from Moat/captcha network continuations, which run off the UI
        /// thread; Avalonia throws there (and the process can die). Always marshal.
        /// </summary>
        private void SetTorStatus(string text)
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(() => SetTorStatus(text));
                return;
            }

            try
            {
                TorStatusText.Text = text;
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.SetTorStatus", ex);
            }
        }

        private static readonly Dictionary<TorMode, string> TorModeOptions = new()
        {
            { TorMode.ONLY_TOR, "Tor only" },
            { TorMode.XRAY_OVER_TOR, "Xray over Tor" }
        };

        private static readonly Dictionary<BridgeType, string> BridgeTypeOptions = new()
        {
            { BridgeType.NONE, "None (direct)" },
            { BridgeType.OBFS4, "obfs4" },
            { BridgeType.SNOWFLAKE, "Snowflake" },
            { BridgeType.MEEK_AZURE, "meek-azure" },
            { BridgeType.WEBTUNNEL, "WebTunnel" }
        };

        private static readonly Dictionary<string, string> ExitCountryOptions = new()
        {
            { "", "Any exit" },
            { "de", "Germany (DE)" },
            { "nl", "Netherlands (NL)" },
            { "fr", "France (FR)" },
            { "us", "United States (US)" },
            { "gb", "United Kingdom (GB)" },
            { "se", "Sweden (SE)" },
            { "ch", "Switzerland (CH)" },
            { "fi", "Finland (FI)" },
            { "ro", "Romania (RO)" },
            { "pl", "Poland (PL)" },
            { "jp", "Japan (JP)" },
            { "ca", "Canada (CA)" },
            { "kr", "Korea (KR)" }
        };

        private readonly TorManager torManager = new TorManager();
        private MoatChallenge? activeMoatChallenge;

        private void InitializeComponent()
        {
            AvaloniaXamlLoader.Load(this);
        }

        private T GetRequiredControl<T>(string name) where T : Control
        {
            return this.FindControl<T>(name)
                ?? throw new InvalidOperationException($"Required control '{name}' was not found.");
        }

        private object? GetViewResource(string key)
        {
            if (Resources.TryGetValue(key, out object? resource))
                return resource;

            if (Avalonia.Application.Current?.TryFindResource(key, out object? appResource) == true)
                return appResource;

            return null;
        }

        private IBrush GetBrushResource(string key, IBrush fallback)
        {
            return GetViewResource(key) as IBrush ?? fallback;
        }

        private ControlTheme? GetControlThemeResource(string key)
        {
            return GetViewResource(key) as ControlTheme;
        }

        private void InitializeControls()
        {
            ShowSection(NavigationSection.Home);
            SetRunningState(false);
            SetServersViewMode(ServersViewMode.Browse);
            SetConfigImportMode(ConfigImportMode.Link);
            SetConfigShareVisible(false);
            UpdateNotificationIndicator.IsVisible = false;
        }

        private void ApplyLocalizedText()
        {
            localizationHandler.TryApplyCurrentLanguage();
            localizationHandler.MergeInto(this);

            ManageServerConfigurationText.Text = Localize("Lang.Window.Main.ManageServerConfiguration");
            CurrentConfigAppRulesButtonText.Text = Localize("Lang.AppRules.Manage");

            RunActionButton.Content = Localize("Lang.Run");
            StopActionButton.Content = Localize("Lang.Stop");

            ServersTitleText.Text = Localize("Lang.Android.Server.HeaderTitle");
            ServersDescriptionText.Text = Localize("Lang.Window.Main.ManageServerConfiguration");
            ConfigurationsTabNavButton.Content = Localize("Lang.Window.Server.Tab.Configuration");
            SubscriptionsTabNavButton.Content = Localize("Lang.Window.Server.Tab.Subscription");
            AvailableConfigurationsText.Text = Localize("Lang.Android.Server.AvailableConfigurations");
            NoGeneralConfigsText.Text = Localize("Lang.Message.NoServerConfiguration");
            SubscriptionGroupsTitleText.Text = Localize("Lang.Android.Server.SubscriptionGroups");
            NoSubscriptionConfigsText.Text = Localize("Lang.Android.Server.NoSubscriptions");
            AddConfigTitleText.Text = Localize("Lang.Android.Server.AddConfigTitle");
            AddConfigDescriptionText.Text = Localize("Lang.Android.Server.AddConfigDescription");
            ConfigImportFileModeActionButton.Content = Localize("Lang.Window.Server.Import.File");
            ConfigImportLinkModeActionButton.Content = Localize("Lang.Window.Server.Import.Link");
            ConfigFileImportTitleText.Text = Localize("Lang.Window.Server.Import.File");
            ChooseConfigFileActionButton.Content = Localize("Lang.Button.ChooseFile");
            SelectedConfigFileText.Text = Localize("Lang.Message.NoFileChoosen");
            ImportConfigTitleText.Text = Localize("Lang.Window.Server.Import.Link");
            PasteConfigLinkActionButton.Content = Localize("Lang.Button.Paste");
            ConfigLinkInput.Watermark = Localize("Lang.Window.Server.AddConfig.Placeholder");
            ConfirmConfigImportActionButton.Content = Localize("Lang.Button.Import");
            CancelConfigImportActionButton.Content = Localize("Lang.Button.Cancel");
            AdvancedImportTitleText.Text = Localize("Lang.Android.Server.AdvancedImport");
            AdvancedImportDescriptionText.Text = Localize("Lang.Android.Server.AdvancedImportDescription");
            ConfigRemarkInput.Watermark = Localize("Lang.Android.Server.ConfigName");
            SaveRawConfigActionButton.Content = Localize("Lang.Android.Server.SaveRawConfig");
            AddSubscriptionTitleText.Text = Localize("Lang.Android.Server.AddOrReplaceSubscription");
            AddSubscriptionDescriptionText.Text = Localize("Lang.Android.Server.AddOrReplaceSubscriptionDescription");
            SubscriptionRemarkInput.Watermark = Localize("Lang.Window.Server.Import.Remarks");
            SubscriptionLinkInput.Watermark = Localize("Lang.Window.Server.AddSub.Placeholder");
            PasteSubscriptionLinkActionButton.Content = Localize("Lang.Button.Paste");
            CancelSubscriptionActionButton.Content = Localize("Lang.Button.Cancel");
            SaveSubscriptionActionButton.Content = Localize("Lang.Button.Import");
            ConfigShareTitleText.Text = Localize("Lang.Android.Share.Title");
            CopyConfigLinkActionButton.Content = Localize("Lang.Android.Share.Option.CopyLink");
            ExportConfigActionButton.Content = Localize("Lang.Android.Share.Option.ExportConfig");
            CancelConfigShareActionButton.Content = Localize("Lang.Button.Cancel");
            ConnectionInfoTitleText.Text = Localize("Lang.ConnectionInfo.Title");
            ConnectionInfoVerdictText.Text = Localize("Lang.ConnectionInfo.Idle");

            SettingsTitleText.Text = Localize("Lang.Window.Settings.Title");
            SettingsDescriptionText.Text = Localize("Lang.Android.Settings.Description");
            BasicSettingsTitleText.Text = Localize("Lang.Window.Settings.Basic");
            ConnectionModeTitleText.Text = Localize("Lang.Window.Settings.Mode");
            ProxyModeBadgeText.Text = Localize("Lang.Notify.Mode.TUN");
            VpnComingSoonBadgeText.Text = Localize("Lang.Android.Settings.VpnReady");
            ProtocolTitleText.Text = Localize("Lang.Window.Settings.Protocol");
            UdpEnabledToggle.Content = Localize("Lang.Window.Settings.UDP");
            AnalyticsToggle.Content = Localize("Lang.Window.Settings.SendAnalytics");
            NetworkTitleText.Text = Localize("Lang.Android.Settings.Network");
            ProxyPortTitleText.Text = Localize("Lang.Window.Settings.ProxyPort");
            DnsTitleText.Text = Localize("Lang.Window.Settings.Dns");
            AppRulesTitleText.Text = Localize("Lang.AppRules.Title");
            AppRulesDescriptionText.Text = Localize("Lang.AppRules.Description.Android");
            OpenAppRulesEditorButtonText.Text = Localize("Lang.AppRules.Manage");
            AppRulesConfigHintText.Text = Localize("Lang.AppRules.NoConfigSelected");
            NoDiscoveredAppsText.Text = Localize("Lang.AppRules.NoAppsFound");
            AppRulesEditorTitleText.Text = Localize("Lang.AppRules.Title");
            AppRulesEditorDescriptionText.Text = Localize("Lang.AppRules.ManagerDescription");
            AppRulesEditorCurrentConfigLabelText.Text = Localize("Lang.AppRules.CurrentConfig");
            AppRulesEditorTemplateTitleText.Text = Localize("Lang.AppRules.Template.Title");
            NewAppRulesTemplateActionButton.Content = Localize("Lang.AppRules.Template.New");
            DeleteAppRulesTemplateActionButton.Content = Localize("Lang.AppRules.Template.Delete");
            AppRulesEditorTemplateNameLabelText.Text = Localize("Lang.AppRules.Template.Name");
            AppRulesEditorModeTitleText.Text = Localize("Lang.AppRules.Mode.Title");
            AppRulesEditorModeDescriptionText.Text = Localize("Lang.AppRules.Mode.Description");
            AppRulesModeAllAppsOption.Content = Localize("Lang.AppRules.Mode.AllApps");
            AppRulesModeBypassOption.Content = Localize("Lang.AppRules.Mode.Bypass");
            AppRulesModeOnlySelectedOption.Content = Localize("Lang.AppRules.Mode.OnlySelected");
            OpenAppPickerButtonText.Text = Localize("Lang.AppRules.SelectApps");
            CancelAppRulesEditorActionButton.Content = Localize("Lang.Button.Cancel");
            SaveAppRulesEditorActionButton.Content = Localize("Lang.AppRules.Save");
            AppPickerTitleText.Text = Localize("Lang.AppRules.SelectApps");
            AppPickerSearchInput.Watermark = Localize("Lang.AppRules.Search");
            AppPickerLoadingText.Text = Localize("Lang.AppRules.Loading");
            AppPickerNoAppsText.Text = Localize("Lang.AppRules.NoAppsFound");
            AppPickerDoneButtonText.Text = Localize("Lang.AppRules.Done");
            TunTitleText.Text = Localize("Lang.Window.Settings.TUN");
            TunDescriptionText.Text = Localize("Lang.Android.Settings.TunDescription");
            GetRequiredControl<TextBlock>("TorTitleTextBlock").Text = Localize("Lang.Window.Settings.Tor");
            TorEnabledToggle.Content = Localize("Lang.Tor.Enable");
            GetRequiredControl<TextBlock>("TorHowToTextBlock").Text = Localize("Lang.Tor.HowTo.Card");
            GetRequiredControl<TextBlock>("TorModeTitleTextBlock").Text = Localize("Lang.Tor.Mode");
            GetRequiredControl<TextBlock>("BridgeTypeTitleTextBlock").Text = Localize("Lang.Tor.BridgeType");
            GetRequiredControl<TextBlock>("ExitCountryTitleTextBlock").Text = Localize("Lang.Tor.ExitCountry");
            GetRequiredControl<TextBlock>("TorSocksPortTitleTextBlock").Text = Localize("Lang.Tor.SocksPort");
            GetRequiredControl<TextBlock>("BridgeSetsTitleTextBlock").Text = Localize("Lang.Tor.Sets");
            GetRequiredControl<TextBlock>("NewBridgeSetButtonTextBlock").Text = Localize("Lang.Tor.Set.New");
            GetRequiredControl<TextBlock>("DeleteBridgeSetButtonTextBlock").Text = Localize("Lang.Tor.Set.Delete");
            GetRequiredControl<TextBlock>("BridgesTitleTextBlock").Text = Localize("Lang.Tor.Bridges");
            GetRequiredControl<TextBlock>("UseDefaultBridgesButtonTextBlock").Text = Localize("Lang.Tor.UseDefault");
            GetRequiredControl<TextBlock>("FetchMoatButtonTextBlock").Text = Localize("Lang.Tor.FetchMoat");
            GetRequiredControl<TextBlock>("CheckBridgeButtonTextBlock").Text = Localize("Lang.Tor.Check");
            ToolTip.SetTip(UseDefaultBridgesActionButton, Localize("Lang.Tor.UseDefault"));
            ToolTip.SetTip(FetchMoatActionButton, Localize("Lang.Tor.FetchMoat"));
            ToolTip.SetTip(CheckBridgeActionButton, Localize("Lang.Tor.Check"));
            GetRequiredControl<TextBlock>("QuickConnectTitleTextBlock").Text = Localize("Lang.Tor.QuickConnect");
            GetRequiredControl<TextBlock>("AskTorButtonTextBlock").Text = Localize("Lang.Tor.AskTor");
            GetRequiredControl<TextBlock>("SnowflakeButtonTextBlock").Text = Localize("Lang.Tor.Method.Snowflake");
            GetRequiredControl<TextBlock>("SnowflakeAmpButtonTextBlock").Text = Localize("Lang.Tor.Method.SnowflakeAmp");
            GetRequiredControl<TextBlock>("MeekAzureButtonTextBlock").Text = Localize("Lang.Tor.Method.Meek");
            GetRequiredControl<TextBlock>("GetBridgesTitleTextBlock").Text = Localize("Lang.Tor.GetBridges");
            GetRequiredControl<TextBlock>("BridgesEmailButtonTextBlock").Text = Localize("Lang.Tor.GetBridges.Email");
            GetRequiredControl<TextBlock>("BridgesTelegramButtonTextBlock").Text = Localize("Lang.Tor.GetBridges.Telegram");
            GetRequiredControl<TextBlock>("CaptchaHintTextBlock").Text = Localize("Lang.Tor.Captcha.Hint");
            GetRequiredControl<TextBlock>("SubmitCaptchaButtonTextBlock").Text = Localize("Lang.Tor.Captcha.Submit");
            LogsAndDiagnosticsTitleText.Text = Localize("Lang.Android.Settings.LogsAndDiagnostics");
            LogsDescriptionText.Text = Localize("Lang.Android.Logs.Description");
            ShareLogButtonText.Text = Localize("Lang.Android.Logs.Share");
            SaveLogButtonText.Text = Localize("Lang.Android.Logs.Save");
            ClearLogButtonText.Text = Localize("Lang.Android.Logs.Clear");
            RefreshLogsStatus();
            UpdatesSectionTitleText.Text = Localize("Lang.Android.Updates.Title");
            CheckForUpdateActionButtonText.Text = Localize("Lang.Android.Updates.Check");
            InstallUpdateActionButtonText.Text = Localize("Lang.Android.Updates.Install");
            OpenReleasePageActionButtonText.Text = Localize("Lang.Android.Updates.OpenRelease");
            RefreshUpdatesStatus();
            SaveSettingsActionButton.Content = Localize("Lang.Window.Settings.Confirm");

            SetAdvancedImportVisible(isShowingAdvancedImport);
            SetConfigImportMode(currentConfigImportMode);
            UpdateSubscriptionEmptyState();
            RefreshAppRulesSummary();

            ApplyGoidaLocalizedText();
            ApplyOpenFluxLocalizedText();
        }

        private string Localize(string key)
        {
            return localizationHandler.GetTerm(key);
        }

        private string LocalizeFormat(string key, params object?[] args)
        {
            try
            {
                return string.Format(Localize(key), args);
            }
            catch (FormatException)
            {
                return Localize(key);
            }
        }

        private AndroidConnectionNotificationText CreateConnectionNotificationText()
        {
            return new AndroidConnectionNotificationText
            {
                AppName = "Invisible Gorilla XRay",
                ChannelName = Localize("Lang.Android.Notification.ChannelName"),
                ChannelDescription = Localize("Lang.Android.Notification.ChannelDescription"),
                StateStarting = Localize("Lang.Status.WaitForRun"),
                StateRunning = Localize("Lang.Status.Running"),
                StateStopping = Localize("Lang.Android.Notification.State.Stopping"),
                StateStopped = Localize("Lang.Status.Stopped"),
                ConfigLabel = Localize("Lang.Android.Notification.Config"),
                EndpointLabel = Localize("Lang.Android.Notification.Endpoint"),
                ListenerLabel = Localize("Lang.Android.Runtime.ProxyListener"),
                ProtocolLabel = Localize("Lang.Window.Settings.Protocol"),
                TrafficLabel = Localize("Lang.Android.Notification.Traffic"),
                SpeedLabel = Localize("Lang.Android.Notification.Speed"),
                UptimeLabel = Localize("Lang.Android.Notification.Uptime"),
                UnknownEndpoint = Localize("Lang.Android.Notification.UnknownEndpoint")
            };
        }

        private AndroidConnectionNotificationSession BuildConnectionNotificationSession(
            string configContent,
            AndroidConnectionNotificationText notificationText)
        {
            Config? currentConfig = configHandler.GetCurrentConfig();

            string endpoint = notificationText.UnknownEndpoint;
            if (TryExtractOutboundEndpoint(configContent, out string host, out int port))
            {
                endpoint = port > 0 ? $"{host}:{port}" : host;
            }
            else
            {
                string? fallbackHost = JsonUtility.Find("address", "outbounds", configContent)
                    ?? JsonUtility.Find("server", "outbounds", configContent)
                    ?? JsonUtility.Find("host", "outbounds", configContent);
                string? fallbackPort = JsonUtility.Find("port", "outbounds", configContent)
                    ?? JsonUtility.Find("server_port", "outbounds", configContent);

                if (!string.IsNullOrWhiteSpace(fallbackHost))
                {
                    endpoint = int.TryParse(fallbackPort, out int parsedFallbackPort) && parsedFallbackPort > 0
                        ? $"{fallbackHost}:{parsedFallbackPort}"
                        : fallbackHost;
                }
            }

            return new AndroidConnectionNotificationSession
            {
                ConfigName = currentConfig?.Name ?? Localize("Lang.Message.NoServerConfiguration"),
                Endpoint = endpoint,
                Listener = $"127.0.0.1:{settingsHandler.UserSettings.GetProxyPort()}",
                Protocol = settingsHandler.UserSettings.GetProtocol().ToString(),
                Text = notificationText
            };
        }

        private void EnsureServersSectionInitialized(bool forceRefresh = false)
        {
            try
            {
                if (!isServersSectionInitialized)
                {
                    Config? currentConfig = configHandler.GetCurrentConfig();
                    ShowServerTab(currentConfig?.Group == GroupType.SUBSCRIPTION
                        ? ServerTab.Subscriptions
                        : ServerTab.Configurations);
                    SetServersViewMode(ServersViewMode.Browse);
                    SetAdvancedImportVisible(false);
                    SetConfigImportMode(ConfigImportMode.Link);
                    isServersSectionInitialized = true;
                    forceRefresh = true;
                }

                if (!forceRefresh)
                    return;

                RefreshConfigs();
                RefreshSubscriptions();
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.Servers.Init", ex);
                SetStatus(ex.Message);
            }
        }

        private void ScheduleServersSectionRefresh(bool forceRefresh = false)
        {
            if (isServersSectionRefreshing)
                return;

            isServersSectionRefreshing = true;
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    EnsureServersSectionInitialized(forceRefresh);
                }
                catch (Exception ex)
                {
                    DiagnosticLog.WriteException("MainView.Servers.Open", ex);
                    SetStatus(ex.Message);
                }
                finally
                {
                    isServersSectionRefreshing = false;
                }
            }, DispatcherPriority.Background);
        }

        private void EnsureSettingsSectionInitialized()
        {
            EnsureSettingsControlsCreated();
            LoadSettingsIntoControls();
            RepairCurrentConfigIfEmpty();
            UpdateRuntimeSummary();
        }

        /// <summary>
        /// A subscription refresh can leave the selected node as an empty file (the app then
        /// reports "invalid configuration" before the user even presses RUN). Fall back to any
        /// usable node of the same group at startup.
        /// </summary>
        private bool isRepairingCurrentConfig;

        private void RepairCurrentConfigIfEmpty(bool force = false)
        {
            if (isRepairingCurrentConfig)
                return;

            isRepairingCurrentConfig = true;
            try
            {
                string current = settingsHandler.UserSettings.GetCurrentConfigPath();
                if (string.IsNullOrWhiteSpace(current)
                    || GoidaProfilePaths.IsMarker(current)
                    || OpenFluxProfilePaths.IsMarker(current)
                    || TorProfilePaths.IsMarker(current)
                    || HasConfigPayload(current))
                    return;

                string directory = System.IO.Path.GetDirectoryName(current);
                if (string.IsNullOrWhiteSpace(directory) || !System.IO.Directory.Exists(directory))
                    return;

                string replacementPath = System.IO.Directory
                    .GetFiles(directory, "*.json")
                    .Where(path => HasConfigPayload(path) && !IsConfigUnusable(path))
                    .OrderBy(path => path.Length)
                    .FirstOrDefault();

                if (string.IsNullOrWhiteSpace(replacementPath))
                {
                    // Nothing usable next to the broken file: drop it so the app stops
                    // offering an empty node, then fall back to any other usable config.
                    try { System.IO.File.Delete(current); } catch { }

                    string rootConfigs = System.IO.Path.GetFullPath(Values.Directory.CONFIGS);
                    if (System.IO.Directory.Exists(rootConfigs))
                    {
                        replacementPath = System.IO.Directory
                            .GetFiles(rootConfigs, "*.json")
                            .Where(path => HasConfigPayload(path) && !IsConfigUnusable(path))
                            .OrderBy(path => path.Length)
                            .FirstOrDefault();
                    }

                    if (string.IsNullOrWhiteSpace(replacementPath))
                        return;

                    settingsHandler.UpdateCurrentConfigPath(replacementPath);
                    DiagnosticLog.Write(
                        "MainView",
                        $"Subscription has no usable nodes; switched to {System.IO.Path.GetFileNameWithoutExtension(replacementPath)}");
                    return;
                }

                settingsHandler.UpdateCurrentConfigPath(replacementPath);
                DiagnosticLog.Write(
                    "MainView",
                    $"Repaired empty current config -> {System.IO.Path.GetFileNameWithoutExtension(replacementPath)}");
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.RepairCurrentConfigIfEmpty", ex);
            }
            finally
            {
                isRepairingCurrentConfig = false;
            }
        }

        // One-time control wiring (ItemsSource) without touching the user-entered values,
        // so it is safe to call right before reading the UI on save.
        private void EnsureSettingsControlsCreated()
        {
            if (isSettingsSectionInitialized)
                return;

            ProtocolSelector.ItemsSource = Enum.GetNames(typeof(Protocol));
            TorModeSelector.ItemsSource = TorModeOptions.Values.ToList();
            BridgeTypeSelector.ItemsSource = BridgeTypeOptions.Values.ToList();
            ExitCountrySelector.ItemsSource = ExitCountryOptions.Values.ToList();
            UsePlainItemsPanel(ProtocolSelector);
            UsePlainItemsPanel(TorModeSelector);
            UsePlainItemsPanel(BridgeTypeSelector);
            UsePlainItemsPanel(ExitCountrySelector);
            if (!bridgeTypeHooked)
            {
                BridgeTypeSelector.SelectionChanged += OnBridgeTypeSelectionChanged;
                TorModeSelector.SelectionChanged += OnTorModeSelectionChanged;
                ExitCountrySelector.SelectionChanged += OnExitCountrySelectionChanged;
                bridgeTypeHooked = true;
            }
            isSettingsSectionInitialized = true;
        }

        private void LoadSettingsIntoControls()
        {
            UserSettings settings = settingsHandler.UserSettings;

            ProtocolSelector.SelectedItem = Protocol.SOCKS.ToString();
            ProtocolSelector.IsEnabled = false;
            ProxyPortInput.Text = settings.GetProxyPort().ToString();
            DnsInput.Text = settings.GetDns();
            UdpEnabledToggle.IsChecked = settings.GetUdpEnabled();
            BlockQuicToggle.IsChecked = settings.GetBlockQuic();
            ApplyAutoBestUi();
            AnalyticsToggle.IsChecked = settings.GetSendingAnalyticsEnabled();
            LoadTorSettingsIntoControls(settings);
            RefreshAppRulesSummary();
            isSettingsLoadedIntoControls = true;

            // UDP and QUIC affect the next session, so persist them the moment they change.
            // The Confirm button is easy to miss and RUN does not save pending edits.
            BlockQuicToggle.IsCheckedChanged += (_, __) =>
            {
                if (isSettingsLoadedIntoControls)
                    TrySaveSettings(showSuccessMessage: false);
            };
            UdpEnabledToggle.IsCheckedChanged += (_, __) =>
            {
                if (isSettingsLoadedIntoControls)
                    TrySaveSettings(showSuccessMessage: false);
            };

        }

        private bool isApplyingTorUi;
        private bool suppressBridgeTypeLoad;
        private bool bridgeTypeHooked;
        private string loadedSetId = "";
        private string loadedEditorText = "";
        private TorSettings bridgeSets;

        private void LoadTorSettingsIntoControls(UserSettings settings)
        {
            EnsureSettingsControlsCreated();
            TorSettings tor = settings.GetTorSettings();
            isApplyingTorUi = true;
            try
            {
                TorEnabledToggle.IsChecked = tor.GetEnabled();
                TorModeSelector.SelectedIndex = TorModeOptions.Keys.ToList().IndexOf(tor.GetMode());
                ExitCountrySelector.SelectedIndex = Math.Max(0, ExitCountryOptions.Keys.ToList().IndexOf(tor.GetExitCountry()));
                TorSocksPortInput.Text = tor.GetSocksPort().ToString();
                bridgeSets = tor.Clone();
                bridgeSets.EnsureSets();
                FillActiveSetEditor();
            }
            finally
            {
                isApplyingTorUi = false;
            }

            SetTorStatus(torManager.IsAvailable
                ? Localize("Lang.Tor.Status.Ready")
                : Localize("Lang.Tor.Status.Unavailable"));
        }

        /// <summary>
        /// The Tor card owns its method, the same way the OpenFlux card owns its document URL.
        /// Writes the editor into <see cref="UserSettings.Tor"/> and into a matching Tor profile.
        /// </summary>
        private void OnBridgesLostFocus(object? sender, RoutedEventArgs e)
        {
            PersistTorEditor();
        }

        private void PersistTorEditor()
        {
            if (isApplyingTorUi)
                return;

            try
            {
                EnsureSettingsControlsCreated();
                UserSettings current = settingsHandler.UserSettings;
                TorSettings edited = BuildTorSettingsFromUi(current);
                string path = current.GetCurrentConfigPath();
                bool onTorCard = TorProfilePaths.IsMarker(path) || current.FindTorProfileByPath(path) != null;
                if (onTorCard)
                    edited.Enabled = true;

                current.Tor = edited;
                TorProfile? profile = current.FindTorProfileByPath(path);
                if (profile != null)
                {
                    profile.Mode = edited.GetMode();
                    profile.BridgeType = edited.GetBridgeType();
                    profile.BridgeLines = edited.GetBridgeLines();
                    profile.SocksPort = edited.GetSocksPort();
                }

                settingsHandler.UpdateUserSettings(current);
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.PersistTorEditor", ex);
            }
        }

        private void ApplyTorEditorPanel()
        {
            // Called from the run worker too: controls belong to the UI thread.
            if (!Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(ApplyTorEditorPanel);
                return;
            }

            Border? panel = this.FindControl<Border>("TorEditorPanel");
            if (panel == null)
            {
                DiagnosticLog.Write("Tor", "Profile editor is not in the tree yet");
                return;
            }

            string path = settingsHandler.UserSettings.GetCurrentConfigPath();
            bool show = TorProfilePaths.IsMarker(path)
                || settingsHandler.UserSettings.FindTorProfileByPath(path) != null;
            panel.IsVisible = show;
            if (show)
                LoadTorSettingsIntoControls(settingsHandler.UserSettings);
        }

        private TorSettings BuildTorSettingsFromUi(UserSettings current)
        {
            TorSettings existing = current.GetTorSettings();
            EnsureBridgeSets(existing);

            // Never overwrite a saved bridge set with an empty editor: the panel is recreated
            // when the user opens another screen, and an empty text box used to wipe the saved
            // WebTunnel line on save.
            string setId = string.IsNullOrWhiteSpace(loadedSetId) ? bridgeSets.ActiveSetId : loadedSetId;
            string editorText = BridgesInput?.Text ?? string.Empty;

            // Only a real edit may reach the stored set: the panel is rebuilt on every screen
            // switch, and flushing an untouched editor erased the saved WebTunnel line.
            if (!string.Equals(editorText, loadedEditorText, StringComparison.Ordinal))
            {
                TorBridgeSet existingSet = bridgeSets.FindSet(setId);
                bool editorEmpty = string.IsNullOrWhiteSpace(editorText);
                bool setHasLines = existingSet != null && existingSet.GetBridgeLines().Count > 0;
                if (!(editorEmpty && setHasLines))
                    FlushEditorInto(setId);
            }
            return new TorSettings
            {
                Enabled = TorEnabledToggle.IsChecked == true,
                Mode = GetSelectedKey(TorModeOptions, TorModeSelector.SelectedIndex, existing.GetMode()),
                BridgeType = bridgeSets.GetBridgeType(),
                ExitCountry = GetSelectedKey(ExitCountryOptions, ExitCountrySelector.SelectedIndex, existing.GetExitCountry()),
                SocksPort = int.TryParse(TorSocksPortInput.Text, out int sp) && sp > 0 ? sp : existing.GetSocksPort(),
                ControlPort = existing.GetControlPort(),
                BridgeLines = bridgeSets.GetBridgeLines(),
                LastLatencyMs = existing.LastLatencyMs,
                ActiveSetId = bridgeSets.ActiveSetId,
                Sets = bridgeSets.GetSets().Select(set => set.Clone()).ToList()
            };
        }

        private void EnsureBridgeSets(TorSettings existing)
        {
            if (bridgeSets != null)
                return;

            bridgeSets = existing.Clone();
            bridgeSets.EnsureSets();
            loadedSetId = bridgeSets.ActiveSetId;
        }

        private void FlushEditorInto(string setId)
        {
            if (bridgeSets == null || string.IsNullOrWhiteSpace(setId) || BridgesInput == null)
                return;

            bridgeSets.ApplyToSet(
                setId,
                GetSelectedKey(BridgeTypeOptions, BridgeTypeSelector.SelectedIndex, bridgeSets.GetBridgeType()),
                SplitBridgeLines(BridgesInput.Text));
        }

        private void FillActiveSetEditor()
        {
            bool previousApply = isApplyingTorUi;
            bool previousType = suppressBridgeTypeLoad;
            isApplyingTorUi = true;
            suppressBridgeTypeLoad = true;
            try
            {
                bridgeSets.RepairSetTypes();
                List<TorBridgeSet> sets = bridgeSets.GetSets();
                TorBridgeSet active = bridgeSets.GetActiveSet();
                List<string> lines = active.GetBridgeLines();
                if (BridgesInput != null)
                    BridgesInput.Text = string.Join(Environment.NewLine, lines);

                int typeIndex = BridgeTypeOptions.Keys.ToList().IndexOf(active.BridgeType);
                if (typeIndex >= 0)
                    BridgeTypeSelector.SelectedIndex = typeIndex;

                BridgeSetsSelector.ItemsSource = sets.Select(DescribeSet).ToList();
                int index = sets.FindIndex(set => string.Equals(set.Id, bridgeSets.ActiveSetId, StringComparison.Ordinal));
                BridgeSetsSelector.SelectedIndex = index < 0 ? 0 : index;
                loadedSetId = bridgeSets.ActiveSetId;
                loadedEditorText = BridgesInput?.Text ?? string.Empty;
            }
            finally
            {
                suppressBridgeTypeLoad = previousType;
                isApplyingTorUi = previousApply;
            }
        }

        private void BindActiveSetToEditor()
        {
            isApplyingTorUi = true;
            suppressBridgeTypeLoad = true;
            try
            {
                FillActiveSetEditor();
            }
            finally
            {
                suppressBridgeTypeLoad = false;
                isApplyingTorUi = false;
            }
        }

        private string DescribeSet(TorBridgeSet set)
        {
            string typeName = BridgeTypeOptions.TryGetValue(set.BridgeType, out string name)
                ? name
                : set.BridgeType.ToString();
            List<string> lines = set.GetBridgeLines();
            string label = string.IsNullOrWhiteSpace(set.Name) ? BuildSetLabel(typeName, lines) : set.Name;

            int ordinal = bridgeSets.SetOrdinal(set);
            return ordinal > 0 ? label + " - " + ordinal : label;
        }

        // A saved list is named after its address, not after a line count.
        private static string BuildSetLabel(string typeName, List<string> lines)
        {
            foreach (string raw in lines)
            {
                if (string.IsNullOrWhiteSpace(raw))
                    continue;

                string line = raw.Trim();
                if (line.StartsWith("Bridge ", StringComparison.OrdinalIgnoreCase))
                    line = line.Substring("Bridge ".Length).TrimStart();

                string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2)
                    continue;

                string host = parts[1];
                int colon = host.IndexOf(':');
                if (colon > 0)
                    host = host.Substring(0, colon);

                if (host.Length > 0)
                    return typeName + " - " + host;
            }

            return typeName;
        }

        private void OnBridgeSetSelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (isApplyingTorUi || bridgeSets == null)
                return;

            List<TorBridgeSet> sets = bridgeSets.GetSets();
            int index = BridgeSetsSelector.SelectedIndex;
            if (index < 0 || index >= sets.Count)
                return;

            string id = sets[index].Id;
            if (string.Equals(id, loadedSetId, StringComparison.Ordinal))
                return;

            FlushEditorInto(loadedSetId);
            bridgeSets.SelectSet(id);
            BindActiveSetToEditor();
            PersistTorEditor();
        }

        private void OnNewBridgeSetClick(object? sender, RoutedEventArgs e)
        {
            EnsureBridgeSets(settingsHandler.UserSettings.GetTorSettings());
            FlushEditorInto(loadedSetId);
            bridgeSets.AddSet(
                GetSelectedKey(BridgeTypeOptions, BridgeTypeSelector.SelectedIndex, BridgeType.OBFS4),
                new List<string>());
            BindActiveSetToEditor();
            SetTorStatus(Localize("Lang.Tor.Status.SetAdded"));
            PersistTorEditor();
        }

        private void OnDeleteBridgeSetClick(object? sender, RoutedEventArgs e)
        {
            EnsureBridgeSets(settingsHandler.UserSettings.GetTorSettings());
            bridgeSets.RemoveActiveSet();
            BindActiveSetToEditor();
            PersistTorEditor();
        }

        private static TKey GetSelectedKey<TKey>(Dictionary<TKey, string> options, int index, TKey fallback) where TKey : notnull
        {
            if (index < 0 || index >= options.Count)
                return fallback;
            return options.Keys.ToList()[index];
        }

        private static List<string> SplitBridgeLines(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return new List<string>();

            return text
                .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Trim())
                .Where(line => line.Length > 0)
                .ToList();
        }

        private void OnUseDefaultBridgesClick(object? sender, RoutedEventArgs e)
        {
            BridgeType type = GetSelectedKey(BridgeTypeOptions, BridgeTypeSelector.SelectedIndex, BridgeType.OBFS4);
            if (type == BridgeType.NONE)
                type = BridgeType.OBFS4;

            List<string> defaults = DefaultBridges.ForType(type);
            ApplyBridgeSelection(type, defaults, LocalizeFormat("Lang.Tor.Status.LoadedDefaults", defaults.Count));
        }

        private void OnBridgeTypeSelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (isApplyingTorUi || suppressBridgeTypeLoad)
                return;

            BridgeType type = GetSelectedKey(BridgeTypeOptions, BridgeTypeSelector.SelectedIndex, BridgeType.NONE);

            // Switching transport starts a fresh draft, so the new defaults are never flushed
            // into the list that was open (that wiped the saved WebTunnel set).
            loadedSetId = string.Empty;
            loadedEditorText = string.Empty;

            if (type == BridgeType.NONE)
            {
                ApplyBridgeSelection(type, new List<string>(), LocalizeFormat("Lang.Tor.Status.MethodSelected", type), enabled: false);
                return;
            }

            List<string> existing = SplitBridgeLines(BridgesInput?.Text);
            if (existing.Count > 0 && TorrcBuilder.InferBridgeType(existing) == type)
            {
                PersistTorEditor();
                SetTorStatus(LocalizeFormat("Lang.Tor.Status.MethodSelected", type));
                return;
            }

            if (type == BridgeType.WEBTUNNEL)
            {
                BridgesInput.Text = string.Empty;
                _ = LoadWebTunnelAndSwitchAsync();
                return;
            }

            List<string> defaults = DefaultBridges.ForType(type);
            ApplyBridgeSelection(
                type,
                defaults,
                defaults.Count > 0
                    ? LocalizeFormat("Lang.Tor.Status.LoadedDefaults", defaults.Count)
                    : LocalizeFormat("Lang.Tor.Status.MethodSelected", type));
        }

        private void OnExitCountrySelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (isApplyingTorUi || suppressBridgeTypeLoad)
                return;

            PersistTorEditor();
            ReconnectTorIfRunning();
        }

        private void OnTorModeSelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (isApplyingTorUi || suppressBridgeTypeLoad)
                return;

            PersistTorEditor();
            ReconnectTorIfRunning();
        }

        private async Task LoadWebTunnelAndSwitchAsync()
        {
            SetTorStatus(Localize("Lang.Tor.Status.AskingTor"));
            try
            {
                MoatResult result = await new MoatClient().GetCircumventionSettingsAsync(null, "webtunnel");
                BridgeType selected = GetSelectedKey(BridgeTypeOptions, BridgeTypeSelector.SelectedIndex, BridgeType.NONE);
                if (selected != BridgeType.WEBTUNNEL)
                    return;

                if (result.Success && result.Bridges.Count > 0)
                {
                    ApplyBridgeSelection(
                        BridgeType.WEBTUNNEL,
                        result.Bridges,
                        LocalizeFormat("Lang.Tor.Status.AskTorOk", result.Bridges.Count, BridgeType.WEBTUNNEL));
                    return;
                }
            }
            catch
            {
            }

            if (GetSelectedKey(BridgeTypeOptions, BridgeTypeSelector.SelectedIndex, BridgeType.NONE) != BridgeType.WEBTUNNEL)
                return;

            ApplyBridgeSelection(BridgeType.WEBTUNNEL, new List<string>(), Localize("Lang.Tor.Status.WebTunnelEmpty"));
        }

        private void ApplyBridgeSelection(BridgeType type, IList<string> lines, string status, bool enabled = true)
        {
            suppressBridgeTypeLoad = true;
            try
            {
                int index = BridgeTypeOptions.Keys.ToList().IndexOf(type);
                if (index >= 0)
                    BridgeTypeSelector.SelectedIndex = index;
                BridgesInput.Text = string.Join(Environment.NewLine, lines ?? Array.Empty<string>());
                if (enabled)
                    TorEnabledToggle.IsChecked = true;
            }
            finally
            {
                suppressBridgeTypeLoad = false;
            }

            SwitchTorLive(status);
        }

        private void SwitchTorLive(string status)
        {
            PersistTorEditor();
            SetTorStatus(status);

            if (!IsCurrentConfigTor() || string.IsNullOrWhiteSpace(BridgesInput?.Text))
                return;

            if (IsConnectionActive())
            {
                _ = RestartConnectionAfterSettingsChangeAsync();
                return;
            }

            _ = CheckTorProfileAsync(ResolveTorProfileForCheck());
        }

        private void ReconnectTorIfRunning()
        {
            if (IsCurrentConfigTor() && IsConnectionActive())
                _ = RestartConnectionAfterSettingsChangeAsync();
        }

        private bool IsCurrentConfigTor()
        {
            string path = settingsHandler.UserSettings.GetCurrentConfigPath();
            return TorProfilePaths.IsMarker(path)
                || settingsHandler.UserSettings.FindTorProfileByPath(path) != null;
        }

        private static void UsePlainItemsPanel(ItemsControl items)
        {
            if (items == null)
                return;

            items.ItemsPanel = new FuncTemplate<Panel>(() => new StackPanel());
        }

        private async void OnAskTorClick(object? sender, RoutedEventArgs e)
        {
            Button? button = sender as Button;
            if (button != null) button.IsEnabled = false;
            SetTorStatus(Localize("Lang.Tor.Status.AskingTor"));

            try
            {
                MoatResult result = await new MoatClient().GetCircumventionSettingsAsync();
                if (result.Success && result.Bridges.Count > 0)
                {
                    BridgeType type = MapTransportToBridgeType(result.Transport);
                    ApplyBridgeSelection(
                        type,
                        result.Bridges,
                        LocalizeFormat("Lang.Tor.Status.AskTorOk", result.Bridges.Count, type));
                }
                else
                {
                    ApplyBuiltinFallback();
                }
            }
            catch (Exception)
            {
                ApplyBuiltinFallback();
            }
            finally
            {
                if (button != null) button.IsEnabled = true;
            }
        }

        private void OnSnowflakeClick(object? sender, RoutedEventArgs e)
            => OpenBuiltinSet("snowflake", BridgeType.SNOWFLAKE, DefaultBridges.ForType(BridgeType.SNOWFLAKE));

        private void OnSnowflakeAmpClick(object? sender, RoutedEventArgs e)
            => OpenBuiltinSet("snowflake-amp", BridgeType.SNOWFLAKE, new List<string> { DefaultBridges.SnowflakeAmp });

        private void OnMeekAzureClick(object? sender, RoutedEventArgs e)
            => OpenBuiltinSet("meek", BridgeType.MEEK_AZURE, new List<string> { DefaultBridges.MeekAzure });

        private void ApplyBuiltinLines(BridgeType type, IList<string> lines)
        {
            ApplyBridgeSelection(type, lines, LocalizeFormat("Lang.Tor.Status.MethodSelected", type));
        }

        private void OpenBuiltinSet(string origin, BridgeType type, IList<string> lines)
        {
            EnsureBridgeSets(settingsHandler.UserSettings.GetTorSettings());
            FlushEditorInto(loadedSetId);
            bridgeSets.OpenOrCreateOrigin(origin, type, lines);
            BindActiveSetToEditor();
            TorEnabledToggle.IsChecked = true;
            SwitchTorLive(LocalizeFormat("Lang.Tor.Status.MethodSelected", type));
        }

        /// <summary>
        /// When the moat / circumvention service is unreachable (e.g. censored), load the bundled
        /// built-in obfs4 bridges so the user still gets a working set instead of an empty box.
        /// </summary>
        private void ApplyBuiltinFallback()
        {
            List<string> defaults = DefaultBridges.ForType(BridgeType.OBFS4);
            ApplyBridgeSelection(
                BridgeType.OBFS4,
                defaults,
                LocalizeFormat("Lang.Tor.Status.MoatFallback", defaults.Count));
        }

        private void OnBridgesEmailClick(object? sender, RoutedEventArgs e)
        {
            OpenExternalUrl(BridgeRequestLinks.BuildEmailUrl("obfs4"));
            SetTorStatus(Localize("Lang.Tor.Status.RequestSent"));
        }

        private void OnBridgesTelegramClick(object? sender, RoutedEventArgs e)
        {
            OpenExternalUrl(BridgeRequestLinks.TelegramBot);
            SetTorStatus(Localize("Lang.Tor.Status.RequestSent"));
        }

        private static BridgeType MapTransportToBridgeType(string? transport)
        {
            switch ((transport ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "snowflake": return BridgeType.SNOWFLAKE;
                case "meek": case "meek-azure": case "meek_lite": return BridgeType.MEEK_AZURE;
                case "webtunnel": return BridgeType.WEBTUNNEL;
                default: return BridgeType.OBFS4;
            }
        }

        private async void OnCheckBridgeClick(object? sender, RoutedEventArgs e)
        {
            PersistTorEditor();
            CheckBridgeActionButton.IsEnabled = false;
            try
            {
                await CheckTorProfileAsync(ResolveTorProfileForCheck());
            }
            finally
            {
                CheckBridgeActionButton.IsEnabled = true;
            }
        }

        private async void OnFetchMoatClick(object? sender, RoutedEventArgs e)
        {
            FetchMoatActionButton.IsEnabled = false;
            SetTorStatus(Localize("Lang.Tor.Status.FetchingCaptcha"));

            try
            {
                MoatClient client = new MoatClient();
                MoatResult result = await client.RequestChallengeAsync("obfs4");

                if (result.Success && result.Challenge != null)
                {
                    activeMoatChallenge = result.Challenge;
                    try
                    {
                        using MemoryStream stream = new MemoryStream(result.Challenge.ImagePng);
                        CaptchaImageControl.Source = new Bitmap(stream);
                    }
                    catch { }
                    CaptchaHost.IsVisible = true;
                    CaptchaInput.Text = string.Empty;
                    SetTorStatus(Localize("Lang.Tor.Status.CaptchaReady"));
                }
                else
                {
                    ApplyBuiltinFallback();
                }
            }
            catch (Exception)
            {
                ApplyBuiltinFallback();
            }
            finally
            {
                FetchMoatActionButton.IsEnabled = true;
            }
        }

        private async void OnSubmitCaptchaClick(object? sender, RoutedEventArgs e)
        {
            if (activeMoatChallenge == null)
                return;

            SubmitCaptchaActionButton.IsEnabled = false;
            SetTorStatus(Localize("Lang.Tor.Status.SubmittingCaptcha"));

            try
            {
                MoatClient client = new MoatClient();
                MoatResult result = await client.SubmitSolutionAsync(activeMoatChallenge, CaptchaInput.Text ?? string.Empty);

                if (result.Success && result.Bridges.Count > 0)
                {
                    CaptchaHost.IsVisible = false;
                    activeMoatChallenge = null;
                    ApplyBridgeSelection(
                        BridgeType.OBFS4,
                        result.Bridges,
                        LocalizeFormat("Lang.Tor.Status.MoatBridges", result.Bridges.Count));
                }
                else
                {
                    SetTorStatus(LocalizeFormat("Lang.Tor.Status.MoatFail", result.Error));
                }
            }
            catch (Exception ex)
            {
                SetTorStatus(LocalizeFormat("Lang.Tor.Status.MoatFail", ex.Message));
            }
            finally
            {
                SubmitCaptchaActionButton.IsEnabled = true;
            }
        }

        private void ReloadDiscoveredAndroidApps()
        {
            HashSet<string> selectedPackages = GetCurrentlySelectedBypassPackageSet();
            discoveredAndroidApps = AndroidInstalledAppDiscovery.GetLaunchableApps().ToList();
            RenderAndroidAppRuleCards(selectedPackages);
        }

        private void RenderAndroidAppRuleCards(ISet<string> selectedPackages)
        {
            AppRulesItemsHost.Children.Clear();
            appRuleToggles.Clear();

            foreach (AndroidInstalledAppInfo app in discoveredAndroidApps)
            {
                CheckBox toggle = new()
                {
                    IsChecked = selectedPackages.Contains(app.PackageName),
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, 2, 0, 0)
                };

                appRuleToggles[app.PackageName] = toggle;

                StackPanel textPanel = new()
                {
                    Spacing = 2
                };
                textPanel.Children.Add(new TextBlock
                {
                    Text = app.DisplayName,
                    Foreground = Brushes.White,
                    FontWeight = FontWeight.SemiBold,
                    TextWrapping = TextWrapping.Wrap
                });

                StringBuilder metaBuilder = new(app.PackageName);
                if (app.IsSystemApp)
                {
                    metaBuilder.Append(" вЂў ")
                        .Append(Localize("Lang.AppRules.SystemBadge"));
                }

                textPanel.Children.Add(new TextBlock
                {
                    Text = metaBuilder.ToString(),
                    Foreground = GetBrushResource("TextMuted", Brushes.Gray),
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap
                });

                Grid root = new();
                root.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
                root.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
                root.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));

                Grid.SetColumn(toggle, 0);
                root.Children.Add(toggle);

                Grid.SetColumn(textPanel, 1);
                root.Children.Add(textPanel);

                Border card = new()
                {
                    Padding = new Thickness(12, 10),
                    Margin = new Thickness(0, 0, 0, 6),
                    Background = GetBrushResource("SurfaceDark", Brushes.Transparent),
                    BorderBrush = GetBrushResource("SurfaceBright", IdleMarkerBrush),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Child = root
                };

                card.PointerPressed += (_, e) =>
                {
                    if (e.Source is Button || e.Source is CheckBox)
                        return;

                    toggle.IsChecked = !(toggle.IsChecked ?? false);
                    PersistAppRulesFromEditor();
                };

                AppRulesItemsHost.Children.Add(card);
            }

            NoDiscoveredAppsText.IsVisible = discoveredAndroidApps.Count == 0;
        }

        private static HashSet<string> GetSelectedBypassPackageSet(UserSettings settings)
        {
            return settings.GetEnabledAppRules()
                .Select(rule => rule.AppId)
                .Where(appId => !string.IsNullOrWhiteSpace(appId))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        private HashSet<string> GetCurrentlySelectedBypassPackageSet()
        {
            if (appRuleToggles.Count == 0)
                return GetSelectedBypassPackageSet(settingsHandler.UserSettings);

            return appRuleToggles
                .Where(pair => pair.Value.IsChecked == true)
                .Select(pair => pair.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        private void RefreshAppRulesSummary()
        {
            UserSettings settings = settingsHandler.UserSettings;
            string summary = BuildAppRulesSummary(settings);
            string boundConfigText = string.IsNullOrWhiteSpace(settings.GetCurrentConfigPath())
                ? Localize("Lang.AppRules.NoConfigSelected")
                : LocalizeFormat("Lang.AppRules.BoundConfig", settings.GetCurrentConfigPath());

            AppRulesSummaryText.Text = summary;
            AppRulesConfigHintText.Text = boundConfigText;
            CurrentConfigAppRulesSummaryText.Text = summary;
        }

        private string BuildAppRulesSummary(UserSettings settings)
        {
            AppRulesMode mode = settings.GetEffectiveAppRulesMode();
            AppRuleTemplate template = settings.GetEffectiveAppRuleTemplate();
            int selectedCount = settings.GetEffectiveEnabledAppRules().Count;
            return LocalizeFormat(
                "Lang.AppRules.Summary",
                GetTemplateDisplayName(settings.GetBoundAppRuleTemplateId(), template),
                LocalizeMode(mode),
                selectedCount);
        }

        private string GetTemplateDisplayName(string templateId, AppRuleTemplate template)
        {
            if (string.IsNullOrWhiteSpace(templateId)
                || string.Equals(templateId, AppRuleTemplate.DefaultTemplateId, StringComparison.OrdinalIgnoreCase))
            {
                return Localize("Lang.AppRules.Template.Default");
            }

            return string.IsNullOrWhiteSpace(template.Name)
                ? Localize("Lang.AppRules.Template.Unnamed")
                : template.Name;
        }

        private string LocalizeMode(AppRulesMode mode)
        {
            return mode switch
            {
                AppRulesMode.BYPASS_SELECTED_APPS => Localize("Lang.AppRules.Mode.Bypass"),
                AppRulesMode.ONLY_SELECTED_APPS => Localize("Lang.AppRules.Mode.OnlySelected"),
                _ => Localize("Lang.AppRules.Mode.AllApps")
            };
        }

        private void OnOpenAppRulesEditorClick(object? sender, RoutedEventArgs e)
        {
            try
            {
                OpenAppRulesEditor();
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.OpenAppRulesEditor", ex);
                SetStatus("Lang.AppRules.LoadFailed");
            }
        }

        private void OnSubscriptionAppRulesClick(object? sender, RoutedEventArgs e)
        {
            if (selectedSubscription == null)
            {
                SetStatus("Lang.Android.Status.SelectSubscriptionFirst");
                return;
            }

            appRulesBindingOverride = selectedSubscription.Directory.FullName;
            try
            {
                OpenAppRulesEditor();
            }
            catch (Exception ex)
            {
                appRulesBindingOverride = string.Empty;
                DiagnosticLog.WriteException("MainView.SubscriptionAppRules", ex);
                SetStatus("Lang.AppRules.LoadFailed");
            }
        }

        private void OpenAppRulesEditor()
        {
            CaptureActiveAppRulesEditorTemplateState();

            UserSettings settings = settingsHandler.UserSettings;
            workingDefaultAppRuleTemplate = settings.GetAppRuleTemplateById(AppRuleTemplate.DefaultTemplateId);

            workingAppRuleTemplates.Clear();
            workingAppRuleTemplates.AddRange(settings.GetAppRuleTemplates());

            workingAppRuleBindings.Clear();
            workingAppRuleBindings.AddRange(settings.GetAppRuleTemplateBindings());

            string bindingKey = string.IsNullOrWhiteSpace(appRulesBindingOverride)
                ? settings.ResolveAppRuleBindingKey()
                : settings.ResolveAppRuleBindingKey(appRulesBindingOverride);
            appRulesBindingOverride = bindingKey;
            AppRulesEditorCurrentConfigText.Text = string.IsNullOrWhiteSpace(bindingKey)
                ? CurrentConfigNameText.Text
                : System.IO.Directory.Exists(bindingKey)
                    ? System.IO.Path.GetFileName(bindingKey)
                    : CurrentConfigNameText.Text;

            PopulateAppRulesTemplateSelector(settings.GetBoundAppRuleTemplateId(
                string.IsNullOrWhiteSpace(bindingKey) ? null : bindingKey));
            AppRulesEditorOverlay.IsVisible = true;
        }

        private void CloseAppRulesEditor()
        {
            CloseAppPicker();
            AppRulesEditorOverlay.IsVisible = false;
            isApplyingAppRulesEditor = false;
            appRulesBindingOverride = string.Empty;
        }

        private async void OnOpenAppPickerClick(object? sender, RoutedEventArgs e)
        {
            try
            {
                CaptureActiveAppRulesEditorTemplateState();
                AppPickerSearchInput.Text = string.Empty;
                AppPickerOverlay.IsVisible = true;

                if (discoveredAndroidApps == null || discoveredAndroidApps.Count == 0)
                {
                    AppPickerLoadingText.IsVisible = true;
                    AppPickerItemsHost.Children.Clear();
                    AppPickerNoAppsText.IsVisible = false;

                    List<AndroidInstalledAppInfo> apps = await Task.Run(() =>
                        AndroidInstalledAppDiscovery.GetLaunchableApps().ToList());

                    discoveredAndroidApps = apps;
                    AppPickerLoadingText.IsVisible = false;
                }

                RenderAppPickerCards(GetActiveAppRulesTemplate());
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.OpenAppPicker", ex);
                SetStatus(Localize("Lang.AppRules.LoadFailed"));
                AppPickerLoadingText.IsVisible = false;
            }
        }

        private void CloseAppPicker()
        {
            // Leaving the picker is a commit point: toggles used to be dropped here.
            try
            {
                if (appRuleToggles.Count > 0)
                    PersistAppRulesFromEditor();
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.CloseAppPicker.Persist", ex);
            }

            AppPickerOverlay.IsVisible = false;
        }

        private void OnAppPickerBackClick(object? sender, RoutedEventArgs e)
        {
            CaptureActiveAppRulesEditorTemplateState();
            UpdateEditorSelectedCount();
            CloseAppPicker();
        }

        private void OnAppPickerDoneClick(object? sender, RoutedEventArgs e)
        {
            CaptureActiveAppRulesEditorTemplateState();
            UpdateEditorSelectedCount();
            CloseAppPicker();
        }

        private void OnAppPickerSearchTextChanged(object? sender, TextChangedEventArgs e)
        {
            if (isApplyingAppRulesEditor)
                return;

            CaptureActiveAppRulesEditorTemplateState();
            RenderAppPickerCards(GetActiveAppRulesTemplate());
        }

        private async void OnAppPickerRefreshClick(object? sender, RoutedEventArgs e)
        {
            try
            {
                CaptureActiveAppRulesEditorTemplateState();
                AppPickerLoadingText.IsVisible = true;
                AppPickerItemsHost.Children.Clear();
                appRuleToggles.Clear();

                List<AndroidInstalledAppInfo> apps = await Task.Run(() =>
                    AndroidInstalledAppDiscovery.GetLaunchableApps().ToList());

                discoveredAndroidApps = apps;
                AppPickerLoadingText.IsVisible = false;
                RenderAppPickerCards(GetActiveAppRulesTemplate());
                SetStatus(Localize("Lang.AppRules.AppsRefreshed"));
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.AppPickerRefresh", ex);
                AppPickerLoadingText.IsVisible = false;
                SetStatus(Localize("Lang.AppRules.LoadFailed"));
            }
        }

        private void UpdateEditorSelectedCount()
        {
            AppRuleTemplate template = GetActiveAppRulesTemplate();
            int count = template.AppRules.Count(rule => rule.Enabled && !string.IsNullOrWhiteSpace(rule.AppId));
            AppRulesEditorSelectedCountText.Text = LocalizeFormat("Lang.AppRules.SelectedCount", count);
        }

        private void PopulateAppRulesTemplateSelector(string preferredTemplateId)
        {
            List<TemplateComboItem> items = new();
            items.Add(new TemplateComboItem
            {
                Id = AppRuleTemplate.DefaultTemplateId,
                Name = Localize("Lang.AppRules.Template.Default")
            });

            items.AddRange(
                workingAppRuleTemplates.Select(template => new TemplateComboItem
                {
                    Id = template.Id,
                    Name = GetTemplateDisplayName(template.Id, template)
                }));

            AppRulesTemplateSelector.ItemsSource = items;

            TemplateComboItem selectedItem = items.FirstOrDefault(item =>
                    string.Equals(item.Id, preferredTemplateId, StringComparison.OrdinalIgnoreCase))
                ?? items[0];

            isApplyingAppRulesEditor = true;
            AppRulesTemplateSelector.SelectedItem = selectedItem;
            activeAppRulesTemplateId = selectedItem.Id;
            ApplyTemplateToAppRulesEditor(GetActiveAppRulesTemplate());
            isApplyingAppRulesEditor = false;
        }

        private void ApplyTemplateToAppRulesEditor(AppRuleTemplate template)
        {
            isApplyingAppRulesEditor = true;
            try
            {
                AppRulesTemplateNameInput.Text = template.Name ?? string.Empty;
                AppRulesTemplateNameInput.IsEnabled = !IsDefaultAppRulesTemplate(template.Id);
                DeleteAppRulesTemplateActionButton.IsEnabled = !IsDefaultAppRulesTemplate(template.Id);

                switch (template.Mode)
                {
                    case AppRulesMode.BYPASS_SELECTED_APPS:
                        AppRulesModeBypassOption.IsChecked = true;
                        break;
                    case AppRulesMode.ONLY_SELECTED_APPS:
                        AppRulesModeOnlySelectedOption.IsChecked = true;
                        break;
                    default:
                        AppRulesModeAllAppsOption.IsChecked = true;
                        break;
                }

                appRuleToggles.Clear();
                UpdateEditorSelectedCount();
            }
            finally
            {
                isApplyingAppRulesEditor = false;
            }
        }

        private void RenderAppPickerCards(AppRuleTemplate template)
        {
            AppPickerItemsHost.Children.Clear();
            appRuleToggles.Clear();

            if (discoveredAndroidApps == null || discoveredAndroidApps.Count == 0)
            {
                AppPickerNoAppsText.IsVisible = true;
                return;
            }

            string filter = AppPickerSearchInput.Text?.Trim() ?? string.Empty;
            IEnumerable<AndroidInstalledAppInfo> filteredApps = discoveredAndroidApps;
            if (!string.IsNullOrWhiteSpace(filter))
            {
                filteredApps = filteredApps.Where(app =>
                    app.DisplayName.Contains(filter, StringComparison.OrdinalIgnoreCase)
                    || app.PackageName.Contains(filter, StringComparison.OrdinalIgnoreCase));
            }

            HashSet<string> selectedPackages = template.AppRules
                .Where(rule => rule.Enabled && !string.IsNullOrWhiteSpace(rule.AppId))
                .Select(rule => rule.AppId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (AndroidInstalledAppInfo app in filteredApps)
            {
                const double tapMoveThreshold = 10;

                CheckBox toggle = new()
                {
                    IsChecked = selectedPackages.Contains(app.PackageName),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 6, 0)
                };

                appRuleToggles[app.PackageName] = toggle;

                Avalonia.Controls.Image iconImage = new()
                {
                    Width = 36,
                    Height = 36,
                    Margin = new Thickness(0, 0, 10, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                TryLoadAppIcon(app.PackageName, iconImage);

                StackPanel textPanel = new() { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                textPanel.Children.Add(new TextBlock
                {
                    Text = app.DisplayName,
                    Foreground = Brushes.White,
                    FontWeight = FontWeight.SemiBold,
                    TextWrapping = TextWrapping.Wrap
                });

                StringBuilder metaBuilder = new(app.PackageName);
                if (app.IsSystemApp)
                    metaBuilder.Append(" \u2022 ").Append(Localize("Lang.AppRules.SystemBadge"));

                textPanel.Children.Add(new TextBlock
                {
                    Text = metaBuilder.ToString(),
                    Foreground = GetBrushResource("TextMuted", Brushes.Gray),
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap
                });

                Grid root = new();
                root.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
                root.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
                root.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));

                Grid.SetColumn(toggle, 0);
                root.Children.Add(toggle);
                Grid.SetColumn(iconImage, 1);
                root.Children.Add(iconImage);
                Grid.SetColumn(textPanel, 2);
                root.Children.Add(textPanel);

                Border card = new()
                {
                    Padding = new Thickness(12, 10),
                    Margin = new Thickness(0, 0, 0, 6),
                    Background = GetBrushResource("SurfaceDark", Brushes.Transparent),
                    BorderBrush = GetBrushResource("SurfaceBright", IdleMarkerBrush),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Child = root
                };

                Point pointerPressedPosition = default;
                bool canToggleOnRelease = false;

                card.PointerPressed += (_, args) =>
                {
                    Control? sourceControl = args.Source as Control;
                    if (!IsAppPickerTapTarget(sourceControl))
                    {
                        canToggleOnRelease = false;
                        return;
                    }

                    pointerPressedPosition = args.GetCurrentPoint(card).Position;
                    canToggleOnRelease = true;
                };

                card.PointerMoved += (_, args) =>
                {
                    if (!canToggleOnRelease)
                        return;

                    Point currentPosition = args.GetCurrentPoint(card).Position;
                    if (!IsWithinTapThreshold(pointerPressedPosition, currentPosition, tapMoveThreshold))
                        canToggleOnRelease = false;
                };

                card.PointerReleased += (_, args) =>
                {
                    if (!canToggleOnRelease)
                        return;

                    canToggleOnRelease = false;

                    Control? sourceControl = args.Source as Control;
                    if (!IsAppPickerTapTarget(sourceControl))
                        return;

                    Point currentPosition = args.GetCurrentPoint(card).Position;
                    if (!IsWithinTapThreshold(pointerPressedPosition, currentPosition, tapMoveThreshold))
                        return;

                    toggle.IsChecked = !(toggle.IsChecked ?? false);
                    PersistAppRulesFromEditor();
                };

                AppPickerItemsHost.Children.Add(card);
            }

            AppPickerNoAppsText.IsVisible = AppPickerItemsHost.Children.Count == 0;
        }

        private static void TryLoadAppIcon(string packageName, Avalonia.Controls.Image target)
        {
            try
            {
                Context? context = global::Android.App.Application.Context;
                if (context?.PackageManager == null)
                    return;

                global::Android.Graphics.Drawables.Drawable? drawable =
                    context.PackageManager.GetApplicationIcon(packageName);
                if (drawable == null)
                    return;

                int size = 72;
                global::Android.Graphics.Bitmap bmp =
                    global::Android.Graphics.Bitmap.CreateBitmap(size, size,
                        global::Android.Graphics.Bitmap.Config.Argb8888!)!;
                global::Android.Graphics.Canvas canvas = new(bmp);
                drawable.SetBounds(0, 0, size, size);
                drawable.Draw(canvas);

                using MemoryStream ms = new();
                bmp.Compress(global::Android.Graphics.Bitmap.CompressFormat.Png!, 80, ms);
                bmp.Recycle();
                ms.Position = 0;

                target.Source = new Bitmap(ms);
            }
            catch
            {
                // icon load is best-effort
            }
        }

        private static bool IsWithinTapThreshold(Point origin, Point current, double threshold)
        {
            return Math.Abs(current.X - origin.X) <= threshold
                   && Math.Abs(current.Y - origin.Y) <= threshold;
        }

        private static bool IsAppPickerTapTarget(Control? sourceControl)
        {
            return sourceControl is not CheckBox
                   && sourceControl?.FindAncestorOfType<CheckBox>() == null
                   && sourceControl is not Button
                   && sourceControl?.FindAncestorOfType<Button>() == null;
        }

        /// <summary>
        /// Saves the current app-list selection immediately, without closing the editor or
        /// restarting the tunnel. Toggles used to live only in the UI until "Save" was pressed,
        /// so RUN applied an empty list ("packages count=0").
        /// </summary>
        private void PersistAppRulesFromEditor()
        {
            try
            {
                CaptureActiveAppRulesEditorTemplateState();

                UserSettings current = settingsHandler.UserSettings;
                List<AppRuleTemplate> templates = workingAppRuleTemplates
                    .Select(template => template.Clone())
                    .Where(template => !string.IsNullOrWhiteSpace(template.Id))
                    .ToList();

                HashSet<string> validTemplateIds = templates
                    .Select(template => template.Id)
                    .Append(AppRuleTemplate.DefaultTemplateId)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                string normalizedCurrentConfigPath = string.IsNullOrWhiteSpace(appRulesBindingOverride)
                    ? current.ResolveAppRuleBindingKey()
                    : current.ResolveAppRuleBindingKey(appRulesBindingOverride);
                bool bindingIsGroup = !string.IsNullOrWhiteSpace(normalizedCurrentConfigPath)
                    && System.IO.Directory.Exists(normalizedCurrentConfigPath)
                    && System.IO.File.Exists(System.IO.Path.Combine(normalizedCurrentConfigPath, "info.dat"));
                List<AppRuleTemplateBinding> bindings = workingAppRuleBindings
                    .Select(binding => binding.Clone())
                    .Where(binding => !BindingMatchesAppRuleTarget(binding.ConfigPath, normalizedCurrentConfigPath, bindingIsGroup))
                    .Where(binding => validTemplateIds.Contains(binding.TemplateId))
                    .ToList();

                if (!string.IsNullOrWhiteSpace(normalizedCurrentConfigPath))
                {
                    bindings.Add(new AppRuleTemplateBinding(
                        configPath: normalizedCurrentConfigPath,
                        templateId: activeAppRulesTemplateId));
                }

                AppRuleTemplate activeTemplate = GetActiveAppRulesTemplate();

                settingsHandler.UpdateUserSettings(new UserSettings
                {
                    Language = current.GetLanguage(),
                    Mode = current.GetMode(),
                    Protocol = current.GetProtocol(),
                    LogLevel = current.GetLogLevel(),
                    IsSystemProxyUse = false,
                    IsUdpEnable = current.GetUdpEnabled(),
                    BlockQuic = current.GetBlockQuic(),
                    IsAutoSelectBest = current.GetAutoSelectBest(),
                    IsRunningAtStartup = current.GetRunningAtStartupEnabled(),
                    IsStartHidden = current.GetStartHiddenEnabled(),
                    IsAutoConnect = current.GetAutoConnectEnabled(),
                    IsSendingAnalytics = current.GetSendingAnalyticsEnabled(),
                    ProxyPort = current.GetProxyPort(),
                    TunPort = current.GetTunPort(),
                    TestPort = current.GetTestPort(),
                    TunIp = current.GetTunIp(),
                    Dns = current.GetDns(),
                    LogPath = current.GetLogPath(),
                    AppRulesMode = workingDefaultAppRuleTemplate.Mode,
                    AppRules = workingDefaultAppRuleTemplate.AppRules.Select(rule => rule.Clone()).ToList(),
                    AppRuleTemplates = templates,
                    AppRuleTemplateBindings = bindings,
                    Tor = current.GetTorSettings()
                });

                DiagnosticLog.Write(
                    "[AppRules] auto-saved selection: " +
                    $"mode={activeTemplate.Mode}, apps={activeTemplate.AppRules.Count(rule => rule.Enabled)}, template={activeAppRulesTemplateId}");
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.PersistAppRulesFromEditor", ex);
            }
        }

        private void CaptureActiveAppRulesEditorTemplateState()
        {
            if (isApplyingAppRulesEditor)
                return;

            AppRuleTemplate template = GetActiveAppRulesTemplate();
            template.Mode = GetSelectedAppRulesEditorMode();
            template.AppRules = BuildSelectedAppRulesForEditor(template);

            if (!IsDefaultAppRulesTemplate(template.Id))
                template.Name = AppRulesTemplateNameInput.Text?.Trim() ?? string.Empty;
        }

        private List<AppRule> BuildSelectedAppRulesForEditor(AppRuleTemplate template)
        {
            HashSet<string> selectedPackages = template.AppRules
                .Where(rule => rule.Enabled && !string.IsNullOrWhiteSpace(rule.AppId))
                .Select(rule => rule.AppId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            if (appRuleToggles.Count > 0)
            {
                foreach (string visiblePackageId in appRuleToggles.Keys)
                    selectedPackages.Remove(visiblePackageId);

                foreach (string checkedPackageId in appRuleToggles
                             .Where(pair => pair.Value.IsChecked == true)
                             .Select(pair => pair.Key))
                {
                    selectedPackages.Add(checkedPackageId);
                }
            }

            List<AppRule> rules = discoveredAndroidApps
                .Where(app => selectedPackages.Contains(app.PackageName))
                .Select(app => new AppRule(
                    appId: app.PackageName,
                    displayName: app.DisplayName,
                    iconRef: app.IconRef,
                    enabled: true))
                .ToList();

            foreach (AppRule existingRule in template.AppRules)
            {
                if (!existingRule.Enabled || string.IsNullOrWhiteSpace(existingRule.AppId))
                    continue;

                if (!selectedPackages.Contains(existingRule.AppId))
                    continue;

                if (rules.Any(rule => string.Equals(rule.AppId, existingRule.AppId, StringComparison.OrdinalIgnoreCase)))
                    continue;

                rules.Add(existingRule.Clone());
            }

            return rules;
        }

        private AppRuleTemplate GetActiveAppRulesTemplate()
        {
            if (IsDefaultAppRulesTemplate(activeAppRulesTemplateId))
                return workingDefaultAppRuleTemplate;

            return workingAppRuleTemplates.FirstOrDefault(template =>
                       string.Equals(template.Id, activeAppRulesTemplateId, StringComparison.OrdinalIgnoreCase))
                ?? workingDefaultAppRuleTemplate;
        }

        private AppRulesMode GetSelectedAppRulesEditorMode()
        {
            if (AppRulesModeOnlySelectedOption.IsChecked == true)
                return AppRulesMode.ONLY_SELECTED_APPS;

            if (AppRulesModeBypassOption.IsChecked == true)
                return AppRulesMode.BYPASS_SELECTED_APPS;

            return AppRulesMode.ALL_APPS;
        }

        private bool IsDefaultAppRulesTemplate(string? templateId)
        {
            return string.IsNullOrWhiteSpace(templateId)
                || string.Equals(templateId, AppRuleTemplate.DefaultTemplateId, StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeConfigPathKey(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return string.Empty;

            try
            {
                return System.IO.Path.GetFullPath(path.Trim());
            }
            catch
            {
                return path.Trim();
            }
        }

        private static bool BindingMatchesAppRuleTarget(string? bindingPath, string targetPath, bool targetIsGroup)
        {
            string normalizedBinding = NormalizeConfigPathKey(bindingPath);
            string normalizedTarget = NormalizeConfigPathKey(targetPath);
            if (string.IsNullOrWhiteSpace(normalizedBinding) || string.IsNullOrWhiteSpace(normalizedTarget))
                return false;

            if (string.Equals(normalizedBinding, normalizedTarget, StringComparison.OrdinalIgnoreCase))
                return true;

            if (!targetIsGroup)
                return false;

            string? parent = System.IO.Path.GetDirectoryName(normalizedBinding);
            return string.Equals(parent, normalizedTarget, StringComparison.OrdinalIgnoreCase);
        }

        private void OnAppRulesTemplateSelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (isApplyingAppRulesEditor)
                return;

            CaptureActiveAppRulesEditorTemplateState();
            activeAppRulesTemplateId = (AppRulesTemplateSelector.SelectedItem as TemplateComboItem)?.Id
                ?? AppRuleTemplate.DefaultTemplateId;
            ApplyTemplateToAppRulesEditor(GetActiveAppRulesTemplate());
        }

        private void OnAppRulesTemplateNameChanged(object? sender, TextChangedEventArgs e)
        {
            if (isApplyingAppRulesEditor || IsDefaultAppRulesTemplate(activeAppRulesTemplateId))
                return;

            GetActiveAppRulesTemplate().Name = AppRulesTemplateNameInput.Text?.Trim() ?? string.Empty;
        }

        private void OnAppRulesModeChanged(object? sender, RoutedEventArgs e)
        {
            if (isApplyingAppRulesEditor)
                return;

            CaptureActiveAppRulesEditorTemplateState();
        }

        

        private void OnNewAppRulesTemplateClick(object? sender, RoutedEventArgs e)
        {
            CaptureActiveAppRulesEditorTemplateState();

            AppRuleTemplate newTemplate = GetActiveAppRulesTemplate().Clone();
            newTemplate.Id = Guid.NewGuid().ToString("N");
            newTemplate.Name = LocalizeFormat("Lang.AppRules.Template.NewName", workingAppRuleTemplates.Count + 1);
            workingAppRuleTemplates.Add(newTemplate);

            PopulateAppRulesTemplateSelector(newTemplate.Id);
        }

        private void OnDeleteAppRulesTemplateClick(object? sender, RoutedEventArgs e)
        {
            if (IsDefaultAppRulesTemplate(activeAppRulesTemplateId))
                return;

            workingAppRuleTemplates.RemoveAll(template =>
                string.Equals(template.Id, activeAppRulesTemplateId, StringComparison.OrdinalIgnoreCase));
            activeAppRulesTemplateId = AppRuleTemplate.DefaultTemplateId;
            PopulateAppRulesTemplateSelector(activeAppRulesTemplateId);
        }

        private void OnCancelAppRulesEditorClick(object? sender, RoutedEventArgs e)
        {
            CloseAppRulesEditor();
        }

        private void OnSaveAppRulesEditorClick(object? sender, RoutedEventArgs e)
        {
            CaptureActiveAppRulesEditorTemplateState();

            UserSettings current = settingsHandler.UserSettings;
            List<AppRuleTemplate> templates = workingAppRuleTemplates
                .Select(template => template.Clone())
                .Where(template => !string.IsNullOrWhiteSpace(template.Id))
                .ToList();

            HashSet<string> validTemplateIds = templates
                .Select(template => template.Id)
                .Append(AppRuleTemplate.DefaultTemplateId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            string normalizedCurrentConfigPath = string.IsNullOrWhiteSpace(appRulesBindingOverride)
                ? current.ResolveAppRuleBindingKey()
                : current.ResolveAppRuleBindingKey(appRulesBindingOverride);
            bool bindingIsGroup = !string.IsNullOrWhiteSpace(normalizedCurrentConfigPath)
                && System.IO.Directory.Exists(normalizedCurrentConfigPath)
                && System.IO.File.Exists(System.IO.Path.Combine(normalizedCurrentConfigPath, "info.dat"));
            List<AppRuleTemplateBinding> bindings = workingAppRuleBindings
                .Select(binding => binding.Clone())
                .Where(binding => !BindingMatchesAppRuleTarget(binding.ConfigPath, normalizedCurrentConfigPath, bindingIsGroup))
                .Where(binding => validTemplateIds.Contains(binding.TemplateId))
                .ToList();

            if (!string.IsNullOrWhiteSpace(normalizedCurrentConfigPath))
            {
                bindings.Add(new AppRuleTemplateBinding(
                    configPath: normalizedCurrentConfigPath,
                    templateId: activeAppRulesTemplateId));
            }

            AppRulesMode previousMode = current.GetEffectiveAppRulesMode();
            HashSet<string> previousIds = current.GetEffectiveEnabledAppRules()
                .Select(rule => rule.AppId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            AppRuleTemplate activeTemplate = GetActiveAppRulesTemplate();
            HashSet<string> nextIds = activeTemplate.AppRules
                .Where(rule => rule.Enabled && !string.IsNullOrWhiteSpace(rule.AppId))
                .Select(rule => rule.AppId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            bool isActive = IsConnectionActive();
            bool modeChanged = previousMode != activeTemplate.Mode;
            bool appsChanged = !previousIds.SetEquals(nextIds);
            bool shouldRestartVpn = isActive && (modeChanged || appsChanged);

            DiagnosticLog.Write($"[AppRules] Save: prevMode={previousMode}, newMode={activeTemplate.Mode}, prevApps={previousIds.Count}, newApps={nextIds.Count}, vpnActive={isActive}, modeChanged={modeChanged}, appsChanged={appsChanged}, shouldRestart={shouldRestartVpn}");
            DiagnosticLog.Write($"[AppRules] Save: templateId={activeAppRulesTemplateId}, configPath={normalizedCurrentConfigPath}, bindings={bindings.Count}");

            settingsHandler.UpdateUserSettings(new UserSettings
            {
                Language = current.GetLanguage(),
                Mode = current.GetMode(),
                Protocol = current.GetProtocol(),
                LogLevel = current.GetLogLevel(),
                IsSystemProxyUse = false,
                IsUdpEnable = current.GetUdpEnabled(),
                BlockQuic = current.GetBlockQuic(),
                IsAutoSelectBest = current.GetAutoSelectBest(),
                IsRunningAtStartup = current.GetRunningAtStartupEnabled(),
                IsStartHidden = current.GetStartHiddenEnabled(),
                IsAutoConnect = current.GetAutoConnectEnabled(),
                IsSendingAnalytics = current.GetSendingAnalyticsEnabled(),
                ProxyPort = current.GetProxyPort(),
                TunPort = current.GetTunPort(),
                TestPort = current.GetTestPort(),
                TunIp = current.GetTunIp(),
                Dns = current.GetDns(),
                LogPath = current.GetLogPath(),
                AppRulesMode = workingDefaultAppRuleTemplate.Mode,
                AppRules = workingDefaultAppRuleTemplate.AppRules.Select(rule => rule.Clone()).ToList(),
                AppRuleTemplates = templates,
                AppRuleTemplateBindings = bindings,
                Tor = current.GetTorSettings()
            });

            RefreshAppRulesSummary();
            UpdateRuntimeSummary();
            CloseAppRulesEditor();

            SetStatus(shouldRestartVpn
                ? Localize("Lang.AppRules.RestartingVpn")
                : Localize("Lang.Android.Status.SettingsSaved"));

            if (shouldRestartVpn)
                _ = RestartConnectionAfterSettingsChangeAsync();
        }

        private void RefreshConfigs()
        {
            SubscriptionJanitor.Clean(InvisibleGorillaXRay.Values.Directory.CONFIGS);
            generalConfigs = configHandler.GetAllGeneralConfigs();

            foreach (Config config in generalConfigs)
                ApplyCachedAvailability(config);

            RenderConfigCards(GeneralConfigsItemsHost, generalConfigs);
            NoGeneralConfigsText.IsVisible = generalConfigs.Count == 0;
        }

        private void SyncAutoBestFromSettings() => ApplyAutoBestUi();

        private void ApplyAutoBestUi()
        {
            try
            {
                UserSettings settings = settingsHandler.UserSettings;
                bool auto = settings.GetAutoSelectBest();

                if (this.FindControl<TextBlock>("AutoBestButtonText") is { } label)
                    label.Text = auto ? "Auto: on" : "Auto: off";

                PaintScopeButton("ScopeAnyButton", settings.GetServerScope() == 0);
                PaintScopeButton("ScopeForeignButton", settings.GetServerScope() == 1);
                PaintScopeButton("ScopeRuButton", settings.GetServerScope() == 2);
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.ApplyAutoBestUi", ex);
            }
        }

        private void PaintScopeButton(string name, bool active)
        {
            if (this.FindControl<Button>(name) is not { } button)
                return;

            button.Opacity = active ? 1.0 : 0.55;
        }

        private void OnToggleAutoBestClick(object? sender, RoutedEventArgs e)
        {
            try
            {
                UserSettings live = settingsHandler.UserSettings;
                live.IsAutoSelectBest = !live.GetAutoSelectBest();
                settingsHandler.UpdateUserSettings(live);
                ApplyAutoBestUi();
                UpdateCurrentConfigSummary();
                SetStatus(live.IsAutoSelectBest ? "Auto select: on" : "Auto select: off");
                DiagnosticLog.Write("Auto", $"auto={live.IsAutoSelectBest}");
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.ToggleAutoBest", ex);
            }
        }

        private void OnScopeAnyClick(object? sender, RoutedEventArgs e) => SetServerScope(0);

        private void OnScopeForeignClick(object? sender, RoutedEventArgs e) => SetServerScope(1);

        private void OnScopeRuClick(object? sender, RoutedEventArgs e) => SetServerScope(2);

        private void SetServerScope(int scope)
        {
            try
            {
                UserSettings live = settingsHandler.UserSettings;
                live.ServerScope = scope;
                settingsHandler.UpdateUserSettings(live);
                ApplyAutoBestUi();
                SetStatus(scope switch
                {
                    1 => "Auto select uses foreign servers",
                    2 => "Auto select uses Russian servers",
                    _ => "Auto select uses any server"
                });
                DiagnosticLog.Write("Auto", $"scope={scope}");
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.SetServerScope", ex);
            }
        }

        private static bool IsRussianNodeName(string name)
        {
            string value = (name ?? "").ToLowerInvariant();
            if (value.Length == 0)
                return false;

            foreach (string marker in new[] { "СЂРѕСЃСЃРё", "СЂС„", "russia", "РјРѕСЃРєРІ", "РІСЃРµ РѕРїРµСЂР°С‚РѕСЂС‹", "РёРіСЂРѕРІРѕР№" })
            {
                if (value.Contains(marker))
                    return true;
            }

            return System.Text.RegularExpressions.Regex.IsMatch(value, @"\bru\b");
        }
        private void RefreshSubscriptions()
        {
            SyncAutoBestFromSettings();
            string? previousSelection = selectedSubscription?.Directory.FullName;
            subscriptionGroups = configHandler.GetAllGroups();

            suppressSubscriptionSelectionChanged = true;
            UsePlainItemsPanel(SubscriptionGroupSelector);
            SubscriptionGroupSelector.ItemsSource = subscriptionGroups.Select(group => group.Directory.Name).ToList();

            int selectedIndex = FindSubscriptionGroupIndexForCurrentConfig();
            if (selectedIndex < 0)
            {
                selectedIndex = subscriptionGroups.FindIndex(group =>
                    string.Equals(group.Directory.FullName, previousSelection, StringComparison.OrdinalIgnoreCase));
            }

            if (selectedIndex < 0 && subscriptionGroups.Count > 0)
                selectedIndex = 0;

            SubscriptionGroupSelector.SelectedIndex = selectedIndex;
            suppressSubscriptionSelectionChanged = false;

            if (selectedIndex >= 0 && selectedIndex < subscriptionGroups.Count)
            {
                selectedSubscription = subscriptionGroups[selectedIndex];
            }
            else
            {
                selectedSubscription = null;
            }

            UpdateSubscriptionActionAvailability();
            RefreshSubscriptionConfigs();
        }

        private void RefreshSubscriptionConfigs()
        {
            subscriptionConfigs = selectedSubscription == null
                ? new List<Config>()
                : configHandler.GetAllSubscriptionConfigs(selectedSubscription.Directory.FullName);

            foreach (Config config in subscriptionConfigs)
                ApplyCachedAvailability(config);

            RenderSubscriptionBlockCards(SubscriptionConfigsItemsHost, subscriptionConfigs);
            UpdateSubscriptionEmptyState();
        }

        private void RenderSubscriptionBlockCards(StackPanel host, IReadOnlyList<Config> configs)
        {
            host.Children.Clear();
            AddSubscriptionBanner(host, configs);
            bool grouped = false;
            foreach (Config config in configs)
            {
                if (BlockTitle(config.Name) != null)
                {
                    grouped = true;
                    break;
                }
            }

            if (!grouped && configs.Count > 1)
            {
                host.Children.Add(new TextBlock
                {
                    Text = LocalizeFormat("Lang.Android.Status.BlockCount", configs.Count),
                    FontSize = 15,
                    FontWeight = FontWeight.SemiBold,
                    Margin = new Thickness(4, 4, 0, 0)
                });
            }

            string? lastBlock = null;
            foreach (Config config in configs)
            {
                string? block = BlockTitle(config.Name);
                if (grouped && !string.Equals(block, lastBlock, StringComparison.Ordinal))
                {
                    lastBlock = block;
                    host.Children.Add(new TextBlock
                    {
                        Text = string.IsNullOrWhiteSpace(block)
                            ? LocalizeFormat("Lang.Android.Status.BlockCount", configs.Count)
                            : block,
                        FontSize = 15,
                        FontWeight = FontWeight.SemiBold,
                        Margin = new Thickness(4, 8, 0, 0)
                    });
                }

                host.Children.Add(CreateConfigCard(config));
            }
        }

        private static string? BlockTitle(string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return null;

            int separator = name.IndexOf(" · ", StringComparison.Ordinal);
            if (separator <= 0)
                return null;

            return name.Substring(0, separator);
        }

        private static string DisplayConfigName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return name ?? string.Empty;

            return name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                ? name.Substring(0, name.Length - 5)
                : name;
        }

        private void AddSubscriptionBanner(StackPanel host, IReadOnlyList<Config> configs)
        {
            if (selectedSubscription == null)
                return;

            SubscriptionMeta meta = SubscriptionMeta.Load(selectedSubscription.Directory.FullName);
            string usage = meta.FormatUserInfo();
            bool noticeOnly = SubscriptionServerEndpoint.IsDeviceLimitText(meta.Announce)
                || (configs != null && configs.Any(config => SubscriptionServerEndpoint.IsDeviceLimitText(config.Name)));
            string text = string.Join("\n", new[]
            {
                noticeOnly ? Localize("Lang.Android.Status.DeviceLimitNotice") : null,
                usage,
                meta.Announce,
                configs == null || configs.Count == 0 ? null : meta.Notice
            }.Where(line => !string.IsNullOrWhiteSpace(line)));

            if (string.IsNullOrWhiteSpace(text))
                return;

            host.Children.Add(new TextBlock
            {
                Text = text,
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                Foreground = GetBrushResource("TextMuted", Brushes.Gray),
                Margin = new Thickness(4, 0, 4, 4)
            });
        }

        private void StartSubscriptionMaintenance()
        {
            DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(15) };
            timer.Tick += (_, _) => _ = Task.Run(RefreshDueSubscriptions);
            timer.Start();
            _ = Task.Run(RefreshDueSubscriptions);
        }

        private void RefreshDueSubscriptions()
        {
            if (isRunWorkerBusy || configHandler == null || templateHandler == null)
                return;

            bool changed = false;
            foreach (Subscription group in configHandler.GetAllGroups().ToList())
            {
                SubscriptionMeta meta = SubscriptionMeta.Load(group.Directory.FullName);
                if (meta.UpdateIntervalHours <= 0)
                    continue;

                string infoPath = System.IO.Path.Combine(group.Directory.FullName, "info.dat");
                if (!System.IO.File.Exists(infoPath))
                    continue;

                if ((DateTime.UtcNow - System.IO.File.GetLastWriteTimeUtc(infoPath)).TotalHours < meta.UpdateIntervalHours)
                    continue;

                SubscriptionFetchContext.Previous = meta;
                Status status = templateHandler.ConvertLinkToSubscription(group.Directory.Name, group.Url);
                if (status.Code == Code.ERROR || status.Content is not string[] payload || payload.Length < 2)
                    continue;

                configHandler.CreateSubscription(payload[0], group.Url, payload[1]);
                changed = true;
            }

            if (!changed)
                return;

            Dispatcher.UIThread.Post(() =>
            {
                RefreshSubscriptions();
                RefreshConfigs();
            });
        }

        private void UpdateSubscriptionEmptyState()
        {
            if (subscriptionGroups.Count == 0)
            {
                NoSubscriptionConfigsText.Text = Localize("Lang.Android.Server.NoSubscriptions");
                NoSubscriptionConfigsText.IsVisible = true;
                return;
            }

            if (selectedSubscription == null)
            {
                NoSubscriptionConfigsText.IsVisible = false;
                return;
            }

            SubscriptionMeta notice = SubscriptionMeta.Load(selectedSubscription.Directory.FullName);
            NoSubscriptionConfigsText.Text = !string.IsNullOrWhiteSpace(notice?.Notice)
                ? notice.Notice
                : !string.IsNullOrWhiteSpace(notice?.Announce)
                    ? notice.Announce
                    : Localize("Lang.Android.Status.NoRealServers");
            NoSubscriptionConfigsText.IsVisible = subscriptionConfigs.Count == 0;
        }

        private void RenderConfigCards(StackPanel host, IReadOnlyList<Config> configs)
        {
            host.Children.Clear();

            foreach (Config config in configs)
                host.Children.Add(CreateConfigCard(config));
        }

        private void ActivateGoidaProfileForSelection()
        {
            UserSettings current = settingsHandler.UserSettings;
            GoidaProfileSettings settings = current.GetGoidaSettings().Clone();
            settings.Enabled = true;
            current.Goida = settings;
            settingsHandler.UpdateUserSettings(current);
            goidaHandler.Manager.UpdateSettings(settings);

            if (isGoidaSectionInitialized)
                ApplyGoidaSettingsToControls();
        }

        private void DeactivateGoidaProfileForSelection()
        {
            UserSettings current = settingsHandler.UserSettings;
            GoidaProfileSettings settings = current.GetGoidaSettings().Clone();
            if (!settings.Enabled)
                return;

            settings.Enabled = false;
            current.Goida = settings;
            settingsHandler.UpdateUserSettings(current);
            goidaHandler.Manager.UpdateSettings(settings);
        }

        private Border CreateConfigCard(Config config)
        {
            bool isGoidaMarker = GoidaProfilePaths.IsMarker(config.Path);
            bool isOpenFluxMarker = OpenFluxProfilePaths.IsMarker(config.Path);
            bool isTorMarker = TorProfilePaths.IsMarker(config.Path);
            string currentPath = settingsHandler.UserSettings.GetCurrentConfigPath();
            bool isGoidaActive = isGoidaMarker
                && GoidaProfilePaths.IsMarker(currentPath);
            bool isOpenFluxActive = isOpenFluxMarker
                && OpenFluxProfilePaths.IsMarker(currentPath);
            bool isTorActive = isTorMarker && TorProfilePaths.IsMarker(currentPath);

            bool isSelected = string.Equals(currentPath, config.Path, StringComparison.OrdinalIgnoreCase)
                || isGoidaActive
                || isOpenFluxActive
                || isTorActive;

            TorProfile? torProfile = isGoidaMarker || isOpenFluxMarker || isTorMarker
                ? null
                : settingsHandler.UserSettings.FindTorProfileByPath(config.Path);

            Border border = new()
            {
                Background = isSelected ? SelectedConfigBrush : IdleConfigBrush,
                BorderBrush = GetBrushResource("SurfaceBright", IdleMarkerBrush),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10)
            };

            Grid root = new();
            root.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(5, GridUnitType.Pixel)));
            root.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            root.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(124, GridUnitType.Pixel)));

            root.Children.Add(new Border
            {
                Background = isSelected ? SelectedMarkerBrush : IdleMarkerBrush
            });

            StackPanel textColumn = new()
            {
                Margin = new Thickness(12, 8),
                Spacing = 0,
                VerticalAlignment = VerticalAlignment.Center
            };
            textColumn.Children.Add(new TextBlock
            {
                Text = DisplayConfigName(config.Name),
                Foreground = Brushes.White,
                FontSize = 14,
                FontWeight = FontWeight.Normal,
                TextWrapping = TextWrapping.Wrap,
                MaxHeight = 40,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            string protocolLine = config.Group == GroupType.SUBSCRIPTION
                ? SubscriptionProtocolLine(config)
                : null;
            textColumn.Children.Add(new TextBlock
            {
                Text = torProfile != null
                    ? BuildTorProfileSubtitle(torProfile)
                    : protocolLine ?? config.UpdateTime,
                Foreground = torProfile != null
                    ? (IBrush)SelectedMarkerBrush
                    : GetBrushResource("TextMuted", Brushes.Gray),
                FontSize = 12
            });
            Grid.SetColumn(textColumn, 1);
            root.Children.Add(textColumn);

            Grid rightColumn = new()
            {
                Margin = new Thickness(8, 8, 8, 8)
            };
            rightColumn.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            rightColumn.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

            (string statusText, IBrush statusBrush) = GetAvailabilityPresentation(config.Availability);
            StackPanel statusRow = new()
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Spacing = 4
            };
            statusRow.Children.Add(new Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = statusBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            statusRow.Children.Add(new TextBlock
            {
                Text = statusText,
                Foreground = Brushes.White,
                FontSize = 12,
                FontWeight = FontWeight.Light,
                VerticalAlignment = VerticalAlignment.Center
            });
            Grid.SetRow(statusRow, 0);
            rightColumn.Children.Add(statusRow);

            StackPanel actionRow = new()
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 4, 0, 0),
                Spacing = 4
            };
            if (torProfile == null && !isGoidaMarker && !isOpenFluxMarker && !isTorMarker)
                actionRow.Children.Add(CreateIconActionButton("Icon.Share", 11, 13, () => _ = ShareConfigAsync(config)));
            if (!isGoidaMarker && !isOpenFluxMarker && !isTorMarker)
                actionRow.Children.Add(CreateIconActionButton("Icon.Delete", 12, 12, () => DeleteSelectedConfig(config)));
            actionRow.Children.Add(CreateIconActionButton("Icon.Connection", 15, 11, () =>
            {
                try
                {
                    if (torProfile != null)
                        _ = CheckTorProfileAsync(torProfile);
                    else if (isTorMarker)
                        _ = CheckTorProfileAsync(BuildBuiltinTorProfile());
                    else if (isGoidaMarker)
                        _ = CheckGoidaProfileAsync();
                    else if (isOpenFluxMarker)
                        _ = CheckOpenFluxProfileAsync();
                    else if (config.Group == GroupType.SUBSCRIPTION)
                        _ = CheckSubscriptionServerAsync(config);
                    else
                        _ = CheckConfigAsync(config);
                }
                catch (Exception ex)
                {
                    DiagnosticLog.WriteException("MainView.CheckCard", ex);
                    SetStatus(Localize("Lang.Goida.ProbeFailed"));
                }
            }));
            Grid.SetRow(actionRow, 1);
            rightColumn.Children.Add(actionRow);

            Grid.SetColumn(rightColumn, 2);
            root.Children.Add(rightColumn);
            border.Child = root;

            void SelectCard(Control? sourceControl)
            {
                if (sourceControl is Button || sourceControl?.FindAncestorOfType<Button>() != null)
                    return;

                try
                {
                    TrySelectConfigByPath(config.Path, showStatus: true);
                    if (!AndroidVpnServiceController.IsRunning)
                        SetConnectionState(ConnectionState.Stopped);
                }
                catch (Exception ex)
                {
                    DiagnosticLog.WriteException("MainView.SelectConfigCard", ex);
                    SetStatus(ex.Message);
                }
            }

            border.PointerPressed += (_, e) => SelectCard(e.Source as Control);
            border.Tapped += (_, e) =>
            {
                SelectCard(e.Source as Control);
                e.Handled = true;
            };

            return border;
        }

        private Button CreateIconActionButton(string iconKey, double iconWidth, double iconHeight, Action onClick)
        {
            Button button = new()
            {
                Width = 36,
                Height = 32,
                Theme = GetControlThemeResource("IconActionButton")
            };
            button.Click += (_, _) => onClick();
            button.Content = new Rectangle
            {
                Fill = GetBrushResource(iconKey, Brushes.White),
                Width = iconWidth,
                Height = iconHeight,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            return button;
        }

        private (string Text, IBrush Brush) GetAvailabilityPresentation(int availability)
        {
            if (availability == InvisibleGorillaXRay.Values.Availability.NOT_CHECKED)
                return (Localize("Lang.Config.Status.NotChecked"), AvailabilityPendingBrush);

            if (availability == InvisibleGorillaXRay.Values.Availability.TIMEOUT)
                return (Localize("Lang.Config.Status.Timeout"), AvailabilityErrorBrush);

            if (availability == InvisibleGorillaXRay.Values.Availability.ERROR)
                return (Localize("Lang.Config.Status.Error"), AvailabilityErrorBrush);

            return ($"{availability} ms", AvailabilitySuccessBrush);
        }

        private void ApplyCachedAvailability(Config config)
        {
            if (configAvailability.TryGetValue(config.Path, out int availability))
                config.SetAvailability(availability);
        }

        private void SetConfigAvailability(string path, int availability)
        {
            configAvailability[path] = availability;
        }

        private void SetServersViewMode(ServersViewMode mode)
        {
            currentServersViewMode = mode;
            if (mode != ServersViewMode.Browse)
                SetConfigShareVisible(false);
            ServersBrowseContainer.IsVisible = mode == ServersViewMode.Browse;
            AddConfigContainer.IsVisible = mode == ServersViewMode.AddConfig;
            AddSubscriptionContainer.IsVisible = mode == ServersViewMode.AddSubscription;

            if (mode == ServersViewMode.AddConfig && currentConfigImportMode == ConfigImportMode.Link)
                RequestConfigLinkFocus();
            else if (mode == ServersViewMode.AddSubscription)
                RequestSubscriptionLinkFocus();
        }

        private void SetConfigImportMode(ConfigImportMode mode)
        {
            currentConfigImportMode = mode;
            ConfigFileImportContainer.IsVisible = mode == ConfigImportMode.File;
            ConfigLinkImportContainer.IsVisible = mode == ConfigImportMode.Link;

            ConfigImportFileModeActionButton.Background = mode == ConfigImportMode.File
                ? GetBrushResource("SurfaceBright", Brushes.Gray)
                : GetBrushResource("SurfaceLight", Brushes.Transparent);
            ConfigImportLinkModeActionButton.Background = mode == ConfigImportMode.Link
                ? GetBrushResource("SurfaceBright", Brushes.Gray)
                : GetBrushResource("SurfaceLight", Brushes.Transparent);

            ConfigImportFileModeActionButton.FontWeight = mode == ConfigImportMode.File
                ? FontWeight.SemiBold
                : FontWeight.Normal;
            ConfigImportLinkModeActionButton.FontWeight = mode == ConfigImportMode.Link
                ? FontWeight.SemiBold
                : FontWeight.Normal;

            if (mode == ConfigImportMode.Link && currentServersViewMode == ServersViewMode.AddConfig)
                RequestConfigLinkFocus();
        }

        private void ResetConfigImportState()
        {
            pendingConfigImportFile = null;
            ConfigLinkInput.Text = string.Empty;
            ConfigRemarkInput.Text = string.Empty;
            RawConfigInput.Text = string.Empty;
            SelectedConfigFileText.Text = Localize("Lang.Message.NoFileChoosen");
            SetAdvancedImportVisible(false);
            SetConfigImportMode(ConfigImportMode.Link);
        }

        private async Task LoadRemoteInfoAsync()
        {
            try
            {
                UpdateInfo? info = await AndroidUpdateService.CheckForUpdateAsync().ConfigureAwait(false);
                Status broadcastStatus = await Task.Run(() => broadcastHandler.CheckForBroadcast()).ConfigureAwait(false);

                updateAvailable = info != null && info.IsNewerThanCurrent;
                latestRemoteVersion = info?.Version ?? string.Empty;

                if (broadcastStatus.Code == Code.SUCCESS && broadcastStatus.Content is Broadcast broadcast)
                    broadcastMessage = broadcast.Text;

                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    UpdateRuntimeSummary();
                    UpdateNotificationIndicator.IsVisible = updateAvailable;
                    SetAvailabilityInfo(string.Empty);
                    SyncUpdatesPanelFromRemoteInfo(info);
                });
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.LoadRemoteInfoAsync", ex);
            }
        }

        private bool TrySaveSettings(bool showSuccessMessage)
        {
            if (!isSettingsLoadedIntoControls)
            {
                if (showSuccessMessage)
                    SetStatus(Localize("Lang.Android.Status.SettingsSaved"));
                return true;
            }

            EnsureSettingsControlsCreated();

            if (!TryParseProxyPort(ProxyPortInput.Text, out int proxyPort))
                return false;

            UserSettings current = settingsHandler.UserSettings;

            settingsHandler.UpdateUserSettings(new UserSettings
            {
                Language = current.GetLanguage(),
                Mode = current.GetMode(),
                Protocol = current.GetProtocol(),
                LogLevel = current.GetLogLevel(),
                IsSystemProxyUse = false,
                IsUdpEnable = UdpEnabledToggle.IsChecked ?? current.GetUdpEnabled(),
                BlockQuic = BlockQuicToggle.IsChecked ?? current.GetBlockQuic(),
                IsAutoSelectBest = current.GetAutoSelectBest(),
                ServerScope = current.GetServerScope(),
                IsRunningAtStartup = current.GetRunningAtStartupEnabled(),
                IsStartHidden = current.GetStartHiddenEnabled(),
                IsAutoConnect = current.GetAutoConnectEnabled(),
                IsSendingAnalytics = AnalyticsToggle.IsChecked ?? current.GetSendingAnalyticsEnabled(),
                ProxyPort = proxyPort,
                TunPort = current.GetTunPort(),
                TestPort = current.GetTestPort(),
                TunIp = current.GetTunIp(),
                Dns = string.IsNullOrWhiteSpace(DnsInput.Text) ? current.GetDns() : DnsInput.Text.Trim(),
                LogPath = current.GetLogPath(),
                AppRulesMode = current.GetAppRulesMode(),
                AppRules = current.GetAppRules(),
                AppRuleTemplates = current.GetAppRuleTemplates(),
                AppRuleTemplateBindings = current.GetAppRuleTemplateBindings(),
                ClientId = current.GetClientId(),
                CurrentConfigPath = current.GetCurrentConfigPath(),
                Tor = BuildTorSettingsFromUi(current),
                TorProfiles = current.GetTorProfiles(),
                Goida = current.GetGoidaSettings().Clone(),
                OpenFlux = current.GetOpenFluxProfile().Clone(),
                OpenFluxProfiles = current.GetOpenFluxProfiles()
            });

            UpdateCurrentConfigSummary();
            UpdateRuntimeSummary();
            RefreshAppRulesSummary();

            if (showSuccessMessage)
                SetStatus(Localize("Lang.Android.Status.SettingsSaved"));

            return true;
        }

        private List<AppRule> BuildSelectedAndroidAppRules()
        {
            if (appRuleToggles.Count == 0)
                return settingsHandler.UserSettings.GetAppRules();

            HashSet<string> selectedPackages = GetCurrentlySelectedBypassPackageSet();
            return discoveredAndroidApps
                .Where(app => selectedPackages.Contains(app.PackageName))
                .Select(app => new AppRule(
                    appId: app.PackageName,
                    displayName: app.DisplayName,
                    iconRef: app.IconRef,
                    enabled: true))
                .ToList();
        }

        private static bool AreAppRuleSetsEquivalent(IReadOnlyCollection<AppRule> currentRules, IReadOnlyCollection<AppRule> nextRules)
        {
            HashSet<string> currentIds = currentRules
                .Where(rule => rule.Enabled && !string.IsNullOrWhiteSpace(rule.AppId))
                .Select(rule => rule.AppId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            HashSet<string> nextIds = nextRules
                .Where(rule => rule.Enabled && !string.IsNullOrWhiteSpace(rule.AppId))
                .Select(rule => rule.AppId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            return currentIds.SetEquals(nextIds);
        }

        // Set from MainActivity when adb passes startOpenFlux=1, so a throttled OpenFlux
        // session can be exercised without walking the UI.
        internal static bool PendingStartOpenFlux;

        // Absolute config path requested over adb; honoured by the next RUN so a running
        // instance can switch without walking the list.
        internal static string? PendingConfigPath;

        // Set from adb (runNow=1) and consumed by a UI timer so a session can be started
        // without tapping the button.
        internal static bool PendingRun;

        // Diagnostic hook: run N downloads of the given size through the live tunnel and log
        // how far each one gets. Lets a maintainer measure carrier stalls without a browser.
        internal static int PendingSpeedTestBytes;

        // Optional custom target for the speed test (YouTube page, CDN file, ...).
        internal static string? PendingSpeedTestUrl;

        // Test override for the zapret-style YouTube WS mode (null = use the setting).
        internal static bool? PendingYoutubeWs;

        private Avalonia.Threading.DispatcherTimer? adbRunPoller;

        private void StartAdbRunPoller()
        {
            try
            {
                adbRunPoller = new Avalonia.Threading.DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(500)
                };
                adbRunPoller.Tick += (_, _) =>
                {
                    int speedTestBytes = PendingSpeedTestBytes;
                    if (speedTestBytes > 0)
                    {
                        PendingSpeedTestBytes = 0;
                        _ = RunSpeedTestAsync(speedTestBytes, PendingSpeedTestUrl);
                        PendingSpeedTestUrl = null;
                    }

                    if (!PendingRun)
                        return;

                    PendingRun = false;
                    try
                    {
                        DiagnosticLog.Write("MainView", "adb run requested");
                        OnRunClick(null, new Avalonia.Interactivity.RoutedEventArgs());
                    }
                    catch (Exception ex)
                    {
                        DiagnosticLog.WriteException("MainView.AdbRun", ex);
                    }
                };
                adbRunPoller.Start();
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.StartAdbRunPoller", ex);
            }
        }

        private async Task RunSpeedTestAsync(int bytes, string? targetUrl = null)
        {
            try
            {
                IWebProxy? proxy = core?.CreateActiveProbeProxy();
                if (proxy == null)
                {
                    DiagnosticLog.Write("SpeedTest", "No active tunnel proxy; test skipped");
                    return;
                }

                // HttpClient on Android/.NET cannot speak SOCKS5 through WebProxy; the probe
                // helper dials the handshake itself and hands the socket to the handler.
                using SocketsHttpHandler socksHandler = new() { ConnectTimeout = TimeSpan.FromSeconds(15) };
                InvisibleGorillaXRay.Services.Socks5Http.Attach(socksHandler, proxy);

                using HttpClient client = new(socksHandler, disposeHandler: false)
                {
                    Timeout = TimeSpan.FromSeconds(25)
                };

                for (int attempt = 1; attempt <= 6; attempt++)
                {
                    System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
                    long received = 0;
                    long firstByteMs = -1;
                    string outcome = "ok";

                    try
                    {
                        string url = string.IsNullOrWhiteSpace(targetUrl)
                            ? $"https://speed.cloudflare.com/__down?bytes={bytes}&i={attempt}"
                            : targetUrl!;

                        using HttpResponseMessage response = await client.GetAsync(
                            url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                        firstByteMs = watch.ElapsedMilliseconds;
                        response.EnsureSuccessStatusCode();

                        using Stream stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                        byte[] buffer = new byte[64 * 1024];
                        int read;
                        while ((read = await stream.ReadAsync(buffer).ConfigureAwait(false)) > 0)
                            received += read;
                    }
                    catch (Exception ex)
                    {
                        outcome = ex.GetType().Name + ": " + ex.Message;
                    }

                    watch.Stop();
                    bool stalled = received < bytes;
                    DiagnosticLog.Write(
                        "SpeedTest",
                        $"run {attempt}: ttfb={firstByteMs}ms {received}/{bytes} bytes in {watch.ElapsedMilliseconds} ms " +
                        $"({(received * 1000.0 / Math.Max(1, watch.ElapsedMilliseconds)):F0} B/s)" +
                        (stalled ? $" STALLED ({outcome})" : " complete"));
                }
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.RunSpeedTestAsync", ex);
            }
        }
        private void TryRunPendingAdbStart()
        {
            try
            {
                if (!PendingStartOpenFlux)
                    return;

                PendingStartOpenFlux = false;
                string marker = System.IO.Path.Combine(
                    System.IO.Path.GetFullPath(InvisibleGorillaXRay.Values.Directory.CONFIGS),
                    "__OpenFluxProfile__.json");
                DiagnosticLog.Write("MainView", $"adb start: selecting {marker}");
                settingsHandler.UpdateCurrentConfigPath(marker);
                UpdateCurrentConfigSummary();
                OnRunClick(null, new Avalonia.Interactivity.RoutedEventArgs());
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.TryRunPendingAdbStart", ex);
            }
        }

        private void HookNetworkMonitoring()
        {
            try
            {
                global::InvisibleGorillaXRay.Android.Services.AndroidVpnService.UnderlyingNetworkChanged -= OnUnderlyingNetworkChanged;
                global::InvisibleGorillaXRay.Android.Services.AndroidVpnService.UnderlyingNetworkChanged += OnUnderlyingNetworkChanged;
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.HookNetworkMonitoring", ex);
            }
        }

        private bool IsConnectionActive()
        {
            return StopActionButton.IsVisible
                || isRunWorkerBusy
                || AndroidVpnServiceController.IsRunning
                || AndroidVpnServiceController.IsStopping;
        }

        /// <summary>
        /// Android hands us a new default network when Wi-Fi drops or LTE comes back. Without
        /// this the tunnel stayed "Running" on a dead path and every request timed out.
        /// </summary>
        private void OnUnderlyingNetworkChanged()
        {
            Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    if (!IsConnectionActive() || !AndroidVpnServiceController.IsRunning)
                        return;

                    DiagnosticLog.Write("Run", "Network changed (Wi-Fi/LTE switch); restarting the session");

                    // Android needs a moment to finish moving the default network before a new
                    // VPN interface can be established; an immediate restart returned CANT_TUNNEL.
                    await Task.Delay(2500);

                    if (!IsConnectionActive() || !AndroidVpnServiceController.IsRunning)
                        return;

                    SetStatus("Lang.Android.Status.LoadingConfig");
                    await RestartConnectionAfterSettingsChangeAsync();

                    // The first establish after a switch often fails with CANT_TUNNEL while
                    // Android is still releasing the old interface; two more attempts are
                    // what actually gets the tunnel back on LTE.
                    for (int attempt = 1; attempt <= 3 && !AndroidVpnServiceController.IsRunning; attempt++)
                    {
                        DiagnosticLog.Write("Run", $"Tunnel did not come back after the switch; retry {attempt}/3");
                        await Task.Delay(2500);
                        if (!IsConnectionActive() && !StopActionButton.IsVisible)
                            break;

                        await RestartConnectionAfterSettingsChangeAsync();
                    }
                }
                catch (Exception ex)
                {
                    DiagnosticLog.WriteException("MainView.OnUnderlyingNetworkChanged", ex);
                }
            });
        }
        // A restart must be single-flight: a network-change event or a failed probe during the
        // restart used to trigger another restart, which looked like connect/disconnect loops.
        private static int restartInFlight;
        private static long restartCompletedMs;

        private static bool TryBeginRestart()
        {
            if (Interlocked.CompareExchange(ref restartInFlight, 1, 0) != 0)
                return false;

            long now = System.Environment.TickCount64;
            if (restartCompletedMs != 0 && now - restartCompletedMs < 8000)
            {
                Interlocked.Exchange(ref restartInFlight, 0);
                return false;
            }

            return true;
        }

        private async Task RestartConnectionAfterSettingsChangeAsync()
        {
            if (!TryBeginRestart())
            {
                DiagnosticLog.Write("Restart", "Restart already in flight or just finished; skipping");
                return;
            }

            try
            {
                await RestartConnectionCoreAsync();
            }
            finally
            {
                restartCompletedMs = System.Environment.TickCount64;
                Interlocked.Exchange(ref restartInFlight, 0);
            }
        }

        private async Task RestartConnectionCoreAsync()
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!isStopWorkerBusy && StopActionButton.IsVisible)
                    OnStopClick(null, new RoutedEventArgs());
            });

            int stopWaitMs = IsGoidaProfileActive() ? 12000 : 20000;
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(stopWaitMs);
            while (DateTime.UtcNow < deadline)
            {
                if (!StopActionButton.IsVisible
                    && !isRunWorkerBusy
                    && !AndroidVpnServiceController.IsRunning
                    && !AndroidVpnServiceController.IsStopping)
                {
                    break;
                }

                await Task.Delay(IsGoidaProfileActive() ? 150 : 250);
            }

            if (StopActionButton.IsVisible
                || isRunWorkerBusy
                || AndroidVpnServiceController.IsRunning
                || AndroidVpnServiceController.IsStopping)
            {
                Dispatcher.UIThread.Post(() => SetStatus(Localize("Lang.AppRules.RestartRequired")));
                return;
            }

            await Task.Delay(IsGoidaProfileActive() ? 100 : 300);
            Dispatcher.UIThread.Post(() =>
            {
                if (!isRunWorkerBusy && !AndroidVpnServiceController.IsRunning)
                    OnRunClick(null, new RoutedEventArgs());
            });
        }

        private bool TryParseProxyPort(string? text, out int value)
        {
            if (int.TryParse(text, out value) && value > 0)
                return true;

            SetStatus(Localize("Lang.Android.Status.InvalidProxyPort"));
            return false;
        }

        private void UpdateCurrentConfigSummary()
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(UpdateCurrentConfigSummary);
                return;
            }

            RepairCurrentConfigIfEmpty();

            Config? currentConfig = configHandler.GetCurrentConfig();
            GoidaProfileSettings goidaSettings = settingsHandler.UserSettings.GetGoidaSettings();
            GoidaNode? activeGoidaNode = null;
            if (goidaSettings.Enabled)
            {
                try
                {
                    activeGoidaNode = goidaHandler.Manager.GetActiveNode();
                }
                catch (Exception ex)
                {
                    DiagnosticLog.WriteException("MainView.Goida.ActiveSummary", ex);
                }
            }

            string currentConfigText;
            if (activeGoidaNode != null)
            {
                string latency = activeGoidaNode.LatencyMs >= 0
                    ? $"{activeGoidaNode.LatencyMs} ms"
                    : "-";
                currentConfigText = LocalizeFormat(
                    "Lang.Goida.ActiveSummary",
                    activeGoidaNode.DisplayName,
                    latency);
            }
            else if (currentConfig == null)
            {
                currentConfigText = Localize("Lang.Message.NoServerConfiguration");
            }
            else
            {
                string suffix = currentConfig.Group == GroupType.SUBSCRIPTION
                    && settingsHandler.UserSettings.GetAutoSelectBest()
                    ? "  ·  auto"
                    : string.Empty;
                currentConfigText = currentConfig.Group == GroupType.SUBSCRIPTION
                    ? $"{Localize("Lang.Window.Server.Subscriptions")} / {DisplayConfigName(currentConfig.Name)}{suffix}"
                    : DisplayConfigName(currentConfig.Name);
            }

            CurrentConfigNameText.Text = currentConfigText;
            AppRulesEditorCurrentConfigText.Text = currentConfigText;
            UpdateHomeGoidaCard(activeGoidaNode);
            if (GoidaSectionScroll.IsVisible)
                SafeRefreshGoidaSummary();
            RefreshAppRulesSummary();
        }

        private void UpdateRuntimeSummary()
        {
            if (!isSettingsSectionInitialized)
                return;

            UserSettings settings = settingsHandler.UserSettings;
            string currentConfigPath = settings.GetCurrentConfigPath();

            if (string.IsNullOrWhiteSpace(currentConfigPath) || !System.IO.File.Exists(currentConfigPath))
                currentConfigPath = Localize("Lang.Android.Runtime.NoneSelected");

            StringBuilder builder = new();
            builder.AppendLine($"{Localize("Lang.Android.Runtime.AppRoot")}: {InvisibleGorillaXRay.Values.Directory.ROOT}");
            builder.AppendLine($"{Localize("Lang.Android.Runtime.CurrentConfigPath")}: {currentConfigPath}");
            builder.AppendLine($"{Localize("Lang.Window.Settings.Mode")}: {Localize("Lang.Notify.Mode.TUN")}");
            builder.AppendLine($"{Localize("Lang.Android.Runtime.ProxyListener")}: 127.0.0.1:{settings.GetProxyPort()}");
            builder.AppendLine($"{Localize("Lang.Android.Runtime.Protocol")}: {settings.GetProtocol()}");
            builder.AppendLine($"{Localize("Lang.Window.Settings.TunIp")}: {settings.GetTunIp()}");
            builder.AppendLine($"{Localize("Lang.Android.Runtime.Dns")}: {settings.GetDns()}");
            builder.AppendLine($"{Localize("Lang.Android.Runtime.Udp")}: {(settings.GetUdpEnabled() ? Localize("Lang.Android.Runtime.Enabled") : Localize("Lang.Android.Runtime.Disabled"))}");
            builder.AppendLine(
                $"{Localize("Lang.AppRules.Title")}: " +
                $"{BuildAppRulesSummary(settings)}");
            builder.Append(Localize("Lang.Android.Runtime.SystemProxyNotice"));

            if (!string.IsNullOrWhiteSpace(broadcastMessage))
            {
                builder.Append(Environment.NewLine)
                       .Append(Environment.NewLine)
                       .Append($"{Localize("Lang.Android.Runtime.Broadcast")}: {broadcastMessage}");
            }

            RuntimeText.Text = builder.ToString();
        }

        private string BuildAvailabilityMessage()
        {
            string message = Localize("Lang.Android.Home.ProxyAvailability");

            if (updateAvailable)
            {
                string template = Localize("Lang.Android.Home.UpdateAvailable");
                string updateLine = string.IsNullOrWhiteSpace(latestRemoteVersion)
                    ? template
                    : string.Format(template, latestRemoteVersion);
                return $"{updateLine} {message}";
            }

            return message;
        }

        private void SetAvailabilityInfo(string message)
        {
            string normalizedMessage = NormalizeStatusMessage(message);
            HomeInfoText.Text = normalizedMessage;
            HomeInfoPanelContainer.IsVisible = !string.IsNullOrWhiteSpace(normalizedMessage);
        }

        private readonly Queue<string> homeActivityLines = new();

        private void SetStatus(string message)
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(() => SetStatus(message));
                return;
            }

            string normalizedMessage = NormalizeStatusMessage(message);
            SetStatusPanel(HomeStatusPanelContainer, HomeStatusText, normalizedMessage);
            SetStatusPanel(ServersStatusPanelContainer, ServersStatusText, normalizedMessage);
            SetStatusPanel(SettingsStatusPanelContainer, SettingsStatusText, normalizedMessage);
            if (!string.IsNullOrWhiteSpace(normalizedMessage))
                AppendHomeActivity(normalizedMessage);
        }

        private void AppendHomeActivity(string message)
        {
            try
            {
                string line = message.Replace('\r', ' ').Replace('\n', ' ').Trim();
                if (line.Length > 96)
                    line = line.Substring(0, 96);
                if (line.Length == 0)
                    return;

                string stamped = DateTime.Now.ToString("HH:mm:ss") + "  " + line;
                if (homeActivityLines.Count > 0 && homeActivityLines.Last().EndsWith(line, StringComparison.Ordinal))
                    return;

                homeActivityLines.Enqueue(stamped);
                while (homeActivityLines.Count > 5)
                    homeActivityLines.Dequeue();

                HomeInfoText.Text = string.Join(Environment.NewLine, homeActivityLines);
                HomeInfoPanelContainer.IsVisible = true;
                TextBlock? title = this.FindControl<TextBlock>("HomeActivityTitleTextBlock");
                if (title != null)
                    title.Text = Localize("Lang.Home.ActivityLog");
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.HomeActivity", ex);
            }
        }

        private static void SetStatusPanel(Border container, TextBlock textBlock, string message)
        {
            textBlock.Text = message;
            container.IsVisible = !string.IsNullOrWhiteSpace(message);
        }

        private void SetHeroWifiPulse(bool enabled)
        {
            Ellipse inner = HeroPulseRingInnerShape;
            Ellipse middle = HeroPulseRingMiddleShape;
            Ellipse outer = HeroPulseRingOuterShape;
            EnsureHeroRingTransform(inner);
            EnsureHeroRingTransform(middle);
            EnsureHeroRingTransform(outer);

            if (!enabled)
            {
                heroWifiPulseTimer?.Stop();
                heroWifiPulseTick = 0;
                ConnectionHeroGlowBorder.Opacity = 0.22;
                HideHeroRing(inner);
                HideHeroRing(middle);
                HideHeroRing(outer);
                return;
            }

            inner.IsVisible = true;
            middle.IsVisible = true;
            outer.IsVisible = true;
            heroWifiPulseTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
            if (!heroWifiPulseHooked)
            {
                heroWifiPulseTimer.Tick += (_, _) => AdvanceHeroWifiPulse();
                heroWifiPulseHooked = true;
            }

            if (!heroWifiPulseTimer.IsEnabled)
                heroWifiPulseTimer.Start();
        }

        private void AdvanceHeroWifiPulse()
        {
            if (heroWifiPulseTimer == null || !heroWifiPulseTimer.IsEnabled)
                return;

            try
            {
                heroWifiPulseTick = (heroWifiPulseTick + 1) % 40;
                double t = heroWifiPulseTick / 40.0;
                ApplyHeroRing(HeroPulseRingInnerShape, HeroWifiWave(t, 0.10));
                ApplyHeroRing(HeroPulseRingMiddleShape, HeroWifiWave(t, 0.32));
                ApplyHeroRing(HeroPulseRingOuterShape, HeroWifiWave(t, 0.54));
                ConnectionHeroGlowBorder.Opacity = 0.16 + 0.18 * (0.5 + 0.5 * Math.Sin(t * Math.PI * 2));
            }
            catch (Exception ex)
            {
                try { heroWifiPulseTimer?.Stop(); } catch { }
                DiagnosticLog.WriteException("MainView.HeroPulse", ex);
            }
        }

        private static double HeroWifiWave(double t, double center)
        {
            double distance = Math.Abs(t - center);
            if (distance > 0.5)
                distance = 1 - distance;

            double wave = Math.Max(0, 1 - distance / 0.16);
            return wave * wave;
        }

        private static void ApplyHeroRing(Ellipse ring, double wave)
        {
            ring.Opacity = wave;
            if (ring.RenderTransform is ScaleTransform scale)
            {
                double size = 0.78 + 0.22 * wave;
                scale.ScaleX = size;
                scale.ScaleY = size;
            }
        }

        private static void HideHeroRing(Ellipse ring)
        {
            ring.IsVisible = false;
            ring.Opacity = 0;
            if (ring.RenderTransform is ScaleTransform scale)
            {
                scale.ScaleX = 0.78;
                scale.ScaleY = 0.78;
            }
        }

        private static void EnsureHeroRingTransform(Ellipse ring)
        {
            if (ring.RenderTransform is ScaleTransform)
                return;

            ring.RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative);
            ring.RenderTransform = new ScaleTransform(0.78, 0.78);
        }

        private void SetRunningState(bool isRunning)
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(() => SetRunningState(isRunning));
                return;
            }

            RunActionButton.IsVisible = !isRunning;
            StopActionButton.IsVisible = isRunning;
        }

        private void SetConnectionState(ConnectionState state)
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(() => SetConnectionState(state));
                return;
            }

            try
            {
                if (state == ConnectionState.Running)
                {
                    sessionStartedMs = System.Environment.TickCount64;
                    earlyRecoveryDone = false;
                }

                ApplyConnectionState(state);
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.SetConnectionState", ex);
            }
        }

        private void SetHomeProgress(double percent, string step)
        {
            try
            {
                ProgressBar? bar = this.FindControl<ProgressBar>("HomeConnectProgress");
                TextBlock? stepText = this.FindControl<TextBlock>("HomeConnectStepText");
                if (bar == null || stepText == null)
                    return;

                bar.IsVisible = percent > 0;
                bar.Value = Math.Clamp(percent, 0, 100);
                if (percent < 100)
                    bar.Foreground = new SolidColorBrush(Color.Parse("#6DCC8E"));

                string shown = step ?? string.Empty;
                string subtitle = ConnectionStateSubtitleText.Text ?? string.Empty;
                string title = ConnectionStateTitleText.Text ?? string.Empty;
                if (string.Equals(shown, subtitle, StringComparison.Ordinal)
                    || string.Equals(shown, title, StringComparison.Ordinal))
                    shown = string.Empty;
                stepText.Text = shown;
                stepText.IsVisible = shown.Length > 0;
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.HomeProgress", ex);
            }
        }

        private void StartHomeTraffic()
        {
            try
            {
                homeTrafficTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                if (!homeTrafficHooked)
                {
                    homeTrafficHooked = true;
                    homeTrafficTimer.Tick += (_, _) => RefreshHomeTraffic();
                }

                TextBlock? traffic = this.FindControl<TextBlock>("HomeTrafficText");
                if (traffic == null)
                    return;

                traffic.IsVisible = true;
                ResetHomeSpeedTrace();
                RefreshHomeTraffic();
                if (!homeTrafficTimer.IsEnabled)
                    homeTrafficTimer.Start();
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.HomeTraffic", ex);
            }
        }

        private void StopHomeTraffic()
        {
            try
            {
                homeTrafficTimer?.Stop();
                TextBlock? traffic = this.FindControl<TextBlock>("HomeTrafficText");
                if (traffic == null)
                    return;

                traffic.IsVisible = false;
                traffic.Text = string.Empty;
                traffic.Foreground = new SolidColorBrush(Color.Parse("#6DCC8E"));
                HideHomeSpeedTrace();
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.HomeTraffic", ex);
            }
        }

        private void RefreshHomeTraffic()
        {
            try
            {
                if (displayedConnectionState != ConnectionState.Running)
                {
                    StopHomeTraffic();
                    return;
                }

                TextBlock? traffic = this.FindControl<TextBlock>("HomeTrafficText");
                if (traffic == null)
                    return;

                AndroidConnectionNotificationManager.LiveTrafficSnapshot sample =
                    AndroidConnectionNotificationManager.ReadLiveTraffic();
                long bytesPerSec = Math.Max(0, sample.RxPerSec) + Math.Max(0, sample.TxPerSec);
                Color speedColor = SpeedColor(bytesPerSec);
                SolidColorBrush speedBrush = new(speedColor);
                traffic.Text = sample.Text;
                traffic.Foreground = speedBrush;

                ProgressBar? bar = this.FindControl<ProgressBar>("HomeConnectProgress");
                if (bar != null)
                {
                    bar.IsVisible = true;
                    bar.Value = 100;
                    bar.Foreground = speedBrush;
                }

                if (sample.TunPresent)
                {
                    homeTunSeen = true;
                    homeTunMissingLatched = false;
                }
                else if (homeTunSeen && !homeTunMissingLatched)
                {
                    homeTunMissingLatched = true;
                    NoteHomeFault("Lang.Home.Glitch.NoTunnel");
                }

                bool fault = homeFaultPending;
                homeFaultPending = false;
                PushHomeSpeedSample(bytesPerSec, fault);
                NoteOpenFluxThroughput(bytesPerSec);
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.HomeTraffic", ex);
            }
        }

        private void NoteOpenFluxThroughput(long bytesPerSec)
        {
            try
            {
                if (!IsOpenFluxProfileActive())
                {
                    openFluxSlowSamples = 0;
                    openFluxSessionStartMs = 0;
                    return;
                }

                if (openFluxSessionStartMs == 0)
                    openFluxSessionStartMs = System.Environment.TickCount64;

                // Give the transport 30 seconds to settle before judging it.
                if (System.Environment.TickCount64 - openFluxSessionStartMs < 12000)
                    return;

                if (bytesPerSec >= 20000)
                {
                    openFluxSlowSamples = 0;
                    return;
                }

                openFluxSlowSamples++;
                if (openFluxSlowSamples < 3)
                    return;

                openFluxSlowSamples = 0;
                DiagnosticLog.Write("OpenFlux", "Transport stays below 20 KB/s; the relay is throttling this session");
                SetStatus("OpenFlux: transport is throttled (429), slow session");
                NoteHomeFault("Lang.Home.Glitch.Probe");

                // A throttled transport is worse than no transport: switch back to the last
                // working node so the user keeps a usable tunnel instead of a dead session.
                if (!openFluxFallbackTried)
                {
                    string fallback = ReadLastNode();
                    if (!string.IsNullOrWhiteSpace(fallback))
                    {
                        openFluxFallbackTried = true;
                        DiagnosticLog.Write("OpenFlux", $"Falling back to {System.IO.Path.GetFileName(fallback)}");
                        _ = Dispatcher.UIThread.InvokeAsync(async () =>
                        {
                            try
                            {
                                settingsHandler.UpdateCurrentConfigPath(fallback);
                                UpdateCurrentConfigSummary();
                                await RestartConnectionAfterSettingsChangeAsync();
                            }
                            catch (Exception ex)
                            {
                                DiagnosticLog.WriteException("MainView.OpenFluxFallback", ex);
                            }
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.NoteOpenFluxThroughput", ex);
            }
        }

        private void NoteTunnelProbeFailure()
        {
            tunnelProbeFailures++;
            if (tunnelProbeFailures < 2)
                return;

            // On mobile a node can come up but carry nothing; move to the next local config
            // instead of restarting the same dead one.
            if (TryFailoverToNextGeneralConfig())
                return;

            long now = System.Environment.TickCount64;
            if (lastTunnelRecoveryMs != 0 && now - lastTunnelRecoveryMs > 600000)
                tunnelRecoveriesInWindow = 0;

            if (tunnelRecoveriesInWindow >= 2)
                return;

            tunnelProbeFailures = 0;
            tunnelRecoveriesInWindow++;
            lastTunnelRecoveryMs = now;
            DiagnosticLog.Write("Run", "Tunnel probes keep failing on a live interface; restarting the session");

            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    if (IsConnectionActive())
                        _ = RestartConnectionAfterSettingsChangeAsync();
                }
                catch (Exception ex)
                {
                    DiagnosticLog.WriteException("MainView.NoteTunnelProbeFailure", ex);
                }
            });
        }

        private bool TryFailoverToNextGeneralConfig()
        {
            try
            {
                if (generalFailoverSteps >= 3)
                    return false;

                if (IsOpenFluxProfileActive()
                    || IsCurrentConfigTor()
                    || GoidaProfilePaths.IsMarker(settingsHandler.UserSettings.GetCurrentConfigPath()))
                    return false;

                List<Config> configs = configHandler.GetAllGeneralConfigs();
                if (configs.Count < 2)
                    return false;

                string current = settingsHandler.UserSettings.GetCurrentConfigPath();
                generalFailoverTried.Add(current);

                Config? next = configs.FirstOrDefault(config =>
                    !generalFailoverTried.Contains(config.Path) && System.IO.File.Exists(config.Path));
                if (next == null)
                    return false;

                generalFailoverSteps++;
                generalFailoverTried.Add(next.Path);
                tunnelProbeFailures = 0;
                DiagnosticLog.Write("Failover", $"Repeated probe failures; switching to {next.Name}");

                Dispatcher.UIThread.Post(() =>
                {
                    try
                    {
                        PendingConfigPath = next.Path;
                        OnRunClick(null, new RoutedEventArgs());
                    }
                    catch (Exception ex)
                    {
                        DiagnosticLog.WriteException("MainView.TryFailoverToNextGeneralConfig", ex);
                    }
                });

                return true;
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.TryFailoverToNextGeneralConfig", ex);
                return false;
            }
        }
        private void NoteHomeFault(string reasonKey)
        {
            string reason = Localize(reasonKey);
            homeFaultPending = true;
            bool repeat = string.Equals(homeFaultLoggedReason, reason, StringComparison.Ordinal)
                && (DateTime.UtcNow - homeFaultLoggedUtc).TotalSeconds < 20;
            if (repeat)
                return;

            homeFaultLoggedReason = reason;
            homeFaultLoggedUtc = DateTime.UtcNow;
            string line = LocalizeFormat("Lang.Home.Glitch", reason);
            DiagnosticLog.Write("Home", line);
            AppendHomeActivity(line);
        }

        private void ResetHomeSpeedTrace()
        {
            homeSpeedWrite = 0;
            homeSpeedFilled = 0;
            homeTunSeen = false;
            homeTunMissingLatched = false;
            homeFaultPending = false;
            homeFaultLoggedReason = string.Empty;
            homeFaultLoggedUtc = DateTime.MinValue;
            EnsureHomeSpeedDots();
            PaintHomeSpeedDots();
            StackPanel? host = this.FindControl<StackPanel>("HomeSpeedTrace");
            if (host != null)
                host.IsVisible = true;
        }

        private void HideHomeSpeedTrace()
        {
            StackPanel? host = this.FindControl<StackPanel>("HomeSpeedTrace");
            if (host != null)
                host.IsVisible = false;
        }

        private void EnsureHomeSpeedDots()
        {
            if (homeSpeedDots != null)
                return;

            StackPanel? host = this.FindControl<StackPanel>("HomeSpeedTrace");
            if (host == null)
                return;

            homeSpeedDots = new Border[HomeSpeedSlotCount];
            host.Children.Clear();
            for (int i = 0; i < HomeSpeedSlotCount; i++)
            {
                Border dot = new()
                {
                    Width = 7,
                    Height = 7,
                    CornerRadius = new CornerRadius(2),
                    Background = new SolidColorBrush(Color.Parse("#3A3A3A")),
                    VerticalAlignment = VerticalAlignment.Center
                };
                homeSpeedDots[i] = dot;
                host.Children.Add(dot);
            }
        }

        private void PushHomeSpeedSample(long bytesPerSec, bool fault)
        {
            homeSpeedSamples[homeSpeedWrite] = bytesPerSec;
            homeSpeedFaults[homeSpeedWrite] = fault;
            homeSpeedWrite = (homeSpeedWrite + 1) % HomeSpeedSlotCount;
            if (homeSpeedFilled < HomeSpeedSlotCount)
                homeSpeedFilled++;
            PaintHomeSpeedDots();
        }

        private void PaintHomeSpeedDots()
        {
            if (homeSpeedDots == null)
                return;

            for (int visual = 0; visual < HomeSpeedSlotCount; visual++)
            {
                int ageFromNewest = HomeSpeedSlotCount - 1 - visual;
                Border dot = homeSpeedDots[visual];
                if (ageFromNewest >= homeSpeedFilled)
                {
                    StyleHomeSpeedDot(dot, Color.Parse("#3A3A3A"), fault: false);
                    continue;
                }

                int index = (homeSpeedWrite - 1 - ageFromNewest + HomeSpeedSlotCount * 2) % HomeSpeedSlotCount;
                if (homeSpeedFaults[index])
                    StyleHomeSpeedDot(dot, Color.Parse("#FF2D2D"), fault: true);
                else
                    StyleHomeSpeedDot(dot, SpeedColor(homeSpeedSamples[index]), fault: false);
            }
        }

        private static void StyleHomeSpeedDot(Border dot, Color color, bool fault)
        {
            dot.Width = fault ? 10 : 7;
            dot.Height = fault ? 10 : 7;
            dot.CornerRadius = new CornerRadius(fault ? 5 : 2);
            dot.Background = new SolidColorBrush(color);
            dot.BorderThickness = fault ? new Thickness(1) : new Thickness(0);
            dot.BorderBrush = fault ? Brushes.White : null;
        }

        private static Color SpeedColor(long bytesPerSec)
        {
            // Quiet traffic stays amber. Red is reserved for a fault dot, so a live
            // slow tunnel does not look like a dropped connection.
            double log2 = Math.Log(Math.Max(bytesPerSec, 1), 2);
            double t = (log2 - 13.0) / 7.0;
            if (t < 0)
                t = 0;
            if (t > 1)
                t = 1;

            Color slow = Color.Parse("#F09A3A");
            Color mid = Color.Parse("#E6C15A");
            Color fast = Color.Parse("#6DCC8E");
            return t < 0.5
                ? LerpColor(slow, mid, t / 0.5)
                : LerpColor(mid, fast, (t - 0.5) / 0.5);
        }

        private static Color LerpColor(Color from, Color to, double t)
        {
            byte Mix(byte a, byte b) => (byte)Math.Round(a + (b - a) * t);
            return Color.FromRgb(Mix(from.R, to.R), Mix(from.G, to.G), Mix(from.B, to.B));
        }

        private void UpdateHomeLinkBadge(bool running)
        {
            Border badge = this.FindControl<Border>("HomeLinkBadge");
            TextBlock text = this.FindControl<TextBlock>("HomeLinkText");
            if (badge == null || text == null)
                return;

            string label = global::InvisibleGorillaXRay.Handlers.Tor.TorManager.LatestLinkLabel;
            bool tor = running && (IsCurrentConfigTor() || settingsHandler.UserSettings.GetTorSettings().GetEnabled());
            if (!tor || string.IsNullOrWhiteSpace(label))
            {
                badge.IsVisible = false;
                return;
            }

            text.Text = LocalizeFormat("Lang.Tor.Link.Badge", label);
            badge.IsVisible = true;
        }

        private void ApplyConnectionState(ConnectionState state)
        {
            bool stateChanged = displayedConnectionState != state;
            displayedConnectionState = state;
            isConnectionInfoConnected = state == ConnectionState.Running;
            if (stateChanged)
                CancelConnectionInfoLookup();

            switch (state)
            {
                case ConnectionState.Starting:
                    SetHeroWifiPulse(false);
                    StopHomeTraffic();
                    ConnectionHeroGlowBorder.IsVisible = false;
                    StoppedHeroIconShape.IsVisible = true;
                    RunningHeroIconShape.IsVisible = false;
                    ConnectionStateIndicatorDot.Background = StartingBrush;
                    ConnectionStateTitleText.Text = Localize("Lang.Status.WaitForRun");
                    ConnectionStateSubtitleText.Text = Localize("Lang.Android.Home.Subtitle.Starting");
                    SetHomeProgress(28, ConnectionStateSubtitleText.Text);
                    ShowLiveConnectionCard(tracking: true);
                    return;

                case ConnectionState.Running:
                    ConnectionHeroGlowBorder.IsVisible = true;
                    SetHeroWifiPulse(true);
                    StoppedHeroIconShape.IsVisible = false;
                    RunningHeroIconShape.IsVisible = true;
                    ConnectionStateIndicatorDot.Background = RunningBrush;
                    ConnectionStateTitleText.Text = Localize("Lang.Status.Running");
                    ConnectionStateSubtitleText.Text = Localize("Lang.Android.Home.Subtitle.Running");
                    SetHomeProgress(100, ConnectionStateSubtitleText.Text);
                    UpdateHomeLinkBadge(true);
                    StartHomeTraffic();
                    ShowLiveConnectionCard(tracking: true);
                    break;

                default:
                    SetHeroWifiPulse(false);
                    StopHomeTraffic();
                    SetHomeProgress(0, string.Empty);
                    ConnectionHeroGlowBorder.IsVisible = false;
                    StoppedHeroIconShape.IsVisible = true;
                    RunningHeroIconShape.IsVisible = false;
                    ConnectionStateIndicatorDot.Background = StoppedBrush;
                    ConnectionStateTitleText.Text = Localize("Lang.Status.Stopped");
                    ConnectionStateSubtitleText.Text = Localize("Lang.Android.Home.Subtitle.Stopped");
                    UpdateHomeLinkBadge(false);
                    if (connectionInfoTimer != null)
                        connectionInfoTimer.Interval = TimeSpan.FromSeconds(45);
                    lastOpenFluxGeo = null;
                    lastOpenFluxGeoIp = string.Empty;
                    StopGoidaLiveHealthMonitor();
                    if (stateChanged)
                    {
                        ShowLiveConnectionCard(tracking: false);
                        ScheduleConnectionInfoRefresh(TimeSpan.FromSeconds(1));
                    }
                    return;
            }

            ScheduleConnectionInfoRefresh(TimeSpan.FromSeconds(1));

            if (IsGoidaProfileActive())
                goidaSwitchGraceUntil = DateTime.UtcNow.AddSeconds(20);
            connectionInfoTimer!.Interval = IsGoidaProfileActive()
                ? TimeSpan.FromSeconds(8)
                : TimeSpan.FromSeconds(45);
            StartGoidaLiveHealthMonitor();
        }

        private bool TryPauseForNativeTest()
        {
            if (!IsConnectionActive())
                return false;

            resumeServerAfterNativeTest = true;
            void RequestStop()
            {
                if (!isStopWorkerBusy && StopActionButton.IsVisible)
                    OnStopClick(null, new RoutedEventArgs());
            }

            if (Dispatcher.UIThread.CheckAccess())
                RequestStop();
            else
                Dispatcher.UIThread.Post(RequestStop);

            // Never sleep on the Android/Avalonia UI thread вЂ” that is the ANR dialog.
            if (Dispatcher.UIThread.CheckAccess())
                return false;

            DateTime deadline = DateTime.UtcNow.AddSeconds(15);
            while (DateTime.UtcNow < deadline)
            {
                if (!isRunWorkerBusy
                    && !AndroidVpnServiceController.IsRunning
                    && !AndroidVpnServiceController.IsStopping)
                    return true;

                Thread.Sleep(50);
            }

            resumeServerAfterNativeTest = false;
            return false;
        }

        private void TryResumeAfterNativeTest()
        {
            if (!resumeServerAfterNativeTest || IsConnectionActive())
                return;

            resumeServerAfterNativeTest = false;
            Dispatcher.UIThread.Post(() =>
            {
                if (!isRunWorkerBusy && !AndroidVpnServiceController.IsRunning)
                    OnRunClick(null, new RoutedEventArgs());
            });
        }

        private void InitializeConnectionInfo()
        {
            connectionInfoTimer?.Stop();
            connectionInfoTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(45)
            };
            connectionInfoTimer.Tick += (_, _) => _ = RefreshConnectionInfoAsync();
            connectionInfoTimer.Start();
            _ = RefreshConnectionInfoAsync();
        }

        private void ScheduleConnectionInfoRefresh(TimeSpan delay)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(delay).ConfigureAwait(false);
                    await RefreshConnectionInfoAsync().ConfigureAwait(false);
                }
                catch
                {
                }
            });
        }

        private void EnsureBaselineBeforeConnect()
        {
            if (!string.IsNullOrWhiteSpace(baselineIp) || IsOpenFluxProfileActive())
                return;

            _ = Task.Run(async () =>
            {
                try
                {
                    ConnectionInfo info = await connectionInfoService
                        .LookupAsync(null, CancellationToken.None)
                        .ConfigureAwait(false);
                    if (info.Ok && !string.IsNullOrWhiteSpace(info.Ip))
                        baselineIp = info.Ip;
                }
                catch (Exception ex)
                {
                    DiagnosticLog.WriteException("MainView.EnsureBaselineBeforeConnect", ex);
                }
            });
        }

        private void OnAppForegroundChanged(bool foreground)
        {
            if (!foreground)
            {
                try { connectionInfoLookupCancellation?.Cancel(); } catch { }
                try { connectionInfoTimer?.Stop(); } catch { }
                return;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(1500).ConfigureAwait(false);
                    if (!global::InvisibleGorillaXRay.Android.MainActivity.IsInForeground)
                        return;
                    if (isStopWorkerBusy)
                        return;
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!global::InvisibleGorillaXRay.Android.MainActivity.IsInForeground)
                            return;
                        if (isStopWorkerBusy)
                            return;
                        try { connectionInfoTimer?.Start(); } catch { }
                        _ = RefreshConnectionInfoAsync();
                    }, DispatcherPriority.Background);
                }
                catch
                {
                }
            });
        }

        private void CancelConnectionInfoLookup()
        {
            System.Threading.Interlocked.Increment(ref connectionInfoGeneration);
            try { connectionInfoLookupCancellation?.Cancel(); } catch { }
        }

        private string CurrentConnectionModeText()
        {
            try
            {
                UserSettings settings = settingsHandler.UserSettings;
                string outbound = ConnectionProbe.DetectOutboundProtocol(settings.GetCurrentConfigPath());
                return ConnectionProbe.DescribeMode(
                    settings.GetMode(),
                    settings.GetProtocol(),
                    settings.GetTorSettings(),
                    outbound);
            }
            catch
            {
                return string.Empty;
            }
        }

        private void ApplyConnectionModeLine()
        {
            if (!isConnectionInfoConnected)
            {
                ConnectionInfoModeText.Text = string.Empty;
                return;
            }

            string mode = CurrentConnectionModeText();
            ConnectionInfoModeText.Text = string.IsNullOrEmpty(mode)
                ? string.Empty
                : $"{Localize("Lang.ConnectionInfo.Mode")} {mode}";
        }

        private void ShowLiveConnectionCard(bool tracking)
        {
            ConnectionInfoLocationText.Text = string.Empty;
            ConnectionInfoOrgText.Text = string.Empty;
            ConnectionInfoDotControl.Background = AvailabilityPendingBrush;
            if (!tracking)
            {
                ConnectionInfoModeText.Text = string.Empty;
                ConnectionInfoIpText.Text = "вЂ”";
                ConnectionInfoVerdictText.Text = Localize("Lang.ConnectionInfo.Idle");
                return;
            }

            ApplyConnectionModeLine();
            ConnectionInfoIpText.Text = Localize("Lang.ConnectionInfo.Checking");
            ConnectionInfoVerdictText.Text = Localize("Lang.ConnectionInfo.Checking");
        }

        private async Task RefreshConnectionInfoAsync()
        {
            if (!global::InvisibleGorillaXRay.Android.MainActivity.IsInForeground)
            {
                System.Threading.Interlocked.Exchange(ref connectionInfoRefreshPending, 1);
                return;
            }

            if (System.Threading.Interlocked.CompareExchange(ref connectionInfoRefreshBusy, 1, 0) != 0)
            {
                System.Threading.Interlocked.Exchange(ref connectionInfoRefreshPending, 1);
                return;
            }

            try
            {
                System.Threading.Interlocked.Exchange(ref connectionInfoRefreshPending, 0);
                if (Dispatcher.UIThread.CheckAccess())
                    await Task.Run(RefreshConnectionInfoBodyAsync).ConfigureAwait(false);
                else
                    await RefreshConnectionInfoBodyAsync().ConfigureAwait(false);
            }
            finally
            {
                System.Threading.Interlocked.Exchange(ref connectionInfoRefreshBusy, 0);
                if (System.Threading.Interlocked.Exchange(ref connectionInfoRefreshPending, 0) == 1
                    && global::InvisibleGorillaXRay.Android.MainActivity.IsInForeground)
                {
                    Dispatcher.UIThread.Post(() => { _ = RefreshConnectionInfoAsync(); });
                }
            }
        }

        private async Task RefreshConnectionInfoBodyAsync()
        {
            int generation = System.Threading.Volatile.Read(ref connectionInfoGeneration);
            bool connected = isConnectionInfoConnected;
            bool StillCurrent() =>
                generation == System.Threading.Volatile.Read(ref connectionInfoGeneration)
                && connected == isConnectionInfoConnected;

            CancellationTokenSource lookup = new CancellationTokenSource();
            CancellationTokenSource? previous = System.Threading.Interlocked.Exchange(ref connectionInfoLookupCancellation, lookup);
            try { previous?.Cancel(); } catch { }
            if (!StillCurrent())
            {
                lookup.Cancel();
                return;
            }

            CancellationToken token = lookup.Token;

            if (connected && IsOpenFluxProfileActive())
            {
                if (lastOpenFluxGeo != null)
                {
                    ConnectionInfo cached = lastOpenFluxGeo;
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (StillCurrent())
                            ApplyConnectionInfo(cached);
                    });
                    return;
                }

                ConnectionInfo? openFluxInfo = await TryLookupOpenFluxExitIpAsync(token).ConfigureAwait(false);
                if (!StillCurrent() || token.IsCancellationRequested)
                    return;
                Dispatcher.UIThread.Post(() =>
                {
                    if (!StillCurrent())
                        return;
                    if (openFluxInfo != null)
                    {
                        connectionInfoFailureRetries = 0;
                        ApplyConnectionInfo(openFluxInfo);
                    }
                    else
                    {
                        ApplyOpenFluxConnectedWithoutLocation();
                        if (connectionInfoFailureRetries < 3)
                        {
                            connectionInfoFailureRetries++;
                            ScheduleConnectionInfoRefresh(TimeSpan.FromSeconds(6));
                        }
                    }
                });
                return;
            }

            // The Android app excludes itself from its own VpnService, so a direct request
            // always leaks the real ISP IP. When connected, probe through the running xray
            // local SOCKS listener so the reported IP matches the actual tunnel exit.
            IWebProxy probeProxy = null;
            try
            {
                UserSettings settings = settingsHandler.UserSettings;
                if (connected)
                    probeProxy = core.CreateActiveProbeProxy();
                isConnectionInfoTor = settings.GetTorSettings().GetEnabled();
            }
            catch
            {
            }

            Dispatcher.UIThread.Post(() =>
            {
                if (!StillCurrent())
                    return;
                ApplyConnectionModeLine();
                string shownIp = ConnectionInfoIpText.Text ?? string.Empty;
                bool hasLiveIp = shownIp.Length > 6
                    && shownIp.IndexOf('.') > 0
                    && !string.Equals(shownIp, Localize("Lang.ConnectionInfo.Checking"), StringComparison.Ordinal)
                    && !string.Equals(shownIp, Localize("Lang.ConnectionInfo.Unknown"), StringComparison.Ordinal);
                if (hasLiveIp)
                    return;
                ConnectionInfoDotControl.Background = AvailabilityPendingBrush;
                ConnectionInfoVerdictText.Text = Localize("Lang.ConnectionInfo.Checking");
                ConnectionInfoIpText.Text = Localize("Lang.ConnectionInfo.Checking");
            });

            if (!StillCurrent())
                return;

            if (connected && probeProxy == null)
            {
                if (connectionInfoProxyWaitRetries < ConnectionInfoMaxProxyWaitRetries)
                {
                    connectionInfoProxyWaitRetries++;
                    ScheduleConnectionInfoRefresh(TimeSpan.FromSeconds(2));
                    return;
                }

                // A young mobile session can take a while before the local proxy accepts
                // connections; keep retrying instead of declaring the tunnel unavailable.
                long proxyAgeMs = sessionStartedMs == 0 ? long.MaxValue : System.Environment.TickCount64 - sessionStartedMs;
                if (proxyAgeMs < 120000)
                {
                    DiagnosticLog.Write(
                        "ConnectionInfo",
                        "Local proxy is not accepting connections yet; retrying while the session warms up");
                    ScheduleConnectionInfoRefresh(TimeSpan.FromSeconds(3));
                    return;
                }

                connectionInfoProxyWaitRetries = 0;
                Dispatcher.UIThread.Post(() =>
                {
                    if (!StillCurrent())
                        return;
                    ConnectionInfoDotControl.Background = AvailabilityErrorBrush;
                    ConnectionInfoIpText.Text = Localize("Lang.ConnectionInfo.Unknown");
                    ConnectionInfoLocationText.Text = string.Empty;
                    ConnectionInfoOrgText.Text = string.Empty;
                    ConnectionInfoVerdictText.Text = Localize("Lang.ConnectionInfo.TunnelProbeUnavailable");
                    NoteHomeFault("Lang.Home.Glitch.Probe");
                });
                return;
            }

            connectionInfoProxyWaitRetries = 0;

            ConnectionInfo info;
            if (connected)
            {
                // Five seconds is fine on Wi-Fi but not on cellular, where the first TLS
                // handshake through a fresh tunnel regularly takes longer. A short probe made
                // healthy sessions look dead ("no connection") while traffic was flowing.
                bool mobileNow = IsMobileNetworkNow();
                int probeSeconds = isConnectionInfoTor ? 30 : (mobileNow ? 14 : 5);
                ConnectionInfo tunnelInfo = await connectionInfoService
                    .LookupThroughTunnelAsync(probeProxy!, token, probeSeconds)
                    .ConfigureAwait(false);
                if (!StillCurrent() || token.IsCancellationRequested)
                    return;

                if (!tunnelInfo.Ok)
                {
                    NoteTunnelProbeFailure();

                    // While a session is still warming up (mobile needs 40-60 s), retry quietly
                    // instead of painting a failure the user does not actually have.
                    long ageMs = sessionStartedMs == 0 ? long.MaxValue : System.Environment.TickCount64 - sessionStartedMs;
                    int warmupRetries = mobileNow ? 15 : 4;
                    if (ageMs < 90000 && connectionInfoFailureRetries < warmupRetries)
                    {
                        connectionInfoFailureRetries++;
                        DiagnosticLog.Write(
                            "ConnectionInfo",
                            $"Tunnel probe failed {connectionInfoFailureRetries}/{warmupRetries} while warming up ({tunnelInfo.Error}); retrying");
                        ScheduleConnectionInfoRefresh(TimeSpan.FromSeconds(6));
                        return;
                    }

                    Dispatcher.UIThread.Post(() =>
                    {
                        if (StillCurrent())
                            ApplyConnectionInfo(tunnelInfo);
                    });
                    return;
                }

                connectionInfoFailureRetries = 0;

                tunnelProbeFailures = 0;

                ConnectionInfo directInfo = await connectionInfoService
                    .LookupAsync(null, token)
                    .ConfigureAwait(false);
                if (!StillCurrent() || token.IsCancellationRequested)
                    return;

                if (directInfo.Ok
                    && !string.IsNullOrWhiteSpace(baselineIp)
                    && string.Equals(directInfo.Ip, tunnelInfo.Ip, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(baselineIp, tunnelInfo.Ip, StringComparison.OrdinalIgnoreCase))
                {
                    DiagnosticLog.Write(
                        "ConnectionInfo",
                        "Tunnel probe returned the same IP as the direct ISP baseline; retrying via SOCKS");
                    if (connectionInfoFailureRetries < ConnectionInfoMaxFailureRetries)
                    {
                        connectionInfoFailureRetries++;
                        ScheduleConnectionInfoRefresh(TimeSpan.FromSeconds(4));
                        return;
                    }
                }

                info = tunnelInfo;
            }
            else
            {
                info = await connectionInfoService.LookupAsync(null, token).ConfigureAwait(false);
                if (!StillCurrent() || token.IsCancellationRequested)
                    return;
            }

            Dispatcher.UIThread.Post(() =>
            {
                if (StillCurrent())
                    ApplyConnectionInfo(info);
            });
        }

        private void ApplyConnectionInfo(ConnectionInfo info)
        {
            if (!info.Ok)
            {
                // OpenFlux mux is a single pipe. Retrying ipify through it while a video
                // is playing freezes both the page and this UI. Keep the last good IP.
                if (IsOpenFluxProfileActive())
                {
                    if (!string.IsNullOrWhiteSpace(ConnectionInfoIpText.Text)
                        && !string.Equals(ConnectionInfoIpText.Text, Localize("Lang.ConnectionInfo.Checking"), StringComparison.Ordinal)
                        && !string.Equals(ConnectionInfoIpText.Text, Localize("Lang.ConnectionInfo.Unknown"), StringComparison.Ordinal)
                        && !string.Equals(ConnectionInfoIpText.Text, "вЂ”", StringComparison.Ordinal))
                        return;
                    ApplyOpenFluxConnectedWithoutLocation();
                    return;
                }

                // A failed lookup must not leave a permanently stale "unknown location" in the
                // widget. Retry a few times with a short backoff so a transient network hiccup
                // (common right after start or right after the tunnel comes up) self-heals.
                bool hardProbeFailure = string.Equals(info.Error, "SSL", StringComparison.OrdinalIgnoreCase)
                    || (info.Error != null && info.Error.StartsWith("HTTP", StringComparison.OrdinalIgnoreCase));
                if (!hardProbeFailure
                    && !IsOpenFluxProfileActive()
                    && !string.Equals(info.Error, "Canceled", StringComparison.OrdinalIgnoreCase)
                    && connectionInfoFailureRetries < ConnectionInfoMaxFailureRetries)
                {
                    connectionInfoFailureRetries++;
                    if (string.IsNullOrWhiteSpace(ConnectionInfoIpText.Text)
                        || string.Equals(ConnectionInfoIpText.Text, Localize("Lang.ConnectionInfo.Unknown"), StringComparison.Ordinal))
                        ConnectionInfoIpText.Text = Localize("Lang.ConnectionInfo.Checking");
                    ConnectionInfoVerdictText.Text = Localize("Lang.ConnectionInfo.Checking");
                    ScheduleConnectionInfoRefresh(TimeSpan.FromSeconds(3));
                    return;
                }

                if (isConnectionInfoConnected && TrySwitchSubscriptionAfterProbeFailure())
                    return;

                ConnectionInfoDotControl.Background = AvailabilityErrorBrush;
                ConnectionInfoIpText.Text = Localize("Lang.ConnectionInfo.Unknown");
                ConnectionInfoLocationText.Text = string.Empty;
                ConnectionInfoOrgText.Text = string.Empty;
                ConnectionInfoVerdictText.Text = LocalizeFormat("Lang.ConnectionInfo.Error", info.Error);
                if (isConnectionInfoConnected)
                    NoteHomeFault("Lang.Home.Glitch.Probe");
                return;
            }

            connectionInfoFailureRetries = 0;
            subscriptionFailoverSteps = 0;
            subscriptionFailoverTried.Clear();
            ApplyConnectionModeLine();

            if (string.IsNullOrWhiteSpace(baselineIp) && !isConnectionInfoConnected)
                baselineIp = info.Ip;

            bool exposed = isConnectionInfoConnected
                && !string.IsNullOrWhiteSpace(baselineIp)
                && string.Equals(baselineIp, info.Ip, StringComparison.OrdinalIgnoreCase);
            bool tunnelOk = !isConnectionInfoConnected
                || !exposed;
            lastTunnelCheckOk = isConnectionInfoConnected ? tunnelOk : null;

            ConnectionInfoDotControl.Background = isConnectionInfoConnected && tunnelOk
                ? AvailabilitySuccessBrush
                : isConnectionInfoConnected
                    ? AvailabilityErrorBrush
                    : AvailabilityPendingBrush;

            ConnectionInfoIpText.Text = info.LatencyMs > 0
                ? $"{info.Ip} \u00B7 {info.LatencyMs} \u043C\u0441"
                : info.Ip;
            // The app font has no flag glyphs, so an emoji flag renders as a box.
            // The ISO code is readable on every device.
            string flag = string.IsNullOrWhiteSpace(info.CountryCode)
                ? string.Empty
                : $"{info.CountryCode.Trim().ToUpperInvariant()}" + " \u00B7 ";
            string place = !string.IsNullOrWhiteSpace(info.PlaceLine) ? info.PlaceLine : info.CountryName;
            string countrySuffix = !string.IsNullOrWhiteSpace(info.PlaceLine) && !string.IsNullOrWhiteSpace(info.CountryName)
                ? $"\n{info.CountryName}"
                : string.Empty;
            ConnectionInfoLocationText.Text = string.IsNullOrWhiteSpace(place)
                ? string.Empty
                : $"{flag}{place}{countrySuffix}";
            ConnectionInfoOrgText.Text = string.IsNullOrWhiteSpace(info.Org) ? "вЂ”" : info.Org;

            if (!isConnectionInfoConnected)
            {
                baselineIp = info.Ip;
                ConnectionInfoVerdictText.Text = Localize("Lang.ConnectionInfo.Idle");
            }
            else if (tunnelOk)
            {
                ConnectionInfoVerdictText.Text = (isConnectionInfoTor
                    ? Localize("Lang.ConnectionInfo.ProtectedTor")
                    : Localize("Lang.ConnectionInfo.Protected"))
                    + (info.LatencyMs > 0 ? $" \u00B7 {info.LatencyMs} \u043C\u0441" : string.Empty);
                consecutiveTunnelFailures = 0;
                generalFailoverSteps = 0;
                generalFailoverTried.Clear();

                // Keep the link latency fresh while the tunnel is up.
                ScheduleConnectionInfoRefresh(TimeSpan.FromSeconds(30));
            }
            else
            {
                ConnectionInfoVerdictText.Text = Localize("Lang.ConnectionInfo.Exposed");
                NoteHomeFault("Lang.Home.Glitch.Exposed");
                RegisterTunnelFailure();
            }

            if (GoidaSectionScroll.IsVisible || IsGoidaProfileActive())
                SafeRefreshGoidaSummary();
        }

        private void ShowSection(NavigationSection section)
        {
            try { CloseAppRulesEditor(); } catch { }
            try { CloseAppPicker(); } catch { }

            HomeSectionScroll.IsVisible = section == NavigationSection.Home;
            ServersSectionScroll.IsVisible = section == NavigationSection.Servers;
            GoidaSectionScroll.IsVisible = section == NavigationSection.Goida;
            SettingsSectionScroll.IsVisible = section == NavigationSection.Settings;

            if (section != NavigationSection.Servers)
                SetConfigShareVisible(false);

            // Nav buttons stay clickable at all times; the active section is shown with a
            // highlight ring instead of disabling the button (which used to dim it to the
            // point of looking broken/non-clickable).
            HomeNavRingBorder.IsVisible = section == NavigationSection.Home;
            GoidaNavRingBorder.IsVisible = section == NavigationSection.Goida;
            SettingsNavRingBorder.IsVisible = section == NavigationSection.Settings;
        }

        private void ShowServerTab(ServerTab tab)
        {
            ConfigurationsContentPanel.IsVisible = tab == ServerTab.Configurations;
            SubscriptionsContentPanel.IsVisible = tab == ServerTab.Subscriptions;
            ConfigurationsTabNavButton.Background = tab == ServerTab.Configurations
                ? GetBrushResource("SurfaceBright", Brushes.Gray)
                : GetBrushResource("SurfaceLight", Brushes.Transparent);
            SubscriptionsTabNavButton.Background = tab == ServerTab.Subscriptions
                ? GetBrushResource("SurfaceBright", Brushes.Gray)
                : GetBrushResource("SurfaceLight", Brushes.Transparent);
            ConfigurationsTabNavButton.FontWeight = tab == ServerTab.Configurations
                ? FontWeight.SemiBold
                : FontWeight.Normal;
            SubscriptionsTabNavButton.FontWeight = tab == ServerTab.Subscriptions
                ? FontWeight.SemiBold
                : FontWeight.Normal;
        }

        private void SetAdvancedImportVisible(bool isVisible)
        {
            isShowingAdvancedImport = isVisible;
            AdvancedImportContainer.IsVisible = isVisible;
            AdvancedImportToggleActionButton.Content = isVisible
                ? Localize("Lang.Android.Server.HideAdvancedTools")
                : Localize("Lang.Android.Server.ShowAdvancedTools");
        }

        private void SetConfigShareVisible(bool isVisible)
        {
            ConfigShareActionSheet.IsVisible = isVisible;
            if (!isVisible)
                pendingConfigShare = null;
        }

        private void ClearSubscriptionEditor()
        {
            SubscriptionRemarkInput.Text = string.Empty;
            SubscriptionLinkInput.Text = string.Empty;
        }

        private void RequestConfigLinkFocus()
        {
            RequestControlFocus(ConfigLinkInput);
        }

        private void RequestSubscriptionLinkFocus()
        {
            RequestControlFocus(SubscriptionLinkInput);
        }

        private void RequestControlFocus(Control control)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!control.IsVisible)
                    return;

                control.Focus();
                if (control is TextBox textBox)
                    textBox.CaretIndex = textBox.Text?.Length ?? 0;
            }, DispatcherPriority.Background);
        }

        private int FindSubscriptionGroupIndexForCurrentConfig()
        {
            string? currentDirectory = System.IO.Path.GetDirectoryName(settingsHandler.UserSettings.GetCurrentConfigPath());
            if (string.IsNullOrWhiteSpace(currentDirectory))
                return -1;

            return subscriptionGroups.FindIndex(group =>
                string.Equals(group.Directory.FullName, currentDirectory, StringComparison.OrdinalIgnoreCase));
        }

        private void UpdateSubscriptionActionAvailability()
        {
            bool hasSelectedSubscription = selectedSubscription != null;
            SubscriptionGroupSelector.IsEnabled = subscriptionGroups.Count > 0;
            CheckSubscriptionActionButton.IsEnabled = hasSelectedSubscription;
            RefreshSubscriptionActionButton.IsEnabled = hasSelectedSubscription;
            ShareSubscriptionActionButton.IsEnabled = hasSelectedSubscription;
            SubscriptionAppRulesActionButton.IsEnabled = hasSelectedSubscription;
            DeleteSubscriptionActionButton.IsEnabled = hasSelectedSubscription;
        }

        private bool TrySelectConfigByPath(string path, bool showStatus = false)
        {
            if (string.IsNullOrWhiteSpace(path))
                return false;

            try
            {
                // The OpenFlux marker is only a valid pick once a document URL has been
                // applied; otherwise the app showed "Selected config: OpenFlux" and then
                // failed to load it.
                if (OpenFluxProfilePaths.IsMarker(path)
                    && string.IsNullOrWhiteSpace(settingsHandler.UserSettings.GetOpenFluxProfile().DocUrl))
                {
                    string fallback = FindFirstUsableConfig();
                    DiagnosticLog.Write("MainView", "OpenFlux has no document; keeping a plain config");
                    if (string.IsNullOrWhiteSpace(fallback) || string.Equals(fallback, path, StringComparison.OrdinalIgnoreCase))
                        return false;

                    path = fallback;
                }

                Config? selectedConfig = null;

                if (GoidaProfilePaths.IsMarker(path))
                {
                    WithGoidaConnectionRestartSuppressed(() =>
                    {
                        ActivateGoidaProfileForSelection();
                        settingsHandler.UpdateCurrentConfigPath(path);
                        selectedConfig = configHandler.GetCurrentConfig();
                    });
                }
                else
                {
                    DeactivateGoidaProfileForSelection();
                    settingsHandler.UpdateCurrentConfigPath(path);
                    selectedConfig = configHandler.GetCurrentConfig();
                }

                if (selectedConfig == null)
                    return false;

                // An explicit pick wins over the automatic one: otherwise the fastest-node
                // selection quietly replaces the node the user just chose.
                if (selectedConfig.Group == GroupType.SUBSCRIPTION
                    && settingsHandler.UserSettings.GetAutoSelectBest())
                {
                    UserSettings live = settingsHandler.UserSettings;
                    live.IsAutoSelectBest = false;
                    settingsHandler.UpdateUserSettings(live);
                    ApplyAutoBestUi();
                    DiagnosticLog.Write("Auto", $"disabled after manual pick {System.IO.Path.GetFileName(path)}");
                }

                ApplyTorStateForSelectedConfig(path);
                ApplyOpenFluxPanel();

                UpdateCurrentConfigSummary();
                UpdateRuntimeSummary();
                RefreshConfigs();
                RefreshSubscriptions();
                ShowServerTab(selectedConfig.Group == GroupType.SUBSCRIPTION
                    ? ServerTab.Subscriptions
                    : ServerTab.Configurations);

                if (showStatus)
                    SetStatus(LocalizeFormat("Lang.Android.Status.SelectedConfig", DisplayConfigName(selectedConfig.Name)));

                return true;
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.TrySelectConfigByPath", ex);
                SetStatus(ex.Message);
                return false;
            }
        }

        /// <summary>
        /// The Tor card with no saved addresses gets the built-in snowflake line.
        /// Addresses the user already saved, including several of them, stay as they are.
        /// </summary>
        private void RefreshBuiltinTorBridgesIfSelected()
        {
            string path = settingsHandler.UserSettings.GetCurrentConfigPath();
            if (!TorProfilePaths.IsMarker(path))
                return;

            UserSettings current = settingsHandler.UserSettings;
            TorSettings tor = current.GetTorSettings();
            tor.Enabled = true;
            tor.Mode = TorMode.ONLY_TOR;
            if (tor.GetBridgeType() == BridgeType.NONE || tor.GetBridgeLines().Count == 0)
            {
                tor.BridgeType = BridgeType.SNOWFLAKE;
                tor.BridgeLines = DefaultBridges.ForType(BridgeType.SNOWFLAKE);
            }

            current.Tor = tor;
            settingsHandler.UpdateUserSettings(current);
        }

        /// <summary>
        /// Selecting the Tor card turns on the method stored on that profile. Selecting any other
        /// server turns Tor off. Empty or broken built-in lines are replaced with the current
        /// snowflake pair; a method the user picked on the card is kept.
        /// </summary>
        private void ApplyTorStateForSelectedConfig(string path)
        {
            UserSettings current = settingsHandler.UserSettings;
            TorSettings tor = current.GetTorSettings();

            if (TorProfilePaths.IsMarker(path))
            {
                tor.Enabled = true;
                tor.Mode = TorMode.ONLY_TOR;
                if (tor.GetBridgeType() == BridgeType.NONE || tor.GetBridgeLines().Count == 0)
                {
                    tor.BridgeType = BridgeType.SNOWFLAKE;
                    tor.BridgeLines = DefaultBridges.ForType(BridgeType.SNOWFLAKE);
                }
            }
            else
            {
                TorProfile? profile = current.FindTorProfileByPath(path);
                if (profile != null)
                {
                    tor.Enabled = true;
                    tor.Mode = profile.Mode;
                    if (profile.GetSocksPort() > 0)
                        tor.SocksPort = profile.GetSocksPort();
                    ActivateSetForLines(tor, profile.BridgeType, profile.GetBridgeLines());
                }
                else if (tor.Enabled)
                {
                    tor.Enabled = false;
                }
            }

            current.Tor = tor;
            settingsHandler.UpdateUserSettings(current);
            ApplyTorEditorPanel();
        }

        private static void ActivateSetForLines(TorSettings tor, BridgeType type, IList<string> lines)
        {
            tor.EnsureSets();
            List<string> copy = TorBridgeSet.CopyLines(lines);
            BridgeType inferred = TorBridgeSet.InferType(copy);
            if (inferred != BridgeType.NONE)
                type = inferred;

            foreach (TorBridgeSet set in tor.GetSets())
            {
                List<string> existing = set.GetBridgeLines();
                if (existing.Count != copy.Count)
                    continue;
                bool same = true;
                for (int i = 0; i < copy.Count; i++)
                {
                    if (!string.Equals(existing[i], copy[i], StringComparison.Ordinal))
                    {
                        same = false;
                        break;
                    }
                }
                if (!same)
                    continue;
                tor.ApplyToSet(set.Id, type, copy);
                tor.SelectSet(set.Id);
                return;
            }

            tor.AddSet(type, copy);
        }

        /// <summary>
        /// Creates a switchable Tor bridge profile (a minimal Tor-only Xray config file that shows up
        /// in the server list) from a set of pasted/fetched bridge lines, and returns its config path.
        /// </summary>
        private string CreateTorBridgeProfile(BridgeType bridgeType, List<string> bridgeLines)
        {
            List<string> cleaned = (bridgeLines ?? new List<string>())
                .Where(line => !string.IsNullOrWhiteSpace(line))
                .Select(line => line.Trim())
                .ToList();

            int socksPort = settingsHandler.UserSettings.GetTorSettings().GetSocksPort();
            string remark = MakeUniqueConfigRemark($"Tor bridge ({DescribeBridgeShort(bridgeType)})");

            configHandler.CreateConfig(remark, TorConfigBuilder.BuildTorOnlyConfig(socksPort));

            Config? created = configHandler.GetAllGeneralConfigs().LastOrDefault(config =>
                string.Equals(config.Name, remark, StringComparison.OrdinalIgnoreCase)
                || string.Equals(System.IO.Path.GetFileNameWithoutExtension(config.Name), remark, StringComparison.OrdinalIgnoreCase));
            string path = created?.Path ?? BuildGeneralConfigPath(remark);

            UserSettings current = settingsHandler.UserSettings;
            current.GetTorProfiles().Add(new TorProfile
            {
                Name = remark,
                ConfigPath = path,
                Mode = TorMode.ONLY_TOR,
                BridgeType = bridgeType,
                BridgeLines = cleaned,
                SocksPort = socksPort,
                LastLatencyMs = -1
            });
            TorSettings tor = current.GetTorSettings();
            ActivateSetForLines(tor, bridgeType, cleaned);
            current.Tor = tor;
            settingsHandler.UpdateUserSettings(current);

            return path;
        }

        private string MakeUniqueConfigRemark(string baseRemark)
        {
            string safeBase = FileUtility.GetValidFileName(baseRemark);
            if (string.IsNullOrWhiteSpace(safeBase))
                safeBase = "Tor bridge";

            HashSet<string> existing = new(
                configHandler.GetAllGeneralConfigs()
                    .Select(config => System.IO.Path.GetFileNameWithoutExtension(config.Name)),
                StringComparer.OrdinalIgnoreCase);

            if (!existing.Contains(safeBase))
                return safeBase;

            for (int i = 2; i < 1000; i++)
            {
                string candidate = $"{safeBase} {i}";
                if (!existing.Contains(candidate))
                    return candidate;
            }

            return $"{safeBase} {Guid.NewGuid():N}".Substring(0, safeBase.Length + 6);
        }

        private static string DescribeBridgeShort(BridgeType bridgeType) => bridgeType switch
        {
            BridgeType.OBFS4 => "obfs4",
            BridgeType.SNOWFLAKE => "snowflake",
            BridgeType.MEEK_AZURE => "meek",
            BridgeType.WEBTUNNEL => "webtunnel",
            _ => "tor"
        };

        private string BuildTorProfileSubtitle(TorProfile profile)
        {
            string subtitle = LocalizeFormat("Lang.Tor.Profile.Subtitle", DescribeBridgeShort(profile.BridgeType));
            if (profile.LastLatencyMs >= 0)
                subtitle += $" · {profile.LastLatencyMs} ms";
            return subtitle;
        }

        private void RemoveTorProfileForPath(string path)
        {
            UserSettings current = settingsHandler.UserSettings;
            TorProfile? profile = current.FindTorProfileByPath(path);
            if (profile == null)
                return;

            current.GetTorProfiles().Remove(profile);
            settingsHandler.UpdateUserSettings(current);
        }

        private TorProfile BuildBuiltinTorProfile()
        {
            TorSettings tor = settingsHandler.UserSettings.GetTorSettings();
            BridgeType type = tor.GetBridgeType() == BridgeType.NONE ? BridgeType.OBFS4 : tor.GetBridgeType();
            List<string> lines = tor.GetBridgeLines();
            if (lines.Count == 0)
                lines = DefaultBridges.ForType(type);

            return new TorProfile
            {
                Name = "Tor bridges",
                ConfigPath = TorProfilePaths.MarkerPath,
                Mode = TorMode.ONLY_TOR,
                BridgeType = type,
                BridgeLines = lines,
                SocksPort = tor.GetSocksPort()
            };
        }

        private TorProfile ResolveTorProfileForCheck()
        {
            string path = settingsHandler.UserSettings.GetCurrentConfigPath();
            TorProfile? stored = settingsHandler.UserSettings.FindTorProfileByPath(path);
            return stored ?? BuildBuiltinTorProfile();
        }

        private async Task CheckTorProfileAsync(TorProfile profile)
        {
            if (torBridgeCheckBusy)
                return;

            if (!torManager.IsAvailable)
            {
                SetTorCheckStatus(Localize("Lang.Tor.Status.Unavailable"));
                return;
            }

            torBridgeCheckBusy = true;
            SetTorCheckStatus(Localize("Lang.Tor.Status.Checking"));
            List<string> lines = profile.GetBridgeLines();

            try
            {
                BridgeCheckResult result = await Task.Run(() => torManager.CheckBridge(profile.BridgeType, lines));
                ApplyTorCheckResult(profile, result);
            }
            finally
            {
                torBridgeCheckBusy = false;
            }
        }

        private void ApplyTorCheckResult(TorProfile profile, BridgeCheckResult result)
        {
            UserSettings current = settingsHandler.UserSettings;
            if (result.Success)
            {
                SetConfigAvailability(profile.ConfigPath, result.LatencyMs);
                TorProfile? stored = current.FindTorProfileByPath(profile.ConfigPath);
                if (stored != null)
                    stored.LastLatencyMs = result.LatencyMs;
                if (TorProfilePaths.IsMarker(profile.ConfigPath))
                    current.GetTorSettings().LastLatencyMs = result.LatencyMs;
                settingsHandler.UpdateUserSettings(current);
                SetTorCheckStatus(string.IsNullOrWhiteSpace(result.LinkLabel)
                    ? LocalizeFormat("Lang.Tor.Status.CheckOk", result.LatencyMs)
                    : LocalizeFormat("Lang.Tor.Link.Badge", result.LinkLabel));
            }
            else
            {
                SetConfigAvailability(profile.ConfigPath, InvisibleGorillaXRay.Values.Availability.ERROR);
                SetTorCheckStatus(LocalizeFormat("Lang.Tor.Status.CheckFail", result.Message));
            }

            RefreshConfigs();
        }

        private void SetTorCheckStatus(string text)
        {
            SetStatus(text);
            SetTorStatus(text);
        }

        private bool TrySelectConfigByName(string name)
        {
            string normalizedName = name?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(normalizedName))
                return false;

            Config? generalConfig = generalConfigs.LastOrDefault(config =>
                string.Equals(config.Name, normalizedName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(
                    System.IO.Path.GetFileNameWithoutExtension(config.Name),
                    normalizedName,
                    StringComparison.OrdinalIgnoreCase));

            if (generalConfig != null)
                return TrySelectConfigByPath(generalConfig.Path);

            foreach (Subscription group in subscriptionGroups)
            {
                Config? subscriptionConfig = configHandler
                    .GetAllSubscriptionConfigs(group.Directory.FullName)
                    .LastOrDefault(config =>
                        string.Equals(config.Name, normalizedName, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(
                            System.IO.Path.GetFileNameWithoutExtension(config.Name),
                            normalizedName,
                            StringComparison.OrdinalIgnoreCase));

                if (subscriptionConfig != null)
                    return TrySelectConfigByPath(subscriptionConfig.Path);
            }

            return false;
        }

        private void EnsureCurrentConfigPathIsValid()
        {
            if (configHandler.GetCurrentConfig() != null)
                return;

            settingsHandler.UpdateCurrentConfigPath(string.Empty);
            UpdateCurrentConfigSummary();
            UpdateRuntimeSummary();
        }

        private void StopCoreAndVpn()
        {
            try { AndroidVpnServiceController.Stop(); }
            catch (Exception ex) { DiagnosticLog.WriteException("MainView.StopVpn", ex); }
            try { core.Stop(); }
            catch (Exception ex) { DiagnosticLog.WriteException("MainView.StopCore", ex); }
            try { AndroidVpnServiceController.Stop(); }
            catch (Exception ex) { DiagnosticLog.WriteException("MainView.StopVpn.Retry", ex); }
            for (int i = 0; i < 30; i++)
            {
                if (!AndroidVpnServiceController.IsRunning && !AndroidVpnServiceController.IsStopping)
                    break;
                Thread.Sleep(100);
            }
        }

        private void PostConnectionUi(int epoch, Action action)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (epoch != Volatile.Read(ref connectionEpoch))
                    return;
                action();
            }, DispatcherPriority.Background);
        }

        private bool TryFailoverSubscriptionBlock(int epoch, out string blockedStatus)
        {
            blockedStatus = null;
            string path = settingsHandler.UserSettings.GetCurrentConfigPath();
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return true;

            string? directory = System.IO.Path.GetDirectoryName(path);
            if (string.IsNullOrWhiteSpace(directory) || !File.Exists(System.IO.Path.Combine(directory, "info.dat")))
                return true;

            List<Config> configs = configHandler.GetAllSubscriptionConfigs(directory);
            SubscriptionMeta groupMeta = SubscriptionMeta.Load(directory);
            bool deviceLimited = SubscriptionServerEndpoint.IsDeviceLimitText(groupMeta.Announce)
                || configs.Any(config => SubscriptionServerEndpoint.IsDeviceLimitText(config.Name));
            List<Config> usable = deviceLimited
                ? new List<Config>()
                : configs
                    .Where(config => !SubscriptionServerEndpoint.IsProviderNotice(config.Name))
                    .Where(config => HasConfigPayload(config.Path) && !IsConfigUnusable(config.Path))
                    .ToList();
            if (configs.Count > 0 && usable.Count == 0)
            {
                blockedStatus = "Lang.Android.Status.DeviceLimitNotice";
                return false;
            }

            DiagnosticLog.Write(
                "Auto",
                $"block: configs={configs.Count} usable={usable.Count} auto={settingsHandler.UserSettings.GetAutoSelectBest()} current={System.IO.Path.GetFileName(path)}");

            // Manual mode: keep the node the user picked, only switch when it is not usable.
            if (!settingsHandler.UserSettings.GetAutoSelectBest())
                return true;

            int scope = settingsHandler.UserSettings.GetServerScope();
            if (scope == 1)
                usable = usable.Where(config => !IsRussianNodeName(config.Name)).ToList();
            else if (scope == 2)
                usable = usable.Where(config => IsRussianNodeName(config.Name)).ToList();

            if (usable.Count == 0)
            {
                blockedStatus = scope == 1
                    ? "No foreign servers in this subscription"
                    : "No Russian servers in this subscription";
                return false;
            }

            if (usable.Count < 2)
            {
                if (usable.Count == 1
                    && !string.Equals(usable[0].Path, path, StringComparison.OrdinalIgnoreCase))
                    settingsHandler.UpdateCurrentConfigPath(usable[0].Path);
                return true;
            }

            PostConnectionUi(epoch, () => SetStatus("Lang.Android.Status.CheckingBlocks"));
            if (!TryPickFastestSubscriptionServer(usable, out Config fastest, out int latency))
            {
                PostConnectionUi(epoch, () => SetStatus("Lang.Android.Status.NoReachableServer"));
                return true;
            }

            if (!string.Equals(fastest.Path, path, StringComparison.OrdinalIgnoreCase))
                settingsHandler.UpdateCurrentConfigPath(fastest.Path);

            string fastestName = DisplayConfigName(fastest.Name);
            int fastestLatency = latency;
            PostConnectionUi(epoch, () =>
            {
                UpdateCurrentConfigSummary();
                RefreshConfigs();
                RefreshSubscriptions();
                SetStatus(LocalizeFormat("Lang.Android.Status.FastestServer", fastestName, fastestLatency));
            });
            return true;
        }

        private bool TrySwitchSubscriptionAfterProbeFailure()
        {
            if (subscriptionFailoverSteps >= 4)
                return false;

            if (IsOpenFluxProfileActive() || IsCurrentConfigTor() || GoidaProfilePaths.IsMarker(settingsHandler.UserSettings.GetCurrentConfigPath()))
                return false;

            string path = settingsHandler.UserSettings.GetCurrentConfigPath();
            string directory = System.IO.Path.GetDirectoryName(path);
            if (string.IsNullOrWhiteSpace(directory) || !System.IO.File.Exists(System.IO.Path.Combine(directory, "info.dat")))
                return false;

            List<Config> configs = configHandler.GetAllSubscriptionConfigs(directory);
            if (configs.Count < 2)
                return false;

            subscriptionFailoverTried.Add(path);
            bool mobileNow = IsMobileNetworkNow();
            bool preferForeignSni = mobileNow
                && configs.Any(config => !IsRussianSni(ReadNodeSni(config.Path)));

            Config next = null;
            foreach (Config candidate in configs)
            {
                if (subscriptionFailoverTried.Contains(candidate.Path))
                    continue;
                if (preferForeignSni && IsRussianSni(ReadNodeSni(candidate.Path)))
                    continue;
                if (SubscriptionServerEndpoint.IsProviderNotice(candidate.Name))
                    continue;
                next = candidate;
                break;
            }

            if (next == null)
                return false;

            subscriptionFailoverSteps++;
            settingsHandler.UpdateCurrentConfigPath(next.Path);
            SetStatus(LocalizeFormat("Lang.Android.Status.SwitchedServer", DisplayConfigName(next.Name)));
            OnRunClick(null, new RoutedEventArgs());
            return true;
        }

        /// <summary>
        /// The node with the best TCP handshake can still make xray-core refuse the config
        /// (for example an XHTTP node the shipped core cannot start). Move to the next fastest
        /// reachable node of the same group so RUN does not die on the first broken entry.
        /// </summary>
        /// <summary>
        /// An empty or unreadable config file used to be selected, fail with "invalid
        /// configuration" and send the user to the provider. Treat such a file as unusable.
        /// </summary>
        private static bool HasConfigPayload(string path)
        {
            try
            {
                return !string.IsNullOrWhiteSpace(path)
                    && System.IO.File.Exists(path)
                    && new System.IO.FileInfo(path).Length > 2;
            }
            catch
            {
                return false;
            }
        }
        private static string StartMarkerPath => System.IO.Path.Combine(
            System.IO.Path.GetFullPath(Values.Directory.CONFIGS), ".starting");

        private static void MarkStartInProgress(string configPath)
        {
            try
            {
                System.IO.File.WriteAllText(StartMarkerPath, configPath ?? string.Empty);
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.MarkStart", ex);
            }
        }

        private static void ClearStartMarker()
        {
            try
            {
                if (System.IO.File.Exists(StartMarkerPath))
                    System.IO.File.Delete(StartMarkerPath);
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.ClearStartMarker", ex);
            }
        }

        /// <summary>
        /// The native core can abort the process on a config it cannot handle. The marker written
        /// before the start tells the next launch which node killed the app, so it is skipped
        /// instead of crash-looping.
        /// </summary>
        private void RecoverFromNativeCrash()
        {
            try
            {
                if (!System.IO.File.Exists(StartMarkerPath))
                    return;

                string crashedPath = System.IO.File.ReadAllText(StartMarkerPath).Trim();
                System.IO.File.Delete(StartMarkerPath);
                if (string.IsNullOrWhiteSpace(crashedPath))
                    return;

                DiagnosticLog.Write("MainView", $"Previous start aborted by the core: {crashedPath}");
                MarkConfigUnusable(crashedPath);

                string current = settingsHandler.UserSettings.GetCurrentConfigPath();
                if (string.Equals(current, crashedPath, StringComparison.OrdinalIgnoreCase))
                    RepairCurrentConfigIfEmpty(force: true);
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.RecoverFromNativeCrash", ex);
            }
        }

        private static readonly HashSet<string> unusableConfigs = new(StringComparer.OrdinalIgnoreCase);

        // Nodes that actually carried traffic over a cellular link. Carriers here block many
        // entry servers, so on mobile we prefer what is known to work instead of the lowest RTT.
        private static readonly HashSet<string> mobileOkConfigs = new(StringComparer.OrdinalIgnoreCase);

        private static string LastNodePath => System.IO.Path.Combine(
            System.IO.Path.GetFullPath(InvisibleGorillaXRay.Values.Directory.CONFIGS), ".last-node");

        private static void RememberLastNode(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || OpenFluxProfilePaths.IsMarker(path) || TorProfilePaths.IsMarker(path))
                    return;

                System.IO.File.WriteAllText(LastNodePath, path);
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.RememberLastNode", ex);
            }
        }

        private static string FindFirstUsableConfig()
        {
            try
            {
                string root = System.IO.Path.GetFullPath(InvisibleGorillaXRay.Values.Directory.CONFIGS);
                if (!System.IO.Directory.Exists(root))
                    return string.Empty;

                foreach (string file in System.IO.Directory.GetFiles(root, "*.json"))
                {
                    string name = System.IO.Path.GetFileName(file);
                    if (name.StartsWith("__", StringComparison.Ordinal))
                        continue;
                    if (HasConfigPayload(file))
                        return file;
                }
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.FindFirstUsableConfig", ex);
            }

            return string.Empty;
        }

        private static string ReadLastNode()
        {
            try
            {
                if (!System.IO.File.Exists(LastNodePath))
                    return string.Empty;

                string path = System.IO.File.ReadAllText(LastNodePath).Trim();
                if (HasConfigPayload(path))
                    return path;
            }
            catch
            {
            }

            // Nothing remembered yet: take any usable plain config so a throttled
            // OpenFlux session still has somewhere to fall back to.
            try
            {
                string root = System.IO.Path.GetFullPath(InvisibleGorillaXRay.Values.Directory.CONFIGS);
                if (System.IO.Directory.Exists(root))
                {
                    foreach (string file in System.IO.Directory.GetFiles(root, "*.json"))
                    {
                        string name = System.IO.Path.GetFileName(file);
                        if (name.StartsWith("__", StringComparison.Ordinal))
                            continue;
                        if (HasConfigPayload(file))
                            return file;
                    }
                }
            }
            catch
            {
            }

            return string.Empty;
        }

        private static string MobileOkListPath => System.IO.Path.Combine(
            System.IO.Path.GetFullPath(InvisibleGorillaXRay.Values.Directory.CONFIGS), ".mobile-ok");

        /// <summary>
        /// Reads the camouflage name from a node config. On this carrier the TLS hello for
        /// Russian SNIs is reset on mobile data while foreign ones pass, so the name decides
        /// whether a node can work over LTE at all.
        /// </summary>
        private static string ReadNodeSni(string path)
        {
            try
            {
                if (!System.IO.File.Exists(path))
                    return string.Empty;

                string text = System.IO.File.ReadAllText(path);
                var match = System.Text.RegularExpressions.Regex.Match(
                    text, "\"serverName\"\\s*:\\s*\"([^\"]+)\"");
                return match.Success ? match.Groups[1].Value.Trim().ToLowerInvariant() : string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static bool IsRussianSni(string sni)
        {
            if (string.IsNullOrWhiteSpace(sni))
                return false;

            if (sni.EndsWith(".ru", StringComparison.Ordinal) || sni.EndsWith(".su", StringComparison.Ordinal))
                return true;

            foreach (string marker in new[]
            {
                "yandex", "vk.com", "vk.ru", "mail.ru", "max.ru", "avito", "sber", "tinkoff",
                "x5.ru", "ozon", "wildberries", "gosuslugi", "kinopoisk", "dzen", "ok.ru"
            })
            {
                if (sni.Contains(marker))
                    return true;
            }

            return false;
        }

        private static bool IsMobileNetworkNow()
        {
            try
            {
                global::Android.Net.ConnectivityManager? manager =
                    global::Android.App.Application.Context.GetSystemService(
                        global::Android.Content.Context.ConnectivityService)
                    as global::Android.Net.ConnectivityManager;
                global::Android.Net.Network? network = manager?.ActiveNetwork;
                global::Android.Net.NetworkCapabilities? capabilities =
                    manager?.GetNetworkCapabilities(network);
                return capabilities != null
                    && capabilities.HasTransport(global::Android.Net.TransportType.Cellular);
            }
            catch
            {
                return false;
            }
        }

        private static void MarkMobileOk(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !mobileOkConfigs.Add(path))
                    return;

                System.IO.File.AppendAllText(MobileOkListPath, path + Environment.NewLine);
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.MarkMobileOk", ex);
            }
        }

        private static bool IsMobileOk(string path)
        {
            try
            {
                if (mobileOkConfigs.Count == 0 && System.IO.File.Exists(MobileOkListPath))
                {
                    foreach (string line in System.IO.File.ReadAllLines(MobileOkListPath))
                    {
                        string trimmed = line.Trim();
                        if (trimmed.Length > 0)
                            mobileOkConfigs.Add(trimmed);
                    }
                }
            }
            catch
            {
            }

            return mobileOkConfigs.Contains(path ?? string.Empty);
        }

        private static string UnusableListPath => System.IO.Path.Combine(
            System.IO.Path.GetFullPath(Values.Directory.CONFIGS), ".unusable");

        private static void MarkConfigUnusable(string path)
        {
            try
            {
                unusableConfigs.Add(path);
                System.IO.File.AppendAllText(UnusableListPath, path + Environment.NewLine);
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.MarkConfigUnusable", ex);
            }
        }

        private static bool IsConfigUnusable(string path)
        {
            try
            {
                if (unusableConfigs.Count == 0 && System.IO.File.Exists(UnusableListPath))
                {
                    foreach (string line in System.IO.File.ReadAllLines(UnusableListPath))
                    {
                        string trimmed = line.Trim();
                        if (trimmed.Length > 0)
                            unusableConfigs.Add(trimmed);
                    }
                }
            }
            catch
            {
            }

            return unusableConfigs.Contains(path ?? string.Empty);
        }
        private bool TrySwitchToNextSubscriptionNode(Exception startFailure)
        {
            try
            {
                string current = settingsHandler.UserSettings.GetCurrentConfigPath();
                if (IsOpenFluxProfileActive() || IsCurrentConfigTor() || GoidaProfilePaths.IsMarker(current))
                    return false;

                string directory = System.IO.Path.GetDirectoryName(current);
                if (string.IsNullOrWhiteSpace(directory)
                    || !System.IO.File.Exists(System.IO.Path.Combine(directory, "info.dat")))
                    return false;

                List<Config> configs = configHandler.GetAllSubscriptionConfigs(directory);
                if (configs.Count < 2)
                    return false;

                subscriptionFailoverTried.Add(current);

                List<Config> candidates = configs
                    .Where(config => !subscriptionFailoverTried.Contains(config.Path))
                    .Where(config => !SubscriptionServerEndpoint.IsProviderNotice(config.Name))
                    .Where(config => HasConfigPayload(config.Path) && !IsConfigUnusable(config.Path))
                    .ToList();
                if (candidates.Count == 0)
                    return false;

                int[] latencies = SubscriptionServerEndpoint.ProbeFiles(
                    candidates.Select(config => config.Path).ToList());

                Config next = null;
                int bestLatency = int.MaxValue;
                for (int index = 0; index < candidates.Count; index++)
                {
                    if (latencies[index] < 0 || latencies[index] >= bestLatency)
                        continue;

                    next = candidates[index];
                    bestLatency = latencies[index];
                }

                next ??= candidates[0];

                DiagnosticLog.Write(
                    "MainView.Run",
                    $"Failover after core start error: {startFailure.Message}; next node {next.Name} ({bestLatency} ms)");

                settingsHandler.UpdateCurrentConfigPath(next.Path);
                PostConnectionUi(Volatile.Read(ref connectionEpoch), () =>
                {
                    UpdateCurrentConfigSummary();
                    SetStatus(LocalizeFormat("Lang.Android.Status.SwitchedServer", DisplayConfigName(next.Name)));
                });
                return true;
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.TrySwitchToNextSubscriptionNode", ex);
                return false;
            }
        }

        private bool TryPickFastestSubscriptionServer(IReadOnlyList<Config> configs, out Config fastest, out int latency)
        {
            fastest = null;
            latency = InvisibleGorillaXRay.Values.Availability.ERROR;
            if (configs == null || configs.Count == 0)
                return false;

            bool fresh = subscriptionProbeUtc != DateTime.MinValue
                && (DateTime.UtcNow - subscriptionProbeUtc).TotalMinutes < 3
                && configs.All(config => configAvailability.ContainsKey(config.Path));

            int[] latencies = fresh
                ? configs.Select(config => configAvailability[config.Path]).ToArray()
                : SubscriptionServerEndpoint.ProbeFiles(configs.Select(config => config.Path).ToList());

            for (int index = 0; index < configs.Count; index++)
                SetConfigAvailability(configs[index].Path, latencies[index]);

            if (!fresh)
                subscriptionProbeUtc = DateTime.UtcNow;

            bool mobile = IsMobileNetworkNow();
            bool anyMobileOk = mobile && configs.Any(config => IsMobileOk(config.Path));

            // On LTE the hello for a Russian SNI is dropped, so prefer nodes that camouflage
            // as a foreign site; keep the full list as a fallback when none is available.
            bool anyForeignSni = mobile
                && configs.Any(config => !IsRussianSni(ReadNodeSni(config.Path)));

            int best = -1;
            int bestLatency = int.MaxValue;
            for (int index = 0; index < latencies.Length; index++)
            {
                if (SubscriptionServerEndpoint.IsProviderNotice(configs[index].Name))
                    continue;
                if (anyMobileOk && !IsMobileOk(configs[index].Path))
                    continue;
                if (anyForeignSni && IsRussianSni(ReadNodeSni(configs[index].Path)))
                    continue;
                if (latencies[index] < 0 || latencies[index] >= bestLatency)
                    continue;

                best = index;
                bestLatency = latencies[index];
            }

            if (best < 0)
                return false;

            fastest = configs[best];
            latency = bestLatency;
            return true;
        }

        private async void OnCheckSubscriptionClick(object? sender, RoutedEventArgs e)
        {
            if (selectedSubscription == null)
            {
                SetStatus("Lang.Android.Status.SelectSubscriptionFirst");
                return;
            }

            if (AndroidVpnServiceController.IsRunning || isRunWorkerBusy)
            {
                SetStatus("Lang.Android.Status.CheckWhileConnected");
                return;
            }

            if (isCheckWorkerBusy)
                return;

            List<Config> configs = configHandler.GetAllSubscriptionConfigs(selectedSubscription.Directory.FullName);
            if (configs.Count == 0)
            {
                SetStatus("Lang.Android.Status.NoRealServers");
                return;
            }

            isCheckWorkerBusy = true;
            CheckSubscriptionActionButton.IsEnabled = false;
            SetStatus("Lang.Android.Status.CheckingBlocks");
            try
            {
                int[] latencies = await Task.Run(() =>
                    SubscriptionServerEndpoint.ProbeFiles(configs.Select(config => config.Path).ToList()));
                for (int index = 0; index < configs.Count; index++)
                    SetConfigAvailability(configs[index].Path, latencies[index]);

                subscriptionProbeUtc = DateTime.UtcNow;
                RefreshSubscriptions();

                if (TryPickFastestSubscriptionServer(configs, out Config fastest, out int latency))
                {
                    TrySelectConfigByPath(fastest.Path, showStatus: false);
                    SetStatus(LocalizeFormat(
                        "Lang.Android.Status.FastestServer",
                        DisplayConfigName(fastest.Name),
                        latency));
                }
                else
                {
                    RefreshSubscriptions();
                    SetStatus("Lang.Android.Status.NoReachableServer");
                }
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.CheckSubscription", ex);
                SetStatus(MapExceptionToStatus(ex));
            }
            finally
            {
                isCheckWorkerBusy = false;
                UpdateSubscriptionActionAvailability();
            }
        }

        private async Task CheckSubscriptionServerAsync(Config config)
        {
            if (isCheckWorkerBusy || config == null)
                return;

            isCheckWorkerBusy = true;
            SetStatus(LocalizeFormat("Lang.Android.Status.CheckingConfig", DisplayConfigName(config.Name)));
            try
            {
                int latency = await Task.Run(() => SubscriptionServerEndpoint.ProbeFile(config.Path));
                SetConfigAvailability(config.Path, latency);
                subscriptionProbeUtc = DateTime.MinValue;
                RefreshSubscriptions();
                SetStatus(latency >= 0
                    ? LocalizeFormat("Lang.Android.Status.CheckedConfigSuccess", DisplayConfigName(config.Name), latency)
                    : LocalizeFormat("Lang.Android.Status.CheckedConfigTimeout", DisplayConfigName(config.Name)));
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.CheckSubscriptionServer", ex);
                SetStatus(MapExceptionToStatus(ex));
            }
            finally
            {
                isCheckWorkerBusy = false;
            }
        }

        private static string SubscriptionProtocolLine(Config config)
        {
            try
            {
                if (config == null || string.IsNullOrWhiteSpace(config.Path) || !File.Exists(config.Path))
                    return null;

                return SubscriptionServerEndpoint.Describe(File.ReadAllText(config.Path));
            }
            catch
            {
                return null;
            }
        }

        private void OnRunClick(object? sender, RoutedEventArgs e)
        {
            // zapret-style YouTube WS: the run pipeline needs the current values.
            InvisibleGorillaXRay.Core.InvisibleGorillaXRayCore.YoutubeWsEnabled =
                PendingYoutubeWs ?? settingsHandler.UserSettings.GetYoutubeWsMode();
            InvisibleGorillaXRay.Core.InvisibleGorillaXRayCore.YoutubeWsClamp =
                settingsHandler.UserSettings.GetYoutubeWsClamp();

            // Everything below must start on the UI thread: the worker posts back here and
            // the app lists are read from the live templates.
            if (!Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(() => OnRunClick(sender, e));
                return;
            }

            if (!TrySaveSettings(showSuccessMessage: false))
                return;

            // Selections made in the app picker must reach the tunnel even if the user did
            // not press Save: only capture when the picker actually holds toggle state.
            try
            {
                if (appRuleToggles.Count > 0)
                    PersistAppRulesFromEditor();
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.Run.PersistAppRules", ex);
            }

            int epoch = Interlocked.Increment(ref connectionEpoch);
            ShowSection(NavigationSection.Home);
            EnsureBaselineBeforeConnect();
            isRunWorkerBusy = true;
            isStopWorkerBusy = false;
            SetRunningState(true);
            StopActionButton.IsEnabled = true;
            SetConnectionState(ConnectionState.Starting);
            SetStatus("Lang.Android.Status.LoadingConfig");

            AndroidConnectionNotificationText notificationText = CreateConnectionNotificationText();
            _ = Task.Run(() => RunConnectionSession(epoch, notificationText));
        }

        private void RunConnectionSession(int epoch, AndroidConnectionNotificationText notificationText)
        {
            StopCoreAndVpn();
            bool lockHeld = false;
            bool started = false;
            string? failureMessage = null;
            bool markAllNodesUnusable = false;
            string activeConfig = string.Empty;
            int notificationGeneration = 0;
            try
            {
                if (!connectionOpLock.Wait(15000))
                {
                    PostConnectionUi(epoch, () =>
                    {
                        isRunWorkerBusy = false;
                        SetRunningState(false);
                        SetConnectionState(ConnectionState.Stopped);
                        SetStatus("Lang.Android.Status.StartCanceled");
                    });
                    return;
                }

                lockHeld = true;
                if (epoch != Volatile.Read(ref connectionEpoch))
                    return;

                StopGoidaProbingForConnectionAsync().GetAwaiter().GetResult();

                bool vpnPrepared = global::InvisibleGorillaXRay.Android.MainActivity
                    .EnsureVpnPreparedAsync()
                    .GetAwaiter()
                    .GetResult();
                if (!vpnPrepared)
                {
                    failureMessage = "Lang.Android.Status.VpnPermissionDenied";
                    return;
                }

                if (epoch != Volatile.Read(ref connectionEpoch))
                    return;

                StopCoreAndVpn();
                for (int i = 0; i < 20; i++)
                {
                    if (!AndroidVpnServiceController.IsRunning && !AndroidVpnServiceController.IsStopping)
                        break;
                    Thread.Sleep(50);
                }

                if (epoch != Volatile.Read(ref connectionEpoch))
                    return;

                RefreshBuiltinTorBridgesIfSelected();

                // The Tor flag may survive from an earlier Tor profile: re-evaluate it against
                // the config that is about to start, so a normal node is not tunnelled via Tor.
                InvisibleGorillaXRay.Core.InvisibleGorillaXRayCore.LanAccessEnabled =
                    settingsHandler.UserSettings.AllowLanAccess;

                string startingConfigPath = settingsHandler.UserSettings.GetCurrentConfigPath();
                // A fresh install (or a wiped profile) can point at the OpenFlux/Tor marker
                // that does not exist yet; RUN then failed with "configuration is invalid".
                // Virtual profiles (OpenFlux/Tor) have no file on disk, so the missing-file
                // check must not replace them: that is why picking OpenFlux silently started
                // the previously selected VLESS node.
                bool virtualProfile = OpenFluxProfilePaths.IsMarker(startingConfigPath)
                    || InvisibleGorillaXRay.Services.Tor.TorProfilePaths.IsMarker(startingConfigPath);

                if (!virtualProfile
                    && (string.IsNullOrWhiteSpace(startingConfigPath)
                        || !System.IO.File.Exists(startingConfigPath)
                        || new System.IO.FileInfo(startingConfigPath).Length <= 2))
                {
                    string recovered = FindFirstUsableConfig();
                    if (!string.IsNullOrWhiteSpace(recovered))
                    {
                        DiagnosticLog.Write("MainView", $"Current config missing; falling back to {System.IO.Path.GetFileName(recovered)}");
                        settingsHandler.UpdateCurrentConfigPath(recovered);
                        UpdateCurrentConfigSummary();
                        startingConfigPath = recovered;
                    }
                }

                if (!string.IsNullOrWhiteSpace(PendingConfigPath))
                {
                    string requested = PendingConfigPath!;
                    PendingConfigPath = null;
                    if (System.IO.File.Exists(requested)
                        || OpenFluxProfilePaths.IsMarker(requested)
                        || InvisibleGorillaXRay.Services.Tor.TorProfilePaths.IsMarker(requested))
                    {
                        DiagnosticLog.Write("MainView", $"adb selected {System.IO.Path.GetFileName(requested)}");
                        settingsHandler.UpdateCurrentConfigPath(requested);
                        UpdateCurrentConfigSummary();
                        startingConfigPath = requested;
                    }
                }
                if (Dispatcher.UIThread.CheckAccess())
                    ApplyTorStateForSelectedConfig(startingConfigPath);
                else
                    Dispatcher.UIThread.Invoke(() => ApplyTorStateForSelectedConfig(startingConfigPath));

                if (!TryFailoverSubscriptionBlock(epoch, out string blockedStatus))
                {
                    failureMessage = blockedStatus;
                    return;
                }

                if (OpenFluxProfilePaths.IsMarker(settingsHandler.UserSettings.GetCurrentConfigPath()))
                {
                    string docUrl = OpenFluxUrl.Trim(settingsHandler.UserSettings.GetOpenFluxProfile().DocUrl);
                    PostConnectionUi(epoch, () =>
                    {
                        SetStatus("Lang.OpenFlux.Status.Opening");
                        SetHomeProgress(46, Localize("Lang.OpenFlux.Status.Opening"));
                    });
                    bool documentReady = OpenFluxDocumentCapture.TryCapture(docUrl);
                    if (documentReady)
                        OpenFluxDocumentCapture.KeepExitCopy();
                    bool clientPage = OpenFluxDocumentCapture.TryCapture(docUrl);
                    if (!clientPage)
                        OpenFluxDocumentCapture.RestoreClientFromExitCopy();
                    DiagnosticLog.Write("OpenFlux", documentReady && (clientPage || documentReady)
                        ? "Browser document ready"
                        : "Browser document not ready");
                }

                // A node can look reachable (TCP handshake) and still make xray-core refuse the
                // config, e.g. an XHTTP node the core cannot start. Walk down the group before
                // giving up, so RUN does not end on the first broken entry.
                const int maxStartAttempts = 6;
                for (int startAttempt = 0; ; startAttempt++)
                {
                    // An empty file left by a subscription refresh must not be "loaded" first:
                    // that produced "The selected configuration is invalid" before any failover.
                    string currentNodePath = settingsHandler.UserSettings.GetCurrentConfigPath();
                    if (!HasConfigPayload(currentNodePath)
                        && startAttempt + 1 < maxStartAttempts
                        && TrySwitchToNextSubscriptionNode(new InvalidOperationException("empty config")))
                    {
                        continue;
                    }

                    Status configStatus = core.LoadConfig();
                    if (configStatus.Code == Code.ERROR)
                    {
                        failureMessage = configStatus.Content?.ToString() ?? "Lang.Message.NoConfig";
                        return;
                    }

                    activeConfig = configStatus.Content?.ToString() ?? string.Empty;
                DiagnosticLog.Write(
                    "MainView.Run",
                    $"Start attempt {startAttempt + 1}: config={settingsHandler.UserSettings.GetCurrentConfigPath()}, bytes={activeConfig.Length}");
                    notificationGeneration = AndroidConnectionNotificationManager.ShowStarting(
                        BuildConnectionNotificationSession(activeConfig, notificationText));

                    Status modeStatus = core.EnableMode();
                    if (modeStatus.Code == Code.ERROR)
                    {
                        failureMessage = modeStatus.Content?.ToString() ?? "Lang.Message.CantProxy";
                        return;
                    }

                    if (modeStatus.Code == Code.INFO && modeStatus.SubCode == SubCode.CANCELED)
                    {
                        failureMessage = "Lang.Android.Status.StartCanceled";
                        return;
                    }

                    started = true;
                    AndroidConnectionNotificationManager.MarkRunning();
                    LogGoidaConnectionEvent(connected: true);

                    try
                    {
                        connectionOpLock.Release();
                        lockHeld = false;
                    }
                    catch (SemaphoreFullException)
                    {
                        lockHeld = false;
                    }

                    if (OpenFluxProfilePaths.IsMarker(settingsHandler.UserSettings.GetCurrentConfigPath()))
                        PostConnectionUi(epoch, () =>
                        {
                            SetStatus("Lang.OpenFlux.Status.WaitingPeer");
                            SetHomeProgress(74, Localize("Lang.OpenFlux.Status.WaitingPeer"));
                        });

                    try
                    {
                        MarkStartInProgress(settingsHandler.UserSettings.GetCurrentConfigPath());
                        core.Run(activeConfig, () =>
                        {
                            ClearStartMarker();
                            PostConnectionUi(epoch, () =>
                            {
                                SetConnectionState(ConnectionState.Running);
                                SetStatus("Lang.Android.Status.RunningTunnel");

                                string runningPath = settingsHandler.UserSettings.GetCurrentConfigPath();
                                if (!string.IsNullOrWhiteSpace(runningPath))
                                    RememberLastNode(runningPath);
                                if (IsMobileNetworkNow() && !string.IsNullOrWhiteSpace(runningPath))
                                    MarkMobileOk(runningPath);
                            });
                        });
                        break;
                    }
                    catch (Exception startFailure)
                    {
                        if (startAttempt + 1 >= maxStartAttempts || !TrySwitchToNextSubscriptionNode(startFailure))
                        {
                            markAllNodesUnusable = true;
                            throw;
                        }

                        DiagnosticLog.Write(
                            "MainView.Run",
                            $"Start failed on {activeConfig} (attempt {startAttempt + 1}): {startFailure.Message}");
                        StopCoreAndVpn();
                        Thread.Sleep(300);
                    }
                }
            }
            catch (Exception ex)
            {
                failureMessage = markAllNodesUnusable
                    ? "No working server in this subscription was found. Update the subscription or try another server."
                    : MapExceptionToStatus(ex);
                DiagnosticLog.WriteException("MainView.Run", ex);
            }
            finally
            {
                if (epoch == Volatile.Read(ref connectionEpoch))
                {
                    isRunWorkerBusy = false;
                    isStopWorkerBusy = false;
                }

                if (!AndroidVpnServiceController.IsRunning && !AndroidVpnServiceController.IsStopping)
                    AndroidConnectionNotificationManager.MarkStopped(notificationGeneration);

                if (started)
                    LogGoidaConnectionEvent(connected: false);
                ResumeGoidaProbingAfterConnection();

                if (!string.IsNullOrWhiteSpace(failureMessage))
                {
                    try
                    {
                        global::Android.Content.Context? logContext = global::Android.App.Application.Context;
                        if (logContext != null)
                        {
                            AndroidLogShareService.SaveResult snapshot =
                                AndroidLogShareService.SaveDiagnosticLogAsync(logContext).GetAwaiter().GetResult();
                            DiagnosticLog.Write(
                                "MainView.Run",
                                $"Auto log snapshot: {snapshot.Kind} {snapshot.Path} {snapshot.ErrorMessage}");
                        }
                    }
                    catch (Exception snapshotException)
                    {
                        DiagnosticLog.WriteException("MainView.Run.AutoLog", snapshotException);
                    }
                }

                if (lockHeld)
                {
                    try { connectionOpLock.Release(); }
                    catch (SemaphoreFullException) { }
                }

                PostConnectionUi(epoch, () =>
                {
                    SetRunningState(false);
                    StopActionButton.IsEnabled = true;
                    SetConnectionState(ConnectionState.Stopped);

                    if (!string.IsNullOrWhiteSpace(failureMessage))
                    {
                        ConnectionStateSubtitleText.Text = NormalizeStatusMessage(failureMessage);
                        SetStatus(failureMessage);
                    }
                    else if (started)
                        SetStatus("Lang.Status.Stopped");
                });
            }
        }

        private void OnStopClick(object? sender, RoutedEventArgs e)
        {
            RequestStop();
        }

        private void RequestStop()
        {
            if (isStopWorkerBusy)
                return;

            if (!StopActionButton.IsVisible
                && !isRunWorkerBusy
                && !AndroidVpnServiceController.IsRunning
                && !AndroidVpnServiceController.IsStopping)
            {
                return;
            }

            int stopEpoch = Interlocked.Increment(ref connectionEpoch);
            CancelConnectionInfoLookup();
            isStopWorkerBusy = true;
            isRunWorkerBusy = false;
            global::InvisibleGorillaXRay.Android.MainActivity.SuppressForegroundChangedUntilUtc =
                DateTime.UtcNow.AddSeconds(8);
            try
            {
                ConnectionStateTitleText.Text = Localize("Lang.Home.Stopping");
                ConnectionStateSubtitleText.Text = Localize("Lang.Home.Stopping");
                SetHomeProgress(72, Localize("Lang.Home.Stopping"));
                SetStatus("Lang.Home.Stopping");
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.RequestStop.Ui", ex);
            }

            _ = Task.Run(() =>
            {
                try
                {
                    if (stopEpoch != Volatile.Read(ref connectionEpoch))
                        return;

                    AndroidConnectionNotificationManager.MarkStopping();
                    try { connectionInfoLookupCancellation?.Cancel(); } catch { }
                    System.Threading.Thread.Sleep(250);
                    StopCoreAndVpn();
                }
                catch (Exception ex) { DiagnosticLog.WriteException("MainView.RequestStop", ex); }
                finally
                {
                    int finishedEpoch = stopEpoch;
                    Dispatcher.UIThread.Post(() =>
                    {
                        isStopWorkerBusy = false;
                        if (finishedEpoch != Volatile.Read(ref connectionEpoch))
                            return;

                        try
                        {
                            SetRunningState(false);
                            SetConnectionState(ConnectionState.Stopped);
                            SetStatus("Lang.Status.Stopped");
                        }
                        catch (Exception ex)
                        {
                            DiagnosticLog.WriteException("MainView.RequestStop.UiDone", ex);
                        }
                    }, DispatcherPriority.Background);
                }
            });
        }

        private void OnSaveSettingsClick(object? sender, RoutedEventArgs e)
        {
            TrySaveSettings(showSuccessMessage: true);
        }

        private void ApplyOpenFluxConnectedWithoutLocation()
        {
            ApplyConnectionModeLine();
            ConnectionInfoDotControl.Background = AvailabilityPendingBrush;
            ConnectionInfoIpText.Text = "вЂ”";
            ConnectionInfoLocationText.Text = string.Empty;
            ConnectionInfoOrgText.Text = string.Empty;
            ConnectionInfoVerdictText.Text = Localize("Lang.OpenFlux.Status.WaitingPeer");
        }

        private async Task<ConnectionInfo?> TryLookupOpenFluxExitIpAsync(CancellationToken token)
        {
            try
            {
                var manager = core.GetOpenFluxManager();
                int port = manager.BoundSocksPort;
                if (!manager.IsRunning || port <= 0)
                    return null;

                string ip = manager.LastExitIp;
                if (ip.Length < 7 || ip.IndexOf('.') < 0)
                {
                    if (System.Threading.Interlocked.CompareExchange(ref openFluxExitIpProbeBusy, 1, 0) != 0)
                        return null;
                    try
                    {
                        // One SOCKS ipify after the mux is up. A loop at RUN used to starve Chrome.
                        string body = await Task.Run(() => Socks5Http.GetHttpsBody(
                            "127.0.0.1",
                            port,
                            "api.ipify.org",
                            "/",
                            5000), token).ConfigureAwait(false);
                        ip = (body ?? "").Trim();
                        if (ip.Length < 7 || ip.IndexOf('.') < 0)
                            DiagnosticLog.Write("ConnectionInfo.OpenFlux", "SOCKS ipify returned no IP");
                        manager.RememberExitIp(ip);
                    }
                    finally
                    {
                        System.Threading.Interlocked.Exchange(ref openFluxExitIpProbeBusy, 0);
                    }
                }

                if (ip.Length < 7 || ip.IndexOf('.') < 0)
                    return null;

                ConnectionInfo info = new ConnectionInfo
                {
                    Ok = true,
                    Ip = ip
                };
                return await EnrichOpenFluxGeoAsync(info, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("ConnectionInfo.OpenFlux", ex);
                return null;
            }
        }

        private async Task<ConnectionInfo> EnrichOpenFluxGeoAsync(ConnectionInfo info, CancellationToken token)
        {
            if (!string.IsNullOrWhiteSpace(lastOpenFluxGeoIp)
                && string.Equals(lastOpenFluxGeoIp, info.Ip, StringComparison.Ordinal)
                && lastOpenFluxGeo != null)
            {
                return lastOpenFluxGeo;
            }

            try
            {
                using SocketsHttpHandler handler = new SocketsHttpHandler
                {
                    UseProxy = false,
                    ConnectTimeout = TimeSpan.FromSeconds(3)
                };
                using HttpClient client = new HttpClient(handler, disposeHandler: true)
                {
                    Timeout = TimeSpan.FromSeconds(3)
                };
                string json = await client.GetStringAsync("https://ipwho.is/" + info.Ip, token).ConfigureAwait(false);
                using JsonDocument doc = JsonDocument.Parse(json);
                JsonElement root = doc.RootElement;
                if (root.TryGetProperty("success", out JsonElement success) && success.ValueKind == JsonValueKind.False)
                    return info;

                string city = root.TryGetProperty("city", out JsonElement cityEl) ? cityEl.GetString() ?? "" : "";
                string region = root.TryGetProperty("region", out JsonElement regionEl) ? regionEl.GetString() ?? "" : "";
                string country = root.TryGetProperty("country", out JsonElement countryEl) ? countryEl.GetString() ?? "" : "";
                string cc = root.TryGetProperty("country_code", out JsonElement ccEl) ? ccEl.GetString() ?? "" : "";
                string org = "";
                if (root.TryGetProperty("connection", out JsonElement conn) && conn.ValueKind == JsonValueKind.Object)
                {
                    if (conn.TryGetProperty("org", out JsonElement orgEl))
                        org = orgEl.GetString() ?? "";
                    if (string.IsNullOrWhiteSpace(org) && conn.TryGetProperty("isp", out JsonElement ispEl))
                        org = ispEl.GetString() ?? "";
                }

                ConnectionInfo geo = new ConnectionInfo
                {
                    Ok = true,
                    Ip = info.Ip,
                    City = city,
                    Region = region,
                    CountryName = country,
                    CountryCode = cc,
                    Org = org
                };
                lastOpenFluxGeoIp = info.Ip;
                lastOpenFluxGeo = geo;
                return geo;
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("ConnectionInfo.OpenFluxGeo", ex);
                return info;
            }
        }

        private void OnRefreshConnectionInfoClick(object? sender, RoutedEventArgs e)
        {
            _ = RefreshConnectionInfoAsync();
        }

        private void OnRefreshInstalledAppsClick(object? sender, RoutedEventArgs e)
        {
            ReloadDiscoveredAndroidApps();
            SetStatus(Localize("Lang.AppRules.AppsRefreshed"));
        }

        private async void OnShareLogClick(object? sender, RoutedEventArgs e)
        {
            try
            {
                ShareLogActionButton.IsEnabled = false;
                SetStatus(Localize("Lang.Android.Logs.Preparing"));

                global::Android.App.Activity? activity = global::Android.App.Application.Context as global::Android.App.Activity
                    ?? global::InvisibleGorillaXRay.Android.MainActivity.CurrentActivity;
                if (activity == null)
                {
                    SetStatus(Localize("Lang.Android.Logs.ShareFailed"));
                    return;
                }

                bool ok = await AndroidLogShareService.ShareDiagnosticLogAsync(
                    activity,
                    Localize("Lang.Android.Logs.ShareChooserTitle"));

                SetStatus(Localize(ok ? "Lang.Android.Logs.ShareLaunched" : "Lang.Android.Logs.ShareFailed"));
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.ShareLog", ex);
                SetStatus(Localize("Lang.Android.Logs.ShareFailed"));
            }
            finally
            {
                ShareLogActionButton.IsEnabled = true;
                RefreshLogsStatus();
            }
        }

        private async void OnSaveLogClick(object? sender, RoutedEventArgs e)
        {
            try
            {
                SaveLogActionButton.IsEnabled = false;
                SetStatus(Localize("Lang.Android.Logs.Saving"));

                global::Android.Content.Context? context = global::Android.App.Application.Context;
                if (context == null)
                {
                    SetStatus(Localize("Lang.Android.Logs.SaveFailed"));
                    return;
                }

                AndroidLogShareService.SaveResult result = await AndroidLogShareService.SaveDiagnosticLogAsync(context);
                if (result.Succeeded)
                {
                    string template = Localize("Lang.Android.Logs.SavedTo");
                    SetStatus(string.Format(template, result.Path ?? string.Empty));
                }
                else
                {
                    string template = Localize("Lang.Android.Logs.SaveFailedWithReason");
                    SetStatus(string.Format(template, result.ErrorMessage ?? string.Empty));
                }
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.SaveLog", ex);
                SetStatus(Localize("Lang.Android.Logs.SaveFailed"));
            }
            finally
            {
                SaveLogActionButton.IsEnabled = true;
                RefreshLogsStatus();
            }
        }

        private void OnClearLogClick(object? sender, RoutedEventArgs e)
        {
            try
            {
                bool cleared = AndroidLogShareService.ClearDiagnosticLog();
                SetStatus(Localize(cleared ? "Lang.Android.Logs.Cleared" : "Lang.Android.Logs.ClearFailed"));
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.ClearLog", ex);
                SetStatus(Localize("Lang.Android.Logs.ClearFailed"));
            }
            finally
            {
                RefreshLogsStatus();
            }
        }

        private void RefreshLogsStatus()
        {
            try
            {
                long bytes = AndroidLogShareService.GetDiagnosticLogSizeBytes();
                string path = AndroidLogShareService.GetDiagnosticLogPath();
                string template = Localize("Lang.Android.Logs.Status");
                LogsStatusText.Text = string.Format(template, FormatLogSize(bytes), path);
            }
            catch
            {
                LogsStatusText.Text = string.Empty;
            }
        }

        private static string FormatLogSize(long bytes)
        {
            if (bytes < 1024)
                return $"{bytes} B";
            if (bytes < 1024 * 1024)
                return $"{bytes / 1024.0:F1} KB";
            return $"{bytes / (1024.0 * 1024.0):F2} MB";
        }

        private void RefreshUpdatesStatus()
        {
            try
            {
                string installed = AndroidUpdateService.GetInstalledVersion();
                UpdatesCurrentVersionText.Text = string.Format(
                    Localize("Lang.Android.Updates.CurrentVersion"),
                    string.IsNullOrEmpty(installed) ? "?" : installed);
            }
            catch
            {
                UpdatesCurrentVersionText.Text = string.Empty;
            }
        }

        private void SyncUpdatesPanelFromRemoteInfo(UpdateInfo? info)
        {
            if (isCheckingForUpdate || isDownloadingUpdate)
                return;

            try
            {
                if (info == null)
                    return;

                if (info.IsNewerThanCurrent)
                {
                    ReleaseAsset? asset = AndroidUpdateService.PickApkAssetForCurrentDevice(info);
                    if (asset == null)
                    {
                        UpdatesStatusText.Text = Localize("Lang.Android.Updates.NoApkAsset");
                        InstallUpdateActionButton.IsVisible = false;
                        pendingUpdateInfo = null;
                        pendingUpdateAsset = null;
                        return;
                    }

                    pendingUpdateInfo = info;
                    pendingUpdateAsset = asset;
                    UpdatesStatusText.Text = string.Format(
                        Localize("Lang.Android.Updates.Available"),
                        info.Version,
                        asset.Name);
                    InstallUpdateActionButton.IsVisible = true;
                }
                else
                {
                    pendingUpdateInfo = null;
                    pendingUpdateAsset = null;
                    InstallUpdateActionButton.IsVisible = false;
                    UpdatesStatusText.Text = string.Format(
                        Localize("Lang.Android.Updates.UpToDate"),
                        info.Version);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.SyncUpdatesPanelFromRemoteInfo", ex);
            }
        }

        private async void OnCheckForUpdateClick(object? sender, RoutedEventArgs e)
        {
            if (isCheckingForUpdate || isDownloadingUpdate)
                return;

            try
            {
                isCheckingForUpdate = true;
                CheckForUpdateActionButton.IsEnabled = false;
                UpdatesStatusText.Text = Localize("Lang.Android.Updates.Checking");
                InstallUpdateActionButton.IsVisible = false;
                pendingUpdateInfo = null;
                pendingUpdateAsset = null;
                pendingUpdateLocalApkPath = null;

                UpdateInfo? info = await AndroidUpdateService.CheckForUpdateAsync().ConfigureAwait(true);

                if (info == null)
                {
                    UpdatesStatusText.Text = Localize("Lang.Android.Updates.CheckFailed");
                    return;
                }

                if (!info.IsNewerThanCurrent)
                {
                    UpdatesStatusText.Text = string.Format(
                        Localize("Lang.Android.Updates.UpToDate"),
                        info.Version);
                    return;
                }

                ReleaseAsset? asset = AndroidUpdateService.PickApkAssetForCurrentDevice(info);
                if (asset == null)
                {
                    UpdatesStatusText.Text = Localize("Lang.Android.Updates.NoApkAsset");
                    return;
                }

                pendingUpdateInfo = info;
                pendingUpdateAsset = asset;
                UpdatesStatusText.Text = string.Format(
                    Localize("Lang.Android.Updates.Available"),
                    info.Version,
                    asset.Name);
                InstallUpdateActionButton.IsVisible = true;
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.OnCheckForUpdateClick", ex);
                UpdatesStatusText.Text = Localize("Lang.Android.Updates.CheckFailed");
            }
            finally
            {
                isCheckingForUpdate = false;
                CheckForUpdateActionButton.IsEnabled = true;
            }
        }

        private async void OnInstallUpdateClick(object? sender, RoutedEventArgs e)
        {
            if (isDownloadingUpdate || pendingUpdateAsset == null)
                return;

            global::Android.App.Activity? activity = global::InvisibleGorillaXRay.Android.MainActivity.CurrentActivity;
            if (activity == null)
            {
                UpdatesStatusText.Text = Localize("Lang.Android.Updates.InstallFailed");
                return;
            }

            try
            {
                isDownloadingUpdate = true;
                InstallUpdateActionButton.IsEnabled = false;
                CheckForUpdateActionButton.IsEnabled = false;
                UpdatesProgressIndicator.Value = 0;
                UpdatesProgressIndicator.IsVisible = true;
                UpdatesStatusText.Text = Localize("Lang.Android.Updates.Downloading");

                Progress<double> progress = new Progress<double>(ratio =>
                {
                    double percent = Math.Clamp(ratio * 100.0, 0.0, 100.0);
                    UpdatesProgressIndicator.Value = percent;
                    UpdatesStatusText.Text = string.Format(
                        Localize("Lang.Android.Updates.DownloadProgress"),
                        percent.ToString("F0"));
                });

                string? localPath = await AndroidUpdateService.DownloadApkAsync(
                    activity,
                    pendingUpdateAsset!,
                    progress,
                    CancellationToken.None).ConfigureAwait(true);

                if (string.IsNullOrEmpty(localPath))
                {
                    UpdatesStatusText.Text = Localize("Lang.Android.Updates.DownloadFailed");
                    return;
                }

                pendingUpdateLocalApkPath = localPath;
                UpdatesStatusText.Text = Localize("Lang.Android.Updates.LaunchingInstaller");

                bool launched = AndroidUpdateService.LaunchPackageInstaller(activity, localPath);
                UpdatesStatusText.Text = launched
                    ? Localize("Lang.Android.Updates.InstallerLaunched")
                    : Localize("Lang.Android.Updates.InstallFailed");
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.OnInstallUpdateClick", ex);
                UpdatesStatusText.Text = Localize("Lang.Android.Updates.InstallFailed");
            }
            finally
            {
                isDownloadingUpdate = false;
                InstallUpdateActionButton.IsEnabled = true;
                CheckForUpdateActionButton.IsEnabled = true;
                UpdatesProgressIndicator.IsVisible = false;
            }
        }

        private void OnHomeSectionClick(object? sender, RoutedEventArgs e)
        {
            ShowSection(NavigationSection.Home);
        }

        private void OnServersSectionClick(object? sender, RoutedEventArgs e)
        {
            ShowSection(NavigationSection.Servers);
            ScheduleServersSectionRefresh(forceRefresh: !isServersSectionInitialized);
        }

        private void OnSettingsSectionClick(object? sender, RoutedEventArgs e)
        {
            ShowSection(NavigationSection.Settings);
            EnsureSettingsSectionInitialized();
        }

        private void OnOpenReleasesClick(object? sender, RoutedEventArgs e)
        {
            OpenExternalUrl(InvisibleGorillaXRay.Values.Route.LATEST_RELEASE);
        }

        private void OnOpenGitHubClick(object? sender, RoutedEventArgs e)
        {
            OpenExternalUrl(InvisibleGorillaXRay.Values.Route.REPOSITORY);
        }

        private void OnOpenBugReportingClick(object? sender, RoutedEventArgs e)
        {
            OpenExternalUrl(InvisibleGorillaXRay.Values.Route.ISSUES);
        }

        private void OnConfigurationsTabClick(object? sender, RoutedEventArgs e)
        {
            ShowServerTab(ServerTab.Configurations);
        }

        private void OnSubscriptionsTabClick(object? sender, RoutedEventArgs e)
        {
            ShowServerTab(ServerTab.Subscriptions);
        }

        private void OnAddConfigButtonClick(object? sender, RoutedEventArgs e)
        {
            ResetConfigImportState();
            SetServersViewMode(ServersViewMode.AddConfig);
        }

        private void OnAddSubscriptionButtonClick(object? sender, RoutedEventArgs e)
        {
            ClearSubscriptionEditor();
            SetServersViewMode(ServersViewMode.AddSubscription);
        }

        private void OnConfigFileModeClick(object? sender, RoutedEventArgs e)
        {
            SetConfigImportMode(ConfigImportMode.File);
        }

        private void OnConfigLinkModeClick(object? sender, RoutedEventArgs e)
        {
            SetConfigImportMode(ConfigImportMode.Link);
        }

        private void OnPasteConfigLinkClick(object? sender, RoutedEventArgs e)
        {
            PasteClipboardTextInto(ConfigLinkInput);
        }

        private async void OnChooseConfigFileClick(object? sender, RoutedEventArgs e)
        {
            TopLevel? topLevel = TopLevel.GetTopLevel(this);
            if (topLevel?.StorageProvider == null || !topLevel.StorageProvider.CanOpen)
            {
                SetStatus("Lang.Android.Status.FilePickerUnavailable");
                return;
            }

            IReadOnlyList<IStorageFile> files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Localize("Lang.Window.Server.Import.File"),
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType(Localize("Lang.Window.Server.Import.File"))
                    {
                        Patterns = ["*.json", "*.toml", "*.yaml", "*.yml"]
                    },
                    new FilePickerFileType("All files")
                    {
                        Patterns = ["*.*"]
                    }
                ]
            });

            if (files.Count == 0)
                return;

            pendingConfigImportFile = files[0];
            SelectedConfigFileText.Text = files[0].Name;
        }

        private void OnToggleAdvancedImportClick(object? sender, RoutedEventArgs e)
        {
            SetAdvancedImportVisible(!isShowingAdvancedImport);
        }

        private void OnCancelConfigImportClick(object? sender, RoutedEventArgs e)
        {
            ResetConfigImportState();
            SetServersViewMode(ServersViewMode.Browse);
        }

        private void OnSubscriptionSelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (suppressSubscriptionSelectionChanged)
                return;

            int selectedIndex = SubscriptionGroupSelector.SelectedIndex;
            if (selectedIndex < 0 || selectedIndex >= subscriptionGroups.Count)
            {
                selectedSubscription = null;
                UpdateSubscriptionActionAvailability();
                RefreshSubscriptionConfigs();
                return;
            }

            selectedSubscription = subscriptionGroups[selectedIndex];
            UpdateSubscriptionActionAvailability();
            RefreshSubscriptionConfigs();
            SetStatus(LocalizeFormat("Lang.Android.Status.SelectedSubscription", selectedSubscription.Directory.Name));
        }

        private async void OnImportConfigClick(object? sender, RoutedEventArgs e)
        {
            if (currentConfigImportMode == ConfigImportMode.Link)
            {
                if (TryImportConfigLink(ConfigLinkInput.Text, clearInputOnSuccess: true))
                {
                    ResetConfigImportState();
                    SetServersViewMode(ServersViewMode.Browse);
                }

                return;
            }

            if (pendingConfigImportFile == null)
            {
                SetStatus(Localize("Lang.Message.NoFileChoosen"));
                return;
            }

            try
            {
                await using var stream = await pendingConfigImportFile.OpenReadAsync();
                using StreamReader reader = new(stream);
                string content = await reader.ReadToEndAsync();
                if (TryImportConfigFileContent(pendingConfigImportFile.Name, content))
                {
                    ResetConfigImportState();
                    SetServersViewMode(ServersViewMode.Browse);
                }
            }
            catch (Exception ex)
            {
                SetStatus(MapExceptionToStatus(ex));
            }
        }

        private bool TryImportConfigLink(string? link, bool clearInputOnSuccess)
        {
            try
            {
                return TryImportConfigLinkCore(link, clearInputOnSuccess);
            }
            catch (Exception ex)
            {
                DiagnosticLog.Write("Import", "config link failed: " + ex.GetType().Name);
                SetStatus("Lang.Message.InvalidConfig");
                return false;
            }
        }

        private bool TryImportConfigLinkCore(string? link, bool clearInputOnSuccess)
        {
            string text = link ?? string.Empty;
            if (string.IsNullOrWhiteSpace(text))
            {
                SetStatus("Lang.Message.NoConfigLinkEntered");
                return false;
            }

            PastedInputResult classified = PastedInputClassifier.Classify(text);
            if (!classified.HasAny)
            {
                SetStatus("Lang.SmartImport.Nothing");
                return false;
            }

            string? firstServerRemark = null;
            SmartImportOutcome outcome = SmartImportService.Apply(
                classified,
                templateHandler.ConverLinkToConfig,
                (remark, data) =>
                {
                    configHandler.CreateConfig(remark, data);
                    firstServerRemark ??= remark;
                },
                templateHandler.ConvertLinkToSubscription,
                (remark, url, data) => configHandler.CreateSubscription(remark, url, data),
                ApplyBridgesFromSmartImport);

            if (classified.ServerLinks.Count == 1 && outcome.ServersAdded == 1 && firstServerRemark != null)
                AndroidConfigShareLinkStore.SaveSourceLink(BuildGeneralConfigPath(firstServerRemark), classified.ServerLinks[0].Trim());

            if (clearInputOnSuccess)
                ConfigLinkInput.Text = string.Empty;

            RefreshConfigs();
            RefreshSubscriptions();
            if (firstServerRemark != null)
                TrySelectConfigByName(firstServerRemark);
            ShowSection(NavigationSection.Servers);
            ShowServerTab(ServerTab.Configurations);
            SetServersViewMode(ServersViewMode.Browse);
            SetStatus(BuildSmartImportSummary(outcome));
            return outcome.AnyAdded;
        }

        private bool ApplyBridgesFromSmartImport(List<string> bridgeLines, BridgeType bridgeType)
        {
            // Create a switchable Tor bridge profile (a server-list entry) from the pasted bridges,
            // then select it so the app immediately routes through it вЂ” just like pasting a VLESS key.
            string profilePath = CreateTorBridgeProfile(bridgeType, bridgeLines);

            if (!string.IsNullOrWhiteSpace(profilePath))
                TrySelectConfigByPath(profilePath, showStatus: false);

            LoadTorSettingsIntoControls(settingsHandler.UserSettings);
            return true;
        }

        private string BuildSmartImportSummary(SmartImportOutcome outcome)
        {
            string summary = LocalizeFormat(
                "Lang.SmartImport.Summary",
                outcome.ServersAdded,
                outcome.SubscriptionsAdded,
                outcome.BridgesAdded);

            if (outcome.Failures > 0)
                summary += LocalizeFormat("Lang.SmartImport.Failures", outcome.Failures);

            if (outcome.BridgesUpdated)
                summary += " " + LocalizeFormat("Lang.SmartImport.BridgesEnabled", outcome.BridgeType);

            return summary;
        }

        private bool TryImportConfigFileContent(string fileName, string? content)
        {
            string normalizedContent = content?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(normalizedContent))
            {
                SetStatus("Lang.Message.InvalidConfig");
                return false;
            }

            string extension = System.IO.Path.GetExtension(fileName);
            if (string.IsNullOrWhiteSpace(extension))
                extension = ".json";

            string tempPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"{Guid.NewGuid():N}{extension}");

            try
            {
                string normalizedConfig = normalizedContent;
                if (!JsonUtility.IsJsonValid(normalizedContent))
                {
                    System.IO.File.WriteAllText(tempPath, normalizedContent);
                    Status loadStatus = core.LoadConfig(tempPath);
                    if (loadStatus.Code == Code.ERROR)
                    {
                        SetStatus(loadStatus.Content?.ToString() ?? "Lang.Message.InvalidConfig");
                        return false;
                    }

                    normalizedConfig = loadStatus.Content?.ToString() ?? normalizedContent;
                }

                string remark = FileUtility.GetValidFileName(System.IO.Path.GetFileNameWithoutExtension(fileName));
                if (string.IsNullOrWhiteSpace(remark))
                    remark = "imported-config";

                configHandler.CreateConfig(remark, normalizedConfig);
                AndroidConfigShareLinkStore.DeleteSourceLink(BuildGeneralConfigPath(remark));
                RefreshConfigs();
                TrySelectConfigByName(remark);
                ShowSection(NavigationSection.Servers);
                ShowServerTab(ServerTab.Configurations);
                SetServersViewMode(ServersViewMode.Browse);
                SetStatus(LocalizeFormat("Lang.Android.Status.ImportedConfigFile", remark));
                return true;
            }
            catch (Exception ex)
            {
                SetStatus(MapExceptionToStatus(ex));
                return false;
            }
            finally
            {
                try
                {
                    if (System.IO.File.Exists(tempPath))
                        System.IO.File.Delete(tempPath);
                }
                catch
                {
                }
            }
        }

        private void OnImportSubscriptionClick(object? sender, RoutedEventArgs e)
        {
            if (TryImportSubscription(SubscriptionRemarkInput.Text, SubscriptionLinkInput.Text))
            {
                ClearSubscriptionEditor();
                SetServersViewMode(ServersViewMode.Browse);
            }
        }

        private void OnCancelSubscriptionClick(object? sender, RoutedEventArgs e)
        {
            ClearSubscriptionEditor();
            SetServersViewMode(ServersViewMode.Browse);
        }

        private void OnPasteSubscriptionLinkClick(object? sender, RoutedEventArgs e)
        {
            PasteClipboardTextInto(SubscriptionLinkInput);
        }

        private bool TryImportSubscription(string? remark, string? link)
        {
            string normalizedRemark = remark?.Trim() ?? string.Empty;
            string normalizedLink = link?.Trim() ?? string.Empty;

            if (string.IsNullOrWhiteSpace(normalizedRemark))
            {
                SetStatus("Lang.Message.NoSubscriptionRemarksEntered");
                return false;
            }

            if (string.IsNullOrWhiteSpace(normalizedLink))
            {
                SetStatus("Lang.Message.NoSubscriptionLinkEntered");
                return false;
            }

            Status status = templateHandler.ConvertLinkToSubscription(normalizedRemark, normalizedLink);
            if (status.Code == Code.ERROR)
            {
                SetStatus(status.Content?.ToString() ?? "Lang.Message.UnsupportedSubscriptionLink");
                return false;
            }

            string[] payload = status.Content as string[] ?? Array.Empty<string>();
            if (payload.Length < 2)
            {
                SetStatus("Lang.Android.Status.ImportSubscriptionFailed");
                return false;
            }

            configHandler.CreateSubscription(payload[0], normalizedLink, payload[1]);
            RefreshSubscriptions();
            RefreshConfigs();

            string groupPath = System.IO.Path.Combine(InvisibleGorillaXRay.Values.Directory.CONFIGS, payload[0]);
            Config? firstConfig = configHandler.GetAllSubscriptionConfigs(groupPath).FirstOrDefault();
            if (firstConfig != null)
            {
                RefreshConfigs();
                TrySelectConfigByPath(firstConfig.Path);
            }

            ShowSection(NavigationSection.Servers);
            ShowServerTab(ServerTab.Subscriptions);
            SetServersViewMode(ServersViewMode.Browse);
            SetStatus(LocalizeFormat("Lang.Android.Status.SavedSubscription", payload[0]));
            return true;
        }

        private async void OnCheckSelectedConfigClick(object? sender, RoutedEventArgs e)
        {
            Config? currentConfig = configHandler.GetCurrentConfig();
            if (currentConfig == null)
            {
                SetStatus("Lang.Android.Status.SelectConfigFirst");
                return;
            }

            await CheckConfigAsync(currentConfig);
        }

        private async Task CheckGoidaProfileAsync()
        {
            if (AndroidVpnServiceController.IsRunning || isRunWorkerBusy)
            {
                SetStatus(Localize("Lang.Goida.CheckWhileTunnel"));
                return;
            }

            if (isCheckWorkerBusy)
                return;

            isCheckWorkerBusy = true;
            goidaCardCheckInProgress = true;
            SetStatus(LocalizeFormat("Lang.Android.Status.CheckingConfig", "Goida"));
            try
            {
                // Card check must not call the native VLESS probe. That probe plus a list
                // rebind is what kills the process from the server-list button.
                GoidaNode? node = await goidaHandler.Manager.ProbeActiveNodeTcpAsync();
                if (node == null)
                {
                    SetStatus(Localize("Lang.Goida.CardCheckNone"));
                    return;
                }

                if (node.LatencyMs >= 0)
                {
                    SetConfigAvailability(GoidaProfilePaths.MarkerPath, node.LatencyMs);
                    SetStatus(LocalizeFormat("Lang.Goida.CardCheckOk", node.DisplayName, node.LatencyMs));
                }
                else
                {
                    SetConfigAvailability(
                        GoidaProfilePaths.MarkerPath,
                        node.LatencyMs == -1
                            ? InvisibleGorillaXRay.Values.Availability.TIMEOUT
                            : InvisibleGorillaXRay.Values.Availability.ERROR);
                    SetStatus(LocalizeFormat("Lang.Goida.CardCheckFail", node.DisplayName));
                }

                RefreshConfigs();
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MainView.CheckGoidaCard", ex);
                SetStatus(Localize("Lang.Goida.ProbeFailed"));
            }
            finally
            {
                goidaCardCheckInProgress = false;
                isCheckWorkerBusy = false;
            }
        }

        private async Task CheckConfigAsync(Config config, string? availabilityKey = null)
        {
            if (isCheckWorkerBusy)
                return;

            string availabilityPath = availabilityKey ?? config.Path;
            isCheckWorkerBusy = true;
            SetStatus(LocalizeFormat("Lang.Android.Status.CheckingConfig", config.Name));
            try
            {
                await Task.Run(() =>
                {
                    Status loadStatus = core.LoadConfig(config.Path);
                    if (loadStatus.Code == Code.ERROR)
                    {
                        Dispatcher.UIThread.Post(() =>
                        {
                            SetConfigAvailability(availabilityPath, InvisibleGorillaXRay.Values.Availability.ERROR);
                            RefreshConfigs();
                            RefreshSubscriptions();
                            SetStatus(loadStatus.Content?.ToString() ?? "Lang.Message.InvalidConfig");
                        });
                        return;
                    }

                    string configContent = loadStatus.Content?.ToString() ?? string.Empty;
                    int ping = core.Test(configContent);

                    Dispatcher.UIThread.Post(() =>
                    {
                        if (ping >= 0)
                        {
                            SetConfigAvailability(availabilityPath, ping);
                            SetStatus(LocalizeFormat(
                                "Lang.Android.Status.CheckedConfigSuccess",
                                config.Name,
                                ping));
                        }
                        else if (ping == -1)
                        {
                            SetConfigAvailability(availabilityPath, InvisibleGorillaXRay.Values.Availability.TIMEOUT);
                            SetStatus(LocalizeFormat("Lang.Android.Status.CheckedConfigTimeout", config.Name));
                        }
                        else
                        {
                            SetConfigAvailability(availabilityPath, InvisibleGorillaXRay.Values.Availability.ERROR);
                            SetStatus(LocalizeFormat("Lang.Android.Status.CheckedConfigError", config.Name));
                        }

                        RefreshConfigs();
                        RefreshSubscriptions();
                    });
                });
            }
            catch (Exception ex)
            {
                SetConfigAvailability(availabilityPath, InvisibleGorillaXRay.Values.Availability.ERROR);
                SetStatus(MapExceptionToStatus(ex));
            }
            finally
            {
                isCheckWorkerBusy = false;
                RefreshConfigs();
                RefreshSubscriptions();
            }
        }

        private void OnShareSelectedConfigClick(object? sender, RoutedEventArgs e)
        {
            Config? currentConfig = configHandler.GetCurrentConfig();
            if (currentConfig == null)
            {
                SetStatus("Lang.Android.Status.SelectConfigFirst");
                return;
            }

            _ = ShareConfigAsync(currentConfig);
        }

        private Task ShareConfigAsync(Config config)
        {
            pendingConfigShare = config;
            ShowSection(NavigationSection.Servers);
            SetConfigShareVisible(true);
            return Task.CompletedTask;
        }

        private void OnCopyConfigLinkClick(object? sender, RoutedEventArgs e)
        {
            if (!TryGetPendingShareConfig(out Config? config))
                return;

            string? sourceLink = GetShareableLink(config);
            if (string.IsNullOrWhiteSpace(sourceLink))
            {
                SetStatus("Lang.Android.Status.ConfigLinkUnavailable");
                SetConfigShareVisible(false);
                return;
            }

            CopyTextToClipboard(sourceLink, config.Name);
            SetStatus(LocalizeFormat("Lang.Android.Status.CopiedConfigLink", config.Name));
            SetConfigShareVisible(false);
        }

        private void OnExportConfigClick(object? sender, RoutedEventArgs e)
        {
            if (!TryGetPendingShareConfig(out Config? config))
                return;

            if (!TryGetConfigContent(config, out string configContent))
                return;

            ShareText(configContent, config.Name);
            SetStatus(LocalizeFormat("Lang.Android.Status.SharedConfig", config.Name));
            SetConfigShareVisible(false);
        }

        private void OnCancelConfigShareClick(object? sender, RoutedEventArgs e)
        {
            SetConfigShareVisible(false);
        }

        private void OnDeleteSelectedConfigClick(object? sender, RoutedEventArgs e)
        {
            Config? currentConfig = configHandler.GetCurrentConfig();
            if (currentConfig == null)
            {
                SetStatus("Lang.Android.Status.SelectConfigFirst");
                return;
            }

            DeleteSelectedConfig(currentConfig);
        }

        private void DeleteSelectedConfig(Config config)
        {
            if (GoidaProfilePaths.IsMarker(config.Path)
                || OpenFluxProfilePaths.IsMarker(config.Path)
                || TorProfilePaths.IsMarker(config.Path))
                return;

            if (pendingConfigShare != null &&
                string.Equals(pendingConfigShare.Path, config.Path, StringComparison.OrdinalIgnoreCase))
            {
                SetConfigShareVisible(false);
            }

            bool deletedCurrentConfig = string.Equals(
                settingsHandler.UserSettings.GetCurrentConfigPath(),
                config.Path,
                StringComparison.OrdinalIgnoreCase);

            try
            {
                System.IO.File.Delete(config.Path);
                CleanupEmptySubscriptionDirectory(config);
                AndroidConfigShareLinkStore.DeleteSourceLink(config.Path);
                configAvailability.Remove(config.Path);
                RemoveTorProfileForPath(config.Path);
            }
            catch (Exception ex)
            {
                SetStatus(ex.Message);
                return;
            }

            RefreshConfigs();
            RefreshSubscriptions();

            if (deletedCurrentConfig)
            {
                string? fallbackPath = generalConfigs.LastOrDefault()?.Path;
                if (string.IsNullOrWhiteSpace(fallbackPath))
                {
                    Subscription? fallbackGroup = subscriptionGroups.LastOrDefault();
                    fallbackPath = fallbackGroup == null
                        ? null
                        : configHandler.GetAllSubscriptionConfigs(fallbackGroup.Directory.FullName).LastOrDefault()?.Path;
                }

                if (!string.IsNullOrWhiteSpace(fallbackPath))
                    TrySelectConfigByPath(fallbackPath);
                else
                    settingsHandler.UpdateCurrentConfigPath(string.Empty);
            }

            EnsureCurrentConfigPathIsValid();
            UpdateCurrentConfigSummary();
            UpdateRuntimeSummary();
            SetStatus(LocalizeFormat("Lang.Android.Status.DeletedConfig", config.Name));
        }

        private static void CleanupEmptySubscriptionDirectory(Config config)
        {
            if (config.Group != GroupType.SUBSCRIPTION)
                return;

            string? directoryPath = System.IO.Path.GetDirectoryName(config.Path);
            if (string.IsNullOrWhiteSpace(directoryPath) || !System.IO.Directory.Exists(directoryPath))
                return;

            bool hasRemainingConfigs = System.IO.Directory
                .EnumerateFiles(directoryPath)
                .Any(filePath => !filePath.EndsWith(".dat", StringComparison.OrdinalIgnoreCase));

            if (!hasRemainingConfigs)
                System.IO.Directory.Delete(directoryPath, true);
        }

        private void OnShareSubscriptionClick(object? sender, RoutedEventArgs e)
        {
            if (selectedSubscription == null)
            {
                SetStatus("Lang.Android.Status.SelectSubscriptionFirst");
                return;
            }

            ShareText(selectedSubscription.Url, selectedSubscription.Directory.Name);
            SetStatus(LocalizeFormat("Lang.Android.Status.SharedSubscription", selectedSubscription.Directory.Name));
        }

        private void OnRefreshSubscriptionClick(object? sender, RoutedEventArgs e)
        {
            if (selectedSubscription == null)
            {
                SetStatus("Lang.Android.Status.SelectSubscriptionFirst");
                return;
            }

            SubscriptionFetchContext.Previous = SubscriptionMeta.Load(selectedSubscription.Directory.FullName);
            Status status = templateHandler.ConvertLinkToSubscription(
                selectedSubscription.Directory.Name,
                selectedSubscription.Url);

            if (status.Code == Code.ERROR)
            {
                SetStatus(status.Content?.ToString() ?? "Lang.Android.Status.RefreshSubscriptionFailed");
                return;
            }

            string[] payload = status.Content as string[] ?? Array.Empty<string>();
            if (payload.Length < 2)
            {
                SetStatus("Lang.Android.Status.RefreshSubscriptionFailed");
                return;
            }

            configHandler.CreateSubscription(payload[0], selectedSubscription.Url, payload[1]);
            RefreshSubscriptions();
            RefreshConfigs();
            SetStatus(LocalizeFormat("Lang.Android.Status.RefreshedSubscription", payload[0]));
        }

        private void OnDeleteSubscriptionClick(object? sender, RoutedEventArgs e)
        {
            if (selectedSubscription == null)
            {
                SetStatus("Lang.Android.Status.SelectSubscriptionFirst");
                return;
            }

            bool deletedCurrentConfig = settingsHandler.UserSettings
                .GetCurrentConfigPath()
                .StartsWith(selectedSubscription.Directory.FullName, StringComparison.OrdinalIgnoreCase);

            string deletedName = selectedSubscription.Directory.Name;
            configHandler.DeleteSubscription(selectedSubscription);
            selectedSubscription = null;

            if (deletedCurrentConfig)
            {
                string? fallbackPath = configHandler.GetAllGeneralConfigs().LastOrDefault()?.Path;
                if (string.IsNullOrWhiteSpace(fallbackPath))
                {
                    Subscription? fallbackGroup = configHandler.GetAllGroups().LastOrDefault();
                    fallbackPath = fallbackGroup == null
                        ? null
                        : configHandler.GetAllSubscriptionConfigs(fallbackGroup.Directory.FullName).LastOrDefault()?.Path;
                }
                settingsHandler.UpdateCurrentConfigPath(fallbackPath ?? string.Empty);
            }

            RefreshSubscriptions();
            RefreshConfigs();
            EnsureCurrentConfigPathIsValid();
            SetStatus(LocalizeFormat("Lang.Android.Status.DeletedSubscription", deletedName));
        }

        private void OnSaveRawConfigClick(object? sender, RoutedEventArgs e)
        {
            string remark = ConfigRemarkInput.Text?.Trim() ?? string.Empty;
            string rawConfig = RawConfigInput.Text?.Trim() ?? string.Empty;

            if (string.IsNullOrWhiteSpace(remark))
            {
                SetStatus("Lang.Android.Status.EnterConfigName");
                return;
            }

            if (!JsonUtility.IsJsonValid(rawConfig))
            {
                SetStatus("Lang.Android.Status.RawConfigInvalidJson");
                return;
            }

            configHandler.CreateConfig(remark, rawConfig);
            AndroidConfigShareLinkStore.DeleteSourceLink(BuildGeneralConfigPath(remark));
            ConfigRemarkInput.Text = string.Empty;
            RawConfigInput.Text = string.Empty;
            RefreshConfigs();
            TrySelectConfigByName(remark);
            ShowSection(NavigationSection.Servers);
            ShowServerTab(ServerTab.Configurations);
            SetServersViewMode(ServersViewMode.Browse);
            SetAdvancedImportVisible(false);
            SetStatus(LocalizeFormat("Lang.Android.Status.SavedRawConfig", remark));
        }

        private void HandlePendingImport(AndroidPendingImport pendingImport)
        {
            ShowSection(NavigationSection.Servers);
            EnsureServersSectionInitialized();

            switch (pendingImport.Kind)
            {
                case AndroidImportKind.ConfigLink:
                    ShowServerTab(ServerTab.Configurations);
                    TryImportConfigLink(pendingImport.Value, clearInputOnSuccess: false);
                    break;

                case AndroidImportKind.SubscriptionLink:
                    ShowServerTab(ServerTab.Subscriptions);
                    TryImportSubscription(BuildSubscriptionRemarkFromLink(pendingImport.Value), pendingImport.Value);
                    break;

                case AndroidImportKind.ConfigFile:
                    ShowServerTab(ServerTab.Configurations);
                    TryImportConfigFileContent(
                        fileName: pendingImport.DisplayName ?? "imported-config.json",
                        content: pendingImport.Value);
                    break;
            }
        }

        private static string BuildSubscriptionRemarkFromLink(string link)
        {
            if (Uri.TryCreate(link, UriKind.Absolute, out Uri? uri))
            {
                string hostRemark = FileUtility.GetValidFileName(uri.Host);
                if (!string.IsNullOrWhiteSpace(hostRemark))
                    return hostRemark;
            }

            return "imported-subscription";
        }

        private static string BuildGeneralConfigPath(string remark)
        {
            string safeRemark = FileUtility.GetValidFileName(remark);
            if (string.IsNullOrWhiteSpace(safeRemark))
                safeRemark = "imported-config";

            return System.IO.Path.Combine(InvisibleGorillaXRay.Values.Directory.CONFIGS, $"{safeRemark}.json");
        }

        private string? GetShareableLink(Config config)
        {
            if (AndroidConfigShareLinkStore.TryGetSourceLink(config.Path, out string? sourceLink))
                return sourceLink;

            if (config.Group != GroupType.SUBSCRIPTION)
                return null;

            string? configDirectory = System.IO.Path.GetDirectoryName(config.Path);
            if (string.IsNullOrWhiteSpace(configDirectory))
                return null;

            Subscription? matchingGroup = subscriptionGroups.FirstOrDefault(group =>
                string.Equals(group.Directory.FullName, configDirectory, StringComparison.OrdinalIgnoreCase));

            matchingGroup ??= configHandler.GetAllGroups().FirstOrDefault(group =>
                string.Equals(group.Directory.FullName, configDirectory, StringComparison.OrdinalIgnoreCase));

            return matchingGroup?.Url?.Trim();
        }

        private bool TryGetPendingShareConfig(out Config config)
        {
            if (pendingConfigShare != null)
            {
                config = pendingConfigShare;
                return true;
            }

            config = null!;
            SetStatus("Lang.Android.Status.SelectConfigFirst");
            SetConfigShareVisible(false);
            return false;
        }

        private bool TryGetConfigContent(Config config, out string configContent)
        {
            configContent = string.Empty;
            if (!System.IO.File.Exists(config.Path))
            {
                SetStatus("Lang.Message.FileDoesntExists");
                SetConfigShareVisible(false);
                return false;
            }

            configContent = System.IO.File.ReadAllText(config.Path).Trim();
            if (!string.IsNullOrWhiteSpace(configContent))
                return true;

            SetStatus("Lang.Message.InvalidConfig");
            SetConfigShareVisible(false);
            return false;
        }

        private string MapExceptionToStatus(Exception exception)
        {
            return exception switch
            {
                DllNotFoundException => Localize("Lang.Android.Status.NativeRuntimeUnavailable"),
                EntryPointNotFoundException => Localize("Lang.Android.Status.NativeRuntimeUnavailable"),
                _ => exception.Message
            };
        }

        private static bool TryExtractOutboundEndpoint(string configContent, out string host, out int port)
        {
            host = string.Empty;
            port = 0;

            if (string.IsNullOrWhiteSpace(configContent))
                return false;

            using JsonDocument document = JsonDocument.Parse(configContent);
            if (!document.RootElement.TryGetProperty("outbounds", out JsonElement outbounds)
                || outbounds.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            foreach (JsonElement outbound in outbounds.EnumerateArray())
            {
                if (TryExtractFromVnext(outbound, out host, out port))
                    return true;

                if (TryExtractFromServers(outbound, out host, out port))
                    return true;

                if (TryExtractRecursively(outbound, out host, out port))
                    return true;
            }

            return false;

            static bool TryExtractFromVnext(JsonElement outbound, out string extractedHost, out int extractedPort)
            {
                extractedHost = string.Empty;
                extractedPort = 0;

                if (!outbound.TryGetProperty("settings", out JsonElement settings)
                    || !settings.TryGetProperty("vnext", out JsonElement vnext)
                    || vnext.ValueKind != JsonValueKind.Array)
                {
                    return false;
                }

                foreach (JsonElement endpoint in vnext.EnumerateArray())
                {
                    if (TryReadEndpoint(endpoint, out extractedHost, out extractedPort))
                        return true;
                }

                return false;
            }

            static bool TryExtractFromServers(JsonElement outbound, out string extractedHost, out int extractedPort)
            {
                extractedHost = string.Empty;
                extractedPort = 0;

                if (!outbound.TryGetProperty("settings", out JsonElement settings)
                    || !settings.TryGetProperty("servers", out JsonElement servers)
                    || servers.ValueKind != JsonValueKind.Array)
                {
                    return false;
                }

                foreach (JsonElement endpoint in servers.EnumerateArray())
                {
                    if (TryReadEndpoint(endpoint, out extractedHost, out extractedPort))
                        return true;
                }

                return false;
            }

            static bool TryReadEndpoint(JsonElement endpoint, out string extractedHost, out int extractedPort)
            {
                extractedHost = string.Empty;
                extractedPort = 0;

                string? address = TryGetString(endpoint, "address")
                    ?? TryGetString(endpoint, "server")
                    ?? TryGetString(endpoint, "host");

                if (string.IsNullOrWhiteSpace(address))
                    return false;

                int parsedPort = TryGetInt(endpoint, "port");
                if (parsedPort <= 0)
                    parsedPort = TryGetInt(endpoint, "server_port");

                if (parsedPort <= 0)
                    return false;

                extractedHost = address;
                extractedPort = parsedPort;
                return true;

                static string? TryGetString(JsonElement element, string propertyName)
                {
                    if (!element.TryGetProperty(propertyName, out JsonElement property))
                        return null;

                    return property.ValueKind == JsonValueKind.String
                        ? property.GetString()
                        : null;
                }

                static int TryGetInt(JsonElement element, string propertyName)
                {
                    if (!element.TryGetProperty(propertyName, out JsonElement property))
                        return 0;

                    return property.ValueKind switch
                    {
                        JsonValueKind.Number when property.TryGetInt32(out int numericValue) => numericValue,
                        JsonValueKind.String when int.TryParse(property.GetString(), out int stringValue) => stringValue,
                        _ => 0
                    };
                }
            }

            static bool TryExtractRecursively(JsonElement element, out string extractedHost, out int extractedPort)
            {
                extractedHost = string.Empty;
                extractedPort = 0;

                if (TryReadEndpoint(element, out extractedHost, out extractedPort))
                    return true;

                switch (element.ValueKind)
                {
                    case JsonValueKind.Object:
                        foreach (JsonProperty property in element.EnumerateObject())
                        {
                            if (TryExtractRecursively(property.Value, out extractedHost, out extractedPort))
                                return true;
                        }
                        break;

                    case JsonValueKind.Array:
                        foreach (JsonElement item in element.EnumerateArray())
                        {
                            if (TryExtractRecursively(item, out extractedHost, out extractedPort))
                                return true;
                        }
                        break;
                }

                return false;
            }
        }

        private static Protocol ParseProtocol(string? selectedValue, Protocol fallback)
        {
            return Enum.TryParse(selectedValue, ignoreCase: true, out Protocol parsed)
                ? parsed
                : fallback;
        }

        private void PasteClipboardTextInto(TextBox target)
        {
            try
            {
                if (global::Android.App.Application.Context?.GetSystemService(Context.ClipboardService) is not ClipboardManager clipboardManager)
                {
                    SetStatus("Lang.Android.Status.ClipboardEmpty");
                    return;
                }

                ClipData? primaryClip = clipboardManager.PrimaryClip;
                if (primaryClip == null || primaryClip.ItemCount == 0)
                {
                    SetStatus("Lang.Android.Status.ClipboardEmpty");
                    return;
                }

                ClipData.Item? item = primaryClip.GetItemAt(0);
                string? text = item?.Text;

                if (string.IsNullOrWhiteSpace(text))
                    text = item?.CoerceToText(global::Android.App.Application.Context)?.ToString();

                if (string.IsNullOrWhiteSpace(text))
                {
                    SetStatus("Lang.Android.Status.ClipboardEmpty");
                    return;
                }

                target.Text = text.Trim();
                RequestControlFocus(target);
                SetStatus("Lang.Android.Status.PastedFromClipboard");
            }
            catch
            {
                SetStatus("Lang.Android.Status.ClipboardEmpty");
            }
        }

        private string NormalizeStatusMessage(string? message)
        {
            if (string.IsNullOrWhiteSpace(message))
                return string.Empty;

            return message.StartsWith("Lang.", StringComparison.Ordinal)
                ? Localize(message)
                : message;
        }

        private static void ShareText(string text, string title)
        {
            try
            {
                Intent shareIntent = new Intent(Intent.ActionSend);
                shareIntent.SetType("text/plain");
                shareIntent.PutExtra(Intent.ExtraText, text);
                shareIntent.PutExtra(Intent.ExtraTitle, title);

                Intent? chooserIntent = Intent.CreateChooser(shareIntent, title);
                if (chooserIntent == null)
                    return;

                chooserIntent.AddFlags(ActivityFlags.NewTask);
                global::Android.App.Application.Context?.StartActivity(chooserIntent);
            }
            catch
            {
            }
        }

        private void CopyTextToClipboard(string text, string title)
        {
            try
            {
                if (global::Android.App.Application.Context?.GetSystemService(Context.ClipboardService) is ClipboardManager clipboardManager)
                    clipboardManager.PrimaryClip = ClipData.NewPlainText(title, text);
            }
            catch
            {
                SetStatus("Lang.Android.Status.ClipboardEmpty");
            }
        }

        private static void OpenExternalUrl(string url)
        {
            try
            {
                Intent intent = new Intent(Intent.ActionView);
                intent.SetData(global::Android.Net.Uri.Parse(url));
                intent.AddFlags(ActivityFlags.NewTask);
                global::Android.App.Application.Context?.StartActivity(intent);
            }
            catch
            {
            }
        }

    }
}
