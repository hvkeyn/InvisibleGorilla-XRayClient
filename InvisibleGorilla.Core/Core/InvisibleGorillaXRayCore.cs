using System;
using System.Linq;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace InvisibleGorillaXRay.Core
{
    using Models;
    using Handlers.Proxies;
    using Handlers.Tunnels;
    using Handlers.Tor;
    using Handlers.OpenFlux;
    using Values;
    using Utilities;
    using Services;
    using Services.OpenFlux;
    using Services.Tor;
    using Services.Analytics.Core;

    public class InvisibleGorillaXRayCore
    {
        private volatile bool stopRequested;

        private Func<Config> getConfig;
        private Func<Mode> getMode;
        private Func<Protocol> getProtocol;
        private Func<LogLevel> getLogLevel;
        private Func<string> getLogPath;
        private Func<int> getProxyPort;
        private Func<int> getTunPort;
        private Func<int> getTestPort;
        private Func<bool> getSystemProxyUsed;
        private Func<bool> getUdpEnabled;
        private Func<string> getTunIp;
        private Func<string> getDns;
        private Func<IProxy> getProxy;
        private Func<ITunnel> getTunnel;
        private Action<string> onFailLoadingConfig;
        private Func<TorSettings> getTorSettings;
        private Func<OpenFluxProfile> getOpenFluxProfile;

        private readonly TorManager torManager = new TorManager();
        private readonly OpenFluxManager openFluxManager = new OpenFluxManager();
        private string currentRuntimeConfig;
        private LocalProxyCredentials activeLocalProxyCredentials = LocalProxyCredentials.None;

        private LocalizationService LocalizationService => ServiceLocator.Get<LocalizationService>();
        private AnalyticsService AnalyticsService => ServiceLocator.Get<AnalyticsService>();

        public void Setup(
            Func<Config> getConfig, 
            Func<Mode> getMode,
            Func<Protocol> getProtocol,
            Func<LogLevel> getLogLevel,
            Func<string> getLogPath,
            Func<int> getProxyPort,
            Func<int> getTunPort,
            Func<int> getTestPort,
            Func<bool> getSystemProxyUsed,
            Func<bool> getUdpEnabled,
            Func<string> getTunIp,
            Func<string> getDns,
            Func<IProxy> getProxy, 
            Func<ITunnel> getTunnel,
            Action<string> onFailLoadingConfig)
        {
            this.getConfig = getConfig;
            this.getMode = getMode;
            this.getProtocol = getProtocol;
            this.getLogLevel = getLogLevel;
            this.getLogPath = getLogPath;
            this.getProxyPort = getProxyPort;
            this.getTunPort = getTunPort;
            this.getTestPort = getTestPort;
            this.getSystemProxyUsed = getSystemProxyUsed;
            this.getUdpEnabled = getUdpEnabled;
            this.getTunIp = getTunIp;
            this.getDns = getDns;
            this.getProxy = getProxy;
            this.getTunnel = getTunnel;
            this.onFailLoadingConfig = onFailLoadingConfig;
        }

        /// <summary>
        /// Optional Tor integration. When wired and enabled in settings, the connection is
        /// routed through the bundled tor daemon (Tor-only or Xray-over-Tor chaining).
        /// </summary>
        public void SetupTor(Func<TorSettings> getTorSettings)
        {
            this.getTorSettings = getTorSettings;
        }

        public void SetupOpenFlux(Func<OpenFluxProfile> getOpenFluxProfile)
        {
            this.getOpenFluxProfile = getOpenFluxProfile;
        }

        public TorManager GetTorManager() => torManager;

        public OpenFluxManager GetOpenFluxManager() => openFluxManager;
        
        public Status LoadConfig()
        {
            Config config = getConfig.Invoke();

            if (config == null)
                return new Status(Code.ERROR, SubCode.NO_CONFIG, LocalizationService.GetTerm(Localization.NO_CONFIGS_FOUND));

            return LoadConfig(config.Path);
        }

        /// <summary>
        /// Modern subscription configs ship apps and balancer strategies that older cores do not
        /// know (observatory "burst", least-load balancer). The core then refuses to start the
        /// whole config. Drop just those sections so the nodes still work.
        /// </summary>
        /// <summary>
        /// Modern subscription configs use apps and balancer strategies that this core build does
        /// not have (observatory "burst", least-load balancer). Removing only the app makes the
        /// core panic with "interface is nil, not inbound.Manager", so such configs are reduced to
        /// a single working proxy with direct/block outbounds.
        /// </summary>
        private static bool UsesUnsupportedTransport(Newtonsoft.Json.Linq.JToken outbound)
        {
            try
            {
                string encoded = outbound?["sender_settings"]?["value"]?.ToString();
                if (string.IsNullOrWhiteSpace(encoded))
                    return false;

                byte[] raw = Convert.FromBase64String(encoded);
                string text = System.Text.Encoding.UTF8.GetString(raw);
                return text.IndexOf("splithttp", StringComparison.OrdinalIgnoreCase) >= 0
                    || text.IndexOf("xhttp", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch
            {
                return false;
            }
        }
        /// <summary>
        /// The core is kept current, so configs written for newer xray builds load as-is. The
        /// hook stays so a future core downgrade has one place to adapt configs.
        /// </summary>
        private static string StripUnsupportedCoreSections(string json) => json;
        /// <summary>
        /// The native loader converts a v2ray JSON file into the proto config the core expects.
        /// It is given a temporary ASCII path: Cyrillic names used to come back empty, and older
        /// transport names are rewritten because a config with unknown fields is rejected whole.
        /// </summary>
        public static string? LastConfigLoadError { get; private set; }

        /// <summary>Bind the local listener to all interfaces so LAN clients can use it.</summary>
        public static bool LanAccessEnabled { get; set; }

        private static bool assetPathApplied;

        private static void EnsureAssetPath()
        {
            if (assetPathApplied)
                return;

            assetPathApplied = true;
            try { XRayCoreWrapper.SetAssetPath(Values.Directory.ROOT); }
            catch (Exception ex) { DiagnosticLog.WriteException("Config.SetAssetPath", ex); }
        }

        /// <summary>
        /// Set by the run pipeline: when UDP is off, QUIC (udp/443) must be rejected instead of
        /// being silently black-holed.
        /// </summary>
        public static bool IsUdpEnabledForCurrentSession { get; set; } = true;

        // zapret-style "YouTube WS": video traffic gets a separate outbound with a clamped
        // TCP window (Linux/Android only).
        public static bool YoutubeWsEnabled { get; set; }
        public static int YoutubeWsClamp { get; set; } = 65535;
        private static string LoadConfigThroughCore(string path, string format)
        {
            EnsureAssetPath();
            string tempPath = null;
            try
            {
                if (System.IO.File.Exists(path))
                {
                    string raw = System.IO.File.ReadAllText(path);
                    string sanitized = raw
                        .Replace("\"splithttpSettings\"", "\"xhttpSettings\"")
                        .Replace("\"splithttp\"", "\"xhttp\"");
                    sanitized = DpiHardening.Apply(sanitized);
                    sanitized = TrafficGuards.Apply(sanitized, IsUdpEnabledForCurrentSession);
                    sanitized = TrafficGuards.ApplyYoutubeClamp(sanitized, YoutubeWsEnabled, YoutubeWsClamp);


                    tempPath = System.IO.Path.Combine(
                        System.IO.Path.GetTempPath(),
                        "igx-config-" + Guid.NewGuid().ToString("N") + ".json");
                    System.IO.File.WriteAllText(tempPath, sanitized);

                    string converted = XRayCoreWrapper.LoadConfig("json", tempPath);
                    if (!string.IsNullOrWhiteSpace(converted))
                    {
                        DiagnosticLog.Write("Config", $"Converted {System.IO.Path.GetFileName(path)} via the core loader");
                        return converted;
                    }

                    // Read why the core refused the file before the temp copy is deleted, and log
                    // enough of the payload to see which field it choked on.
                    string reason = "";
                    try
                    {
                        string errorPath = tempPath + ".loaderr";
                        if (System.IO.File.Exists(errorPath))
                            reason = System.IO.File.ReadAllText(errorPath).Trim();
                    }
                    catch { }

                    LastConfigLoadError = reason;
                    string head = sanitized.Length > 700 ? sanitized.Substring(0, 700) : sanitized;
                    DiagnosticLog.Write(
                        "Config",
                        $"Core loader rejected {System.IO.Path.GetFileName(path)}: {reason} || payload={head}");
                }
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("Config.LoadThroughCore", ex);
            }
            finally
            {
                if (tempPath != null)
                {
                    try { System.IO.File.Delete(tempPath); } catch { }
                }
            }

            return XRayCoreWrapper.LoadConfig(format, path);
        }
        public Status LoadConfig(string path)
        {
            if (OpenFluxProfilePaths.IsMarker(path))
                return new Status(Code.SUCCESS, SubCode.SUCCESS, OpenFluxManager.DummyConfig);

            if (TorProfilePaths.IsMarker(path))
                return new Status(Code.SUCCESS, SubCode.SUCCESS, "{\"outbounds\":[]}");

            if (!XRayCoreWrapper.IsFileExists(path))
            {
                onFailLoadingConfig.Invoke(path);
                return new Status(Code.ERROR, SubCode.NO_CONFIG, LocalizationService.GetTerm(Localization.NO_CONFIGS_FOUND));
            }

            string format = XRayCoreWrapper.GetConfigFormat(path);
            string file = LoadConfigThroughCore(path, format);
            file = StripUnsupportedCoreSections(file);

            if (!JsonUtility.IsJsonValid(file))
            {
                DiagnosticLog.Write(
                    "Config",
                    $"Invalid JSON from {System.IO.Path.GetFileName(path)}: length={file?.Length ?? 0}, head={(file?.Length > 300 ? file.Substring(0, 300) : file)}");
                return new Status(Code.ERROR, SubCode.INVALID_CONFIG, LocalizationService.GetTerm(Localization.INVALID_CONFIG));
            }

            return new Status(Code.SUCCESS, SubCode.SUCCESS, file);
        }

        public Status EnableMode()
        {
            Mode mode = getMode.Invoke();

            if (mode == Mode.PROXY || mode == Mode.TUN)
            {
                // For Android and other platforms, defer the system mode activation until
                // xray-core is already listening on the local port. This avoids race
                // conditions where the browser or tunnel bridge hits a dead listener.
                return new Status(
                    code: Code.SUCCESS,
                    subCode: SubCode.SUCCESS,
                    content: null
                );
            }
            else
            {
                return EnableTunnel(LocalProxyCredentials.None);
            }
        }

        public void DisableMode()
        {
            DisableProxy();
            DisableTunnel();
        }

        /// <summary>
        /// xray-core reports a rejected config only in its own log file. Copy the tail into the
        /// diagnostic log so a failed start is explained in logcat / diagnostic.log instead of a
        /// bare "cannot enable tunnel mode".
        /// </summary>
        private static void LogCoreLogTail(string logPath)
        {
            try
            {
                string debugFile = logPath + ".debug";
                if (System.IO.File.Exists(debugFile))
                {
                    foreach (string line in System.IO.File.ReadAllLines(debugFile))
                    {
                        if (!string.IsNullOrWhiteSpace(line))
                            DiagnosticLog.Write("CoreDebug", line.Trim());
                    }
                }

                string errorFile = logPath + ".err";
                if (System.IO.File.Exists(errorFile))
                {
                    foreach (string line in System.IO.File.ReadAllLines(errorFile))
                    {
                        if (!string.IsNullOrWhiteSpace(line))
                            DiagnosticLog.Write("CoreError", line.Trim());
                    }
                }

                string file = logPath;
                if (!System.IO.File.Exists(file))
                    file = logPath + ".log";
                if (!System.IO.File.Exists(file))
                    return;

                using System.IO.FileStream stream = new(file, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite);
                long length = stream.Length;
                long start = Math.Max(0, length - 8192);
                stream.Seek(start, System.IO.SeekOrigin.Begin);
                using System.IO.StreamReader reader = new(stream);
                string text = reader.ReadToEnd();
                if (string.IsNullOrWhiteSpace(text))
                    return;

                foreach (string line in text.Split('\n'))
                {
                    string trimmed = line.Trim();
                    if (trimmed.Length > 0)
                        DiagnosticLog.Write("CoreLog", trimmed);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("CoreLog.Tail", ex);
            }
        }
        public void Run(string config, Action? onReady = null)
        {
            stopRequested = false;
            DiagnosticLog.Clear();

            if (IsOpenFluxProfile())
            {
                RunOpenFlux(onReady);
                return;
            }

            Mode mode = getMode.Invoke();
            int proxyPort = getProxyPort.Invoke();
            int tunnelServicePort = getTunPort.Invoke();
            LogLevel logLevel = getLogLevel.Invoke();
            // When the core refuses a config it prints the reason into its own log file only.
            // Keep at least warnings on Android so a failed start can be explained instead of
            // showing a bare "cannot enable tunnel mode".
            if (logLevel == LogLevel.NONE && OperatingSystem.IsAndroid())
                logLevel = LogLevel.WARNING;
            string configuredLogDirectory = getLogPath.Invoke();
            if (!System.IO.Path.IsPathRooted(configuredLogDirectory))
            {
                configuredLogDirectory = System.IO.Path.GetFullPath(
                    System.IO.Path.Combine(Values.Directory.ROOT, configuredLogDirectory));
            }

            // Tor sits in front of xray-core as a local SOCKS daemon. Start it (if enabled)
            // and rewrite the runtime config so xray's egress (or chain entry) goes through Tor.
            TorSettings torSettings = getTorSettings?.Invoke();
            bool torEnabled = torSettings != null && torSettings.GetEnabled();


            if (torEnabled)
            {
                DiagnosticLog.Write("Run", $"Tor enabled (mode={torSettings.GetMode()}). Starting tor daemon...");
                Status torStatus = torManager.Start(torSettings);
                if (torStatus.Code != Code.SUCCESS)
                {
                    DiagnosticLog.Write("Run", $"Tor failed to start: {torStatus.Content}");
                    throw new InvalidOperationException(torStatus.Content?.ToString() ?? "Tor failed to start.");
                }

                config = BuildTorRuntimeConfig(torSettings);
            }

            currentRuntimeConfig = config;

            Config activeConfig = getConfig.Invoke();
            string configName = activeConfig?.Name ?? (torEnabled ? "Tor" : "config");
            string logPath = System.IO.Path.GetFullPath(
                System.IO.Path.Combine(configuredLogDirectory, configName));
            bool isSocks = getProtocol.Invoke() == Protocol.SOCKS || mode == Mode.TUN;
            bool isUdpEnabled = getUdpEnabled.Invoke();
            IsUdpEnabledForCurrentSession = isUdpEnabled;
            bool systemProxy = getSystemProxyUsed.Invoke();
            LocalProxyCredentials localProxyCredentials = CreateLocalProxyCredentials(mode, isSocks);
            activeLocalProxyCredentials = localProxyCredentials;

            // Xray always listens on the local proxy port; the TUN port is reserved for the control service.
            DiagnosticLog.Write("Run", $"mode={mode}, proxyPort={proxyPort}, tunnelServicePort={tunnelServicePort}, logLevel={logLevel}, isSocks={isSocks}, isUdpEnabled={isUdpEnabled}, systemProxy={systemProxy}");
            DiagnosticLog.Write("Run", $"logPath={logPath}");
            DiagnosticLog.Write("Run", $"localSocksAuth={(localProxyCredentials.HasValue ? "enabled" : "disabled")}");
            DiagnosticLog.Write("Run", $"config length={config?.Length ?? 0}, first 200 chars: {(config?.Length > 200 ? config.Substring(0, 200) : config)}");

            // A previous core may still own the proxy port (fast STOP -> RUN). Reuse of that
            // socket is what produced "connected, traffic counters move, nothing loads".
            if (IsPortListening(proxyPort))
            {
                DiagnosticLog.Write("Run", $"Port {proxyPort} is still busy; forcing the previous core down");
                try { XRayCoreWrapper.StopServer(); } catch (Exception ex) { DiagnosticLog.WriteException("Run.ForceStop", ex); }
                WaitForPortClosed(proxyPort, maxWaitMs: 6000);
            }

            SendServerStartEvent();

            bool serverStarted = false;
            Exception serverException = null;

            Thread serverThread = new Thread(() =>
            {
                try
                {
                    DiagnosticLog.Write("ServerThread", "Calling XRayCoreWrapper.StartServer...");
                    bool lanAccess = LanAccessEnabled;
                    if (lanAccess)
                        DiagnosticLog.Write("Run", $"LAN access enabled: listener binds 0.0.0.0:{proxyPort}");

                    // Guards run on the final config, whatever path produced it (file, core
                    // loader or subscription), so a disabled UDP actually rejects QUIC.
                    config = TrafficGuards.Apply(config, isUdpEnabled);
                    config = TrafficGuards.ApplyYoutubeClamp(config, YoutubeWsEnabled, YoutubeWsClamp);

                    XRayCoreWrapper.StartServer(
                        config,
                        proxyPort,
                        logLevel,
                        logPath,
                        isSocks,
                        isUdpEnabled,
                        lanAccess,
                        localProxyCredentials);
                    DiagnosticLog.Write("ServerThread", "StartServer returned (server stopped)");
                }
                catch (Exception ex)
                {
                    serverException = ex;
                    DiagnosticLog.WriteException("ServerThread", ex);
                }
            });
            serverThread.IsBackground = true;
            serverThread.Start();

            DiagnosticLog.Write("Run", $"Server thread started (ID={serverThread.ManagedThreadId}), waiting for port {proxyPort}...");

            // 5s was too tight on a fresh install: the first launch of the freshly extracted
            // self-contained build is often slowed by on-access AV scanning of the large binary
            // and native core, so the local SOCKS listener can need >5s to come up. A premature
            // timeout surfaced as "The application can't tunnel the system". 15s is forgiving
            // without making a genuine startup failure feel hung.
            bool portActive = WaitForPortActive(proxyPort, maxWaitMs: 15000);

            DiagnosticLog.Write("Run", $"WaitForPortActive result: portActive={portActive}");

            if (serverException != null)
            {
                DiagnosticLog.Write("Run", $"Server thread threw exception, aborting: {serverException.Message}");
                if (torEnabled) torManager.Stop();
                throw new InvalidOperationException(
                    serverException.Message ?? LocalizationService.GetTerm(Localization.CANT_TUNNEL_SYSTEM));
            }

            if (!serverThread.IsAlive)
            {
                DiagnosticLog.Write("Run", "WARNING: Server thread is no longer alive! xray-core likely failed to start.");
                DiagnosticLog.Write("Run", "Skipping proxy enable since server is not running.");
                LogCoreLogTail(logPath);
                if (torEnabled) torManager.Stop();
                throw new InvalidOperationException(
                    LocalizationService.GetTerm(Localization.CANT_TUNNEL_SYSTEM));
            }

            if (!portActive)
            {
                DiagnosticLog.Write("Run", "Local proxy listener did not become active in time, stopping server.");
                XRayCoreWrapper.StopServer();
                serverThread.Join(2000);
                LogCoreLogTail(logPath);
                if (torEnabled) torManager.Stop();
                throw new InvalidOperationException(mode == Mode.TUN
                    ? LocalizationService.GetTerm(Localization.CANT_TUNNEL_SYSTEM)
                    : LocalizationService.GetTerm(Localization.CANT_PROXY_SYSTEM));
            }

            if (mode == Mode.PROXY)
            {
                DiagnosticLog.Write("Run", "Enabling proxy...");
                Status proxyStatus = EnableProxy();
                DiagnosticLog.Write("Run", $"EnableProxy result: code={proxyStatus.Code}, subCode={proxyStatus.SubCode}");
            }
            else
            {
                DiagnosticLog.Write("Run", "Enabling tunnel...");
                Status tunnelStatus = EnableTunnel(localProxyCredentials);
                DiagnosticLog.Write("Run", $"EnableTunnel result: code={tunnelStatus.Code}, subCode={tunnelStatus.SubCode}");

                if (tunnelStatus.Code == Code.ERROR)
                {
                    XRayCoreWrapper.StopServer();
                    serverThread.Join(2000);
                    if (torEnabled) torManager.Stop();
                    throw new InvalidOperationException(
                        tunnelStatus.Content?.ToString()
                        ?? LocalizationService.GetTerm(Localization.CANT_TUNNEL_SYSTEM));
                }
            }

            try
            {
                onReady?.Invoke();
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("Run.OnReady", ex);
            }

            DiagnosticLog.Write("Run", "Waiting for server thread to complete (Join)...");

            // The join is the session itself: wait while the server runs, and only after a stop
            // request bound the wait so a stuck native teardown cannot freeze the app.
            while (!stopRequested && serverThread.IsAlive)
                serverThread.Join(200);

            if (serverThread.IsAlive && !serverThread.Join(TimeSpan.FromSeconds(8)))
            {
                DiagnosticLog.Write("Run", "Server thread did not finish 8s after the stop; continuing.");
            }
            else
            {
                DiagnosticLog.Write("Run", "Server thread completed.");
            }

            if (mode == Mode.PROXY)
            {
                DiagnosticLog.Write("Run", "Disabling proxy...");
                DisableProxy();
                DiagnosticLog.Write("Run", "Proxy disabled.");
            }
            else
            {
                DiagnosticLog.Write("Run", "Disabling tunnel...");
                DisableTunnel();
                DiagnosticLog.Write("Run", "Tunnel disabled.");
            }

            if (torEnabled)
            {
                DiagnosticLog.Write("Run", "Stopping tor daemon...");
                torManager.Stop();
                DiagnosticLog.Write("Run", "Tor daemon stopped.");
            }
            currentRuntimeConfig = null;
            DiagnosticLog.Write("Run", "Stop completed.");

            void SendServerStartEvent()
            {
                if (mode == Mode.PROXY)
                    AnalyticsService.SendEvent(new ProxyStartedEvent());
                else
                    AnalyticsService.SendEvent(new TunStartedEvent());
            }
        }

        /// <summary>
        /// Builds the runtime xray config for a Tor session as user-facing Xray JSON, then runs
        /// it through the native loader so StartServer receives the same marshalled core.Config
        /// form it expects (the JSON the wrapper produces from core.LoadConfig).
        /// </summary>
        private string BuildTorRuntimeConfig(TorSettings torSettings)
        {
            int torSocksPort = torSettings.GetSocksPort();
            string userJson;

            if (torSettings.GetMode() == TorMode.ONLY_TOR)
            {
                userJson = TorConfigBuilder.BuildTorOnlyConfig(torSocksPort);
            }
            else
            {
                string original = null;
                Config active = getConfig.Invoke();
                if (active != null && System.IO.File.Exists(active.Path))
                {
                    try { original = System.IO.File.ReadAllText(active.Path); } catch { }
                }

                userJson = string.IsNullOrWhiteSpace(original)
                    ? TorConfigBuilder.BuildTorOnlyConfig(torSocksPort)
                    : TorConfigBuilder.WrapConfigOverTor(original, torSocksPort);
            }

            System.IO.Directory.CreateDirectory(Values.Directory.TOR_DATA);
            string tempPath = System.IO.Path.Combine(Values.Directory.TOR_DATA, "runtime.json");
            System.IO.File.WriteAllText(tempPath, userJson);

            string format = XRayCoreWrapper.GetConfigFormat(tempPath);
            string loaded = XRayCoreWrapper.LoadConfig(format, tempPath);
            if (!JsonUtility.IsJsonValid(loaded))
                throw new InvalidOperationException("Failed to build the Tor runtime configuration.");

            return loaded;
        }

        private static bool IsPortListening(int port)
        {
            try
            {
                using TcpClient client = new TcpClient(AddressFamily.InterNetwork);
                client.Connect(IPAddress.Loopback, port);
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Waits until nothing listens on the local proxy port. A quick STOP/RUN used to attach
        /// the new TUN to a socket the old core still owned, which looked like "connected, data
        /// flows, nothing loads".
        /// </summary>
        private static bool WaitForPortClosed(int port, int maxWaitMs)
        {
            int elapsed = 0;
            const int interval = 100;

            while (elapsed < maxWaitMs)
            {
                if (!IsPortListening(port))
                {
                    DiagnosticLog.Write("WaitForPort", $"Port {port} closed after {elapsed}ms");
                    return true;
                }

                Thread.Sleep(interval);
                elapsed += interval;
            }

            DiagnosticLog.Write("WaitForPort", $"Port {port} is still listening after {maxWaitMs}ms");
            return false;
        }

        private static bool WaitForPortActive(int port, int maxWaitMs)
        {
            int elapsed = 0;
            const int interval = 100;

            while (elapsed < maxWaitMs)
            {
                try
                {
                    using (var client = new TcpClient(AddressFamily.InterNetwork))
                    {
                        client.Connect(IPAddress.Loopback, port);
                        DiagnosticLog.Write("WaitForPort", $"Port {port} is active after {elapsed}ms");
                        return true;
                    }
                }
                catch
                {
                    Thread.Sleep(interval);
                    elapsed += interval;
                }
            }

            DiagnosticLog.Write("WaitForPort", $"TIMEOUT: Port {port} not active after {maxWaitMs}ms");
            return false;
        }

        public void Stop()
        {
            stopRequested = true;
            // OpenFlux first: StopServer is a no-op for that mode but can block native
            // tun2socks teardown and never reach the sidecar kill.
            long stopStartedMs = Environment.TickCount64;
            try { openFluxManager.Stop(); }
            catch (Exception ex) { DiagnosticLog.WriteException("Stop.OpenFlux", ex); }
            DiagnosticLog.Write("Stop", $"OpenFlux stopped at {Environment.TickCount64 - stopStartedMs}ms");
            if (OperatingSystem.IsAndroid())
            {
                try { XRayCoreWrapper.StopAndroidTunnel(); }
                catch (Exception ex) { DiagnosticLog.WriteException("Stop.AndroidTunnel", ex); }
                DiagnosticLog.Write("Stop", $"Android tunnel stopped at {Environment.TickCount64 - stopStartedMs}ms");
            }
            try { torManager.Stop(); }
            catch (Exception ex) { DiagnosticLog.WriteException("Stop.Tor", ex); }
            try { XRayCoreWrapper.StopServer(); }
            catch (Exception ex) { DiagnosticLog.WriteException("Stop.Server", ex); }
            try
            {
                if (!OperatingSystem.IsAndroid())
                    WaitForPortClosed(getProxyPort.Invoke(), maxWaitMs: 6000);
            }
            catch (Exception ex) { DiagnosticLog.WriteException("Stop.WaitPort", ex); }
            DiagnosticLog.Write("Stop", $"Stop sequence issued in {Environment.TickCount64 - stopStartedMs}ms");
            try { AnalyticsService.SendEvent(new StoppedEvent()); }
            catch { }
        }

        public void Cancel()
        {
            CancelProxy();
            CancelTunnel();
            torManager.Stop();
            openFluxManager.Stop();
        }

        public int Test(string config)
        {
            return XRayCoreWrapper.TestConnection(config, getTestPort.Invoke());
        }

        public string GetVersion()
        {
            return XRayCoreWrapper.GetVersion();
        }

        private Status EnableProxy()
        {
            if (!ShouldChangeSystemProxy())
                return new Status(
                    code: Code.SUCCESS,
                    subCode: SubCode.SUCCESS,
                    content: null
                );

            IProxy proxy = getProxy.Invoke();

            return proxy.Enable(
                address: GetProxyAddress(),
                port: GetProxyPort()
            );

            int GetProxyPort() => getProxyPort.Invoke();

            string GetProxyAddress() => IsSocksProtocol() ? $"socks={Global.LOCAL_HOST}" : Global.LOCAL_HOST;

            bool IsSocksProtocol() => getProtocol.Invoke() == Protocol.SOCKS;
        }

        private void DisableProxy()
        {
            if (!ShouldChangeSystemProxy())
                return;
            
            IProxy proxy = getProxy.Invoke();
            proxy.Disable();
        }

        private Status EnableTunnel(LocalProxyCredentials localProxyCredentials)
        {
            Status configStatus = LoadConfigFile();
            if (configStatus.Code == Code.ERROR)
                return configStatus;

            string server = ResolveTunnelServerAddress(configStatus.Content?.ToString());
            if (string.IsNullOrWhiteSpace(server) && getTorSettings?.Invoke()?.GetEnabled() == true)
            {
                // Tor dials the bridge from this process, which is excluded from the VPN.
                // The xray outbound is only the local SOCKS port, so there is no remote address to bypass.
                server = Global.LOCAL_HOST;
                DiagnosticLog.Write("EnableTunnel", "Tor egress stays in the excluded app process; no remote bypass route.");
            }
            if (string.IsNullOrWhiteSpace(server))
            {
                DiagnosticLog.Write("EnableTunnel", "Failed to resolve outbound server address for TUN bypass route.");
                return new Status(
                    Code.ERROR,
                    SubCode.CANT_TUNNEL,
                    "Could not determine the VPN server address from the active config.");
            }

            int proxyPort = getProxyPort.Invoke();
            string address = getTunIp.Invoke();
            string dns = getDns.Invoke();
            
            ITunnel tunnel = getTunnel.Invoke();

            return tunnel.Enable(
                ip: Global.LOCAL_HOST,
                port: proxyPort,
                address: address,
                server: server,
                dns: dns,
                localProxyCredentials: localProxyCredentials
            );

            Status LoadConfigFile()
            {
                // When Tor rewrote the runtime config (Tor-only has no file on disk), use it
                // directly so server-address extraction / bypass routing still works.
                if (!string.IsNullOrEmpty(currentRuntimeConfig))
                    return new Status(Code.SUCCESS, SubCode.SUCCESS, currentRuntimeConfig);

                Config config = getConfig.Invoke();

                if (config == null)
                    return new Status(Code.ERROR, SubCode.NO_CONFIG, LocalizationService.GetTerm(Localization.NO_CONFIGS_FOUND));
                
                return new Status(Code.SUCCESS, SubCode.SUCCESS, System.IO.File.ReadAllText(config.Path));
            }
        }

        private string ResolveTunnelServerAddress(string? runtimeConfig)
        {
            string server = JsonUtility.ExtractOutboundServerAddress(runtimeConfig);
            if (string.IsNullOrWhiteSpace(server))
            {
                server = JsonUtility.Find(key: "address", parent: "outbounds", jsonString: runtimeConfig);
            }

            if (!string.IsNullOrWhiteSpace(server))
            {
                DiagnosticLog.Write("EnableTunnel", $"Resolved bypass server address='{server}' from runtime config.");
                return server.Trim();
            }

            Config? config = getConfig.Invoke();
            if (config == null || !System.IO.File.Exists(config.Path))
                return string.Empty;

            try
            {
                string userConfig = System.IO.File.ReadAllText(config.Path);
                server = JsonUtility.ExtractOutboundServerAddress(userConfig);
                if (string.IsNullOrWhiteSpace(server))
                {
                    server = JsonUtility.Find(key: "address", parent: "outbounds", jsonString: userConfig);
                }

                if (!string.IsNullOrWhiteSpace(server))
                {
                    DiagnosticLog.Write("EnableTunnel", "Resolved bypass server from original config file.");
                    return server.Trim();
                }
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("EnableTunnel.ResolveTunnelServerAddress", ex);
            }

            return string.Empty;
        }

        private void DisableTunnel()
        {
            ITunnel tunnel = getTunnel.Invoke();
            tunnel.Disable();
        }

        private void CancelProxy()
        {
            IProxy proxy = getProxy.Invoke();
            proxy.Cancel();
        }

        private void CancelTunnel()
        {
            ITunnel tunnel = getTunnel.Invoke();
            tunnel.Cancel();
        }

        private static LocalProxyCredentials CreateLocalProxyCredentials(Mode mode, bool isSocks)
        {
            if (mode != Mode.TUN || !isSocks)
                return LocalProxyCredentials.None;

            return LocalProxyCredentials.CreateSessionScoped();
        }

        /// <summary>
        /// Proxy that routes an IP-check probe through the running xray listener, so the
        /// live connection widget reports the real exit IP. This matters most on Android,
        /// where the app excludes itself from its own VPN (AddDisallowedApplication), so a
        /// direct request from the app always leaks the real ISP IP; the only reliable way
        /// to observe the tunnel exit from inside the app is the local SOCKS listener.
        /// Returns null when nothing is running / no valid port is configured.
        /// </summary>
        public IWebProxy CreateActiveProbeProxy()
        {
            if (IsOpenFluxProfile() && openFluxManager.IsRunning && openFluxManager.BoundSocksPort > 0)
            {
                return new WebProxy($"socks5://{Global.LOCAL_HOST}:{openFluxManager.BoundSocksPort}");
            }

            int proxyPort = getProxyPort.Invoke();
            if (proxyPort <= 0)
                return null;

            Mode mode = getMode.Invoke();
            bool isSocks = getProtocol.Invoke() == Protocol.SOCKS || mode == Mode.TUN;

            if (activeLocalProxyCredentials != null && activeLocalProxyCredentials.HasValue)
            {
                // Put credentials in both the URI and WebProxy.Credentials: some Android/.NET
                // runtimes only honour one of the two for SOCKS5 auth.
                string proxyUri = activeLocalProxyCredentials.BuildSocks5Uri(Global.LOCAL_HOST, proxyPort);
                return new WebProxy(proxyUri)
                {
                    Credentials = new NetworkCredential(
                        activeLocalProxyCredentials.Username,
                        activeLocalProxyCredentials.Password)
                };
            }

            string scheme = isSocks ? "socks5" : "http";
            return new WebProxy($"{scheme}://{Global.LOCAL_HOST}:{proxyPort}");
        }

        private bool ShouldChangeSystemProxy() => getSystemProxyUsed.Invoke();

        private bool IsOpenFluxProfile()
        {
            Config config = getConfig?.Invoke();
            return config != null && OpenFluxProfilePaths.IsMarker(config.Path);
        }

        private void RunOpenFlux(Action? onReady)
        {
            DiagnosticLog.Write("Run", "OpenFlux profile selected; using TUN over local SOCKS.");

            try { getTunnel.Invoke()?.Disable(); }
            catch (Exception ex) { DiagnosticLog.WriteException("Run.OpenFlux.DisableTunnel", ex); }

            OpenFluxProfile profile = getOpenFluxProfile?.Invoke()?.Clone() ?? new OpenFluxProfile();
            openFluxManager.BeginSession();
            bool tunnelEnabled = false;
            int lastTunSocksPort = 0;

            try
            {
                bool first = true;
                while (true)
                {
                    profile = getOpenFluxProfile?.Invoke()?.Clone() ?? profile;
                    profile.DocUrl = OpenFluxUrl.Trim(profile.DocUrl);
                    profile.EncryptionKey = OpenFluxUrl.DeriveKey(profile.DocUrl);
                    bool registered = OpenFluxExitRegistry.Register(
                        profile.DocUrl,
                        profile.EncryptionKey,
                        null,
                        CancellationToken.None);
                    DiagnosticLog.Write("Run", registered
                        ? "OpenFlux exit register ok"
                        : "OpenFlux exit register not ok");
                    // The exit authorizes from the same captured page. Starting the
                    // phone sidecar in that same second makes Volga reject one side.
                    if (registered)
                        Thread.Sleep(8000);
                    Status start = openFluxManager.Start(profile, getLogPath.Invoke());
                    for (int attempt = 0; start.Code != Code.SUCCESS && attempt < 2; attempt++)
                    {
                        if (string.Equals(start.Content?.ToString(), "captcha", StringComparison.OrdinalIgnoreCase))
                            break;

                        DiagnosticLog.Write("Run", $"OpenFlux start retry {attempt + 1}: {start.Content}");
                        Thread.Sleep(1000);
                        start = openFluxManager.Start(profile, getLogPath.Invoke());
                    }
                    if (start.Code != Code.SUCCESS)
                    {
                        throw new InvalidOperationException(
                            LocalizationService.GetTerm(MapOpenFluxError(start.Content?.ToString())));
                    }

                    if (openFluxManager.CaptchaRequired)
                    {
                        // Yandex wants a solved captcha; probing the exit for 75 seconds only
                        // hides the real reason behind a generic peer error.
                        openFluxManager.Stop();
                        throw new InvalidOperationException(MapOpenFluxError("captcha"));
                    }

                    if (!openFluxManager.WaitForPeer(75000))
                    {
                        bool canceled = openFluxManager.IsSessionCanceled;
                        string peerError = openFluxManager.LastPeerError;
                        openFluxManager.Stop();
                        if (canceled)
                            break;

                        DiagnosticLog.Write("Run", $"OpenFlux peer probe failed: {peerError}");
                        throw new InvalidOperationException(
                            openFluxManager.CaptchaRequired
                                ? MapOpenFluxError("captcha")
                                : MapOpenFluxError("peer"));
                    }

                    int socksPort = openFluxManager.BoundSocksPort;
                    activeLocalProxyCredentials = LocalProxyCredentials.None;

                    if (!tunnelEnabled || lastTunSocksPort != socksPort)
                    {
                        if (tunnelEnabled)
                        {
                            try { DisableTunnel(); }
                            catch (Exception ex) { DiagnosticLog.WriteException("Run.OpenFlux.Retune", ex); }
                            tunnelEnabled = false;
                        }

                        Status tunnelStatus = EnableOpenFluxTunnel(socksPort);
                        DiagnosticLog.Write("Run", $"EnableOpenFluxTunnel result: code={tunnelStatus.Code}, subCode={tunnelStatus.SubCode}");
                        if (tunnelStatus.Code == Code.ERROR)
                        {
                            openFluxManager.Stop();
                            throw new InvalidOperationException(
                                tunnelStatus.Content?.ToString()
                                ?? LocalizationService.GetTerm(Localization.CANT_TUNNEL_SYSTEM));
                        }

                        tunnelEnabled = true;
                        lastTunSocksPort = socksPort;
                    }

                    if (first)
                    {
                        first = false;
                        try { onReady?.Invoke(); } catch (Exception ex) { DiagnosticLog.WriteException("Run.OpenFlux.OnReady", ex); }
                    }

                    openFluxManager.WaitSession();
                    if (!openFluxManager.ConsumeRestartRequest())
                        break;
                }
            }
            finally
            {
                openFluxManager.Stop();
                if (tunnelEnabled)
                    DisableTunnel();
                activeLocalProxyCredentials = LocalProxyCredentials.None;
            }
        }

        public Status ApplyOpenFluxDocUrl(string url)
        {
            string trimmed = OpenFluxUrl.Trim(url);
            if (!OpenFluxUrl.TryValidate(trimmed, out string error))
                return new Status(Code.ERROR, SubCode.INVALID_CONFIG, error);

            string key = OpenFluxUrl.DeriveKey(trimmed);
            if (string.IsNullOrWhiteSpace(key) || key.Length < 16)
                return new Status(Code.ERROR, SubCode.INVALID_CONFIG, "key-short");

            OpenFluxProfile profile = getOpenFluxProfile?.Invoke();
            if (profile != null)
                profile.EncryptionKey = key;

            bool registered = OpenFluxExitRegistry.Register(trimmed, key, null, CancellationToken.None);
            string tag = registered ? "registered" : "register-fail";

            if (openFluxManager.SameLiveUrl(trimmed) && openFluxManager.IsRunning)
                return new Status(Code.SUCCESS, SubCode.SUCCESS, tag);

            if (openFluxManager.IsRunning)
                openFluxManager.RequestRestart();

            return new Status(Code.SUCCESS, SubCode.SUCCESS, tag);
        }

        private static string MapOpenFluxError(string detail)
        {
            return detail switch
            {
                "empty" or "scheme" or "host" => "Lang.OpenFlux.Error.BadUrl",
                "key-short" => "Lang.OpenFlux.Error.KeyShort",
                "document" => "Lang.OpenFlux.Error.Document",
                "captcha" => "Lang.OpenFlux.Error.Captcha",
                "transport" => "Lang.OpenFlux.Error.Transport",
                "listen" => "Lang.OpenFlux.Error.Listen",
                "peer" => "Lang.OpenFlux.Error.Peer",
                _ => "Lang.OpenFlux.Error.Generic"
            };
        }

        private Status EnableOpenFluxTunnel(int socksPort)
        {
            ITunnel tunnel = getTunnel.Invoke();
            return tunnel.Enable(
                ip: Global.LOCAL_HOST,
                port: socksPort,
                address: getTunIp.Invoke(),
                server: "127.0.0.1",
                dns: getDns.Invoke(),
                localProxyCredentials: LocalProxyCredentials.None
            );
        }
    }
}