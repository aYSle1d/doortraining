using System.Globalization;
using DeadworksManaged.Api;
using DeadworksManaged.Api.UI;
using DoorTraining.Models;
using DoorTraining.Services;
using PanoramaUI = DeadworksManaged.Api.UI.UI;

namespace DoorTraining.Ui;

public sealed class InGameMenuState
{
    public IReadOnlyCollection<TrainingSpot> Spots { get; init; } = Array.Empty<TrainingSpot>();
    public string? ActiveSpot { get; init; }
    public TargetMode Mode { get; init; }
    public bool StrictZone { get; init; }
    public bool LaneKit { get; init; }
    public string StatsLine { get; init; } = "";
    public string DraftStatus { get; init; } = "";
    public PlayerBinds Binds { get; init; } = new();
    public string BindCommandString { get; init; } = "";
    public string Language { get; init; } = "en";
    public IReadOnlyList<LocaleMeta> AvailableLocales { get; init; } = Array.Empty<LocaleMeta>();
}

public sealed class InGameMenu
{
    private const string MenuPanelId = "doortraining_menu";
    private const string MiniHudPanelId = "doortraining_minihud";
    private const string ResultPanelId = "doortraining_result";
    private const string AuthorWatermarkUrl = "https://github.com/aYSle1d";
    private const int SpotsPerPage = 6;

    private static readonly string[] MenuKeyChoices = { "m", "f6", "f8", "k", "l", "n", "p", "ins", "home" };
    private static readonly string[] RestartKeyChoices = { "f5", "r", "t", "g", "h", "v", "x", "z", "backspace" };

    private readonly LocalizationService _i18n;
    private readonly UIPanel _panel;
    private readonly UIPanel _miniHud;
    private readonly UIPanel _resultPanel;
    private readonly HashSet<int> _openSlots = new();
    private readonly HashSet<int> _resultOpenSlots = new();

    // Per-viewer UI filter state
    private string _activeTab = "spots"; // "spots" | "settings" | "binds"
    private int _teamFilter;             // 0 = all, 2 = Amber (Hidden King), 3 = Sapphire (Archmother)
    private string _catFilter = "all";   // all | t1_front | t1_behind | walker_front | walker_cross | base | patron_spawn | custom
    private int _page;
    private string? _pendingDeleteSpot;

    public event Action<CCitadelPlayerController, string>? OnStartSpot;
    public event Action<CCitadelPlayerController, string>? OnDeleteSpot;
    public event Action<CCitadelPlayerController>? OnRestart;
    public event Action<CCitadelPlayerController>? OnNextSpot;
    public event Action<CCitadelPlayerController>? OnOpenMenuFromResult;
    public event Action<CCitadelPlayerController>? OnStop;
    public event Action<CCitadelPlayerController>? OnSetup;
    public event Action<CCitadelPlayerController, TargetMode>? OnSetMode;
    public event Action<CCitadelPlayerController, bool>? OnSetStrictZone;
    public event Action<CCitadelPlayerController, bool>? OnSetLaneKit;
    public event Action<CCitadelPlayerController, string>? OnCaptureStep;
    public event Action<CCitadelPlayerController, string>? OnSetMenuKey;
    public event Action<CCitadelPlayerController, string>? OnSetRestartKey;
    public event Action<CCitadelPlayerController, string>? OnSetLanguage;
    public event Action<CCitadelPlayerController>? OnRedrawRequested;

    public InGameMenu(LocalizationService i18n)
    {
        _i18n = i18n;
        _panel = PanoramaUI.Panel(MenuPanelId);
        _miniHud = PanoramaUI.Panel(MiniHudPanelId);
        _resultPanel = PanoramaUI.Panel(ResultPanelId);
        RegisterHandlers();
    }

