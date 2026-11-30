using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace InvisibleGorillaXRay.Mac.Views
{
    using Models;
    using Values;
    using InvisibleGorillaXRay.Services;
    using Utilities;
    using InvisibleGorillaXRay.Services.Analytics.ServerWindow;
    using InvisibleGorillaXRay.Services.Analytics.Configuration;
    using InvisibleGorillaXRay.Handlers.SmartInput;
    using InvisibleGorillaXRay.Services.Goida;
    using InvisibleGorillaXRay.Services.OpenFlux;

    public partial class ServerWindow : Window
    {
        private enum ImportingType { FILE, LINK }
        private enum SubscriptionOperation { CREATE, EDIT }

        private string configPath;
        private string groupPath;
        private ImportingType importingType;
        private SubscriptionOperation subscriptionOperation;

        private Func<string> getCurrentConfigPath;
        private Func<UserSettings> getUserSettings;
        private Func<AppRulesWindow> openAppRulesWindow;
        private Action openGoidaProfileWindow;
        private Func<bool> isCurrentPathEqualRootConfigPath;
        private Func<List<Config>> getAllGeneralConfigs;
        private Func<string, List<Config>> getAllSubscriptionConfigs;
        private Func<List<Subscription>> getAllGroups;
        private Func<string, Status> convertLinkToConfig;
        private Func<string, string, Status> convertLinkToSubscription;
        private Func<string, Status> loadConfig;
        private Func<string, int> testConnection;
        private Func<string> getLogPath;
        private Action<string> onCopyConfig;
        private Action<string, string> onCreateConfig;
        private Action<string, string, string> onCreateSubscription;
        private Action<Subscription> onDeleteSubscription;
        private Action<GroupType, string> onDeleteConfig;
        private Action<string> onUpdateConfig;
        private Func<List<string>, BridgeType, bool> onAddBridges;
        private Func<OpenFluxProfile> getOpenFluxProfile;
        private Action<OpenFluxProfile> onSaveOpenFlux;
        private Func<string, Status> onApplyOpenFluxUrl;
        private string editingConfigPath;
        private bool openFluxEditorBusy;
        private bool openFluxTransportReady;

        private AnalyticsService AnalyticsService => ServiceLocator.Get<AnalyticsService>();
        private LocalizationService LocalizationService => ServiceLocator.Get<LocalizationService>();

        public ServerWindow()
        {
            InitializeComponent();
            SetActiveFileImportingGroup(true);
            SetActiveLinkImportingGroup(false);
            importingType = ImportingType.FILE;

            Opened += OnWindowOpened;
        }

        public void Setup(
            Func<string> getCurrentConfigPath,
            Func<UserSettings> getUserSettings,
            Func<AppRulesWindow> openAppRulesWindow,
            Action openGoidaProfileWindow,
            Func<bool> isCurrentPathEqualRootConfigPath,
            Func<List<Config>> getAllGeneralConfigs,
            Func<string, List<Config>> getAllSubscriptionConfigs,
            Func<List<Subscription>> getAllGroups,
            Func<string, Status> convertLinkToConfig,
            Func<string, string, Status> convertLinkToSubscription,
            Func<string, Status> loadConfig,
            Func<string, int> testConnection,
            Func<string> getLogPath,
            Action<string> onCopyConfig,
            Action<string, string> onCreateConfig,
            Action<string, string, string> onCreateSubscription,
            Action<Subscription> onDeleteSubscription,
            Action<GroupType, string> onDeleteConfig,
            Action<string> onUpdateConfig,
            Func<List<string>, BridgeType, bool> onAddBridges = null,
            Func<OpenFluxProfile> getOpenFluxProfile = null,
            Action<OpenFluxProfile> onSaveOpenFlux = null,
            Func<string, Status> onApplyOpenFluxUrl = null)
        {
            this.onAddBridges = onAddBridges;
            this.getOpenFluxProfile = getOpenFluxProfile;
            this.onSaveOpenFlux = onSaveOpenFlux;
            this.onApplyOpenFluxUrl = onApplyOpenFluxUrl;
            this.getCurrentConfigPath = getCurrentConfigPath;
            this.getUserSettings = getUserSettings;
            this.openAppRulesWindow = openAppRulesWindow;
            this.openGoidaProfileWindow = openGoidaProfileWindow;
            this.isCurrentPathEqualRootConfigPath = isCurrentPathEqualRootConfigPath;
            this.getAllGeneralConfigs = getAllGeneralConfigs;
            this.getAllSubscriptionConfigs = getAllSubscriptionConfigs;
            this.getAllGroups = getAllGroups;
            this.convertLinkToConfig = convertLinkToConfig;
            this.convertLinkToSubscription = convertLinkToSubscription;
            this.loadConfig = loadConfig;
            this.testConnection = testConnection;
            this.getLogPath = getLogPath;
            this.onCopyConfig = onCopyConfig;
            this.onCreateConfig = onCreateConfig;
            this.onCreateSubscription = onCreateSubscription;
            this.onDeleteSubscription = onDeleteSubscription;
            this.onDeleteConfig = onDeleteConfig;
            this.onUpdateConfig = onUpdateConfig;
        }

        private void OnWindowOpened(object sender, EventArgs e)
        {
            groupPath = getCurrentConfigPath?.Invoke();
            LoadGroupsList();
            LoadConfigsList(GroupType.GENERAL);
            LoadConfigsList(GroupType.SUBSCRIPTION);
            ShowServersPanel();
            RefreshAppRulesSummary();

            if (isCurrentPathEqualRootConfigPath?.Invoke() == true)
                OnConfigTabClick(null, null);
            else
                OnSubscriptionTabClick(null, null);
        }

        private void OnConfigTabClick(object sender, RoutedEventArgs e)
        {
            EnableAllTabs();
            HideAllPanels();
            buttonConfigTab.IsEnabled = false;
            panelConfig.IsVisible = true;
            panelConfigFabButtons.IsVisible = true;
            panelSubscriptionFabButton.IsVisible = false;
        }

        private void OnSubscriptionTabClick(object sender, RoutedEventArgs e)
        {
            EnableAllTabs();
            HideAllPanels();
            buttonSubscriptionTab.IsEnabled = false;
            panelSubscription.IsVisible = true;
            panelConfigFabButtons.IsVisible = false;
            panelSubscriptionFabButton.IsVisible = true;
        }

        private void OnAddConfigButtonClick(object sender, RoutedEventArgs e)
        {
            panelServers.IsVisible = false;
            panelAddConfigs.IsVisible = true;
            AnalyticsService.SendEvent(new AddConfigButtonClickedEvent());
        }

        private void OnAddSubscriptionButtonClick(object sender, RoutedEventArgs e)
        {
            subscriptionOperation = SubscriptionOperation.CREATE;
            textBoxSubscriptionRemarks.Text = "";
            textBoxSubscriptionLink.Text = "";
            panelServers.IsVisible = false;
            panelAddSubscriptions.IsVisible = true;
            AnalyticsService.SendEvent(new AddSubButtonClickedEvent());
        }

        private void OnFileRadioButtonClick(object sender, RoutedEventArgs e)
        {
            SetActiveFileImportingGroup(true);
            SetActiveLinkImportingGroup(false);
            importingType = ImportingType.FILE;
        }

        private void OnLinkRadioButtonClick(object sender, RoutedEventArgs e)
        {
            SetActiveFileImportingGroup(false);
            SetActiveLinkImportingGroup(true);
            importingType = ImportingType.LINK;
        }

        private async void OnChooseFileButtonClick(object sender, RoutedEventArgs e)
        {
            var topLevel = TopLevel.GetTopLevel(this);
            var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Add configuration",
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("Config files") { Patterns = new[] { "*.json", "*.toml", "*.yaml", "*.yml" } },
                    new FilePickerFileType("All files") { Patterns = new[] { "*.*" } }
                }
            });

            if (files.Count == 0) return;

            var file = files[0];
            textBlockFileName.Text = file.Name;
            configPath = file.Path.LocalPath;
        }

        private void OnImportConfigButtonClick(object sender, RoutedEventArgs e)
        {
            if (importingType == ImportingType.FILE)
            {
                if (string.IsNullOrEmpty(configPath))
                    return;

                panelLoading.IsVisible = true;
                TryAddConfigFromFile();
                AnalyticsService.SendEvent(new ConfigFromFileImportedEvent());
            }
            else
            {
                if (string.IsNullOrEmpty(textBoxConfigLink.Text))
                    return;

                panelLoading.IsVisible = true;
                TryAddConfigFromLink();
                AnalyticsService.SendEvent(new ConfigFromLinkImportedEvent());
            }
        }

        private void TryAddConfigFromFile()
        {
            Status configStatus = loadConfig.Invoke(configPath);
            if (configStatus.Code == Code.ERROR)
            {
                panelLoading.IsVisible = false;
                return;
            }

            onCopyConfig.Invoke(configPath);
            FinishAddConfig();
        }

        private void TryAddConfigFromLink()
        {
            var classified = PastedInputClassifier.Classify(textBoxConfigLink.Text);
            if (!classified.HasAny)
            {
                panelLoading.IsVisible = false;
                ShowSmartImportStatus(Localize("Lang.SmartImport.Nothing"), false);
                return;
            }

            var outcome = SmartImportService.Apply(
                classified,
                convertLinkToConfig,
                onCreateConfig,
                convertLinkToSubscription,
                onCreateSubscription,
                onAddBridges);

            if (outcome.ServersAdded > 0 || outcome.SubscriptionsAdded > 0)
            {
                string lastPath = GetLastConfigPath(GroupType.GENERAL);
                groupPath = lastPath;
                onUpdateConfig.Invoke(lastPath);
            }

            LoadGroupsList();
            LoadConfigsList(GroupType.GENERAL);
            LoadConfigsList(GroupType.SUBSCRIPTION);
            panelLoading.IsVisible = false;
            textBoxConfigLink.Text = "";
            ShowSmartImportStatus(BuildSmartImportSummary(outcome), outcome.AnyAdded);
        }

        private string BuildSmartImportSummary(SmartImportOutcome outcome)
        {
            string summary = string.Format(
                Localize("Lang.SmartImport.Summary"),
                outcome.ServersAdded,
                outcome.SubscriptionsAdded,
                outcome.BridgesAdded);

            if (outcome.Failures > 0)
                summary += string.Format(Localize("Lang.SmartImport.Failures"), outcome.Failures);

            if (outcome.BridgesUpdated)
                summary += " " + string.Format(Localize("Lang.SmartImport.BridgesEnabled"), outcome.BridgeType);

            return summary;
        }

        private void ShowSmartImportStatus(string message, bool success)
        {
            if (textBlockSmartImportStatus == null)
                return;

            textBlockSmartImportStatus.Text = message;
            textBlockSmartImportStatus.Foreground = success
                ? Avalonia.Media.Brush.Parse("#43b581")
                : Avalonia.Media.Brush.Parse("#faa61a");
            textBlockSmartImportStatus.IsVisible = true;
        }

        private void FinishAddConfig()
        {
            string lastPath = GetLastConfigPath(GroupType.GENERAL);
            groupPath = lastPath;
            onUpdateConfig.Invoke(lastPath);
            panelLoading.IsVisible = false;
            LoadConfigsList(GroupType.GENERAL);
            configPath = null;
            textBlockFileName.Text = "No file chosen";
            textBoxConfigLink.Text = "";
            ShowServersPanel();
        }

        private void OnImportSubscriptionButtonClick(object sender, RoutedEventArgs e)
        {
            if (subscriptionOperation == SubscriptionOperation.CREATE)
            {
                HandleImportingSubscription();
                AnalyticsService.SendEvent(new SubFromLinkImportedEvent());
            }
            else
            {
                HandleEditSubscription();
                AnalyticsService.SendEvent(new SubFromLinkEditedEvent());
            }
        }

        private void HandleImportingSubscription()
        {
            if (string.IsNullOrEmpty(textBoxSubscriptionRemarks.Text) ||
                string.IsNullOrEmpty(textBoxSubscriptionLink.Text))
                return;

            panelLoading.IsVisible = true;

            Status status = convertLinkToSubscription.Invoke(
                textBoxSubscriptionRemarks.Text,
                textBoxSubscriptionLink.Text);

            if (status.Code == Code.ERROR)
            {
                panelLoading.IsVisible = false;
                return;
            }

            string[] sub = (string[])status.Content;
            groupPath = "";
            onCreateSubscription.Invoke(sub[0], textBoxSubscriptionLink.Text, sub[1]);
            onUpdateConfig.Invoke(GetLastConfigPath(GroupType.SUBSCRIPTION));
            panelLoading.IsVisible = false;
            LoadGroupsList();
            LoadConfigsList(GroupType.SUBSCRIPTION);
            textBoxSubscriptionRemarks.Text = "";
            textBoxSubscriptionLink.Text = "";
            ShowServersPanel();
        }

        private void HandleEditSubscription()
        {
            var selected = comboBoxSubscription.SelectedItem;
            if (selected == null) return;

            var subscription = ((KeyValuePair<Subscription, string>)selected).Key;
            string oldRemarks = ((KeyValuePair<Subscription, string>)selected).Value;

            HandleImportingSubscription();

            if (oldRemarks != ((KeyValuePair<Subscription, string>)comboBoxSubscription.SelectedItem).Value)
            {
                onDeleteSubscription.Invoke(subscription);
                LoadGroupsList();
                LoadConfigsList(GroupType.SUBSCRIPTION);
            }
        }

        private void OnCancelButtonClick(object sender, RoutedEventArgs e)
        {
            ShowServersPanel();
        }

        private void OnSubscriptionComboBoxSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (comboBoxSubscription.SelectedItem == null) return;
            var selected = (KeyValuePair<Subscription, string>)comboBoxSubscription.SelectedItem;
            groupPath = selected.Key.Directory.FullName;
            LoadConfigsList(GroupType.SUBSCRIPTION);
        }

        private void OnUpdateSubscriptionButtonClick(object sender, RoutedEventArgs e)
        {
            AnalyticsService.SendEvent(new SubUpdateButtonClickedEvent());
            if (comboBoxSubscription.SelectedItem == null) return;

            var selected = (KeyValuePair<Subscription, string>)comboBoxSubscription.SelectedItem;
            textBoxSubscriptionRemarks.Text = selected.Value;
            textBoxSubscriptionLink.Text = selected.Key.Url;

            HandleEditSubscription();
        }

        private void OnEditSubscriptionButtonClick(object sender, RoutedEventArgs e)
        {
            AnalyticsService.SendEvent(new SubEditButtonClickedEvent());
            if (comboBoxSubscription.SelectedItem == null) return;

            subscriptionOperation = SubscriptionOperation.EDIT;
            var selected = (KeyValuePair<Subscription, string>)comboBoxSubscription.SelectedItem;
            textBoxSubscriptionRemarks.Text = selected.Value;
            textBoxSubscriptionLink.Text = selected.Key.Url;

            panelServers.IsVisible = false;
            panelAddSubscriptions.IsVisible = true;
        }

        private void OnDeleteSubscriptionButtonClick(object sender, RoutedEventArgs e)
        {
            AnalyticsService.SendEvent(new SubDeleteButtonClickedEvent());
            if (comboBoxSubscription.SelectedItem == null) return;

            var selected = (KeyValuePair<Subscription, string>)comboBoxSubscription.SelectedItem;
            onDeleteSubscription.Invoke(selected.Key);
            LoadGroupsList();
            LoadConfigsList(GroupType.SUBSCRIPTION);
            onUpdateConfig.Invoke(GetLastConfigPath(GroupType.SUBSCRIPTION));
        }

        private void ShowServersPanel()
        {
            panelAddConfigs.IsVisible = false;
            panelAddSubscriptions.IsVisible = false;
            panelServers.IsVisible = true;
            RefreshAppRulesSummary();
        }

        private void LoadConfigsList(GroupType group)
        {
            if (group == GroupType.GENERAL)
                LoadGeneralConfigsList();
            else
                LoadSubscriptionConfigsList();

            RefreshAppRulesSummary();
        }

        private void LoadGeneralConfigsList()
        {
            List<Config> configs = getAllGeneralConfigs.Invoke();
            listConfigs.Children.Clear();

            textNoConfig.IsVisible = configs == null || configs.Count == 0;

            if (configs == null) return;

            foreach (Config config in configs)
            {
                var item = CreateConfigItem(config, GroupType.GENERAL);
                listConfigs.Children.Add(item);
            }
        }

        public void ReloadGeneralConfigsList()
        {
            LoadGeneralConfigsList();
            RefreshAppRulesSummary();
        }

        private void LoadSubscriptionConfigsList()
        {
            List<Config> configs = getAllSubscriptionConfigs?.Invoke(groupPath);
            List<Subscription> groups = getAllGroups?.Invoke() ?? new List<Subscription>();
            listSubscriptions.Children.Clear();

            panelSubscriptionControl.IsVisible = groups.Count > 0;
            textNoSubscription.IsVisible = (configs == null || configs.Count == 0) && groups.Count == 0;

            if (configs == null) return;

            foreach (Config config in configs)
            {
                var item = CreateConfigItem(config, GroupType.SUBSCRIPTION);
                listSubscriptions.Children.Add(item);
            }
        }

        private Border CreateConfigItem(Config config, GroupType group)
        {
            string currentPath = getCurrentConfigPath?.Invoke();
            bool isSelected = config.Path == currentPath;

            var border = new Border
            {
                Background = isSelected
                    ? Avalonia.Media.Brush.Parse("#3d3d3d")
                    : Avalonia.Media.Brushes.Transparent,
                Padding = new Avalonia.Thickness(10, 6),
                Cursor = new Avalonia.Input.Cursor(StandardCursorType.Hand)
            };

            var outerStack = new StackPanel { Spacing = 2 };

            var topRow = new Grid();
            topRow.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            topRow.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));

            var nameBlock = new TextBlock
            {
                Text = config.Name,
                Foreground = Avalonia.Media.Brushes.White,
                FontSize = 14,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(nameBlock, 0);

            var statusBlock = new TextBlock
            {
                Text = isSelected ? "●" : "",
                FontSize = 11,
                Foreground = isSelected
                    ? Avalonia.Media.Brush.Parse("#43b581")
                    : Avalonia.Media.Brushes.Gray,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                Margin = new Avalonia.Thickness(6, 0)
            };
            Grid.SetColumn(statusBlock, 1);

            topRow.Children.Add(nameBlock);
            topRow.Children.Add(statusBlock);

            var btnRow = new StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal,
                Spacing = 4,
                Margin = new Avalonia.Thickness(0, 2, 0, 0)
            };

            Button MakeBtn(string label, string fg = "#aaa")
            {
                return new Button
                {
                    Content = label,
                    FontSize = 11,
                    Foreground = Avalonia.Media.Brush.Parse(fg),
                    Background = Avalonia.Media.Brush.Parse("#2a2a2a"),
                    BorderBrush = Avalonia.Media.Brush.Parse("#444"),
                    BorderThickness = new Avalonia.Thickness(1),
                    Padding = new Avalonia.Thickness(8, 2),
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                    Cursor = new Avalonia.Input.Cursor(StandardCursorType.Hand)
                };
            }

            var selectBtn = MakeBtn(LocalizationService.GetTerm("Lang.Config.Select"), "#43b581");
            selectBtn.Click += (s, e) =>
            {
                onUpdateConfig.Invoke(config.Path);
                LoadConfigsList(group);
                AnalyticsService.SendEvent(new SelectButtonClickedEvent());
            };
            btnRow.Children.Add(selectBtn);

            var editBtn = MakeBtn(LocalizationService.GetTerm("Lang.Config.Edit"));
            editBtn.Click += (_, _) => EditListedConfig(config);
            btnRow.Children.Add(editBtn);

            bool isVirtualProfile = OpenFluxProfilePaths.IsMarker(config.Path)
                || GoidaProfilePaths.IsMarker(config.Path);
            if (isVirtualProfile)
            {
                outerStack.Children.Add(topRow);
                outerStack.Children.Add(btnRow);
                border.Child = outerStack;
                border.PointerPressed += (s, e) =>
                {
                    if (e.GetCurrentPoint(border).Properties.IsLeftButtonPressed &&
                        e.Source is not Button)
                    {
                        onUpdateConfig.Invoke(config.Path);
                        LoadConfigsList(group);
                        AnalyticsService.SendEvent(new SelectButtonClickedEvent());
                    }
                };
                return border;
            }

            var checkBtn = MakeBtn(LocalizationService.GetTerm("Lang.Config.Check"));
            checkBtn.Click += (s, e) =>
            {
                statusBlock.Text = "...";
                statusBlock.Foreground = Avalonia.Media.Brushes.Gray;
                checkBtn.IsEnabled = false;
                Task.Run(() =>
                {
                    try
                    {
                        Status configStatus = loadConfig.Invoke(config.Path);
                        if (configStatus.Code == Code.ERROR)
                        {
                            Dispatcher.UIThread.InvokeAsync(() =>
                            {
                                checkBtn.IsEnabled = true;
                                statusBlock.Text = "error";
                                statusBlock.Foreground = Avalonia.Media.Brush.Parse("#f04747");
                            });
                            return;
                        }

                        int ping = testConnection.Invoke(configStatus.Content.ToString());
                        Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            checkBtn.IsEnabled = true;
                            if (ping >= 0)
                            {
                                statusBlock.Text = $"{ping}ms";
                                statusBlock.Foreground = ping < 300
                                    ? Avalonia.Media.Brush.Parse("#43b581")
                                    : Avalonia.Media.Brush.Parse("#faa61a");
                            }
                            else
                            {
                                statusBlock.Text = "timeout";
                                statusBlock.Foreground = Avalonia.Media.Brush.Parse("#f04747");
                            }
                        });
                    }
                    catch
                    {
                        Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            checkBtn.IsEnabled = true;
                            statusBlock.Text = "error";
                            statusBlock.Foreground = Avalonia.Media.Brush.Parse("#f04747");
                        });
                    }
                });
                AnalyticsService.SendEvent(new CheckButtonClickedEvent());
            };
            btnRow.Children.Add(checkBtn);

            var shareBtn = MakeBtn(LocalizationService.GetTerm("Lang.Config.Share"));
            shareBtn.Click += (s, e) =>
            {
                try
                {
                    var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
                    clipboard?.SetTextAsync(config.Path);
                    shareBtn.Content = "✓";
                    Task.Delay(1500).ContinueWith(_ =>
                        Dispatcher.UIThread.InvokeAsync(() =>
                            shareBtn.Content = LocalizationService.GetTerm("Lang.Config.Share")));
                }
                catch { }
                AnalyticsService.SendEvent(new ShareButtonClickedEvent());
            };
            btnRow.Children.Add(shareBtn);

            var logBtn = MakeBtn(LocalizationService.GetTerm("Lang.Config.Log"));
            logBtn.Click += (s, e) =>
            {
                try
                {
                    string logPath = getLogPath?.Invoke();
                    if (!string.IsNullOrEmpty(logPath) && File.Exists(logPath))
                        Process.Start("open", logPath);
                }
                catch { }
                AnalyticsService.SendEvent(new LogButtonClickedEvent());
            };
            btnRow.Children.Add(logBtn);

            var deleteBtn = MakeBtn(LocalizationService.GetTerm("Lang.Config.Delete"), "#f04747");
            deleteBtn.Click += (s, e) =>
            {
                DeleteConfig(config, group);
                AnalyticsService.SendEvent(new DeleteButtonClickedEvent());
            };
            btnRow.Children.Add(deleteBtn);

            outerStack.Children.Add(topRow);
            outerStack.Children.Add(btnRow);

            border.PointerPressed += (s, e) =>
            {
                if (e.GetCurrentPoint(border).Properties.IsLeftButtonPressed &&
                    e.Source is not Button)
                {
                    onUpdateConfig.Invoke(config.Path);
                    LoadConfigsList(group);
                    AnalyticsService.SendEvent(new SelectButtonClickedEvent());
                }
            };

            border.Child = outerStack;

            return border;
        }

        private void DeleteConfig(Config config, GroupType group)
        {
            // The Avalonia head used to refresh the list without removing the file, so the
            // entry came straight back. WPF deletes from its Config component; do it here.
            if (!string.IsNullOrWhiteSpace(config.Path))
            {
                try
                {
                    if (File.Exists(config.Path))
                        File.Delete(config.Path);
                }
                catch (Exception ex)
                {
                    InvisibleGorillaXRay.Core.DiagnosticLog.WriteException("MacServerWindow.DeleteConfig", ex);
                }
            }

            onDeleteConfig.Invoke(group, config.Path);
            groupPath = config.Path;
            if (group == GroupType.SUBSCRIPTION)
            {
                List<Config> remaining = getAllSubscriptionConfigs.Invoke(groupPath);
                if (remaining == null || remaining.Count == 0)
                    LoadGroupsList();
            }
            LoadConfigsList(group);
            if (getCurrentConfigPath.Invoke() == config.Path)
                onUpdateConfig.Invoke(GetLastConfigPath(group));
        }

        private void LoadGroupsList()
        {
            var groups = getAllGroups?.Invoke() ?? new List<Subscription>();
            var dict = new Dictionary<Subscription, string>();
            foreach (var group in groups)
                dict.Add(group, group.Directory.Name);

            comboBoxSubscription.ItemsSource = dict.ToList();
            comboBoxSubscription.DisplayMemberBinding = new Avalonia.Data.Binding("Value");
            comboBoxSubscription.SelectedValueBinding = new Avalonia.Data.Binding("Key");

            if (dict.Count > 0)
            {
                var current = dict.FirstOrDefault(g =>
                    g.Key.Directory.FullName == FileUtility.GetDirectory(groupPath));
                if (current.Key == null)
                    comboBoxSubscription.SelectedIndex = dict.Count - 1;
                else
                    comboBoxSubscription.SelectedItem = current;
            }
        }

        private string GetLastConfigPath(GroupType group)
        {
            if (group == GroupType.GENERAL)
            {
                var configs = getAllGeneralConfigs?.Invoke();
                if (configs != null && configs.Count > 0) return configs.Last().Path;
                var subConfigs = getAllSubscriptionConfigs?.Invoke(groupPath);
                if (subConfigs != null && subConfigs.Count > 0) return subConfigs.Last().Path;
            }
            else
            {
                var configs = getAllSubscriptionConfigs?.Invoke(groupPath);
                if (configs != null && configs.Count > 0) return configs.Last().Path;
                var genConfigs = getAllGeneralConfigs?.Invoke();
                if (genConfigs != null && genConfigs.Count > 0) return genConfigs.Last().Path;
            }
            return null;
        }

        private void SetActiveFileImportingGroup(bool isActive)
        {
            textBoxConfigLink.Text = "";
            buttonConfigFile.IsEnabled = isActive;
        }

        private void SetActiveLinkImportingGroup(bool isActive)
        {
            configPath = null;
            textBlockFileName.Text = "No file chosen";
            textBoxConfigLink.IsEnabled = isActive;
        }

        private void HideAllPanels()
        {
            panelConfig.IsVisible = false;
            panelSubscription.IsVisible = false;
            panelConfigFabButtons.IsVisible = false;
            panelSubscriptionFabButton.IsVisible = false;
        }

        private void EnableAllTabs()
        {
            buttonConfigTab.IsEnabled = true;
            buttonSubscriptionTab.IsEnabled = true;
        }

        private async void OnManageAppRulesClick(object? sender, RoutedEventArgs e)
        {
            AppRulesWindow appRulesWindow = openAppRulesWindow.Invoke();
            await appRulesWindow.ShowDialog(this);
            RefreshAppRulesSummary();
        }

        private void OnOpenGoidaProfileClick(object? sender, RoutedEventArgs e)
        {
            openGoidaProfileWindow?.Invoke();
        }

        private void RefreshAppRulesSummary()
        {
            UserSettings settings = getUserSettings.Invoke();
            AppRulesMode mode = settings.GetEffectiveAppRulesMode();
            AppRuleTemplate template = settings.GetEffectiveAppRuleTemplate();
            int selectedCount = settings.GetEffectiveEnabledAppRules().Count;

            textBlockAppRulesSummary.Text = string.Format(
                Localize("Lang.AppRules.Summary"),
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

        private string Localize(string key) => LocalizationService.GetTerm(key);

        private void EditListedConfig(Config config)
        {
            if (config == null)
                return;

            if (OpenFluxProfilePaths.IsMarker(config.Path))
            {
                ShowOpenFluxEditor();
                return;
            }

            if (GoidaProfilePaths.IsMarker(config.Path))
            {
                openGoidaProfileWindow?.Invoke();
                return;
            }

            if (string.IsNullOrWhiteSpace(config.Path) || !File.Exists(config.Path))
                return;

            try
            {
                editingConfigPath = config.Path;
                profileEditorTitle.Text = config.Name;
                fileEditorBox.Text = File.ReadAllText(config.Path);
                openFluxEditorFields.IsVisible = false;
                fileEditorBox.IsVisible = true;
                fileEditorSaveButton.IsVisible = true;
                panelProfileEditor.IsVisible = true;
            }
            catch
            {
            }
        }

        private void ShowOpenFluxEditor()
        {
            EnsureOpenFluxTransportItems();
            OpenFluxProfile profile = getOpenFluxProfile?.Invoke() ?? new OpenFluxProfile();
            openFluxUrlBox.Text = OpenFluxUrl.Trim(profile.DocUrl);
            openFluxKeyBox.Text = OpenFluxUrl.DeriveKey(openFluxUrlBox.Text);
            openFluxTransportBox.SelectedIndex = profile.Transport switch
            {
                OpenFluxTransportMode.Vyandex => 1,
                OpenFluxTransportMode.Yandex => 2,
                _ => 0
            };
            openFluxStatusText.Text = "";
            profileEditorTitle.Text = Localize("Lang.OpenFlux.ServerListName");
            openFluxEditorFields.IsVisible = true;
            fileEditorBox.IsVisible = false;
            fileEditorSaveButton.IsVisible = false;
            panelProfileEditor.IsVisible = true;
        }

        private void EnsureOpenFluxTransportItems()
        {
            if (openFluxTransportReady)
                return;

            openFluxTransportBox.Items.Clear();
            openFluxTransportBox.Items.Add(Localize("Lang.OpenFlux.Transport.Auto"));
            openFluxTransportBox.Items.Add(Localize("Lang.OpenFlux.Transport.Vyandex"));
            openFluxTransportBox.Items.Add(Localize("Lang.OpenFlux.Transport.Yandex"));
            openFluxTransportBox.SelectedIndex = 0;
            openFluxTransportReady = true;
        }

        private OpenFluxTransportMode ReadOpenFluxTransport()
        {
            return openFluxTransportBox.SelectedIndex switch
            {
                1 => OpenFluxTransportMode.Vyandex,
                2 => OpenFluxTransportMode.Yandex,
                _ => OpenFluxTransportMode.Auto
            };
        }

        private async void OnOpenFluxEditorApplyClick(object sender, RoutedEventArgs e)
        {
            if (openFluxEditorBusy)
                return;

            openFluxEditorBusy = true;
            try
            {
                string url = OpenFluxUrl.Trim(openFluxUrlBox.Text);
                openFluxUrlBox.Text = url;
                openFluxKeyBox.Text = OpenFluxUrl.DeriveKey(url);
                openFluxStatusText.Text = Localize("Lang.OpenFlux.Status.Connecting");

                OpenFluxUrlCheckResult check = await OpenFluxUrlCheck.InspectAsync(url, CancellationToken.None);
                if (!check.FormatOk || !check.LooksLikeDocument)
                {
                    openFluxStatusText.Text = Localize(MapOpenFluxEditorError(check.Error));
                    return;
                }

                OpenFluxProfile profile = (getOpenFluxProfile?.Invoke() ?? new OpenFluxProfile()).Clone();
                profile.DocUrl = url;
                profile.Transport = ReadOpenFluxTransport();
                profile.EncryptionKey = OpenFluxUrl.DeriveKey(url);
                profile.ConfigPath = OpenFluxProfilePaths.MarkerPath;
                onSaveOpenFlux?.Invoke(profile);

                string ping = string.Format(Localize("Lang.OpenFlux.Status.UrlOk"), check.LatencyMs);
                if (onApplyOpenFluxUrl == null)
                {
                    openFluxStatusText.Text = ping;
                    return;
                }

                Status result = await Task.Run(() => onApplyOpenFluxUrl(url));
                if (result.Code != Code.SUCCESS)
                {
                    openFluxStatusText.Text = ping + " · " + Localize(MapOpenFluxEditorError(result.Content?.ToString()));
                    return;
                }

                string register = result.Content?.ToString() == "register-fail"
                    ? Localize("Lang.OpenFlux.Status.RegisterFail")
                    : Localize("Lang.OpenFlux.Status.Registered");
                openFluxStatusText.Text = ping + " · " + register;
            }
            finally
            {
                openFluxEditorBusy = false;
            }
        }

        private void OnSaveFileEditorClick(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(editingConfigPath))
                return;

            try
            {
                File.WriteAllText(editingConfigPath, fileEditorBox.Text ?? "");
                editingConfigPath = null;
                panelProfileEditor.IsVisible = false;
                LoadConfigsList(GroupType.GENERAL);
                LoadConfigsList(GroupType.SUBSCRIPTION);
            }
            catch
            {
            }
        }

        private void OnCloseProfileEditorClick(object sender, RoutedEventArgs e)
        {
            panelProfileEditor.IsVisible = false;
            editingConfigPath = null;
        }

        private static string MapOpenFluxEditorError(string detail)
        {
            return detail switch
            {
                "empty" or "scheme" or "host" => "Lang.OpenFlux.Error.BadUrl",
                "key-short" => "Lang.OpenFlux.Error.KeyShort",
                "document" => "Lang.OpenFlux.Error.Document",
                "captcha" => "Lang.OpenFlux.Error.Captcha",
                "transport" => "Lang.OpenFlux.Error.Transport",
                "listen" => "Lang.OpenFlux.Error.Listen",
                "login" => "Lang.OpenFlux.Error.Login",
                "timeout" => "Lang.OpenFlux.Error.Timeout",
                "http" => "Lang.OpenFlux.Error.Http",
                "register-fail" => "Lang.OpenFlux.Status.RegisterFail",
                "peer" => "Lang.OpenFlux.Status.PeerMissing",
                _ => "Lang.OpenFlux.Error.Generic"
            };
        }
    }
}
