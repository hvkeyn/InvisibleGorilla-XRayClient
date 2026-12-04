using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Newtonsoft.Json;

namespace InvisibleGorillaXRay.Models
{
    public enum Mode { PROXY, TUN }

    public enum Protocol { HTTP, SOCKS }

    public enum LogLevel { NONE, DEBUG, INFO, WARNING, ERROR }

    public class UserSettings
    {
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate), DefaultValue("")]
        public string ClientId;

        [JsonProperty(PropertyName = "language", DefaultValueHandling = DefaultValueHandling.Populate), DefaultValue("en-US")]
        public string Language;

        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate), DefaultValue("./Configs")]
        public string CurrentConfigPath;

        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate), DefaultValue(Mode.PROXY)]
        public Mode Mode;

        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate), DefaultValue(Protocol.HTTP)]
        public Protocol Protocol;

        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate), DefaultValue(true)]
        public bool IsSystemProxyUse;

        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate), DefaultValue(true)]
        public bool IsUdpEnable;

        // Android: drop QUIC (UDP/443) so video falls back to TCP through the proxy.
        // QUIC (UDP/443) is the first thing carriers throttle; a browser that keeps trying it
        // looks like "the page never loads". Block it unless the user turns it off.
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate), DefaultValue(true)]
        public bool BlockQuic;

        // "YouTube WS" analog borrowed from zapret: video traffic gets its own outbound with a
        // clamped TCP window, which keeps googlevideo flowing when the carrier throttles it.
        // Android/Linux only (Windows has no TCP_WINDOW_CLAMP).
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate), DefaultValue(false)]
        public bool YoutubeWsMode;

        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate), DefaultValue(65535)]
        public int YoutubeWsClamp;

        // Pick the fastest reachable node of a subscription before connecting.
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate), DefaultValue(true)]
        public bool IsAutoSelectBest = true;

        // Which nodes the automatic pick may choose: 0 any, 1 foreign only, 2 Russia only.
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate), DefaultValue(0)]
        public int ServerScope;

        // Let other devices on the same Wi-Fi use this listener as a proxy.
        public bool AllowLanAccess;

        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate), DefaultValue(false)]
        public bool IsRunningAtStartup;

        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate), DefaultValue(false)]
        public bool IsStartHidden;

        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate), DefaultValue(false)]
        public bool IsAutoConnect;

        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate), DefaultValue(true)]
        public bool IsSendingAnalytics;

        // Windows: download, install and restart automatically when a newer release exists.
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate), DefaultValue(true)]
        public bool IsAutoUpdate;

        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate), DefaultValue(10801)]
        public int ProxyPort;

        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate), DefaultValue(10802)]
        public int TunPort;

        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate), DefaultValue(10803)]
        public int TestPort;

        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate), DefaultValue("10.0.236.10")]
        public string TunIp;

        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate), DefaultValue("77.88.8.8,1.1.1.1")]
        public string Dns;

        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate), DefaultValue(0)]
        public int SettingsVersion;

        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate), DefaultValue(LogLevel.NONE)]
        public LogLevel LogLevel;

        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate), DefaultValue("./Logs")]
        public string LogPath;

        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate), DefaultValue(AppRulesMode.ALL_APPS)]
        public AppRulesMode AppRulesMode;

        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate)]
        public List<AppRule> AppRules;

        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate)]
        public List<AppRuleTemplate> AppRuleTemplates;

        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate)]
        public List<AppRuleTemplateBinding> AppRuleTemplateBindings;

        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate)]
        public TorSettings Tor;

        // Switchable Tor bridge profiles that appear in the server list alongside VLESS configs.
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate)]
        public List<TorProfile> TorProfiles;

        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate)]
        public GoidaProfileSettings Goida;

        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate)]
        public OpenFluxProfile OpenFlux;

        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate)]
        public List<OpenFluxProfile> OpenFluxProfiles;

        public UserSettings()
        {
            this.ClientId = "";
            this.Language = "en-US";
            this.CurrentConfigPath = Values.Directory.CONFIGS;
            this.Mode = Mode.PROXY;
            this.Protocol = Protocol.HTTP;
            this.IsSystemProxyUse = true;
            this.IsUdpEnable = true;
            this.IsRunningAtStartup = false;
            this.IsStartHidden = false;
            this.IsAutoConnect = false;
            this.IsSendingAnalytics = true;
            this.TunIp = "10.0.236.10";
            this.ProxyPort = 10801;
            this.TunPort = 10802;
            this.TestPort = 10803;
            this.Dns = "77.88.8.8,1.1.1.1";
            this.LogLevel = LogLevel.NONE;
            this.LogPath = Values.Directory.LOGS;
            this.AppRulesMode = AppRulesMode.ALL_APPS;
            this.AppRules = new List<AppRule>();
            this.AppRuleTemplates = new List<AppRuleTemplate>();
            this.AppRuleTemplateBindings = new List<AppRuleTemplateBinding>();
            this.Tor = new TorSettings();
            this.TorProfiles = new List<TorProfile>();
            this.Goida = new GoidaProfileSettings();
            this.OpenFlux = new OpenFluxProfile();
            this.OpenFluxProfiles = new List<OpenFluxProfile>();
        }

        public UserSettings(
            string language,
            Mode mode,
            Protocol protocol,
            LogLevel logLevel,
            bool isUdpEnable,
            bool isSystemProxyUse,
            bool isRunningAtStartup,
            bool isStartHidden,
            bool isAutoConnect,
            bool isSendingAnalytics,
            int proxyPort,
            int tunPort,
            int testPort,
            string tunIp,
            string dns,
            string logPath,
            AppRulesMode appRulesMode = AppRulesMode.ALL_APPS,
            List<AppRule>? appRules = null,
            List<AppRuleTemplate>? appRuleTemplates = null,
            List<AppRuleTemplateBinding>? appRuleTemplateBindings = null
        )
        {
            this.Language = language;
            this.Mode = mode;
            this.Protocol = protocol;
            this.LogLevel = logLevel;
            this.IsSystemProxyUse = isSystemProxyUse;
            this.IsUdpEnable = isUdpEnable;
            this.IsRunningAtStartup = isRunningAtStartup;
            this.IsStartHidden = isStartHidden;
            this.IsAutoConnect = isAutoConnect;
            this.IsSendingAnalytics = isSendingAnalytics;
            this.ProxyPort = proxyPort;
            this.TunPort = tunPort;
            this.TestPort = testPort;
            this.TunIp = tunIp;
            this.Dns = dns;
            this.LogPath = logPath;
            this.AppRulesMode = NormalizeAppRulesMode(appRulesMode);
            this.AppRules = NormalizeAppRules(appRules);
            this.AppRuleTemplates = NormalizeAppRuleTemplates(appRuleTemplates);
            this.AppRuleTemplateBindings = NormalizeTemplateBindings(appRuleTemplateBindings);
            this.Tor = new TorSettings();
            this.TorProfiles = new List<TorProfile>();
            this.Goida = new GoidaProfileSettings();
            this.OpenFlux = new OpenFluxProfile();
            this.OpenFluxProfiles = new List<OpenFluxProfile>();
        }

        public TorSettings GetTorSettings() => Tor ??= new TorSettings();

        public GoidaProfileSettings GetGoidaSettings() => Goida ??= new GoidaProfileSettings();

        public OpenFluxProfile GetOpenFluxProfile()
        {
            OpenFlux ??= new OpenFluxProfile();
            if (string.IsNullOrWhiteSpace(OpenFlux.ConfigPath))
                OpenFlux.ConfigPath = Services.OpenFlux.OpenFluxProfilePaths.MarkerPath;
            return OpenFlux;
        }

        public List<OpenFluxProfile> GetOpenFluxProfiles()
        {
            OpenFluxProfiles ??= new List<OpenFluxProfile>();
            return OpenFluxProfiles;
        }

        public List<TorProfile> GetTorProfiles() => TorProfiles ??= new List<TorProfile>();

        public TorProfile FindTorProfileByPath(string configPath)
        {
            if (string.IsNullOrWhiteSpace(configPath))
                return null;

            string normalized = NormalizeConfigPath(configPath);
            return GetTorProfiles().LastOrDefault(profile =>
                profile != null
                && (string.Equals(NormalizeConfigPath(profile.ConfigPath), normalized, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(profile.ConfigPath, configPath, StringComparison.OrdinalIgnoreCase)));
        }

        public string GetClientId() => ClientId;

        public string GetLanguage() => Language;

        public string GetCurrentConfigPath() => CurrentConfigPath;

        public Mode GetMode() => Mode;

        public Protocol GetProtocol() => Protocol;

        public bool GetSystemProxyUsed() => IsSystemProxyUse;

        public bool GetUdpEnabled() => IsUdpEnable;

        public bool GetBlockQuic() => BlockQuic;

        public bool GetYoutubeWsMode() => YoutubeWsMode;

        public int GetYoutubeWsClamp() => YoutubeWsClamp > 0 ? YoutubeWsClamp : 65535;

        public bool GetAutoSelectBest() => IsAutoSelectBest;

        public int GetServerScope() => ServerScope;

        public bool GetRunningAtStartupEnabled() => IsRunningAtStartup;

        public bool GetStartHiddenEnabled() => IsStartHidden;

        public bool GetAutoConnectEnabled() => IsAutoConnect;

        public bool GetSendingAnalyticsEnabled() => IsSendingAnalytics;

        public bool GetAutoUpdateEnabled() => IsAutoUpdate;

        public int GetProxyPort() => ProxyPort;

        public int GetTunPort() => TunPort;

        public int GetTestPort() => TestPort;

        public string GetTunIp() => TunIp;

        public string GetDns() => Dns;

        public LogLevel GetLogLevel() => LogLevel;

        public string GetLogPath() => LogPath;

        public AppRulesMode GetAppRulesMode() => NormalizeAppRulesMode(AppRulesMode);

        public List<AppRule> GetAppRules() => NormalizeAppRules(AppRules);

        public List<AppRule> GetEnabledAppRules() => GetAppRules().Where(rule => rule.Enabled).ToList();

        public List<AppRuleTemplate> GetAppRuleTemplates() => NormalizeAppRuleTemplates(AppRuleTemplates);

        public List<AppRuleTemplateBinding> GetAppRuleTemplateBindings() => NormalizeTemplateBindings(AppRuleTemplateBindings);

        public List<AppRuleTemplate> GetAvailableAppRuleTemplates()
        {
            List<AppRuleTemplate> templates = new() { CreateDefaultAppRuleTemplate() };
            templates.AddRange(
                GetAppRuleTemplates()
                    .Where(template => !string.Equals(
                        template.Id,
                        AppRuleTemplate.DefaultTemplateId,
                        StringComparison.OrdinalIgnoreCase))
                    .Select(template => template.Clone()));
            return templates;
        }

        public string ResolveAppRuleBindingKey(string? configPath = null)
        {
            string normalizedConfigPath = NormalizeConfigPath(configPath ?? CurrentConfigPath);
            if (string.IsNullOrWhiteSpace(normalizedConfigPath))
                return string.Empty;

            string directory = System.IO.Directory.Exists(normalizedConfigPath)
                ? normalizedConfigPath
                : System.IO.Path.GetDirectoryName(normalizedConfigPath) ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(directory)
                && System.IO.File.Exists(System.IO.Path.Combine(directory, "info.dat")))
                return NormalizeConfigPath(directory);

            return normalizedConfigPath;
        }

        public string GetBoundAppRuleTemplateId(string? configPath = null)
        {
            string normalizedConfigPath = NormalizeConfigPath(configPath ?? CurrentConfigPath);
            if (string.IsNullOrWhiteSpace(normalizedConfigPath))
                return AppRuleTemplate.DefaultTemplateId;

            List<AppRuleTemplateBinding> bindings = GetAppRuleTemplateBindings();
            string groupKey = ResolveAppRuleBindingKey(normalizedConfigPath);
            if (!string.IsNullOrWhiteSpace(groupKey)
                && !string.Equals(groupKey, normalizedConfigPath, StringComparison.OrdinalIgnoreCase))
            {
                AppRuleTemplateBinding? groupBinding = bindings.LastOrDefault(candidate => string.Equals(
                    candidate.ConfigPath,
                    groupKey,
                    StringComparison.OrdinalIgnoreCase));
                if (groupBinding != null)
                    return groupBinding.TemplateId;
            }

            AppRuleTemplateBinding? binding = bindings.LastOrDefault(candidate => string.Equals(
                candidate.ConfigPath,
                normalizedConfigPath,
                StringComparison.OrdinalIgnoreCase));

            return binding?.TemplateId ?? AppRuleTemplate.DefaultTemplateId;
        }

        public AppRuleTemplate GetAppRuleTemplateById(string? templateId)
        {
            string normalizedTemplateId = NormalizeTemplateId(templateId);
            if (string.IsNullOrWhiteSpace(normalizedTemplateId)
                || string.Equals(normalizedTemplateId, AppRuleTemplate.DefaultTemplateId, StringComparison.OrdinalIgnoreCase))
            {
                return CreateDefaultAppRuleTemplate();
            }

            AppRuleTemplate? template = GetAppRuleTemplates()
                .LastOrDefault(candidate => string.Equals(
                    candidate.Id,
                    normalizedTemplateId,
                    StringComparison.OrdinalIgnoreCase));

            return template?.Clone() ?? CreateDefaultAppRuleTemplate();
        }

        public AppRuleTemplate GetEffectiveAppRuleTemplate(string? configPath = null)
        {
            return GetAppRuleTemplateById(GetBoundAppRuleTemplateId(configPath));
        }

        public AppRulesMode GetEffectiveAppRulesMode(string? configPath = null)
        {
            return NormalizeAppRulesMode(GetEffectiveAppRuleTemplate(configPath).Mode);
        }

        public List<AppRule> GetEffectiveAppRules(string? configPath = null)
        {
            return NormalizeAppRules(GetEffectiveAppRuleTemplate(configPath).AppRules);
        }

        public List<AppRule> GetEffectiveEnabledAppRules(string? configPath = null)
        {
            return GetEffectiveAppRules(configPath)
                .Where(rule => rule.Enabled)
                .ToList();
        }

        private static List<AppRule> NormalizeAppRules(List<AppRule>? appRules)
        {
            if (appRules == null)
                return new List<AppRule>();

            return appRules
                .Where(rule => rule != null && !string.IsNullOrWhiteSpace(rule.AppId))
                .Select(rule => rule.Clone())
                .ToList();
        }

        private static List<AppRuleTemplate> NormalizeAppRuleTemplates(List<AppRuleTemplate>? templates)
        {
            if (templates == null)
                return new List<AppRuleTemplate>();

            return templates
                .Where(template => template != null && !string.IsNullOrWhiteSpace(template.Id))
                .Select(template =>
                {
                    AppRuleTemplate clone = template.Clone();
                    clone.Id = NormalizeTemplateId(clone.Id);
                    clone.Mode = NormalizeAppRulesMode(clone.Mode);
                    clone.AppRules = NormalizeAppRules(clone.AppRules);
                    clone.Name = clone.Name?.Trim() ?? string.Empty;
                    return clone;
                })
                .Where(template => !string.IsNullOrWhiteSpace(template.Id)
                    && !string.Equals(template.Id, AppRuleTemplate.DefaultTemplateId, StringComparison.OrdinalIgnoreCase))
                .GroupBy(template => template.Id, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.Last().Clone())
                .ToList();
        }

        private static List<AppRuleTemplateBinding> NormalizeTemplateBindings(List<AppRuleTemplateBinding>? bindings)
        {
            if (bindings == null)
                return new List<AppRuleTemplateBinding>();

            return bindings
                .Where(binding => binding != null)
                .Select(binding => new AppRuleTemplateBinding(
                    configPath: NormalizeConfigPath(binding.ConfigPath),
                    templateId: NormalizeTemplateId(binding.TemplateId)))
                .Where(binding => !string.IsNullOrWhiteSpace(binding.ConfigPath)
                    && !string.IsNullOrWhiteSpace(binding.TemplateId))
                .GroupBy(binding => binding.ConfigPath, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.Last().Clone())
                .ToList();
        }

        private AppRuleTemplate CreateDefaultAppRuleTemplate()
        {
            return new AppRuleTemplate(
                id: AppRuleTemplate.DefaultTemplateId,
                name: string.Empty,
                mode: NormalizeAppRulesMode(AppRulesMode),
                appRules: NormalizeAppRules(AppRules));
        }

        private static string NormalizeTemplateId(string? templateId)
        {
            return string.IsNullOrWhiteSpace(templateId)
                ? string.Empty
                : templateId.Trim();
        }

        private static string NormalizeConfigPath(string? configPath)
        {
            if (string.IsNullOrWhiteSpace(configPath))
                return string.Empty;

            try
            {
                return System.IO.Path.GetFullPath(configPath.Trim());
            }
            catch
            {
                return configPath.Trim();
            }
        }

        private static AppRulesMode NormalizeAppRulesMode(AppRulesMode mode)
        {
            return mode switch
            {
                AppRulesMode.BYPASS_SELECTED_APPS => AppRulesMode.BYPASS_SELECTED_APPS,
                AppRulesMode.ONLY_SELECTED_APPS => AppRulesMode.ONLY_SELECTED_APPS,
                _ => AppRulesMode.ALL_APPS
            };
        }
    }
}