    private void RegisterHandlers()
    {
        _panel.On("close", e => Close(e.Caller));
        _panel.On("tab", e =>
        {
            _pendingDeleteSpot = null;
            if (e.Args.Length > 0) _activeTab = e.Args[0];
            OnRedrawRequested?.Invoke(e.Caller);
        });
        _panel.On("team", e =>
        {
            _pendingDeleteSpot = null;
            if (e.Args.Length > 0 && int.TryParse(e.Args[0], out var t))
            {
                _teamFilter = t;
                _page = 0;
            }
            OnRedrawRequested?.Invoke(e.Caller);
        });
        _panel.On("cat", e =>
        {
            _pendingDeleteSpot = null;
            if (e.Args.Length > 0)
            {
                _catFilter = e.Args[0];
                _page = 0;
            }
            OnRedrawRequested?.Invoke(e.Caller);
        });
        _panel.On("page", e =>
        {
            _pendingDeleteSpot = null;
            if (e.Args.Length > 0 && int.TryParse(e.Args[0], out var delta))
            {
                _page = Math.Max(0, _page + delta);
            }
            OnRedrawRequested?.Invoke(e.Caller);
        });

        _panel.On("start", e =>
        {
            _pendingDeleteSpot = null;
            var spot = e.Args.Length > 0 ? e.Args[0] : "";
            OnStartSpot?.Invoke(e.Caller, spot);
        });
        _panel.On("delete_spot", e =>
        {
            if (e.Args.Length == 0 || string.IsNullOrWhiteSpace(e.Args[0])) return;
            var spotName = e.Args[0];
            if (string.Equals(_pendingDeleteSpot, spotName, StringComparison.OrdinalIgnoreCase))
            {
                _pendingDeleteSpot = null;
                OnDeleteSpot?.Invoke(e.Caller, spotName);
            }
            else
            {
                _pendingDeleteSpot = spotName;
                OnRedrawRequested?.Invoke(e.Caller);
            }
        });
        _panel.On("restart", e => { _pendingDeleteSpot = null; OnRestart?.Invoke(e.Caller); });
        _panel.On("stop", e => { _pendingDeleteSpot = null; OnStop?.Invoke(e.Caller); });
        _panel.On("setup", e => { _pendingDeleteSpot = null; OnSetup?.Invoke(e.Caller); });
        _panel.On("mode", e =>
        {
            _pendingDeleteSpot = null;
            if (e.Args.Length > 0 && Enum.TryParse<TargetMode>(e.Args[0], true, out var m))
                OnSetMode?.Invoke(e.Caller, m);
        });
        _panel.On("zone", e =>
        {
            _pendingDeleteSpot = null;
            if (e.Args.Length > 0)
                OnSetStrictZone?.Invoke(e.Caller, e.Args[0].Equals("strict", StringComparison.OrdinalIgnoreCase));
        });
        _panel.On("kit", e =>
        {
            _pendingDeleteSpot = null;
            if (e.Args.Length > 0)
                OnSetLaneKit?.Invoke(e.Caller, e.Args[0].Equals("lane", StringComparison.OrdinalIgnoreCase));
        });
        _panel.On("capture", e =>
        {
            _pendingDeleteSpot = null;
            if (e.Args.Length > 0)
                OnCaptureStep?.Invoke(e.Caller, e.Args[0]);
        });
        _panel.On("bind_menu", e =>
        {
            _pendingDeleteSpot = null;
            if (e.Args.Length > 0)
                OnSetMenuKey?.Invoke(e.Caller, e.Args[0]);
        });
        _panel.On("bind_restart", e =>
        {
            _pendingDeleteSpot = null;
            if (e.Args.Length > 0)
                OnSetRestartKey?.Invoke(e.Caller, e.Args[0]);
        });
        _panel.On("lang", e =>
        {
            _pendingDeleteSpot = null;
            if (e.Args.Length > 0)
                OnSetLanguage?.Invoke(e.Caller, e.Args[0]);
        });

        _resultPanel.On("repeat", e =>
        {
            CloseResultChoice(e.Caller);
            OnRestart?.Invoke(e.Caller);
        });
        _resultPanel.On("next", e =>
        {
            CloseResultChoice(e.Caller);
            OnNextSpot?.Invoke(e.Caller);
        });
        _resultPanel.On("menu", e =>
        {
            CloseResultChoice(e.Caller);
            OnOpenMenuFromResult?.Invoke(e.Caller);
        });
        _resultPanel.On("close", e =>
        {
            CloseResultChoice(e.Caller);
        });
    }

    public bool IsOpen(int slot) => _openSlots.Contains(slot);

    public bool IsResultOpen(int slot) => _resultOpenSlots.Contains(slot);

    public bool HasBootstrap(int slot) => PanoramaUI.HasClientBootstrap(slot);

    public void ShowMiniHud(CCitadelPlayerController player, PlayerBinds binds, string? activeSpot, string statsLine)
    {
        if (!PanoramaUI.HasClientBootstrap(player.Slot)) return;

        string lang = _i18n.GetPlayerLanguage(player);

        var pill = PanoramaUI.Vertical("dtMiniRoot");
        pill.Styles.Add(("horizontal-align", "right"));
        pill.Styles.Add(("vertical-align", "top"));
        pill.Styles.Add(("margin-top", "18px"));
        pill.Styles.Add(("margin-right", "18px"));
        pill.Styles.Add(("padding", "8px 12px"));
        pill.Styles.Add(("background-color", "#11161edd"));
        pill.Styles.Add(("border", "1px solid #f0b84966"));
        pill.Styles.Add(("border-radius", "8px"));

        var titleText = _i18n.T(lang, "hud.mini_title",
            ("menuKey", binds.MenuKey.ToUpperInvariant()),
            ("restartKey", binds.RestartKey.ToUpperInvariant()));
        var line1 = PanoramaUI.Label("dtMiniTitle", titleText);
        line1.Styles.Add(("color", "#f0b849"));
        line1.Styles.Add(("font-size", "13px"));
        line1.Styles.Add(("font-weight", "bold"));
        pill.Children.Add(line1);

        var line2 = PanoramaUI.Label("dtMiniSub", string.IsNullOrEmpty(activeSpot) ? statsLine : $"{activeSpot}  •  {statsLine}");
        line2.Styles.Add(("color", "#c5d1e0"));
        line2.Styles.Add(("font-size", "12px"));
        line2.Styles.Add(("margin-top", "2px"));
        pill.Children.Add(line2);

        _miniHud.BuildLayout(player.Recipients, pill);
    }

