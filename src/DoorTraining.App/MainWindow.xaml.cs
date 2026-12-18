using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Navigation;
using System.Windows.Threading;
using DoorTraining.App.Models;
using DoorTraining.App.Services;
using Microsoft.Win32;
using WinForms = System.Windows.Forms;

namespace DoorTraining.App;

public partial class MainWindow : Window
{
    private static readonly string[] MenuKeyChoices = { "m", "f6", "f8", "k", "l", "n", "p", "ins", "home" };
    private static readonly string[] RestartKeyChoices = { "v", "f5", "r", "t", "g", "h", "x", "z", "backspace" };

    private readonly AppSettingsService _settingsService;
    private readonly BridgeClient _bridge;
    private readonly DeadworksServerService _serverService;
    private readonly GlobalHotkeyService _hotkeyService;
    private readonly SessionHistoryService _historyService;
    private readonly TrayIconService _tray;

    private readonly DispatcherTimer _pollTimer;
    private readonly List<string> _launcherLogs = new();
    private readonly List<string> _serverLogs = new();
    private readonly ObservableCollection<SessionRecord> _historyRows = new();
    private readonly ObservableCollection<SpotDto> _filteredSpots = new();
    private List<SpotDto> _allSpots = new();

    private string _activePage = "home";
    private string _spotFilter = "all";
    private bool _serverOnline;
    private bool _isLaunching;
    private bool _isExiting;
    private bool _suppressLangComboEvent;
    private TrainingStateDto? _latestTraining;

    public MainWindow()
    {
        InitializeComponent();
        Icon = TrayIconService.CreateWindowIconSource();

        _settingsService = new AppSettingsService();
        _bridge = new BridgeClient("http://127.0.0.1:27099/");
        _serverService = new DeadworksServerService();
        _serverService.OnLog += AppendLauncherLog;

        _hotkeyService = new GlobalHotkeyService(_bridge, _settingsService.Current.MenuKey, _settingsService.Current.RestartKey);
        _hotkeyService.OnHotkeyTriggered += action => AppendLauncherLog($"{DateTime.Now:HH:mm:ss} [Hotkey] Triggered {action}");
        _hotkeyService.Start();

        _historyService = new SessionHistoryService(_settingsService.DataDirectory);

        _tray = new TrayIconService();
        _tray.OnOpenRequested += () => Dispatcher.Invoke(RestoreFromTray);
        _tray.OnLaunchRequested += () => Dispatcher.Invoke(() => _ = LaunchTrainingFlowAsync());
        _tray.OnRestoreVanillaRequested += () => Dispatcher.Invoke(RunStopAndRestoreVanilla);
        _tray.OnExitRequested += () => Dispatcher.Invoke(FullExit);

        HistoryGrid.ItemsSource = _historyRows;
        SpotsListControl.ItemsSource = _filteredSpots;

        PopulateSettingsControls();
        RefreshLanguageHighlights();
        SwitchPage("home");
        RefreshEnvironmentUi();
        RefreshHistoryUi();
        LoadSpotsOffline();
        UpdateBindLabels();

        AppLocalizationService.Instance.PropertyChanged += (_, _) =>
        {
            Dispatcher.Invoke(() =>
            {
                RefreshLanguageHighlights();
                RefreshEnvironmentUi();
                UpdateBindLabels();
                ApplySpotFilter();
                _tray.RefreshLabels();
                UpdateServerBadge(_serverOnline, _isLaunching);
            });
        };

        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        _pollTimer.Tick += async (_, _) => await PollServerTickAsync();
        _pollTimer.Start();

        AppendLauncherLog($"{DateTime.Now:HH:mm:ss} [App] DoorTraining Desktop started. Deadlock: {_settingsService.Current.DeadlockDir}");
        _ = PollServerTickAsync();
    }

    // ==================== NAVIGATION & CHROME ====================

