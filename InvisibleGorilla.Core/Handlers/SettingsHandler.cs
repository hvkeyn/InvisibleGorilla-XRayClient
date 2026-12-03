using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace InvisibleGorillaXRay.Handlers
{
    using Models;
    using Values;
    using Utilities;
    using Settings.Startup;
    using InvisibleGorillaXRay.Core;

    public class SettingsHandler : Handler
    {
        private UserSettings userSettings;
        private Func<IStartupSetting> startupFactory;

        public UserSettings UserSettings => userSettings;

        public SettingsHandler(Func<IStartupSetting> startupFactory)
        {
            this.startupFactory = startupFactory;
            this.userSettings = LoadUserSettings();
        }

        private const int CurrentSettingsVersion = 2;

        /// <summary>
        /// One-time defaults that existing profiles must inherit: the public DNS server that is
        /// filtered on mobile networks and QUIC pass-through were both behind the "30 seconds,
        /// then silence" reports.
        /// </summary>
        private static UserSettings ApplyMigrations(UserSettings settings, bool persist)
        {
            if (settings == null || settings.SettingsVersion >= CurrentSettingsVersion)
                return settings;

            bool changed = false;

            if (string.IsNullOrWhiteSpace(settings.Dns) || settings.Dns.Trim() == "8.8.8.8")
            {
                settings.Dns = "77.88.8.8,1.1.1.1";
                changed = true;
            }

            if (!settings.BlockQuic)
            {
                settings.BlockQuic = true;
                changed = true;
            }

            settings.SettingsVersion = CurrentSettingsVersion;

            if (changed)
            {
                DiagnosticLog.Write("Settings", $"Migrated settings: dns={settings.Dns}, blockQuic={settings.BlockQuic}");

                if (persist)
                {
                    try
                    {
                        File.WriteAllText(Path.USER_SETTINGS, JsonConvert.SerializeObject(settings, Formatting.Indented));
                    }
                    catch (Exception ex)
                    {
                        DiagnosticLog.WriteException("Settings.Migrate", ex);
                    }
                }
            }

            return settings;
        }

        public void UpdateUserSettings(UserSettings userSettings)
        {
            // A profile loaded before the migration is saved back from the UI state; migrating
            // here as well keeps the new defaults from being overwritten with the old values.
            userSettings = ApplyMigrations(userSettings, persist: false);

            this.userSettings.Language = userSettings.Language;
            this.userSettings.Mode = userSettings.Mode;
            this.userSettings.Protocol = userSettings.Protocol;
            this.userSettings.LogLevel = userSettings.LogLevel;
            this.userSettings.IsSystemProxyUse = userSettings.IsSystemProxyUse;
            this.userSettings.IsUdpEnable = userSettings.IsUdpEnable;
            this.userSettings.BlockQuic = userSettings.BlockQuic;
            this.userSettings.IsAutoSelectBest = userSettings.IsAutoSelectBest;
            this.userSettings.ServerScope = userSettings.ServerScope;
            this.userSettings.IsRunningAtStartup = userSettings.IsRunningAtStartup;
            this.userSettings.IsStartHidden = userSettings.IsStartHidden;
            this.userSettings.IsAutoConnect = userSettings.IsAutoConnect;
            this.userSettings.IsSendingAnalytics = userSettings.IsSendingAnalytics;
            this.userSettings.IsAutoUpdate = userSettings.IsAutoUpdate;
            this.userSettings.ProxyPort = userSettings.ProxyPort;
            this.userSettings.TunPort = userSettings.TunPort;
            this.userSettings.TestPort = userSettings.TestPort;
            this.userSettings.TunIp = userSettings.TunIp;
            this.userSettings.Dns = userSettings.Dns;
            this.userSettings.SettingsVersion = userSettings.SettingsVersion;
            this.userSettings.LogPath = NormalizePath(userSettings.LogPath, Values.Directory.LOGS);
            this.userSettings.AppRulesMode = userSettings.AppRulesMode;
            this.userSettings.AppRules = CloneAppRules(userSettings.AppRules);
            this.userSettings.AppRuleTemplates = CloneAppRuleTemplates(userSettings.AppRuleTemplates);
            this.userSettings.AppRuleTemplateBindings = CloneAppRuleTemplateBindings(userSettings.AppRuleTemplateBindings);
            this.userSettings.Tor = (userSettings.Tor ?? this.userSettings.Tor ?? new TorSettings()).Clone();
            this.userSettings.TorProfiles = CloneTorProfiles(userSettings.TorProfiles);
            this.userSettings.Goida = (userSettings.Goida ?? this.userSettings.Goida ?? new GoidaProfileSettings()).Clone();
            this.userSettings.OpenFlux = MergeOpenFlux(userSettings.OpenFlux, this.userSettings.OpenFlux);
            this.userSettings.OpenFluxProfiles = MergeOpenFluxProfiles(userSettings.OpenFluxProfiles, this.userSettings.OpenFluxProfiles);

            UpdateStartupSetting();
            SaveUserSettings();
        }

        public void GenerateClientId()
        {
            userSettings.ClientId = IdentificationUtility.GenerateClientId();
            SaveUserSettings();
        }

        public void UpdateCurrentConfigPath(string path)
        {
            userSettings.CurrentConfigPath = NormalizePath(path, Values.Directory.CONFIGS);
            SaveUserSettings();
        }

        public void UpdateMode(Mode mode)
        {
            userSettings.Mode = mode;
            SaveUserSettings();
        }

        private void UpdateStartupSetting()
        {
            IStartupSetting startupSetting = startupFactory();

            if (userSettings.IsRunningAtStartup)
                startupSetting.EnableRunAtStartup();
            else
                startupSetting.DisableRunAtStartup();
        }

        private UserSettings LoadUserSettings()
        {
            Values.Directory.EnsureWritableDirectories();

            UserSettings loaded = TryLoad(Path.USER_SETTINGS);
            if (loaded != null)
                return ApplyMigrations(NormalizePaths(loaded), persist: true);

            UserSettings backup = TryLoad(Path.USER_SETTINGS + ".bak");
            if (backup != null)
            {
                DiagnosticLog.Write("Settings", "Settings.json is unreadable; restored from Settings.json.bak");
                return ApplyMigrations(NormalizePaths(backup), persist: true);
            }

            return NormalizePaths(new UserSettings());

            UserSettings TryLoad(string path)
            {
                try
                {
                    if (!File.Exists(path))
                        return null;

                    string rawSettings = File.ReadAllText(path);
                    if (!JsonUtility.IsJsonValid(rawSettings))
                        return null;

                    return JsonConvert.DeserializeObject<UserSettings>(rawSettings);
                }
                catch (Exception ex)
                {
                    DiagnosticLog.WriteException("Settings.Load", ex);
                    return null;
                }
            }

            UserSettings Migrate(UserSettings settings) => MigrateSettings(settings, persist: true);

            /// <summary>
            /// One-time defaults that existing profiles must inherit: an unreachable DNS server
            /// and QUIC pass-through were both part of the "30 seconds, then silence" reports.
            /// </summary>
            UserSettings MigrateSettings(UserSettings settings, bool persist)
            {
                const int CurrentVersion = 2;
                if (settings.SettingsVersion >= CurrentVersion)
                    return settings;

                bool changed = false;

                if (string.IsNullOrWhiteSpace(settings.Dns)
                    || settings.Dns.Trim() == "8.8.8.8")
                {
                    settings.Dns = "77.88.8.8,1.1.1.1";
                    changed = true;
                }

                if (!settings.BlockQuic)
                {
                    settings.BlockQuic = true;
                    changed = true;
                }

                settings.SettingsVersion = CurrentVersion;

                if (changed && persist)
                {
                    try
                    {
                        File.WriteAllText(
                            Path.USER_SETTINGS,
                            JsonConvert.SerializeObject(settings, Formatting.Indented));
                        DiagnosticLog.Write("Settings", "Migrated settings: DNS list and QUIC blocking");
                    }
                    catch (Exception ex)
                    {
                        DiagnosticLog.WriteException("Settings.Migrate", ex);
                    }
                }

                return settings;
            }

            UserSettings NormalizePaths(UserSettings settings)
            {
                settings.CurrentConfigPath = NormalizePath(settings.CurrentConfigPath, Values.Directory.CONFIGS);
                settings.LogPath = NormalizePath(settings.LogPath, Values.Directory.LOGS);
                settings.AppRules ??= new System.Collections.Generic.List<AppRule>();
                settings.AppRules = CloneAppRules(settings.AppRules);
                settings.AppRuleTemplates ??= new System.Collections.Generic.List<AppRuleTemplate>();
                settings.AppRuleTemplateBindings ??= new System.Collections.Generic.List<AppRuleTemplateBinding>();
                settings.AppRuleTemplates = CloneAppRuleTemplates(settings.AppRuleTemplates);
                settings.AppRuleTemplateBindings = CloneAppRuleTemplateBindings(settings.AppRuleTemplateBindings);
                settings.Tor = (settings.Tor ?? new TorSettings()).Clone();
                settings.TorProfiles = CloneTorProfiles(settings.TorProfiles);
                settings.Goida = (settings.Goida ?? new GoidaProfileSettings()).Clone();
                settings.OpenFlux = (settings.OpenFlux ?? new OpenFluxProfile()).Clone();
                settings.OpenFluxProfiles = CloneOpenFluxProfiles(settings.OpenFluxProfiles);
                return settings;
            }
        }

        private void SaveUserSettings()
        {
            try
            {
                Values.Directory.EnsureWritableDirectories();
                string rawSettings = JsonConvert.SerializeObject(userSettings);
                string target = Path.USER_SETTINGS;
                if (File.Exists(target))
                {
                    try { File.Copy(target, target + ".bak", true); }
                    catch (Exception ex) { DiagnosticLog.WriteException("Settings.Backup", ex); }
                }

                FileUtility.WriteAllTextAtomic(target, rawSettings);
            }
            catch (Exception ex)
            {
                DiagnosticLog.WriteException("SettingsHandler.SaveUserSettings", ex);
            }
        }

        private static string NormalizePath(string path, string fallback)
        {
            if (string.IsNullOrWhiteSpace(path))
                return fallback;

            if (!System.IO.Path.IsPathRooted(path))
                return System.IO.Path.GetFullPath(System.IO.Path.Combine(Values.Directory.ROOT, path));

            return path;
        }

        private static System.Collections.Generic.List<AppRule> CloneAppRules(System.Collections.Generic.IEnumerable<AppRule>? appRules)
        {
            if (appRules == null)
                return new System.Collections.Generic.List<AppRule>();

            return appRules
                .Where(rule => rule != null && !string.IsNullOrWhiteSpace(rule.AppId))
                .Select(rule => rule.Clone())
                .ToList();
        }

        private static System.Collections.Generic.List<AppRuleTemplate> CloneAppRuleTemplates(System.Collections.Generic.IEnumerable<AppRuleTemplate>? templates)
        {
            if (templates == null)
                return new System.Collections.Generic.List<AppRuleTemplate>();

            return templates
                .Where(template => template != null && !string.IsNullOrWhiteSpace(template.Id))
                .Select(template =>
                {
                    AppRuleTemplate clone = template.Clone();
                    clone.AppRules = CloneAppRules(clone.AppRules);
                    clone.Name = clone.Name?.Trim() ?? string.Empty;
                    return clone;
                })
                .ToList();
        }

        private static System.Collections.Generic.List<AppRuleTemplateBinding> CloneAppRuleTemplateBindings(System.Collections.Generic.IEnumerable<AppRuleTemplateBinding>? bindings)
        {
            if (bindings == null)
                return new System.Collections.Generic.List<AppRuleTemplateBinding>();

            return bindings
                .Where(binding => binding != null
                    && !string.IsNullOrWhiteSpace(binding.ConfigPath)
                    && !string.IsNullOrWhiteSpace(binding.TemplateId))
                .Select(binding => new AppRuleTemplateBinding(
                    configPath: NormalizeConfigPath(binding.ConfigPath),
                    templateId: binding.TemplateId.Trim()))
                .ToList();
        }

        private static System.Collections.Generic.List<TorProfile> CloneTorProfiles(System.Collections.Generic.IEnumerable<TorProfile>? profiles)
        {
            if (profiles == null)
                return new System.Collections.Generic.List<TorProfile>();

            return profiles
                .Where(profile => profile != null && !string.IsNullOrWhiteSpace(profile.ConfigPath))
                .Select(profile => profile.Clone())
                .ToList();
        }

        private static System.Collections.Generic.List<OpenFluxProfile> CloneOpenFluxProfiles(System.Collections.Generic.IEnumerable<OpenFluxProfile>? profiles)
        {
            if (profiles == null)
                return new System.Collections.Generic.List<OpenFluxProfile>();

            return profiles
                .Where(profile => profile != null)
                .Select(profile => profile.Clone())
                .ToList();
        }

        private static OpenFluxProfile MergeOpenFlux(OpenFluxProfile incoming, OpenFluxProfile current)
        {
            bool incomingHasUrl = incoming != null && !string.IsNullOrWhiteSpace(incoming.DocUrl);
            bool currentHasUrl = current != null && !string.IsNullOrWhiteSpace(current.DocUrl);
            OpenFluxProfile source = incomingHasUrl ? incoming : currentHasUrl ? current : (incoming ?? current ?? new OpenFluxProfile());
            return source.Clone();
        }

        private static System.Collections.Generic.List<OpenFluxProfile> MergeOpenFluxProfiles(
            System.Collections.Generic.IEnumerable<OpenFluxProfile>? incoming,
            System.Collections.Generic.IEnumerable<OpenFluxProfile>? current)
        {
            System.Collections.Generic.List<OpenFluxProfile> next = CloneOpenFluxProfiles(incoming);
            if (next.Count > 0)
                return next;
            return CloneOpenFluxProfiles(current);
        }

        public void UpdateOpenFlux(OpenFluxProfile profile)
        {
            userSettings.OpenFlux = (profile ?? new OpenFluxProfile()).Clone();
            if (string.IsNullOrWhiteSpace(userSettings.OpenFlux.ConfigPath))
                userSettings.OpenFlux.ConfigPath = Services.OpenFlux.OpenFluxProfilePaths.MarkerPath;
            SaveUserSettings();
        }

        private static string NormalizeConfigPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return string.Empty;

            return NormalizePath(path, path.Trim());
        }
    }
}