    public void Toggle(CCitadelPlayerController player, InGameMenuState state)
    {
        if (_openSlots.Contains(player.Slot))
        {
            Close(player);
        }
        else
        {
            Open(player, state);
        }
    }

    public void Open(CCitadelPlayerController player, InGameMenuState state)
    {
        int slot = player.Slot;
        var to = player.Recipients;

        if (!PanoramaUI.HasClientBootstrap(slot))
        {
            Chat.PrintToChat(player, _i18n.T(state.Language, "hud.no_bootstrap"));
        }

        var root = BuildTree(state);
        _panel.BuildLayout(to, root);
        _panel.RequestCursor(to);
        _openSlots.Add(slot);
    }

    public void RefreshIfOpen(CCitadelPlayerController player, InGameMenuState state)
    {
        if (!_openSlots.Contains(player.Slot)) return;
        Open(player, state);
    }

    public void Close(CCitadelPlayerController player)
    {
        int slot = player.Slot;
        var to = player.Recipients;
        _pendingDeleteSpot = null;
        _panel.ReleaseCursor(to);
        _panel.Clear(to);
        _panel.DestroyLayout(to);
        _openSlots.Remove(slot);
    }

    public void ShowResultChoice(
        CCitadelPlayerController player,
        string spotName,
        string nextSpotName,
        string grade,
        float elapsed,
        int streak,
        string restartKey)
    {
        if (!PanoramaUI.HasClientBootstrap(player.Slot)) return;

        string lang = _i18n.GetPlayerLanguage(player);
        string elapsedStr = elapsed.ToString("F2", CultureInfo.InvariantCulture);

        var box = PanoramaUI.Vertical("dtResRoot");
        box.Styles.Add(("horizontal-align", "center"));
        box.Styles.Add(("vertical-align", "center"));
        box.Styles.Add(("width", "430px"));
        box.Styles.Add(("padding", "18px"));
        box.Styles.Add(("background-color", "#0f171ef5"));
        box.Styles.Add(("border", "2px solid #00e5a0"));
        box.Styles.Add(("border-radius", "12px"));

        var headerRow = PanoramaUI.Horizontal("dtResHeader");
        headerRow.Styles.Add(("width", "100%"));
        headerRow.Styles.Add(("margin-bottom", "4px"));

        var title = PanoramaUI.Label("dtResTitle", _i18n.T(lang, "result.title",
            ("grade", grade),
            ("elapsed", elapsedStr)));
        title.Styles.Add(("color", "#00e5a0"));
        title.Styles.Add(("font-size", "20px"));
        title.Styles.Add(("font-weight", "bold"));
        title.Styles.Add(("width", "fill-parent-flow(1.0)"));
        title.Styles.Add(("vertical-align", "center"));
        headerRow.Children.Add(title);

        headerRow.Children.Add(MakeButton("btnResClose", "X", "close", "#3a1b21", "#8c3240", "32px"));
        box.Children.Add(headerRow);

        var sub = PanoramaUI.Label("dtResSub", _i18n.T(lang, "result.sub",
            ("spot", spotName),
            ("streak", streak)));
        sub.Styles.Add(("color", "#c5d1e0"));
        sub.Styles.Add(("font-size", "13px"));
        sub.Styles.Add(("horizontal-align", "center"));
        sub.Styles.Add(("margin-bottom", "14px"));
        box.Children.Add(sub);

        var row = PanoramaUI.Horizontal("dtResBtns");
        row.Styles.Add(("width", "100%"));
        row.Styles.Add(("margin-bottom", "8px"));
        row.Children.Add(MakeButton("btnResNext", _i18n.T(lang, "result.btn_next", ("nextSpot", nextSpotName)), "next", "#143a2e", "#00e5a0", "fill-parent-flow(1.0)"));
        row.Children.Add(MakeButton("btnResRepeat", _i18n.T(lang, "result.btn_repeat", ("key", restartKey.ToUpperInvariant())), "repeat", "#382a10", "#f0b849", "fill-parent-flow(1.0)"));
        box.Children.Add(row);

        var menuBtn = MakeButton("btnResMenu", _i18n.T(lang, "result.btn_menu"), "menu", "#1b222d", "#3a4b61", "100%");
        box.Children.Add(menuBtn);

        _resultPanel.BuildLayout(player.Recipients, box);
        _resultPanel.RequestCursor(player.Recipients);
        _resultOpenSlots.Add(player.Slot);
    }

    public void CloseResultChoice(CCitadelPlayerController player)
    {
        var to = player.Recipients;
        _resultPanel.ReleaseCursor(to);
        _resultPanel.Clear(to);
        _resultPanel.DestroyLayout(to);
        _resultOpenSlots.Remove(player.Slot);
    }

    public void ResetState()
    {
        _openSlots.Clear();
        _resultOpenSlots.Clear();
        _pendingDeleteSpot = null;
    }