    private void SwitchPage(string page)
    {
        _activePage = page;
        PageHome.Visibility = page == "home" ? Visibility.Visible : Visibility.Collapsed;
        PageStats.Visibility = page == "stats" ? Visibility.Visible : Visibility.Collapsed;
        PageSpots.Visibility = page == "spots" ? Visibility.Visible : Visibility.Collapsed;
        PageConsole.Visibility = page == "console" ? Visibility.Visible : Visibility.Collapsed;
        PageSettings.Visibility = page == "settings" ? Visibility.Visible : Visibility.Collapsed;

        HighlightNav(NavHome, page == "home");
        HighlightNav(NavStats, page == "stats");
        HighlightNav(NavSpots, page == "spots");
        HighlightNav(NavConsole, page == "console");
        HighlightNav(NavSettings, page == "settings");

        if (page == "spots") _ = RefreshSpotsAsync();
        if (page == "stats") RefreshHistoryUi();
        if (page == "console") RenderConsoleLogs();
    }

    private static void HighlightNav(Button btn, bool active)
    {
        btn.Background = active ? new SolidColorBrush(Color.FromRgb(0x1D, 0x26, 0x35)) : Brushes.Transparent;
        btn.BorderBrush = active ? new SolidColorBrush(Color.FromRgb(0xF0, 0xB8, 0x49)) : Brushes.Transparent;
        btn.Foreground = active ? new SolidColorBrush(Color.FromRgb(0xEE, 0xF3, 0xF8)) : new SolidColorBrush(Color.FromRgb(0x9E, 0xB0, 0xC4));
    }

