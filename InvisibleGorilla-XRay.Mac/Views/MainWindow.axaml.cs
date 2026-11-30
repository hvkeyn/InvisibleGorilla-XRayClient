using System;
using System.Collections.Generic;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace InvisibleGorillaXRay.Mac.Views
{
    using Core;
    using Models;
    using Values;
    using InvisibleGorillaXRay.Services;
    using InvisibleGorillaXRay.Services.Analytics.General;
    using InvisibleGorillaXRay.Services.Analytics.MainWindow;

    public partial class MainWindow : Window
    {
        private bool isRerunRequest;
        private bool isRunWorkerBusy;

        public bool IsServerRunning => isRunWorkerBusy;
        private bool isDialogOpen;
        private readonly ConnectionInfoService connectionInfoService = new();
        private DispatcherTimer connectionInfoTimer;
        private CancellationTokenSource connectionInfoCancellation;
        private CancellationTokenSource scheduledRefreshCts;
        private readonly SemaphoreSlim connectionInfoRefreshGate = new(1, 1);
        private int connectionInfoFailureRetries;
        private int connectionInfoProxyWaitRetries;
        private const int ConnectionInfoMaxFailureRetries = 4;
        private const int ConnectionInfoMaxProxyWaitRetries = 8;
        private DateTime connectionCheckGraceUntil = DateTime.MinValue;
        private string baselineIp = string.Empty;
        private bool isConnected;

        private DispatcherTimer trafficTimer;
        private long trafficPrevUp;
        private long trafficPrevDown;
        private DateTime trafficPrevAt;
        private int trafficBusy;
        private bool trafficLogged;
        private const int TrafficSlotCount = 32;
        private readonly double[] trafficSamples = new double[TrafficSlotCount];
        private int trafficWriteIndex;
        private int trafficLogTicks;

        [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "sel_registerName")]
        private static extern IntPtr sel_registerName(string name);

        [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
        private static extern IntPtr objc_msgSend(IntPtr receiver, IntPtr selector);

        [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
        private static extern void objc_msgSendUlong(IntPtr receiver, IntPtr selector, ulong value);

        private Func<bool> isNeedToShowPolicyWindow;
        private Func<bool> shouldStartHidden;
        private Func<bool> isNeedToAutoConnect;
        private Func<Config> getConfig;
        private Func<UserSettings> getUserSettings;
        private Func<Status> loadConfig;
        private Func<Status> enableMode;
        private Func<Status> checkForUpdate;
        private Func<ServerWindow> openServerWindow;
        private Func<SettingsWindow> openSettingsWindow;
        private Func<UpdateWindow> openUpdateWindow;
        private Func<AboutWindow> openAboutWindow;
        private Func<PolicyWindow> openPolicyWindow;
        private Func<string> getServerDisplayText;
        private Action<string> onRunServer;
        private Action<string> onRunFailed;
        private Action onCancelServer;
        private Action onStopServer;
        private Action onDisableMode;
        private Action onGenerateClientId;
        private Action onGitHubClick;
        private Action onBugReportingClick;
        private Action<string> onCustomLinkClick;
        private Func<InvisibleGorillaXRay.Services.Goida.GoidaMainPresentation> getGoidaPresentation;
        private Func<IWebProxy> createActiveProbeProxy;

        private LocalizationService LocalizationService => ServiceLocator.Get<LocalizationService>();
        private AnalyticsService AnalyticsService => ServiceLocator.Get<AnalyticsService>();

        public MainWindow()
        {
            InitializeComponent();
#if DEBUG
            Title = "Invisible Gorilla XRay · debug";
#endif

            Opened += OnWindowOpened;

            Resized += (_, _) => InvisibleGorillaXRay.Core.DiagnosticLog.Write(
                "Window", $"resized {Bounds.Width:0}x{Bounds.Height:0} state={WindowState}");
            PropertyChanged += (_, e) =>
            {
                if (e.Property == WindowStateProperty)
                    InvisibleGorillaXRay.Core.DiagnosticLog.Write("Window", $"state changed to {WindowState}");
            };
        }

        public void Setup(
            Func<bool> isNeedToShowPolicyWindow,
            Func<bool> shouldStartHidden,
            Func<bool> isNeedToAutoConnect,
            Func<Config> getConfig,
            Func<UserSettings> getUserSettings,
            Func<Status> loadConfig,
            Func<Status> enableMode,
            Func<Status> checkForUpdate,
            Func<ServerWindow> openServerWindow,
            Func<SettingsWindow> openSettingsWindow,
            Func<UpdateWindow> openUpdateWindow,
            Func<AboutWindow> openAboutWindow,
            Func<PolicyWindow> openPolicyWindow,
            Func<string> getServerDisplayText,
            Action<string> onRunServer,
            Action onStopServer,
            Action onCancelServer,
            Action onDisableMode,
            Action onGenerateClientId,
            Action onGitHubClick,
            Action onBugReportingClick,
            Action<string> onCustomLinkClick,
            Func<InvisibleGorillaXRay.Services.Goida.GoidaMainPresentation> getGoidaPresentation = null,
            Func<IWebProxy> createActiveProbeProxy = null,
            Action<string> onRunFailed = null)
        {
            this.isNeedToShowPolicyWindow = isNeedToShowPolicyWindow;
            this.shouldStartHidden = shouldStartHidden;
            this.isNeedToAutoConnect = isNeedToAutoConnect;
            this.getConfig = getConfig;
            this.getUserSettings = getUserSettings;
            this.loadConfig = loadConfig;
            this.checkForUpdate = checkForUpdate;
            this.openServerWindow = openServerWindow;
            this.openSettingsWindow = openSettingsWindow;
            this.openUpdateWindow = openUpdateWindow;
            this.openAboutWindow = openAboutWindow;
            this.openPolicyWindow = openPolicyWindow;
            this.getServerDisplayText = getServerDisplayText;
            this.onRunServer = onRunServer;
            this.onRunFailed = onRunFailed;
            this.onCancelServer = onCancelServer;
            this.onStopServer = onStopServer;
            this.enableMode = enableMode;
            this.onDisableMode = onDisableMode;
            this.onGenerateClientId = onGenerateClientId;
            this.onGitHubClick = onGitHubClick;
            this.onBugReportingClick = onBugReportingClick;
            this.onCustomLinkClick = onCustomLinkClick;
            this.getGoidaPresentation = getGoidaPresentation;
            this.createActiveProbeProxy = createActiveProbeProxy;

            UpdateUI();
        }

        private void FitDesktopWindow()
        {
            var screen = Screens?.ScreenFromWindow(this) ?? Screens?.Primary;
            if (screen == null)
                return;

            double scaling = screen.Scaling <= 0 ? 1 : screen.Scaling;
            double availWidth = screen.WorkingArea.Width / scaling;
            double availHeight = screen.WorkingArea.Height / scaling;
            if (availWidth < 200 || availHeight < 200)
                return;

            double fittedWidth = Math.Min(Width, Math.Max(320, availWidth - 8));
            double fittedHeight = Math.Min(Height, Math.Max(420, availHeight - 8));
            MinWidth = Math.Min(400, fittedWidth);
            MinHeight = Math.Min(640, fittedHeight);
            Width = fittedWidth;
            Height = fittedHeight;
        }

        private void OnWindowOpened(object sender, EventArgs e)
        {
            try
            {
                FitDesktopWindow();
                ScheduleWindowChromeLog();
                MaybeCaptureSnapshot();
                MaybeRunMinimizeTest();
                TryOpenPolicyWindow();
                InitializeConnectionInfoTimer();
                TryStartHidden();
                ScheduleAutoConnect();
                RunUpdateCheck();

                AnalyticsService.SendEvent(new AppOpenedEvent());
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("MacMainWindow.OnWindowOpened", ex);
            }
        }

        public void UpdateUI()
        {
            if (getServerDisplayText != null)
                textServerConfig.Text = getServerDisplayText.Invoke();
            else
            {
                Config config = getConfig?.Invoke();
                textServerConfig.Text = config == null
                    ? LocalizationService.GetTerm(Localization.NO_SERVER_CONFIGURATION)
                    : config.Name;
            }

            ApplyGoidaSummary();
        }

        private static readonly IBrush WifiInactiveBrush = new SolidColorBrush(Color.Parse("#4A4A4A"));

        private void ApplyGoidaSummary()
        {
            if (panelGoidaDetails == null)
                return;

            InvisibleGorillaXRay.Services.Goida.GoidaMainPresentation presentation =
                getGoidaPresentation?.Invoke() ?? new InvisibleGorillaXRay.Services.Goida.GoidaMainPresentation();

            if (string.IsNullOrWhiteSpace(presentation.Summary))
            {
                panelGoidaDetails.IsVisible = false;
                return;
            }

            IBrush statusBrush = new SolidColorBrush(Color.Parse(presentation.ColorHex));
            int level = presentation.SignalLevel;

            wifiDot.Fill = statusBrush;
            wifiArcInner.Stroke = level >= 2 ? statusBrush : WifiInactiveBrush;
            wifiArcMiddle.Stroke = level >= 3 ? statusBrush : WifiInactiveBrush;
            wifiArcOuter.Stroke = level >= 4 ? statusBrush : WifiInactiveBrush;

            textGoidaSignalLabel.Text = LocalizeOrKey(presentation.QualityLabel);
            textGoidaSignalLabel.Foreground = statusBrush;
            textGoidaLatency.Text = presentation.LatencyText;
            textGoidaSummary.Text = presentation.Summary;
            panelGoidaDetails.IsVisible = true;
        }

        private string LocalizeOrKey(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
                return string.Empty;

            object value = null;
            Avalonia.Application.Current?.TryFindResource(key, out value);
            return value as string ?? key;
        }

        public void TryRerun()
        {
            if (!isRunWorkerBusy)
                return;

            onStopServer.Invoke();
            isRerunRequest = true;
        }

        public void TryDisableModeAndRerun()
        {
            if (!isRunWorkerBusy)
                return;

            Task.Run(() => onDisableMode.Invoke());
            onStopServer.Invoke();
            isRerunRequest = true;
        }

        private void RunWorkerAsync()
        {
            if (isRunWorkerBusy)
                return;

            isRunWorkerBusy = true;

            Task.Run(() =>
            {
                try
                {
                    Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        ShowWaitForRunStatus();
                        SetHomeProgress(10, Loc("Lang.Home.Step.Connecting"));
                    });

                    Status configStatus = loadConfig.Invoke();

                    Dispatcher.UIThread.InvokeAsync(() => SetHomeProgress(45, Loc("Lang.Home.Step.Core")));

                    if (configStatus.Code == Code.ERROR)
                    {
                        Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            HandleConfigError(configStatus);
                            ShowStopStatus();
                        });
                        return;
                    }

                    Dispatcher.UIThread.InvokeAsync(() => SetHomeProgress(75, Loc("Lang.Home.Step.Proxy")));
                    Status modeStatus = enableMode.Invoke();

                    if (modeStatus.Code == Code.ERROR)
                    {
                        Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            System.Diagnostics.Debug.WriteLine(
                                $"Mode error: {modeStatus.Content}");
                            ShowStopStatus();
                        });
                        return;
                    }
                    else if (modeStatus.Code == Code.INFO && modeStatus.SubCode == SubCode.CANCELED)
                    {
                        Dispatcher.UIThread.InvokeAsync(ShowStopStatus);
                        return;
                    }

                    Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        SetHomeProgress(100, Loc("Lang.Home.Step.Running"));
                        ShowRunStatus();
                    });

                    try
                    {
                        onRunServer.Invoke(configStatus.Content.ToString());
                    }
                    catch (Exception ex)
                    {
                        Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            System.Diagnostics.Debug.WriteLine($"Run server error: {ex.Message}");
                            onRunFailed?.Invoke(ex.Message);
                            ShowStopStatus();
                        });
                        return;
                    }

                    Dispatcher.UIThread.InvokeAsync(ShowStopStatus);
                }
                finally
                {
                    isRunWorkerBusy = false;

                    if (isRerunRequest)
                    {
                        isRerunRequest = false;
                        RunWorkerAsync();
                    }
                }
            });
        }

        private void HandleConfigError(Status configStatus)
        {
            switch (configStatus.SubCode)
            {
                case SubCode.NO_CONFIG:
                    OpenServerWindow();
                    break;
                case SubCode.INVALID_CONFIG:
                    System.Diagnostics.Debug.WriteLine(
                        $"Invalid config: {configStatus.Content}");
                    break;
            }
        }

        private void RunUpdateCheck()
        {
            Task.Run(() =>
            {
                try
                {
                    Status updateStatus = checkForUpdate.Invoke();
                    if (updateStatus.SubCode == SubCode.UPDATE_AVAILABLE)
                    {
                        Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            notificationUpdate.IsVisible = true;
                        });
                    }
                }
                catch { }
            });
        }

        private void OnManageServersClick(object sender, TappedEventArgs e)
        {
            e.Handled = true;
            OpenServerWindow();
            AnalyticsService.SendEvent(new ManageServersButtonClickedEvent());
        }

        private void OnRunButtonClick(object sender, RoutedEventArgs e)
        {
            RunWorkerAsync();
            AnalyticsService.SendEvent(new RunButtonClickedEvent());
        }

        private void OnStopButtonClick(object sender, RoutedEventArgs e)
        {
            onStopServer.Invoke();
            Task.Run(() => onDisableMode.Invoke());
            isRerunRequest = false;
            AnalyticsService.SendEvent(new StopButtonClickedEvent());
        }

        private void OnCancelButtonClick(object sender, RoutedEventArgs e)
        {
            if (!isRunWorkerBusy)
                return;

            onCancelServer.Invoke();
        }

        private void OnGitHubButtonClick(object sender, RoutedEventArgs e)
        {
            onGitHubClick.Invoke();
            AnalyticsService.SendEvent(new GitHubButtonClickedEvent());
        }

        private void OnBugReportingButtonClick(object sender, RoutedEventArgs e)
        {
            onBugReportingClick.Invoke();
            AnalyticsService.SendEvent(new BugReportingButtonClickedEvent());
        }

        private void OnSettingsButtonClick(object sender, RoutedEventArgs e)
        {
            OpenSettingsWindow();
            AnalyticsService.SendEvent(new SettingsButtonClickedEvent());
        }

        private void OnUpdateButtonClick(object sender, RoutedEventArgs e)
        {
            OpenUpdateWindow();
            AnalyticsService.SendEvent(new UpdateButtonClickedEvent());
        }

        private void OnRefreshInfoButtonClick(object sender, RoutedEventArgs e)
        {
            _ = RefreshConnectionInfoAsync();
        }

        private void OnAboutButtonClick(object sender, RoutedEventArgs e)
        {
            OpenAboutWindow();
            AnalyticsService.SendEvent(new AboutButtonClickedEvent());
        }

        private void TryStartHidden()
        {
            if (!shouldStartHidden.Invoke())
                return;

            Hide();
        }

        private void ScheduleAutoConnect()
        {
            if (isNeedToAutoConnect == null || !isNeedToAutoConnect.Invoke())
                return;

            // Grab a direct-connection baseline before the tunnel is up, otherwise the
            // "IP changed" check compares the VPN address with itself.
            ScheduleConnectionInfoRefresh(TimeSpan.FromMilliseconds(150));

            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                if (!isRunWorkerBusy && !isConnected)
                    OnRunButtonClick(null, null);
            };
            timer.Start();
        }

        private void TryAutoConnect()
        {
            if (!isNeedToAutoConnect.Invoke())
                return;

            OnRunButtonClick(null, null);
        }

        private void TryOpenPolicyWindow()
        {
            if (!isNeedToShowPolicyWindow.Invoke())
                return;

            onGenerateClientId.Invoke();
            AnalyticsService.SendEvent(new NewUserEvent());

            PolicyWindow policyWindow = openPolicyWindow.Invoke();
            policyWindow.ShowDialog(this);
        }

        private async void OpenServerWindow()
        {
            if (isDialogOpen) return;
            isDialogOpen = true;
            try
            {
                ServerWindow serverWindow = openServerWindow.Invoke();
                await serverWindow.ShowDialog(this);
                UpdateUI();
            }
            finally { isDialogOpen = false; }
        }

        private async void OpenSettingsWindow()
        {
            if (isDialogOpen) return;
            isDialogOpen = true;
            try
            {
                SettingsWindow settingsWindow = openSettingsWindow.Invoke();
                await settingsWindow.ShowDialog(this);
                UpdateUI();
            }
            finally { isDialogOpen = false; }
        }

        private void OpenUpdateWindow()
        {
            UpdateWindow updateWindow = openUpdateWindow.Invoke();
            updateWindow.ShowDialog(this);
        }

        private void OpenAboutWindow()
        {
            AboutWindow aboutWindow = openAboutWindow.Invoke();
            aboutWindow.ShowDialog(this);
        }

        private void ShowRunStatus()
        {
            isConnected = true;
            connectionInfoFailureRetries = 0;
            connectionInfoProxyWaitRetries = 0;
            connectionCheckGraceUntil = DateTime.UtcNow.AddSeconds(6);
            statusRun.IsVisible = true;
            statusStop.IsVisible = false;
            statusWaitForRun.IsVisible = false;

            buttonStop.IsVisible = true;
            buttonCancel.IsVisible = false;
            buttonRun.IsVisible = false;
            UpdateHomeLinkBadge();
            StartTrafficMonitor();
            ScheduleConnectionInfoRefresh(TimeSpan.FromSeconds(4));
        }

        private void ShowStopStatus()
        {
            SetHomeProgress(0, string.Empty);
            isConnected = false;
            connectionInfoFailureRetries = 0;
            connectionInfoProxyWaitRetries = 0;
            connectionCheckGraceUntil = DateTime.MinValue;
            statusStop.IsVisible = true;
            if (homeLinkBadge != null)
                homeLinkBadge.IsVisible = false;
            statusRun.IsVisible = false;
            statusWaitForRun.IsVisible = false;

            buttonRun.IsVisible = true;
            buttonCancel.IsVisible = false;
            buttonStop.IsVisible = false;
            StopTrafficMonitor();
            ScheduleConnectionInfoRefresh(TimeSpan.FromMilliseconds(200));
        }

        private void UpdateHomeLinkBadge()
        {
            if (homeLinkBadge == null || homeLinkText == null)
                return;

            string label = InvisibleGorillaXRay.Handlers.Tor.TorManager.LatestLinkLabel;
            UserSettings settings = getUserSettings?.Invoke();
            bool tor = settings != null && (
                InvisibleGorillaXRay.Services.Tor.TorProfilePaths.IsMarker(settings.GetCurrentConfigPath())
                || settings.GetTorSettings().GetEnabled());
            if (!tor || string.IsNullOrWhiteSpace(label))
            {
                homeLinkBadge.IsVisible = false;
                return;
            }

            homeLinkText.Text = string.Format(Loc("Lang.Tor.Link.Badge"), label);
            homeLinkBadge.IsVisible = true;
        }

        private void ShowWaitForRunStatus()
        {
            statusWaitForRun.IsVisible = true;
            statusStop.IsVisible = false;
            statusRun.IsVisible = false;

            buttonCancel.IsVisible = true;
            buttonRun.IsVisible = false;
            buttonStop.IsVisible = false;
            StopTrafficMonitor();
        }

        private void MaybeRunMinimizeTest()
        {
            if (Environment.GetEnvironmentVariable("IGX_MINIMIZE_TEST") != "1")
                return;

            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                InvisibleGorillaXRay.Core.DiagnosticLog.Write("Window", "minimize test: setting Minimized");
                WindowState = WindowState.Minimized;

                var restore = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                restore.Tick += (_, _) =>
                {
                    restore.Stop();
                    InvisibleGorillaXRay.Core.DiagnosticLog.Write("Window", "minimize test: restoring Normal");
                    WindowState = WindowState.Normal;
                    Activate();
                };
                restore.Start();
            };
            timer.Start();
        }

        private void MaybeCaptureSnapshot()
        {
            try
            {
                string path = Environment.GetEnvironmentVariable("IGX_SNAPSHOT");
                if (string.IsNullOrWhiteSpace(path))
                    return;

                string sizeSetting = Environment.GetEnvironmentVariable("IGX_SNAPSHOT_SIZE");
                if (!string.IsNullOrWhiteSpace(sizeSetting))
                {
                    string[] parts = sizeSetting.Split('x');
                    if (parts.Length == 2
                        && double.TryParse(parts[0], out double w)
                        && double.TryParse(parts[1], out double h))
                    {
                        Width = Math.Max(320, w);
                        Height = Math.Max(420, h);
                    }
                }

                var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    try
                    {
                        var size = new PixelSize(
                            Math.Max(1, (int)Math.Round(Bounds.Width)),
                            Math.Max(1, (int)Math.Round(Bounds.Height)));
                        using var bitmap = new RenderTargetBitmap(size, new Vector(96, 96));
                        bitmap.Render(this);
                        bitmap.Save(path);
                        InvisibleGorillaXRay.Core.DiagnosticLog.Write("Snapshot", $"saved {path} {size.Width}x{size.Height}");
                    }
                    catch (Exception ex)
                    {
                        InvisibleGorillaXRay.Core.DiagnosticLog.WriteException("Snapshot", ex);
                    }
                };
                timer.Start();
            }
            catch { }
        }

        private void ScheduleWindowChromeLog()
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                LogWindowChrome();
            };
            timer.Start();
        }

        private void LogWindowChrome()
        {
            try
            {
                long mask = -1;
                var handle = TryGetPlatformHandle();
                if (handle != null && handle.Handle != IntPtr.Zero)
                {
                    IntPtr window = handle.Handle;
                    mask = (long)objc_msgSend(window, sel_registerName("styleMask"));

                    // The green button should zoom (maximise) the window instead of entering
                    // macOS fullscreen, where the traffic lights disappear and the window looks
                    // impossible to restore.
                    const ulong NSWindowCollectionBehaviorFullScreenNone = 1UL << 9;
                    ulong behavior = (ulong)objc_msgSend(window, sel_registerName("collectionBehavior"));
                    objc_msgSendUlong(window, sel_registerName("setCollectionBehavior:"),
                        behavior | NSWindowCollectionBehaviorFullScreenNone);
                }

                InvisibleGorillaXRay.Core.DiagnosticLog.Write(
                    "Window",
                    $"decorations={SystemDecorations} canResize={CanResize} " +
                    $"state={WindowState} size={Width}x{Height} styleMask={mask}");
            }
            catch (Exception ex)
            {
                InvisibleGorillaXRay.Core.DiagnosticLog.WriteException("Window.Chrome", ex);
            }
        }

        private void PushTrafficSample(double bytesPerSecond)
        {
            trafficSamples[trafficWriteIndex] = bytesPerSecond;
            trafficWriteIndex = (trafficWriteIndex + 1) % TrafficSlotCount;

            double max = 1024;
            for (int i = 0; i < trafficSamples.Length; i++)
                max = Math.Max(max, trafficSamples[i]);

            const double width = 300;
            const double height = 18;
            const double inset = 2;
            double step = (width - inset * 2) / (TrafficSlotCount - 1);

            var line = new List<Avalonia.Point>(TrafficSlotCount);
            for (int i = 0; i < TrafficSlotCount; i++)
            {
                double value = trafficSamples[(trafficWriteIndex + i) % TrafficSlotCount];
                double normalized = Math.Min(1, value / max);
                double y = height - 1 - Math.Max(1, normalized * (height - 4));
                line.Add(new Avalonia.Point(inset + i * step, y));
            }

            if (trafficLine != null)
                trafficLine.Points = line;

            if (trafficArea != null)
            {
                var area = new List<Avalonia.Point>(line);
                area.Add(new Avalonia.Point(width - inset, height));
                area.Add(new Avalonia.Point(inset, height));
                trafficArea.Points = area;
            }
        }

        private void SetHomeProgress(double percent, string step)
        {
            if (panelConnect != null)
                panelConnect.IsVisible = percent > 0 && percent < 100;

            if (homeConnectProgress != null)
            {
                homeConnectProgress.Value = Math.Max(0, Math.Min(100, percent));
                homeConnectProgress.IsVisible = percent > 0 && percent < 100;
            }

            if (homeConnectStep != null)
                homeConnectStep.Text = percent > 0 && percent < 100 ? step : string.Empty;
        }

        private void StartTrafficMonitor()
        {
            if (panelHomeTraffic != null)
                panelHomeTraffic.IsVisible = true;

            trafficPrevUp = 0;
            trafficPrevDown = 0;
            trafficPrevAt = DateTime.MinValue;
            trafficLogged = false;
            trafficLogTicks = 0;
            trafficWriteIndex = 0;
            Array.Clear(trafficSamples, 0, trafficSamples.Length);

            if (textHomeDown != null)
                textHomeDown.Text = "↓ 0 B/s";
            if (textHomeUp != null)
                textHomeUp.Text = "↑ 0 B/s";

            if (trafficTimer == null)
            {
                trafficTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                trafficTimer.Tick += (_, _) => RefreshTraffic();
            }

            if (!trafficTimer.IsEnabled)
                trafficTimer.Start();
        }

        private void StopTrafficMonitor()
        {
            trafficTimer?.Stop();
            Interlocked.Exchange(ref trafficBusy, 0);
            if (panelHomeTraffic != null)
                panelHomeTraffic.IsVisible = false;
        }

        private void RefreshTraffic()
        {
            if (Interlocked.CompareExchange(ref trafficBusy, 1, 0) != 0)
                return;

            Task.Run(() =>
            {
                long up = 0;
                long down = 0;
                bool ok;

                try { ok = XRayCoreWrapper.GetTraffic(out up, out down); }
                catch { ok = false; }

                Dispatcher.UIThread.Post(() =>
                {
                    try { ApplyTraffic(ok, up, down); }
                    finally { Interlocked.Exchange(ref trafficBusy, 0); }
                });
            });
        }

        private void ApplyTraffic(bool ok, long up, long down)
        {
            if (!isConnected || textHomeDown == null || textHomeUp == null)
                return;

            DateTime now = DateTime.UtcNow;
            if (!ok || trafficPrevAt == DateTime.MinValue)
            {
                trafficPrevUp = up;
                trafficPrevDown = down;
                trafficPrevAt = now;
                textHomeDown.Text = "↓ 0 B/s";
                textHomeUp.Text = "↑ 0 B/s";
                return;
            }

            double seconds = Math.Max(0.001, (now - trafficPrevAt).TotalSeconds);
            double downRate = Math.Max(0, down - trafficPrevDown) / seconds;
            double upRate = Math.Max(0, up - trafficPrevUp) / seconds;

            trafficPrevUp = up;
            trafficPrevDown = down;
            trafficPrevAt = now;

            textHomeDown.Text = "↓ " + FormatRate(downRate);
            textHomeUp.Text = "↑ " + FormatRate(upRate);
            PushTrafficSample(downRate + upRate);

            if (++trafficLogTicks % 15 == 0)
            {
                InvisibleGorillaXRay.Core.DiagnosticLog.Write(
                    "Traffic",
                    $"live: down={down} up={up} rateDown={downRate:0} rateUp={upRate:0}");
            }

            if (!trafficLogged && (downRate > 0 || upRate > 0))
            {
                trafficLogged = true;
                InvisibleGorillaXRay.Core.DiagnosticLog.Write(
                    "Traffic",
                    $"counters live: down={down} up={up} rateDown={downRate:0} rateUp={upRate:0}");
            }
        }

        private static string FormatRate(double bytesPerSecond)
        {
            if (bytesPerSecond < 1024)
                return string.Format("{0:0} B/s", bytesPerSecond);
            if (bytesPerSecond < 1024 * 1024)
                return string.Format("{0:0.0} KB/s", bytesPerSecond / 1024);
            return string.Format("{0:0.00} MB/s", bytesPerSecond / (1024 * 1024));
        }

        private void InitializeConnectionInfoTimer()
        {
            if (connectionInfoTimer != null)
                return;

            connectionInfoTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(60)
            };
            connectionInfoTimer.Tick += (_, _) => _ = RefreshConnectionInfoAsync();
            connectionInfoTimer.Start();
            _ = RefreshConnectionInfoAsync();
        }

        private void ScheduleConnectionInfoRefresh(TimeSpan delay)
        {
            scheduledRefreshCts?.Cancel();
            scheduledRefreshCts = new CancellationTokenSource();
            CancellationToken token = scheduledRefreshCts.Token;

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(delay, token).ConfigureAwait(false);
                    await RefreshConnectionInfoAsync().ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                }
                catch
                {
                }
            });
        }

        private async Task RefreshConnectionInfoAsync()
        {
            if (!await connectionInfoRefreshGate.WaitAsync(0).ConfigureAwait(false))
                return;

            try
            {
                connectionInfoCancellation?.Cancel();
                connectionInfoCancellation = new CancellationTokenSource();
                CancellationToken token = connectionInfoCancellation.Token;

                bool connected = isConnected;

                if (connected && DateTime.UtcNow < connectionCheckGraceUntil)
                {
                    TimeSpan wait = connectionCheckGraceUntil - DateTime.UtcNow + TimeSpan.FromSeconds(2);
                    ScheduleConnectionInfoRefresh(wait);
                    return;
                }

                IWebProxy probeProxy = null;
                string modeText = string.Empty;
                UserSettings settings = getUserSettings?.Invoke();
                if (settings != null)
                {
                    if (connected)
                        probeProxy = createActiveProbeProxy?.Invoke();

                    if (probeProxy == null)
                    {
                        probeProxy = ConnectionProbe.BuildExitProxy(
                            connected,
                            settings.GetMode(),
                            settings.GetProtocol(),
                            settings.GetProxyPort());
                    }

                    string outbound = ConnectionProbe.DetectOutboundProtocol(getConfig?.Invoke()?.Path);
                    modeText = ConnectionProbe.DescribeMode(
                        settings.GetMode(),
                        settings.GetProtocol(),
                        settings.GetTorSettings(),
                        outbound);
                }

                if (connected && probeProxy == null)
                {
                    if (connectionInfoProxyWaitRetries < ConnectionInfoMaxProxyWaitRetries)
                    {
                        connectionInfoProxyWaitRetries++;
                        ScheduleConnectionInfoRefresh(TimeSpan.FromSeconds(3));
                        return;
                    }

                    connectionInfoProxyWaitRetries = 0;
                }
                else
                {
                    connectionInfoProxyWaitRetries = 0;
                }

                Dispatcher.UIThread.Post(() =>
                {
                    infoStatusDot.Fill = Brushes.Gray;
                    textInfoVerdict.Text = Loc("Lang.ConnectionInfo.Checking");
                    SetModeBadge(connected, modeText);
                });

                int probeSeconds = connected && settings?.GetTorSettings()?.GetEnabled() == true ? 30 : 0;
                ConnectionInfo info = await connectionInfoService.LookupAsync(probeProxy, token, probeSeconds).ConfigureAwait(false);
                if (token.IsCancellationRequested)
                    return;

                Dispatcher.UIThread.Post(() => ApplyConnectionInfo(info));
            }
            finally
            {
                connectionInfoRefreshGate.Release();
            }
        }

        private void ApplyConnectionInfo(ConnectionInfo info)
        {
            if (!info.Ok)
            {
                if (isConnected
                    && !string.Equals(info.Error, "Canceled", StringComparison.OrdinalIgnoreCase)
                    && connectionInfoFailureRetries < ConnectionInfoMaxFailureRetries)
                {
                    connectionInfoFailureRetries++;
                    infoStatusDot.Fill = Brushes.Gray;
                    textInfoVerdict.Text = Loc("Lang.ConnectionInfo.Checking");
                    ScheduleConnectionInfoRefresh(TimeSpan.FromSeconds(5));
                    return;
                }

                infoStatusDot.Fill = Brushes.IndianRed;
                textInfoIp.Text = Loc("Lang.ConnectionInfo.Unknown");
                textInfoFlag.Text = "🌐";
                textInfoLocation.Text = "—";
                textInfoCountry.Text = string.Empty;
                textInfoOrg.Text = "—";
                textInfoVerdict.Text = string.Format(Loc("Lang.ConnectionInfo.Error"), info.Error);
                return;
            }

            connectionInfoFailureRetries = 0;

            if (string.IsNullOrWhiteSpace(baselineIp) && !isConnected)
                baselineIp = info.Ip;

            bool changedFromBaseline = !string.IsNullOrWhiteSpace(baselineIp)
                && !string.Equals(baselineIp, info.Ip, StringComparison.OrdinalIgnoreCase);

            infoStatusDot.Fill = isConnected && changedFromBaseline
                ? Brushes.LightGreen
                : isConnected
                    ? Brushes.IndianRed
                    : Brushes.Gray;

            textInfoIp.Text = info.Ip;
            textInfoFlag.Text = !string.IsNullOrWhiteSpace(info.FlagEmoji) ? info.FlagEmoji : "🌐";
            textInfoLocation.Text = !string.IsNullOrWhiteSpace(info.PlaceLine)
                ? info.PlaceLine
                : !string.IsNullOrWhiteSpace(info.CountryName) ? info.CountryName : "—";
            textInfoCountry.Text = !string.IsNullOrWhiteSpace(info.PlaceLine) ? info.CountryName : string.Empty;
            textInfoOrg.Text = string.IsNullOrWhiteSpace(info.Org) ? "—" : info.Org;

            if (!isConnected)
            {
                baselineIp = info.Ip;
                textInfoVerdict.Text = Loc("Lang.ConnectionInfo.Idle");
            }
            else if (changedFromBaseline)
            {
                bool torActive = getUserSettings?.Invoke()?.GetTorSettings()?.GetEnabled() == true;
                textInfoVerdict.Text = Loc(torActive ? "Lang.ConnectionInfo.ProtectedTor" : "Lang.ConnectionInfo.Protected");
            }
            else
            {
                textInfoVerdict.Text = Loc("Lang.ConnectionInfo.Exposed");
            }
        }

        private void SetModeBadge(bool connected, string modeText)
        {
            if (connected && !string.IsNullOrEmpty(modeText))
            {
                textInfoMode.Text = $"{Loc("Lang.ConnectionInfo.Mode")} {modeText}";
                borderInfoMode.IsVisible = true;
                return;
            }

            textInfoMode.Text = string.Empty;
            borderInfoMode.IsVisible = false;
        }

        private string Loc(string key)
        {
            string term = LocalizationService.GetTerm(key);
            return string.IsNullOrWhiteSpace(term) ? key : term;
        }

        public void ShowAndActivate()
        {
            WindowState = WindowState.Normal;
            Show();
            Activate();
        }

        protected override void OnClosing(WindowClosingEventArgs e)
        {
            e.Cancel = true;
            Hide();
        }
    }
}