    private UINode BuildTree(InGameMenuState state)
    {
        string lang = state.Language;

        var root = PanoramaUI.Vertical("dtRoot");
        root.Styles.Add(("horizontal-align", "center"));
        root.Styles.Add(("vertical-align", "center"));
        root.Styles.Add(("width", "580px"));
        root.Styles.Add(("padding", "16px"));
        root.Styles.Add(("background-color", "#11161ef5"));
        root.Styles.Add(("border", "2px solid #f0b84988"));
        root.Styles.Add(("border-radius", "10px"));

        // Header + quick language switcher + Close
        var header = PanoramaUI.Horizontal("dtHeader");
        header.Styles.Add(("width", "100%"));
        header.Styles.Add(("margin-bottom", "6px"));

        var title = PanoramaUI.Label("dtTitle", "DOORTRAINING // DOORMAN 2+3");
        title.Styles.Add(("color", "#f0b849"));
        title.Styles.Add(("font-size", "18px"));
        title.Styles.Add(("font-weight", "bold"));
        title.Styles.Add(("width", "fill-parent-flow(1.0)"));
        title.Styles.Add(("vertical-align", "center"));
        header.Children.Add(title);

        if (state.AvailableLocales.Count > 1 && state.AvailableLocales.Count <= 3)
        {
            foreach (var loc in state.AvailableLocales)
            {
                bool active = loc.Code.Equals(lang, StringComparison.OrdinalIgnoreCase);
                header.Children.Add(MakeButton(
                    $"btnHdrLang_{loc.Code}",
                    loc.ShortName,
                    "lang",
                    active ? "#2a2315" : "#171d27",
                    active ? "#f0b849" : "#2b3647",
                    "36px",
                    loc.Code));
            }
        }
        else if (state.AvailableLocales.Count > 3)
        {
            var curMeta = _i18n.GetMeta(lang);
            var nextCode = _i18n.NextLanguageCode(lang);
            header.Children.Add(MakeButton("btnHdrLangCycle", curMeta.ShortName, "lang", "#2a2315", "#f0b849", "44px", nextCode));
        }

        header.Children.Add(MakeButton("btnClose", "X", "close", "#3a1b21", "#8c3240", "32px"));
        root.Children.Add(header);

        // Stats bar
        var statsLbl = PanoramaUI.Label("dtStats", _i18n.T(lang, "menu.stats_bar",
            ("stats", state.StatsLine),
            ("menuKey", state.Binds.MenuKey.ToUpperInvariant()),
            ("restartKey", state.Binds.RestartKey.ToUpperInvariant())));
        statsLbl.Styles.Add(("color", "#b8c7d9"));
        statsLbl.Styles.Add(("font-size", "13px"));
        statsLbl.Styles.Add(("margin-bottom", "10px"));
        root.Children.Add(statsLbl);

        // Primary quick actions row (always visible)
        var actions = PanoramaUI.Horizontal("dtActions");
        actions.Styles.Add(("width", "100%"));
        actions.Styles.Add(("margin-bottom", "10px"));
        actions.Children.Add(MakeButton("btnRestart", _i18n.T(lang, "menu.btn_restart"), "restart", "#143a2e", "#00e5a0", "fill-parent-flow(1.0)"));
        actions.Children.Add(MakeButton("btnSetup", _i18n.T(lang, "menu.btn_setup"), "setup", "#3a2e12", "#f0b849", "fill-parent-flow(1.0)"));
        actions.Children.Add(MakeButton("btnStop", _i18n.T(lang, "menu.btn_stop"), "stop", "#3a1b21", "#8c3240", "80px"));
        root.Children.Add(actions);

        // Main navigation tabs
        var tabs = PanoramaUI.Horizontal("dtTabs");
        tabs.Styles.Add(("width", "100%"));
        tabs.Styles.Add(("margin-bottom", "10px"));
        tabs.Children.Add(MakeTab("tabSpots", _i18n.T(lang, "menu.tab_spots"), "spots", _activeTab == "spots"));
        tabs.Children.Add(MakeTab("tabSettings", _i18n.T(lang, "menu.tab_settings"), "settings", _activeTab == "settings"));
        tabs.Children.Add(MakeTab("tabBinds", _i18n.T(lang, "menu.tab_binds"), "binds", _activeTab == "binds"));
        root.Children.Add(tabs);

        // Divider
        var div = PanoramaUI.Container("dtDiv");
        div.Styles.Add(("width", "100%"));
        div.Styles.Add(("height", "1px"));
        div.Styles.Add(("background-color", "#2b3748"));
        div.Styles.Add(("margin-bottom", "10px"));
        root.Children.Add(div);

        if (_activeTab == "spots")
        {
            BuildSpotsTab(root, state);
        }
        else if (_activeTab == "settings")
        {
            BuildSettingsTab(root, state);
        }
        else
        {
            BuildBindsTab(root, state);
        }

        // Subtle author watermark (click copies URL to clipboard)
        var wm = PanoramaUI.Button("btnWatermark", AuthorWatermarkUrl);
        wm.CopyOnClick(AuthorWatermarkUrl);
        wm.Styles.Add(("horizontal-align", "right"));
        wm.Styles.Add(("margin-top", "8px"));
        wm.Styles.Add(("padding", "2px 6px"));
        wm.Styles.Add(("background-color", "#00000000"));
        wm.Styles.Add(("border-radius", "4px"));
        wm.HoverStyles.Add(("background-color", "#1a2330"));
        var wmLbl = wm.TextLabel();
        wmLbl.Styles.Add(("color", "#66788e"));
        wmLbl.Styles.Add(("font-size", "11px"));
        root.Children.Add(wm);

        return root;
    }