    private void Nav_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string page }) SwitchPage(page);
    }

    private void BtnMinimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void BtnMaximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void Watermark_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch { }
        e.Handled = true;
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!_isExiting && _settingsService.Current.MinimizeToTrayOnClose)
        {
            e.Cancel = true;
            Hide();
            _tray.ShowBalloon("DoorTraining", AppLocalizationService.Instance["status.hotkeys_on"]);
            return;
        }

        _pollTimer.Stop();
        _historyService.FlushPending();
        _hotkeyService.Dispose();
        _bridge.Dispose();

        if (_settingsService.Current.AutoRestoreVanillaOnExit)
        {
            _serverService.StopAndRestoreVanilla(_settingsService.Current.DeadlockDir);
        }

        _tray.Dispose();
        Application.Current.Shutdown();
    }

    private void RestoreFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void FullExit()
    {
        _isExiting = true;
        Close();
    }

    // ==================== LANGUAGE SWITCHING ====================

    private void BtnLangEn_Click(object sender, RoutedEventArgs e) => _ = SetLanguageAsync("en");
    private void BtnLangRu_Click(object sender, RoutedEventArgs e) => _ = SetLanguageAsync("ru");

    private void CmbLanguage_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressLangComboEvent) return;
        if (CmbLanguage.SelectedItem is ComboBoxItem { Tag: string code })
        {
            _ = SetLanguageAsync(code);
        }
    }

    private async Task SetLanguageAsync(string code)
    {
        if (!AppLocalizationService.Instance.SetLanguage(code)) return;

        _settingsService.Current.Language = code;
        _settingsService.Save();

        if (_serverOnline)
        {
            await _bridge.SetLanguageAsync(code);
        }
        SetFooterStatus($"Language -> {code.ToUpperInvariant()}");
    }

    private void RefreshLanguageHighlights()
    {
        string lang = AppLocalizationService.Instance.CurrentLanguage;
        BtnLangEn.Style = (Style)FindResource(lang == "en" ? "PrimaryGoldButton" : "GhostButton");
        BtnLangRu.Style = (Style)FindResource(lang == "ru" ? "PrimaryGoldButton" : "GhostButton");

        _suppressLangComboEvent = true;
        foreach (var item in CmbLanguage.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(item.Tag as string, lang, StringComparison.OrdinalIgnoreCase))
            {
                CmbLanguage.SelectedItem = item;
                break;
            }
        }
        _suppressLangComboEvent = false;
    }

    // ==================== POLLING & LIVE STATE ====================

    private async Task PollServerTickAsync()
    {
        var state = await _bridge.GetStateAsync();
        bool wasOnline = _serverOnline;
        _serverOnline = state is { Ok: true };

        if (!_isLaunching)
        {
            UpdateServerBadge(_serverOnline, starting: false);
        }

        BtnRemoteMenu.IsEnabled = _serverOnline;
        BtnRemoteRestart.IsEnabled = _serverOnline;
        BtnRemoteStop.IsEnabled = _serverOnline;

        if (_serverOnline && state != null)
        {
            // Sync hotkey listener if player changed binds inside the in-game HUD
            if (state.Binds != null)
            {
                bool bindsChanged = !string.Equals(_hotkeyService.MenuKey, state.Binds.MenuKey, StringComparison.OrdinalIgnoreCase)
                                 || !string.Equals(_hotkeyService.RestartKey, state.Binds.RestartKey, StringComparison.OrdinalIgnoreCase);
                if (bindsChanged)
                {
                    _hotkeyService.UpdateKeys(state.Binds.MenuKey, state.Binds.RestartKey);
                    _settingsService.Current.MenuKey = state.Binds.MenuKey;
                    _settingsService.Current.RestartKey = state.Binds.RestartKey;
                    _settingsService.Save();
                    UpdateBindLabels();
                }
            }

            // Sync language if changed inside the in-game HUD
            if (!string.IsNullOrWhiteSpace(state.Localization?.Language) &&
                !string.Equals(state.Localization.Language, AppLocalizationService.Instance.CurrentLanguage, StringComparison.OrdinalIgnoreCase))
            {
                AppLocalizationService.Instance.SetLanguage(state.Localization.Language);
                _settingsService.Current.Language = state.Localization.Language;
                _settingsService.Save();
            }

            _latestTraining = state.Training;
            if (_historyService.ObserveLiveState(state.Training))
            {
                RefreshHistoryUi();
            }

            UpdateLiveStatsUi(state);

            if (!wasOnline)
            {
                _ = RefreshSpotsAsync();
            }

            if (_activePage == "console")
            {
                var logsResp = await _bridge.GetLogsAsync();
                if (logsResp is { Ok: true, Logs: not null })
                {
                    _serverLogs.Clear();
                    _serverLogs.AddRange(logsResp.Logs);
                    RenderConsoleLogs();
                }
            }
        }
        else
        {
            if (wasOnline && _historyService.ObserveLiveState(null))
            {
                RefreshHistoryUi();
            }
            _latestTraining = null;
            UpdateLiveStatsUi(null);
        }

        RefreshEnvironmentUi();
    }

    private void UpdateServerBadge(bool online, bool starting)
    {
        var loc = AppLocalizationService.Instance;
        if (starting)
        {
            ServerStatusPill.Background = new SolidColorBrush(Color.FromRgb(0x33, 0x28, 0x10));
            ServerStatusPill.BorderBrush = new SolidColorBrush(Color.FromRgb(0xF0, 0xB8, 0x49));
            ServerStatusDot.Fill = new SolidColorBrush(Color.FromRgb(0xF0, 0xB8, 0x49));
            ServerStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xEC, 0xC2));
            ServerStatusText.Text = loc["status.starting"];
        }
        else if (online)
        {
            ServerStatusPill.Background = new SolidColorBrush(Color.FromRgb(0x10, 0x33, 0x28));
            ServerStatusPill.BorderBrush = new SolidColorBrush(Color.FromRgb(0x00, 0xE5, 0xA0));
            ServerStatusDot.Fill = new SolidColorBrush(Color.FromRgb(0x00, 0xE5, 0xA0));
            ServerStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0xD2, 0xFF, 0xF0));
            ServerStatusText.Text = loc["status.online"];
        }
        else
        {
            ServerStatusPill.Background = new SolidColorBrush(Color.FromRgb(0x26, 0x15, 0x1B));
            ServerStatusPill.BorderBrush = new SolidColorBrush(Color.FromRgb(0x6E, 0x2B, 0x37));
            ServerStatusDot.Fill = new SolidColorBrush(Color.FromRgb(0xE8, 0x4A, 0x5F));
            ServerStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0xF6, 0xC8, 0xCF));
            ServerStatusText.Text = loc["status.offline"];
        }
    }

    private void UpdateLiveStatsUi(StateResponse? state)
    {
        var loc = AppLocalizationService.Instance;
        var tr = state?.Training;

        if (tr == null)
        {
            LiveSpotText.Text = loc["home.live_none"];
            LiveModeText.Text = "-";
            LivePlayersText.Text = "0";
            HomeKpiScore.Text = "0/0";
            HomeKpiStreak.Text = "0";
            HomeKpiRank.Text = "-";

            StatCurSuccess.Text = "0/0";
            StatCurRate.Text = "0%";
            StatCurStreak.Text = "0 (0)";
            StatCurAvg.Text = "-";
            StatCurRank.Text = "-";
            return;
        }

        int humans = state?.Players?.Count(p => !p.IsBot) ?? 0;
        float rate = tr.Attempts > 0 ? (tr.Successes * 100f / tr.Attempts) : 0f;

        LiveSpotText.Text = string.IsNullOrWhiteSpace(tr.Spot) ? loc["home.live_none"] : tr.Spot;
        LiveModeText.Text = string.IsNullOrWhiteSpace(tr.Mode) ? "Static" : tr.Mode;
        LivePlayersText.Text = humans.ToString(CultureInfo.InvariantCulture);

        HomeKpiScore.Text = $"{tr.Successes}/{tr.Attempts}";
        HomeKpiStreak.Text = tr.Streak.ToString(CultureInfo.InvariantCulture);
        HomeKpiRank.Text = string.IsNullOrWhiteSpace(tr.Rank) ? "-" : tr.Rank;

        StatCurSuccess.Text = $"{tr.Successes}/{tr.Attempts}";
        StatCurRate.Text = $"{rate:F0}%";
        StatCurStreak.Text = $"{tr.Streak} ({tr.BestStreak})";
        StatCurAvg.Text = tr.AvgTime > 0 ? $"{tr.AvgTime:F2}s" : "-";
        StatCurRank.Text = string.IsNullOrWhiteSpace(tr.Rank) ? "-" : tr.Rank;
    }

    private void RefreshEnvironmentUi()
    {
        var loc = AppLocalizationService.Instance;
        var env = PayloadDeployService.InspectEnvironment(_settingsService.Current.DeadlockDir);

        SetBadge(EnvDeadlockBadge, env.DeadlockFound, loc["home.env_ok"], loc["home.env_missing"]);
        SetBadge(EnvDotNetBadge, env.DotNet10Installed, loc["home.env_ok"], loc["home.env_missing"]);
        SetBadge(EnvDeadworksBadge, env.DeadworksInstalled, loc["home.env_ok"], loc["home.env_missing"]);
        SetBadge(EnvPluginBadge, env.PluginInstalled && env.LocalesInstalled, loc["home.env_ok"], loc["home.env_missing"]);
        SetBadge(EnvBootstrapBadge, env.UiBootstrapInstalled, loc["home.env_ok"], loc["home.env_missing"]);
        SetBadge(EnvHudBadge, env.HudPatched, loc["home.env_patched"], loc["home.env_vanilla"], neutralWhenFalse: true);

        FooterDeadlockPath.Text = string.IsNullOrWhiteSpace(_settingsService.Current.DeadlockDir)
            ? "Deadlock: -"
            : _settingsService.Current.DeadlockDir;
    }

    private static void SetBadge(TextBlock tb, bool ok, string okText, string failText, bool neutralWhenFalse = false)
    {
        tb.Text = ok ? okText : failText;
        tb.Foreground = ok
            ? new SolidColorBrush(Color.FromRgb(0x00, 0xE5, 0xA0))
            : neutralWhenFalse
                ? new SolidColorBrush(Color.FromRgb(0x9E, 0xB0, 0xC4))
                : new SolidColorBrush(Color.FromRgb(0xE8, 0x4A, 0x5F));
    }

    private void UpdateBindLabels()
    {
        var loc = AppLocalizationService.Instance;
        string m = _hotkeyService.MenuKey.ToUpperInvariant();
        string r = _hotkeyService.RestartKey.ToUpperInvariant();
        SidebarBindsText.Text = $"[{m}] Menu  •  [{r}] Restart";
        HomeQuickBindsText.Text = loc.Get("home.quick_binds", ("menuKey", m), ("restartKey", r));
    }

    // ==================== LAUNCHER ACTIONS ====================

    private async void BtnLaunchTraining_Click(object sender, RoutedEventArgs e) => await LaunchTrainingFlowAsync();

    private async Task LaunchTrainingFlowAsync()
    {
        if (_isLaunching) return;
        _isLaunching = true;
        BtnLaunchTraining.IsEnabled = false;
        UpdateServerBadge(online: false, starting: true);
        SetFooterStatus(AppLocalizationService.Instance["status.starting"]);

        try
        {
            var (ok, msg) = await _serverService.LaunchFullTrainingAsync(_settingsService.Current, _bridge);
            if (ok)
            {
                SetFooterStatus(AppLocalizationService.Instance.Get("msg.server_started", ("port", _settingsService.Current.Port)));
            }
            else
            {
                SetFooterStatus(msg);
                MessageBox.Show(msg, AppLocalizationService.Instance["msg.error_title"], MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        catch (Exception ex)
        {
            SetFooterStatus(ex.Message);
            MessageBox.Show(ex.Message, AppLocalizationService.Instance["msg.error_title"], MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isLaunching = false;
            BtnLaunchTraining.IsEnabled = true;
            await PollServerTickAsync();
        }
    }

    private void BtnConnectDeadlock_Click(object sender, RoutedEventArgs e)
    {
        _serverService.ConnectDeadlock(_settingsService.Current.Port);
        SetFooterStatus($"steam://connect/127.0.0.1:{_settingsService.Current.Port}");
    }

    private void BtnStopVanilla_Click(object sender, RoutedEventArgs e) => RunStopAndRestoreVanilla();

    private void RunStopAndRestoreVanilla()
    {
        _historyService.FlushPending();
        var (ok, msg) = _serverService.StopAndRestoreVanilla(_settingsService.Current.DeadlockDir);
        RefreshEnvironmentUi();
        RefreshHistoryUi();
        SetFooterStatus(ok ? AppLocalizationService.Instance["msg.server_stopped"] : msg);
        if (!ok)
        {
            MessageBox.Show(msg, AppLocalizationService.Instance["msg.error_title"], MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BtnDeployFiles_Click(object sender, RoutedEventArgs e)
    {
        var (ok, logs) = PayloadDeployService.DeployAll(_settingsService.Current.DeadlockDir);
        foreach (var l in logs) AppendLauncherLog($"{DateTime.Now:HH:mm:ss} [Deploy] {l}");
        RefreshEnvironmentUi();
        if (ok)
        {
            SetFooterStatus(AppLocalizationService.Instance["msg.deploy_ok"]);
            LoadSpotsOffline();
        }
        else
        {
            MessageBox.Show(string.Join("\n", logs), AppLocalizationService.Instance["msg.error_title"], MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BtnEnableHud_Click(object sender, RoutedEventArgs e)
    {
        var (ok, msg) = GameInfoService.EnableHud(_settingsService.Current.DeadlockDir);
        AppendLauncherLog($"{DateTime.Now:HH:mm:ss} [HUD] {msg}");
        RefreshEnvironmentUi();
        SetFooterStatus(ok ? AppLocalizationService.Instance["msg.hud_enabled"] : msg);
        if (!ok) MessageBox.Show(msg, AppLocalizationService.Instance["msg.error_title"], MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void BtnRestoreHud_Click(object sender, RoutedEventArgs e)
    {
        var (ok, msg) = GameInfoService.RestoreVanilla(_settingsService.Current.DeadlockDir);
        AppendLauncherLog($"{DateTime.Now:HH:mm:ss} [HUD] {msg}");
        RefreshEnvironmentUi();
        SetFooterStatus(ok ? AppLocalizationService.Instance["msg.hud_restored"] : msg);
        if (!ok) MessageBox.Show(msg, AppLocalizationService.Instance["msg.error_title"], MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private async void BtnRemoteMenu_Click(object sender, RoutedEventArgs e) => await _bridge.ToggleMenuAsync();
    private async void BtnRemoteRestart_Click(object sender, RoutedEventArgs e) => await _bridge.RestartRoundAsync();
    private async void BtnRemoteStop_Click(object sender, RoutedEventArgs e) => await _bridge.StopTrainingAsync();

    // ==================== STATS & HISTORY ====================

    private void RefreshHistoryUi()
    {
        _historyRows.Clear();
        foreach (var rec in _historyService.Records) _historyRows.Add(rec);

        var (sessions, attempts, _, rate, bestStreak) = _historyService.GetLifetimeTotals();
        StatLifeSessions.Text = sessions.ToString(CultureInfo.InvariantCulture);
        StatLifeAttempts.Text = attempts.ToString(CultureInfo.InvariantCulture);
        StatLifeRate.Text = $"{rate:F0}%";
        StatLifeStreak.Text = bestStreak.ToString(CultureInfo.InvariantCulture);
    }

    private void BtnSaveSessionNow_Click(object sender, RoutedEventArgs e)
    {
        if (_historyService.SaveCurrentSnapshot(_latestTraining))
        {
            RefreshHistoryUi();
            SetFooterStatus("Session saved to history.");
        }
    }

    private void BtnClearHistory_Click(object sender, RoutedEventArgs e)
    {
        var res = MessageBox.Show(
            AppLocalizationService.Instance["msg.confirm_clear_history"],
            AppLocalizationService.Instance["msg.info_title"],
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (res == MessageBoxResult.Yes)
        {
            _historyService.Clear();
            RefreshHistoryUi();
        }
    }

    // ==================== SPOTS MANAGER ====================

    private void LoadSpotsOffline()
    {
        _allSpots = OfflineSpotStore.LoadAll(_settingsService.Current.DeadlockDir);
        ApplySpotFilter();
    }

    private async Task RefreshSpotsAsync()
    {
        if (_serverOnline)
        {
            var resp = await _bridge.GetSpotsAsync();
            if (resp is { Ok: true, Spots: not null })
            {
                _allSpots = resp.Spots;
                ApplySpotFilter();
                return;
            }
        }
        LoadSpotsOffline();
    }

    private void ApplySpotFilter()
    {
        var query = (TxtSpotSearch?.Text ?? "").Trim();
        var filtered = _allSpots.Where(s =>
        {
            bool matchFilter = _spotFilter switch
            {
                "amber" => s.Team == 2,
                "sapphire" => s.Team == 3,
                "custom" => s.IsCustom,
                _ => true
            };
            if (!matchFilter) return false;
            if (string.IsNullOrEmpty(query)) return true;
            return s.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || s.Description.Contains(query, StringComparison.OrdinalIgnoreCase);
        }).ToList();

        _filteredSpots.Clear();
        foreach (var s in filtered) _filteredSpots.Add(s);

        int customCount = _allSpots.Count(s => s.IsCustom);
        SpotsCountLabel.Text = AppLocalizationService.Instance.Get("spots.count_format",
            ("shown", filtered.Count),
            ("total", _allSpots.Count),
            ("custom", customCount));
    }

    private void SpotFilter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string filter }) return;
        _spotFilter = filter;
        BtnSpotFilterAll.Style = (Style)FindResource(filter == "all" ? "PrimaryGoldButton" : "GhostButton");
        BtnSpotFilterAmber.Style = (Style)FindResource(filter == "amber" ? "PrimaryGoldButton" : "GhostButton");
        BtnSpotFilterSapphire.Style = (Style)FindResource(filter == "sapphire" ? "PrimaryGoldButton" : "GhostButton");
        BtnSpotFilterCustom.Style = (Style)FindResource(filter == "custom" ? "PrimaryGoldButton" : "GhostButton");
        ApplySpotFilter();
    }

    private void TxtSpotSearch_TextChanged(object sender, TextChangedEventArgs e) => ApplySpotFilter();

    private async void BtnRefreshSpots_Click(object sender, RoutedEventArgs e) => await RefreshSpotsAsync();

    private async void BtnPlaySpot_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string spotName }) return;
        if (!_serverOnline)
        {
            SetFooterStatus(AppLocalizationService.Instance["status.offline"]);
            return;
        }
        await _bridge.StartSpotAsync(spotName);
        SetFooterStatus($"Started spot: {spotName}");
    }

    private async void BtnDeleteCustomSpot_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string spotName }) return;

        var res = MessageBox.Show(
            AppLocalizationService.Instance.Get("spots.confirm_delete", ("name", spotName)),
            AppLocalizationService.Instance["msg.info_title"],
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (res != MessageBoxResult.Yes) return;

        bool ok = _serverOnline
            ? await _bridge.DeleteSpotAsync(spotName)
            : OfflineSpotStore.DeleteCustomSpot(_settingsService.Current.DeadlockDir, spotName);

        if (ok)
        {
            AppendLauncherLog($"{DateTime.Now:HH:mm:ss} [Spots] Deleted custom spot '{spotName}'.");
            await RefreshSpotsAsync();
        }
    }

    private void BtnExportSpots_Click(object sender, RoutedEventArgs e)
    {
        int customCount = _allSpots.Count(s => s.IsCustom);
        if (customCount == 0)
        {
            MessageBox.Show(AppLocalizationService.Instance["spots.export_empty"], AppLocalizationService.Instance["msg.info_title"], MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dlg = new SaveFileDialog
        {
            Filter = "JSON files (*.json)|*.json",
            FileName = "doortraining_custom_spots.json"
        };
        if (dlg.ShowDialog() != true) return;

        int exported = OfflineSpotStore.ExportCustomSpots(_allSpots, dlg.FileName);
        SetFooterStatus(AppLocalizationService.Instance.Get("spots.export_done", ("count", exported)));
    }

    private async void BtnImportSpots_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Filter = "JSON files (*.json)|*.json"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            var imported = OfflineSpotStore.ReadSpotsFromFile(dlg.FileName);
            int saved = 0;

            if (_serverOnline)
            {
                foreach (var s in imported)
                {
                    s.Category = "custom";
                    if (await _bridge.SaveSpotAsync(s)) saved++;
                }
            }
            else
            {
                saved = OfflineSpotStore.SaveImportedOffline(_settingsService.Current.DeadlockDir, imported);
            }

            SetFooterStatus(AppLocalizationService.Instance.Get("spots.import_done", ("count", saved)));
            await RefreshSpotsAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, AppLocalizationService.Instance["msg.error_title"], MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // ==================== CONSOLE & LOGS ====================

    private void AppendLauncherLog(string line)
    {
        Dispatcher.Invoke(() =>
        {
            _launcherLogs.Add(line);
            if (_launcherLogs.Count > 250) _launcherLogs.RemoveAt(0);
            if (_activePage == "console") RenderConsoleLogs();
        });
    }

    private void RenderConsoleLogs()
    {
        var sb = new StringBuilder();
        foreach (var l in _launcherLogs) sb.AppendLine(l);
        if (_serverLogs.Count > 0)
        {
            sb.AppendLine("--- Deadworks Plugin Logs ---");
            foreach (var l in _serverLogs) sb.AppendLine(l);
        }
        TxtConsoleOutput.Text = sb.ToString();
        TxtConsoleOutput.ScrollToEnd();
    }

    private void BtnCopyLogs_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(TxtConsoleOutput.Text);
            SetFooterStatus("Logs copied to clipboard.");
        }
        catch { }
    }

    private void BtnClearLogs_Click(object sender, RoutedEventArgs e)
    {
        _launcherLogs.Clear();
        _serverLogs.Clear();
        TxtConsoleOutput.Clear();
    }

    private async void BtnSendCmd_Click(object sender, RoutedEventArgs e) => await SendConsoleCommandAsync();

    private async void TxtConsoleCmd_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await SendConsoleCommandAsync();
        }
    }

    private async Task SendConsoleCommandAsync()
    {
        var cmd = TxtConsoleCmd.Text.Trim();
        if (string.IsNullOrEmpty(cmd)) return;
        TxtConsoleCmd.Clear();

        AppendLauncherLog($"{DateTime.Now:HH:mm:ss} [CMD] > {cmd}");
        if (!_serverOnline)
        {
            AppendLauncherLog($"{DateTime.Now:HH:mm:ss} [CMD] Server is offline.");
            return;
        }

        var resp = await _bridge.SendCommandAsync(cmd);
        if (resp?.Output != null)
        {
            foreach (var line in resp.Output) AppendLauncherLog($"    {line}");
        }
        else if (!string.IsNullOrEmpty(resp?.Error))
        {
            AppendLauncherLog($"    ERROR: {resp.Error}");
        }
    }

    // ==================== SETTINGS ====================

    private void PopulateSettingsControls()
    {
        var s = _settingsService.Current;
        TxtDeadlockDir.Text = s.DeadlockDir;
        TxtPort.Text = s.Port.ToString(CultureInfo.InvariantCulture);
        TxtMap.Text = s.Map;
        ChkMinimizeTray.IsChecked = s.MinimizeToTrayOnClose;
        ChkAutoRestore.IsChecked = s.AutoRestoreVanillaOnExit;

        _suppressLangComboEvent = true;
        CmbLanguage.Items.Clear();
        foreach (var loc in AppLocalizationService.Instance.AvailableLocales)
        {
            var item = new ComboBoxItem { Content = $"{loc.Name} ({loc.Code})", Tag = loc.Code };
            CmbLanguage.Items.Add(item);
            if (loc.Code.Equals(s.Language, StringComparison.OrdinalIgnoreCase))
            {
                CmbLanguage.SelectedItem = item;
            }
        }
        _suppressLangComboEvent = false;

        CmbMenuKey.Items.Clear();
        foreach (var k in MenuKeyChoices)
        {
            CmbMenuKey.Items.Add(k.ToUpperInvariant());
        }
        CmbMenuKey.SelectedItem = s.MenuKey.ToUpperInvariant();
        if (CmbMenuKey.SelectedItem == null) CmbMenuKey.SelectedIndex = 0;

        CmbRestartKey.Items.Clear();
        foreach (var k in RestartKeyChoices)
        {
            CmbRestartKey.Items.Add(k.ToUpperInvariant());
        }
        CmbRestartKey.SelectedItem = s.RestartKey.ToUpperInvariant();
        if (CmbRestartKey.SelectedItem == null) CmbRestartKey.SelectedIndex = 0;
    }

    private void BtnBrowseDeadlock_Click(object sender, RoutedEventArgs e)
    {
        using var dlg = new WinForms.FolderBrowserDialog
        {
            Description = "Select Deadlock installation folder (contains 'game' subfolder)",
            UseDescriptionForTitle = true,
            SelectedPath = TxtDeadlockDir.Text
        };
        if (dlg.ShowDialog() == WinForms.DialogResult.OK)
        {
            TxtDeadlockDir.Text = dlg.SelectedPath;
            _settingsService.Current.DeadlockDir = dlg.SelectedPath;
            _settingsService.Save();
            RefreshEnvironmentUi();
        }
    }

    private void BtnAutoDetect_Click(object sender, RoutedEventArgs e)
    {
        var found = AppSettingsService.AutoDetectDeadlockDir();
        if (!string.IsNullOrEmpty(found))
        {
            TxtDeadlockDir.Text = found;
            _settingsService.Current.DeadlockDir = found;
            _settingsService.Save();
            RefreshEnvironmentUi();
            SetFooterStatus(AppLocalizationService.Instance.Get("msg.autodetect_ok", ("path", found)));
        }
        else
        {
            MessageBox.Show(AppLocalizationService.Instance["msg.autodetect_fail"], AppLocalizationService.Instance["msg.info_title"], MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private async void BtnApplyBindsAndLang_Click(object sender, RoutedEventArgs e)
    {
        string menuKey = (CmbMenuKey.SelectedItem as string ?? "M").ToLowerInvariant();
        string restartKey = (CmbRestartKey.SelectedItem as string ?? "V").ToLowerInvariant();

        _settingsService.Current.MenuKey = menuKey;
        _settingsService.Current.RestartKey = restartKey;
        _settingsService.Save();

        _hotkeyService.UpdateKeys(menuKey, restartKey);
        UpdateBindLabels();

        if (_serverOnline)
        {
            await _bridge.SetBindsAsync(menuKey, restartKey);
            await _bridge.SetLanguageAsync(_settingsService.Current.Language);
        }

        SetFooterStatus(AppLocalizationService.Instance["msg.saved"]);
    }

    private void BtnSaveSettings_Click(object sender, RoutedEventArgs e)
    {
        _settingsService.Current.DeadlockDir = TxtDeadlockDir.Text.Trim();
        if (int.TryParse(TxtPort.Text.Trim(), out var port) && port is >= 1024 and <= 65535)
        {
            _settingsService.Current.Port = port;
        }
        _settingsService.Current.Map = string.IsNullOrWhiteSpace(TxtMap.Text) ? "dl_midtown" : TxtMap.Text.Trim();
        _settingsService.Current.MinimizeToTrayOnClose = ChkMinimizeTray.IsChecked == true;
        _settingsService.Current.AutoRestoreVanillaOnExit = ChkAutoRestore.IsChecked == true;
        _settingsService.Save();

        RefreshEnvironmentUi();
        LoadSpotsOffline();
        SetFooterStatus(AppLocalizationService.Instance["msg.saved"]);
    }

    private void SetFooterStatus(string text)
    {
        FooterStatusText.Text = text;
    }
}