    private void BuildSpotsTab(UIContainer root, InGameMenuState state)
    {
        string lang = state.Language;

        // Faction filter row
        var teamRow = PanoramaUI.Horizontal("dtTeamRow");
        teamRow.Styles.Add(("width", "100%"));
        teamRow.Styles.Add(("margin-bottom", "6px"));
        teamRow.Children.Add(MakeToggle("ftAll", _i18n.T(lang, "menu.filter_all_sides"), "team", "0", _teamFilter == 0));
        teamRow.Children.Add(MakeToggle("ftAmber", _i18n.T(lang, "faction.amber_upper"), "team", "2", _teamFilter == 2, "#382a10", "#f0b849"));
        teamRow.Children.Add(MakeToggle("ftSapp", _i18n.T(lang, "faction.sapphire_upper"), "team", "3", _teamFilter == 3, "#122944", "#4ea8ff"));
        root.Children.Add(teamRow);

        // Category filter row
        var catRow = PanoramaUI.Horizontal("dtCatRow");
        catRow.Styles.Add(("width", "100%"));
        catRow.Styles.Add(("margin-bottom", "8px"));
        catRow.Children.Add(MakeCompactToggle("fcAll", _i18n.T(lang, "menu.filter_all"), "cat", "all", _catFilter == "all"));
        catRow.Children.Add(MakeCompactToggle("fcT1F", _i18n.T(lang, "menu.filter_t1"), "cat", "t1_front", _catFilter == "t1_front"));
        catRow.Children.Add(MakeCompactToggle("fcT1B", _i18n.T(lang, "menu.filter_t1_behind"), "cat", "t1_behind", _catFilter == "t1_behind"));
        catRow.Children.Add(MakeCompactToggle("fcWF", _i18n.T(lang, "menu.filter_walker"), "cat", "walker_front", _catFilter == "walker_front"));
        catRow.Children.Add(MakeCompactToggle("fcWC", _i18n.T(lang, "menu.filter_cross"), "cat", "walker_cross", _catFilter == "walker_cross"));
        catRow.Children.Add(MakeCompactToggle("fcBase", _i18n.T(lang, "menu.filter_base"), "cat", "base", _catFilter == "base"));
        catRow.Children.Add(MakeCompactToggle("fcPat", _i18n.T(lang, "menu.filter_patron"), "cat", "patron_spawn", _catFilter == "patron_spawn"));
        catRow.Children.Add(MakeCompactToggle("fcCust", _i18n.T(lang, "menu.filter_custom"), "cat", "custom", _catFilter == "custom", "#2a2315", "#f0b849"));
        root.Children.Add(catRow);

        var filtered = state.Spots
            .Where(s => _teamFilter == 0 || s.Team == _teamFilter)
            .Where(s => _catFilter == "all" || string.Equals(s.Category, _catFilter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(s => TrainingSpot.GetCategoryOrder(s.Category))
            .ThenBy(s => s.Team)
            .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        int totalPages = Math.Max(1, (int)Math.Ceiling(filtered.Count / (double)SpotsPerPage));
        if (_page >= totalPages) _page = totalPages - 1;
        if (_page < 0) _page = 0;

        var pageSpots = filtered.Skip(_page * SpotsPerPage).Take(SpotsPerPage).ToList();

        var list = PanoramaUI.Vertical("dtSpotList");
        list.Styles.Add(("width", "100%"));
        list.Styles.Add(("margin-bottom", "8px"));

        if (pageSpots.Count == 0)
        {
            var empty = PanoramaUI.Label("dtEmpty", _i18n.T(lang, "menu.spots_empty"));
            empty.Styles.Add(("color", "#8a99ad"));
            empty.Styles.Add(("font-size", "13px"));
            empty.Styles.Add(("margin", "12px 0px"));
            list.Children.Add(empty);
        }
        else
        {
            string amberTag = _i18n.T(lang, "faction.amber_tag");
            string sapphireTag = _i18n.T(lang, "faction.sapphire_tag");
            string webBadge = _i18n.T(lang, "menu.badge_web");
            string doorBadge = _i18n.T(lang, "menu.badge_door");

            int idx = 0;
            foreach (var s in pageSpots)
            {
                bool isAct = string.Equals(state.ActiveSpot, s.Name, StringComparison.OrdinalIgnoreCase);
                bool isCustom = string.Equals(s.Category, "custom", StringComparison.OrdinalIgnoreCase);
                string side = s.Team == 3 ? sapphireTag : amberTag;
                string web = s.GrantVortexWeb ? webBadge : "";
                string door = s.ExitDoorCastPos != null ? doorBadge : "";
                string label = $"{(isAct ? "> " : "")}{side} {s.Name}{web}{door}";

                string bg = isAct ? "#143a2e" : (s.Team == 3 ? "#152130" : "#221e16");
                string border = isAct ? "#00e5a0" : (s.Team == 3 ? "#2b496b" : "#5c4a24");

                if (isCustom)
                {
                    var row = PanoramaUI.Horizontal($"dtSpotRow{idx}");
                    row.Styles.Add(("width", "100%"));
                    row.Styles.Add(("margin-bottom", "4px"));

                    var btn = MakeButton($"btnSpot{idx}", label, "start", bg, border, "fill-parent-flow(1.0)", s.Name);
                    row.Children.Add(btn);

                    bool confirming = string.Equals(_pendingDeleteSpot, s.Name, StringComparison.OrdinalIgnoreCase);
                    var delBtn = MakeButton(
                        $"btnDelSpot{idx}",
                        confirming ? _i18n.T(lang, "menu.btn_delete_confirm") : "X",
                        "delete_spot",
                        confirming ? "#5c1620" : "#3a1b21",
                        confirming ? "#ff4d5a" : "#8c3240",
                        confirming ? "64px" : "34px",
                        s.Name);
                    row.Children.Add(delBtn);

                    list.Children.Add(row);
                    idx++;
                }
                else
                {
                    var btn = MakeButton($"btnSpot{idx++}", label, "start", bg, border, "100%", s.Name);
                    btn.Styles.Add(("margin-bottom", "4px"));
                    list.Children.Add(btn);
                }
            }
        }
        root.Children.Add(list);

        // Footer: Pagination
        var footer = PanoramaUI.Horizontal("dtFooter");
        footer.Styles.Add(("width", "100%"));
        footer.Children.Add(MakeButton("btnPrev", _i18n.T(lang, "menu.page_prev"), "page", "#1d2430", "#344154", "110px", "-1"));

        var pageLbl = PanoramaUI.Label("dtPageLbl", _i18n.T(lang, "menu.page_label",
            ("page", _page + 1),
            ("total", totalPages),
            ("count", filtered.Count)));
        pageLbl.Styles.Add(("color", "#9eb0c4"));
        pageLbl.Styles.Add(("font-size", "13px"));
        pageLbl.Styles.Add(("width", "fill-parent-flow(1.0)"));
        pageLbl.Styles.Add(("text-align", "center"));
        pageLbl.Styles.Add(("vertical-align", "center"));
        footer.Children.Add(pageLbl);

        footer.Children.Add(MakeButton("btnNext", _i18n.T(lang, "menu.page_next"), "page", "#1d2430", "#344154", "110px", "1"));
        root.Children.Add(footer);
    }

    private void BuildSettingsTab(UIContainer root, InGameMenuState state)
    {
        string lang = state.Language;

        if (state.AvailableLocales.Count > 1)
        {
            root.Children.Add(MakeSectionLabel("lblLang", _i18n.T(lang, "menu.sec_lang")));
            for (int rowStart = 0; rowStart < state.AvailableLocales.Count; rowStart += 4)
            {
                var langRow = PanoramaUI.Horizontal($"dtLangRow{rowStart}");
                langRow.Styles.Add(("width", "100%"));
                langRow.Styles.Add(("margin-bottom", rowStart + 4 >= state.AvailableLocales.Count ? "10px" : "4px"));

                for (int i = rowStart; i < Math.Min(rowStart + 4, state.AvailableLocales.Count); i++)
                {
                    var loc = state.AvailableLocales[i];
                    bool active = loc.Code.Equals(lang, StringComparison.OrdinalIgnoreCase);
                    langRow.Children.Add(MakeToggle($"btnLang_{loc.Code}", $"{loc.ShortName} — {loc.Name}", "lang", loc.Code, active, "#2a2315", "#f0b849"));
                }
                root.Children.Add(langRow);
            }
        }

        root.Children.Add(MakeSectionLabel("lblMode", _i18n.T(lang, "menu.sec_mode")));
        var modeRow1 = PanoramaUI.Horizontal("dtModes1");
        modeRow1.Styles.Add(("width", "100%"));
        modeRow1.Styles.Add(("margin-bottom", "4px"));
        modeRow1.Children.Add(MakeToggle("btnModeStatic", _i18n.T(lang, "menu.mode_static"), "mode", "static", state.Mode == TargetMode.Static));
        modeRow1.Children.Add(MakeToggle("btnModeStrafe", _i18n.T(lang, "menu.mode_strafe"), "mode", "strafe", state.Mode == TargetMode.Strafe));
        modeRow1.Children.Add(MakeToggle("btnModeRetreat", _i18n.T(lang, "menu.mode_retreat"), "mode", "retreat", state.Mode == TargetMode.Retreat));
        root.Children.Add(modeRow1);

        var modeRow2 = PanoramaUI.Horizontal("dtModes2");
        modeRow2.Styles.Add(("width", "100%"));
        modeRow2.Styles.Add(("margin-bottom", "10px"));
        modeRow2.Children.Add(MakeToggle("btnModeChase", _i18n.T(lang, "menu.mode_chase"), "mode", "chase", state.Mode == TargetMode.Chase));
        modeRow2.Children.Add(MakeToggle("btnModePatrol", _i18n.T(lang, "menu.mode_patrol"), "mode", "patrol", state.Mode == TargetMode.Patrol));
        modeRow2.Children.Add(MakeToggle("btnModeRandom", _i18n.T(lang, "menu.mode_random"), "mode", "random", state.Mode == TargetMode.Random));
        root.Children.Add(modeRow2);

        root.Children.Add(MakeSectionLabel("lblKit", _i18n.T(lang, "menu.sec_kit")));
        var kitRow = PanoramaUI.Horizontal("dtKit");
        kitRow.Styles.Add(("width", "100%"));
        kitRow.Styles.Add(("margin-bottom", "10px"));
        kitRow.Children.Add(MakeToggle("btnKitLane", _i18n.T(lang, "menu.kit_lane"), "kit", "lane", state.LaneKit));
        kitRow.Children.Add(MakeToggle("btnKitFull", _i18n.T(lang, "menu.kit_full"), "kit", "full", !state.LaneKit));
        root.Children.Add(kitRow);

        root.Children.Add(MakeSectionLabel("lblZone", _i18n.T(lang, "menu.sec_zone")));
        var zoneRow = PanoramaUI.Horizontal("dtZone");
        zoneRow.Styles.Add(("width", "100%"));
        zoneRow.Styles.Add(("margin-bottom", "12px"));
        zoneRow.Children.Add(MakeToggle("btnZoneAny", _i18n.T(lang, "menu.zone_any"), "zone", "any", !state.StrictZone));
        zoneRow.Children.Add(MakeToggle("btnZoneStrict", _i18n.T(lang, "menu.zone_strict"), "zone", "strict", state.StrictZone));
        root.Children.Add(zoneRow);

        root.Children.Add(MakeSectionLabel("lblBuilder", _i18n.T(lang, "menu.sec_builder")));
        var bRow1 = PanoramaUI.Horizontal("dtBuild1");
        bRow1.Styles.Add(("width", "100%"));
        bRow1.Styles.Add(("margin-bottom", "6px"));
        bRow1.Children.Add(MakeButton("btnCapPlayer", _i18n.T(lang, "menu.cap_player"), "capture", "#1d2430", "#3a4b61", "fill-parent-flow(1.0)", "player"));
        bRow1.Children.Add(MakeButton("btnCapTarget", _i18n.T(lang, "menu.cap_target"), "capture", "#1d2430", "#3a4b61", "fill-parent-flow(1.0)", "target"));
        root.Children.Add(bRow1);

        var bRow2 = PanoramaUI.Horizontal("dtBuild2");
        bRow2.Styles.Add(("width", "100%"));
        bRow2.Styles.Add(("margin-bottom", "6px"));
        bRow2.Children.Add(MakeButton("btnCapStrafe", _i18n.T(lang, "menu.cap_strafe"), "capture", "#1d2430", "#3a4b61", "fill-parent-flow(1.0)", "strafe"));
        bRow2.Children.Add(MakeButton("btnCapZone", _i18n.T(lang, "menu.cap_zone"), "capture", "#1d2430", "#3a4b61", "fill-parent-flow(1.0)", "zone"));
        root.Children.Add(bRow2);

        var saveBtn = MakeButton("btnCapSave", _i18n.T(lang, "menu.cap_save"), "capture", "#143a2e", "#00e5a0", "100%", "save");
        saveBtn.Styles.Add(("margin-bottom", "6px"));
        root.Children.Add(saveBtn);

        var draftLbl = PanoramaUI.Label("dtDraft", state.DraftStatus);
        draftLbl.Styles.Add(("color", "#9eb0c4"));
        draftLbl.Styles.Add(("font-size", "12px"));
        root.Children.Add(draftLbl);
    }

    private void BuildBindsTab(UIContainer root, InGameMenuState state)
    {
        string lang = state.Language;

        root.Children.Add(MakeSectionLabel("lblBindMenu", _i18n.T(lang, "menu.sec_bind_menu", ("key", state.Binds.MenuKey.ToUpperInvariant()))));
        root.Children.Add(BuildKeyRow("bm", MenuKeyChoices, "bind_menu", state.Binds.MenuKey));

        root.Children.Add(MakeSectionLabel("lblBindRestart", _i18n.T(lang, "menu.sec_bind_restart", ("key", state.Binds.RestartKey.ToUpperInvariant()))));
        root.Children.Add(BuildKeyRow("br", RestartKeyChoices, "bind_restart", state.Binds.RestartKey));

        var info = PanoramaUI.Label("dtBindInfo", _i18n.T(lang, "menu.bind_console_cmd", ("cmd", state.BindCommandString)));
        info.Styles.Add(("color", "#f0b849"));
        info.Styles.Add(("font-size", "12px"));
        info.Styles.Add(("margin-top", "6px"));
        info.Styles.Add(("margin-bottom", "8px"));
        root.Children.Add(info);

        // Native client-side clipboard copy button (dw_bootstrap handles CopyOnClick!)
        var copyBtn = PanoramaUI.Button("btnCopyBinds", _i18n.T(lang, "menu.bind_copy"));
        copyBtn.CopyOnClick(state.BindCommandString);
        copyBtn.Styles.Add(("width", "100%"));
        copyBtn.Styles.Add(("height", "34px"));
        copyBtn.Styles.Add(("background-color", "#143a2e"));
        copyBtn.Styles.Add(("border", "1px solid #00e5a0"));
        copyBtn.Styles.Add(("border-radius", "6px"));
        copyBtn.HoverStyles.Add(("background-color", "#1c5241"));
        var cLbl = copyBtn.TextLabel();
        cLbl.Styles.Add(("color", "#eef3f8"));
        cLbl.Styles.Add(("font-size", "13px"));
        cLbl.Styles.Add(("font-weight", "bold"));
        cLbl.Styles.Add(("horizontal-align", "center"));
        cLbl.Styles.Add(("vertical-align", "center"));
        root.Children.Add(copyBtn);

        var note = PanoramaUI.Label("dtBindNote", _i18n.T(lang, "menu.bind_note"));
        note.Styles.Add(("color", "#8a99ad"));
        note.Styles.Add(("font-size", "11px"));
        note.Styles.Add(("margin-top", "6px"));
        root.Children.Add(note);
    }

    private static UINode BuildKeyRow(string prefix, string[] keys, string evt, string currentKey)
    {
        var box = PanoramaUI.Vertical($"{prefix}Box");
        box.Styles.Add(("width", "100%"));
        box.Styles.Add(("margin-bottom", "10px"));

        for (int rowStart = 0; rowStart < keys.Length; rowStart += 5)
        {
            var row = PanoramaUI.Horizontal($"{prefix}Row{rowStart}");
            row.Styles.Add(("width", "100%"));
            row.Styles.Add(("margin-bottom", "4px"));

            for (int i = rowStart; i < Math.Min(rowStart + 5, keys.Length); i++)
            {
                var k = keys[i];
                bool active = string.Equals(k, currentKey, StringComparison.OrdinalIgnoreCase);
                row.Children.Add(MakeToggle($"{prefix}_{k}", k.ToUpperInvariant(), evt, k, active));
            }
            box.Children.Add(row);
        }

        return box;
    }

    private static UILabel MakeSectionLabel(string id, string text)
    {
        var lbl = PanoramaUI.Label(id, text);
        lbl.Styles.Add(("color", "#8a99ad"));
        lbl.Styles.Add(("font-size", "11px"));
        lbl.Styles.Add(("font-weight", "bold"));
        lbl.Styles.Add(("margin-bottom", "4px"));
        return lbl;
    }

    private static UIButton MakeTab(string id, string text, string tabKey, bool active) =>
        MakeButton(id, text, "tab", active ? "#2a2315" : "#171d27", active ? "#f0b849" : "#2b3647", "fill-parent-flow(1.0)", tabKey);

    private static UIButton MakeToggle(string id, string text, string evt, string arg, bool active, string activeBg = "#143a2e", string activeBorder = "#00e5a0") =>
        MakeButton(id, text, evt, active ? activeBg : "#1b222d", active ? activeBorder : "#303c4d", "fill-parent-flow(1.0)", arg);

    private static UIButton MakeCompactToggle(string id, string text, string evt, string arg, bool active, string activeBg = "#143a2e", string activeBorder = "#00e5a0") =>
        MakeButton(id, text, evt, active ? activeBg : "#1b222d", active ? activeBorder : "#303c4d", "fill-parent-flow(1.0)", fontSize: "11px", padding: "4px 2px", marginRight: "3px", args: new[] { arg });

    private static UIButton MakeButton(string id, string text, string evt, string bg, string border, string width, params string[] args) =>
        MakeButton(id, text, evt, bg, border, width, fontSize: "12px", padding: "4px 6px", marginRight: "4px", args: args);

    private static UIButton MakeButton(string id, string text, string evt, string bg, string border, string width, string fontSize, string padding, string marginRight, string[] args)
    {
        var btn = PanoramaUI.Button(id, text, evt, args);
        btn.Styles.Add(("width", width));
        btn.Styles.Add(("height", "32px"));
        btn.Styles.Add(("margin-right", marginRight));
        btn.Styles.Add(("background-color", bg));
        btn.Styles.Add(("border", $"1px solid {border}"));
        btn.Styles.Add(("border-radius", "6px"));
        btn.Styles.Add(("padding", padding));
        btn.HoverStyles.Add(("background-color", "#2b374a"));
        btn.PressStyles.Add(("background-color", "#0f151e"));

        var lbl = btn.TextLabel();
        lbl.Styles.Add(("color", "#eef3f8"));
        lbl.Styles.Add(("font-size", fontSize));
        lbl.Styles.Add(("font-weight", "bold"));
        lbl.Styles.Add(("horizontal-align", "center"));
        lbl.Styles.Add(("vertical-align", "center"));
        return btn;
    }
}
