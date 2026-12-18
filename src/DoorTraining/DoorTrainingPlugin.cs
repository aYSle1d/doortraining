using System.Collections.Concurrent;
using System.Drawing;
using System.Globalization;
using System.Net;
using System.Numerics;
using System.Text.Json;
using DeadworksManaged.Api;
using DeadworksManaged.Game;
using DoorTraining.Models;
using DoorTraining.Services;
using DoorTraining.Ui;

namespace DoorTraining;

public sealed class DoorTrainingPlugin : DeadworksPluginBase
{
    public override string Name => "DoorTraining (Doorman 2+3 Trainer)";

    private const float PortalJumpThreshold = 250f;
    private const float FallbackKidnapDistance = 550f;
    private const float RandomSpawnRadius = 180f;

    private SpotStore _spotStore = null!;
    private BindStore _bindStore = null!;
    private LocalizationService _i18n = null!;
    private TrainingSpot? _draftSpot;
    private string _draftStatusKey = "draft.idle";
    private (string Name, object? Value)[] _draftStatusArgs = Array.Empty<(string, object?)>();
    private TrainingSpot? _activeSpot;
    private TargetMode _mode = TargetMode.Static;
    private TargetMode _activeRoundBehavior = TargetMode.Static;
    private bool _strictZone; // false = any successful portal kidnap towards exit side; true = strict circle radius
    private bool _laneKit;    // true = early-game laning AP (no maxed cart range); false = full 50k/20AP

    private CCitadelPlayerController? _trainer;
    private CCitadelPlayerPawn? _targetBot;
    private List<CBeam> _zoneBeams = new();
    private CPointWorldText? _zoneLabel;

    private bool _roundActive;
    private bool _roundCompleted;
    private bool _awaitingChoice;
    private string? _announcedSpotName;
    private string _lastSuccessGrade = "";
    private float _lastSuccessTime;
    private string _nextSpotPreview = "";
    private bool _waitingForExitDoor;
    private bool _pendingCloseDoors;
    private Vector3 _pendingBotSpawnPos;
    private int _roundToken;
    private float _roundStartTime;
    private bool _cartSeenThisRound;
    private float _cartGoneTime;
    private Vector3 _targetStartPos;
    private Vector3 _lastTargetPos;
    private bool _strafeHeadingToB = true;
    private float _nextAiDecisionTime;
    private float _aiStrafeSign = 1f;
    private float _aiForwardSign;
    private bool _aiPaused;
    private int _patrolIndex = 1;
    private int _patrolDir = 1;

    // Session stats
    private int _attempts;
    private int _successes;
    private int _streak;
    private int _bestStreak;
    private float _totalSuccessTime;

    private readonly Random _rng = new();
    private DevHttpBridge? _httpBridge;
    private InGameMenu? _inGameMenu;
    private readonly ConcurrentQueue<string> _recentLogs = new();

    public override void OnLoad(bool isReload)
    {
        var spotsPath = Path.Combine(AppContext.BaseDirectory, "DoorTraining.spots.json");
        _spotStore = new SpotStore(spotsPath);

        var bindsJson = Path.Combine(AppContext.BaseDirectory, "DoorTraining.binds.json");
        var cfgPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "citadel", "cfg", "doortraining_binds.cfg"));
        _bindStore = new BindStore(bindsJson, cfgPath);

        var langPrefsPath = Path.Combine(AppContext.BaseDirectory, "DoorTraining.lang.json");
        var asmDir = Path.GetDirectoryName(typeof(DoorTrainingPlugin).Assembly.Location) ?? AppContext.BaseDirectory;
        _i18n = new LocalizationService(
            langPrefsPath,
            Path.Combine(AppContext.BaseDirectory, "locales"),
            Path.Combine(AppContext.BaseDirectory, "plugins", "locales"),
            Path.Combine(asmDir, "locales"));

        _inGameMenu = new InGameMenu(_i18n);
        // Defer ALL menu callbacks via Timer.NextTick so heavy work (Bots.Add, SwapOrReset, 3D traces)
        // NEVER runs synchronously inside CNetChan::ProcessMessages (prevents excessive CPU netchan kick!)
        _inGameMenu.OnStartSpot += (p, spot) => Timer.NextTick(() =>
        {
            StartTraining(p, spot);
            _inGameMenu?.Close(p);
            UpdateMiniHud(p);
        });
        _inGameMenu.OnDeleteSpot += (p, spot) => Timer.NextTick(() =>
        {
            DeleteSpotSafe(spot, customOnly: true, p);
        });
        _inGameMenu.OnRestart += p => Timer.NextTick(() =>
        {
            RestartRound();
            _inGameMenu?.Close(p);
            UpdateMiniHud(p);
        });
        _inGameMenu.OnNextSpot += p => Timer.NextTick(() =>
        {
            StartNextSpot(p);
            _inGameMenu?.Close(p);
            UpdateMiniHud(p);
        });
        _inGameMenu.OnOpenMenuFromResult += p => Timer.NextTick(() =>
        {
            _inGameMenu?.Open(p, BuildMenuState(p));
        });
        _inGameMenu.OnStop += p => Timer.NextTick(() =>
        {
            StopTraining(silent: false);
            RefreshInGameMenu(p);
            UpdateMiniHud(p);
        });
        _inGameMenu.OnSetup += p => Timer.NextTick(() =>
        {
            SetupDoorman(p);
            RefreshInGameMenu(p);
        });
        _inGameMenu.OnSetMode += (p, m) => Timer.NextTick(() =>
        {
            _mode = m;
            if (_roundActive) RestartRound();
            RefreshInGameMenu(p);
        });
        _inGameMenu.OnSetStrictZone += (p, strict) => Timer.NextTick(() =>
        {
            _strictZone = strict;
            RefreshInGameMenu(p);
        });
        _inGameMenu.OnSetLaneKit += (p, lane) => Timer.NextTick(() =>
        {
            _laneKit = lane;
            SetupDoorman(p);
            RefreshInGameMenu(p);
        });
        _inGameMenu.OnCaptureStep += (p, step) => Timer.NextTick(() =>
        {
            HandleInGameCapture(p, step);
            RefreshInGameMenu(p);
        });
        _inGameMenu.OnSetMenuKey += (p, key) => Timer.NextTick(() =>
        {
            ApplyBindChange(p, isMenu: true, key);
            RefreshInGameMenu(p);
        });
        _inGameMenu.OnSetRestartKey += (p, key) => Timer.NextTick(() =>
        {
            ApplyBindChange(p, isMenu: false, key);
            RefreshInGameMenu(p);
        });
        _inGameMenu.OnSetLanguage += (p, code) => Timer.NextTick(() =>
        {
            ApplyLanguageChange(p, code, announceInChat: false);
        });
        _inGameMenu.OnRedrawRequested += p => Timer.NextTick(() => RefreshInGameMenu(p));

        _httpBridge = new DevHttpBridge("http://127.0.0.1:27099/", HandleHttpRequest);
        _httpBridge.Start();

        Log($"[DoorTraining] {(isReload ? "Reloaded" : "Loaded")}! Spots={_spotStore.All.Count}, Lang={_i18n.DefaultLanguage} [{_i18n.GetAvailableCodesText()}], Binds=[menu={_bindStore.Current.MenuKey}, restart={_bindStore.Current.RestartKey}]");
        if (isReload)
        {
            var human = FindFirstHumanController();
            if (human != null) UpdateMiniHud(human);
        }
    }

    public override void OnUnload()
    {
        _httpBridge?.Dispose();
        _httpBridge = null;
        _inGameMenu?.ResetState();
        _inGameMenu = null;
        _roundActive = false;
        _roundCompleted = false;
        _zoneBeams.Clear();
        _zoneLabel = null;
        _targetBot = null;
        Console.WriteLine("[DoorTraining] Unloaded safely.");
    }

    public override void OnStartupServer()
    {
        _inGameMenu?.ResetState();
        Server.ExecuteCommand("net_limit_sv_message_process_time_ms_drop_burst 5000");
        Server.ExecuteCommand("net_limit_sv_message_process_time_ms_drop_rate 5000");
    }

    private void Log(string message)
    {
        Console.WriteLine(message);
        _recentLogs.Enqueue($"{DateTime.Now:HH:mm:ss} {message}");
        while (_recentLogs.Count > 100) _recentLogs.TryDequeue(out _);
    }

    [Command("dt", Description = "DoorTraining (Doorman 2+3) — !dt help")]
    public void OnDtCommand(Caller caller, string sub = "help", string? arg1 = null, string? arg2 = null)
    {
        var player = caller.Player;
        if (player == null)
        {
            caller.Reply(_i18n.T(_i18n.DefaultLanguage, "chat.player_only"));
            return;
        }

        if (string.IsNullOrWhiteSpace(sub) || sub.Equals("help", StringComparison.OrdinalIgnoreCase))
        {
            PrintHelp(player);
            return;
        }

        var args = new[] { arg1, arg2 }.Where(a => !string.IsNullOrWhiteSpace(a)).Cast<string>().ToArray();

        switch (sub.ToLowerInvariant())
        {
            case "setup":
                Timer.NextTick(() => SetupDoorman(player));
                break;
            case "pos":
                PrintPosition(player);
                break;
            case "spot":
                HandleSpotCommand(player, args);
                break;
            case "start":
                Timer.NextTick(() => StartTraining(player, arg1));
                break;
            case "stop":
                Timer.NextTick(() => StopTraining(silent: false));
                break;
            case "r":
            case "restart":
                Timer.NextTick(() => RestartRound());
                break;
            case "next":
                Timer.NextTick(() => StartNextSpot(player));
                break;
            case "mode":
                Timer.NextTick(() => HandleModeCommand(player, args));
                break;
            case "zone":
                HandleZoneModeCommand(player, args);
                break;
            case "kit":
                Timer.NextTick(() => HandleKitCommand(player, args));
                break;
            case "lang":
            case "language":
                Timer.NextTick(() => HandleLangCommand(player, args));
                break;
            case "stats":
                PrintStats(player);
                break;
            case "menu":
                Timer.NextTick(() => ToggleInGameMenu(player));
                break;
            case "generate":
                Timer.NextTick(() => GenerateSpotsCommand(player));
                break;
            case "bind":
                HandleBindCommand(player, args);
                break;
            default:
                Chat.PrintToChat(player, _i18n.T(player, "chat.unknown_cmd", ("sub", sub)));
                break;
        }
    }

    [Command("dtm", Description = "Toggle DoorTraining in-game HUD menu", SuppressChat = true)]
    public void OnToggleMenuCommand(Caller caller)
    {
        var p = caller.Player;
        if (p == null) return;
        Timer.NextTick(() => ToggleInGameMenu(p));
    }

    [Command("dtr", Description = "Instant attempt restart in DoorTraining", SuppressChat = true)]
    public void OnQuickRestart(Caller caller)
    {
        var p = caller.Player;
        if (p == null) return;
        Timer.NextTick(() =>
        {
            _trainer = p;
            _activeSpot ??= _spotStore.FirstOrDefault();
            Log($"[DoorTraining] Quick restart (/dtr) by {p.PlayerName}");
            RestartRound();
        });
    }

    [Command("dtn", Description = "Go to next DoorTraining spot", SuppressChat = true)]
    public void OnNextSpotCommand(Caller caller)
    {
        var p = caller.Player;
        if (p == null) return;
        Timer.NextTick(() => StartNextSpot(p));
    }

    private InGameMenuState BuildMenuState(CCitadelPlayerController? player)
    {
        string lang = _i18n.GetPlayerLanguage(player);
        return new InGameMenuState
        {
            Spots = _spotStore.All,
            ActiveSpot = _activeSpot?.Name,
            Mode = _mode,
            StrictZone = _strictZone,
            LaneKit = _laneKit,
            StatsLine = BuildStatsLine(lang),
            DraftStatus = _i18n.T(lang, _draftStatusKey, _draftStatusArgs),
            Binds = _bindStore.Current,
            BindCommandString = _bindStore.BuildBindCommandString(),
            Language = lang,
            AvailableLocales = _i18n.AvailableLocales
        };
    }

    private void ToggleInGameMenu(CCitadelPlayerController player)
    {
        _inGameMenu?.Toggle(player, BuildMenuState(player));
    }

    private void RefreshInGameMenu(CCitadelPlayerController player)
    {
        _inGameMenu?.RefreshIfOpen(player, BuildMenuState(player));
    }

    private void UpdateMiniHud(CCitadelPlayerController player)
    {
        string lang = _i18n.GetPlayerLanguage(player);
        _inGameMenu?.ShowMiniHud(player, _bindStore.Current, _activeSpot?.Name, BuildStatsLine(lang));
    }

    private void HandleLangCommand(CCitadelPlayerController player, string[] args)
    {
        if (args.Length == 0 || args[0].Equals("list", StringComparison.OrdinalIgnoreCase))
        {
            var cur = _i18n.GetMeta(_i18n.GetPlayerLanguage(player));
            Chat.PrintToChat(player, _i18n.T(player, "chat.lang_current",
                ("name", cur.Name),
                ("code", cur.Code),
                ("available", _i18n.GetAvailableCodesText())));
            Chat.PrintToChat(player, _i18n.T(player, "chat.lang_usage"));
            return;
        }

        if (!ApplyLanguageChange(player, args[0], announceInChat: true))
        {
            Chat.PrintToChat(player, _i18n.T(player, "chat.lang_invalid",
                ("code", args[0]),
                ("available", _i18n.GetAvailableCodesText())));
        }
    }

    private bool ApplyLanguageChange(CCitadelPlayerController player, string code, bool announceInChat)
    {
        if (!_i18n.SetPlayerLanguage(player, code)) return false;

        string newLang = _i18n.GetPlayerLanguage(player);
        var meta = _i18n.GetMeta(newLang);
        Log($"[DoorTraining] Language for {player.PlayerName} -> {meta.Code}");

        RefreshInGameMenu(player);
        UpdateMiniHud(player);
        if (_activeSpot != null && _zoneLabel != null && _zoneLabel.IsValid)
        {
            DrawZoneVisuals(_activeSpot);
        }
        if (_awaitingChoice && _activeSpot != null && (_inGameMenu?.IsResultOpen(player.Slot) ?? false))
        {
            _inGameMenu?.ShowResultChoice(
                player,
                _activeSpot.Name,
                _nextSpotPreview,
                _lastSuccessGrade,
                _lastSuccessTime,
                _streak,
                _bindStore.Current.RestartKey);
        }

        if (announceInChat)
        {
            Chat.PrintToChat(player, _i18n.T(newLang, "chat.lang_changed",
                ("name", meta.Name),
                ("code", meta.Code)));
        }

        return true;
    }

    private void HandleBindCommand(CCitadelPlayerController player, string[] args)
    {
        if (args.Length < 2)
        {
            Chat.PrintToChat(player, _i18n.T(player, "chat.bind_current",
                ("menuKey", _bindStore.Current.MenuKey),
                ("restartKey", _bindStore.Current.RestartKey)));
            Chat.PrintToChat(player, _i18n.T(player, "chat.bind_usage"));
            return;
        }

        var kind = args[0].ToLowerInvariant();
        if (kind == "menu") ApplyBindChange(player, isMenu: true, args[1]);
        else if (kind == "restart" || kind == "r") ApplyBindChange(player, isMenu: false, args[1]);
        else Chat.PrintToChat(player, _i18n.T(player, "chat.bind_invalid"));
    }

    private void ApplyBindChange(CCitadelPlayerController player, bool isMenu, string key)
    {
        if (isMenu) _bindStore.SetMenuKey(key);
        else _bindStore.SetRestartKey(key);

        string cmdStr = _bindStore.BuildBindCommandString();
        try
        {
            Server.ClientCommand(player.Slot, $"bind {_bindStore.Current.MenuKey} \"say /dtm\"");
            Server.ClientCommand(player.Slot, $"bind {_bindStore.Current.RestartKey} \"say /dtr\"");
        }
        catch { }

        Log($"[DoorTraining] Binds updated -> {cmdStr}");
        UpdateMiniHud(player);
    }

    private void HandleInGameCapture(CCitadelPlayerController player, string step)
    {
        var pawn = player.GetHeroPawn();
        if (pawn == null || !pawn.IsValid) return;

        int nextIdx = 1;
        while (_spotStore.Get($"custom_{nextIdx}") != null) nextIdx++;
        _draftSpot ??= new TrainingSpot
        {
            Name = $"custom_{nextIdx}",
            Team = pawn.TeamNum is 2 or 3 ? pawn.TeamNum : 2,
            Category = "custom",
            GrantVortexWeb = true
        };

        var pos = pawn.Position;
        var ang = pawn.EyeAngles;
        switch (step.ToLowerInvariant())
        {
            case "player":
                _draftSpot.PlayerPos = new Vec3Dto(pos);
                _draftSpot.PlayerAngles = new Vec3Dto(ang);
                _draftSpot.Team = pawn.TeamNum is 2 or 3 ? pawn.TeamNum : 2;
                _draftStatusKey = "draft.player";
                _draftStatusArgs = new (string, object?)[] { ("name", _draftSpot.Name), ("pos", _draftSpot.PlayerPos) };
                break;
            case "target":
                _draftSpot.TargetPos = new Vec3Dto(pos);
                _draftStatusKey = "draft.target";
                _draftStatusArgs = new (string, object?)[] { ("name", _draftSpot.Name), ("pos", _draftSpot.TargetPos) };
                break;
            case "strafe":
                _draftSpot.TargetStrafePos = new Vec3Dto(pos);
                _draftStatusKey = "draft.strafe";
                _draftStatusArgs = new (string, object?)[] { ("name", _draftSpot.Name), ("pos", _draftSpot.TargetStrafePos) };
                break;
            case "zone":
                _draftSpot.ExitZoneCenter = new Vec3Dto(pos);
                _draftSpot.ExitDoorCastPos = new Vec3Dto(pos);
                _draftSpot.ExitDoorCastAngles = new Vec3Dto(ang);
                _draftStatusKey = "draft.zone";
                _draftStatusArgs = new (string, object?)[] { ("name", _draftSpot.Name), ("pos", _draftSpot.ExitZoneCenter) };
                break;
            case "save":
                var savedName = _draftSpot.Name;
                _spotStore.SaveSpot(_draftSpot);
                _draftStatusKey = "draft.saved";
                _draftStatusArgs = new (string, object?)[] { ("name", savedName) };
                _draftSpot = null;
                break;
        }
    }

    private string BuildStatsLine(string lang)
    {
        float rate = _attempts > 0 ? (_successes * 100f / _attempts) : 0f;
        float avgTime = _successes > 0 ? (_totalSuccessTime / _successes) : 0f;
        string rank = _successes > 0 ? CalculateSessionRank(rate, avgTime) : "-";
        return _i18n.T(lang, "hud.stats_line",
            ("successes", _successes),
            ("attempts", _attempts),
            ("rate", rate.ToString("F0", CultureInfo.InvariantCulture)),
            ("streak", _streak),
            ("rank", rank));
    }

    private void PrintHelp(CCitadelPlayerController player)
    {
        string lang = _i18n.GetPlayerLanguage(player);
        Chat.PrintToChat(player, _i18n.T(lang, "help.header"));
        Chat.PrintToChat(player, _i18n.T(lang, "help.setup"));
        Chat.PrintToChat(player, _i18n.T(lang, "help.pos"));
        Chat.PrintToChat(player, _i18n.T(lang, "help.spot"));
        Chat.PrintToChat(player, _i18n.T(lang, "help.start"));
        Chat.PrintToChat(player, _i18n.T(lang, "help.restart"));
        Chat.PrintToChat(player, _i18n.T(lang, "help.mode"));
        Chat.PrintToChat(player, _i18n.T(lang, "help.zone"));
        Chat.PrintToChat(player, _i18n.T(lang, "help.kit"));
        Chat.PrintToChat(player, _i18n.T(lang, "help.lang", ("available", _i18n.GetAvailableCodesText())));
        Chat.PrintToChat(player, _i18n.T(lang, "help.generate"));
        Chat.PrintToChat(player, _i18n.T(lang, "help.stats"));
        Chat.PrintToChat(player, _i18n.T(lang, "help.stop"));
    }

    private void GenerateSpotsCommand(CCitadelPlayerController player)
    {
        var report = SpotGenerator.GenerateMidtownSpots();
        _spotStore.ReplaceAutoGeneratedSpots(report.Spots);
        Log($"[SpotGenerator] Generated {report.SpotsGenerated} spots (Amber={report.AmberSpots}, Sapphire={report.SapphireSpots}, CrossWalker={report.CrossWalkerSpots}, WithExitDoor={report.SpotsWithExitDoor})");
    }

    private void SetupDoorman(CCitadelPlayerController player)
    {
        EnableTrainingSandbox();

        var pawn = player.GetHeroPawn();
        if (pawn == null || !pawn.IsValid)
        {
            player.SelectHero(Heroes.Doorman);
            return;
        }

        pawn.SwapOrReset(Heroes.Doorman, () =>
        {
            var updatedPawn = player.GetHeroPawn();
            if (updatedPawn != null && updatedPawn.IsValid)
            {
                GrantDoormanKit(updatedPawn, _laneKit);
            }
        });
    }

    private void EnableTrainingSandbox()
    {
        Server.ExecuteCommand("sv_cheats 1");
        Server.ExecuteCommand("citadel_trooper_force_idle 1");
        Server.ExecuteCommand("citadel_doorway_infinite_duration 1");
        Server.ExecuteCommand("net_limit_sv_message_process_time_ms_drop_burst 5000");
        Server.ExecuteCommand("net_limit_sv_message_process_time_ms_drop_rate 5000");
        CleanupTroopers();
    }

    private static void GrantDoormanKit(CCitadelPlayerPawn pawn, bool laneKit)
    {
        if (laneKit)
        {
            pawn.ModifyCurrency(ECurrencyType.EGold, 1500, ECurrencySource.ECheats, silent: true, forceGain: true, spendOnly: false);
            pawn.ModifyCurrency(ECurrencyType.EAbilityPoints, 2, ECurrencySource.ECheats, silent: true, forceGain: true, spendOnly: false);
        }
        else
        {
            pawn.ModifyCurrency(ECurrencyType.EGold, 50000, ECurrencySource.ECheats, silent: true, forceGain: true, spendOnly: false);
            pawn.ModifyCurrency(ECurrencyType.EAbilityPoints, 20, ECurrencySource.ECheats, silent: true, forceGain: true, spendOnly: false);
        }
        pawn.Heal(99999f);
        pawn.SetStamina(10f);
        pawn.ResetAllAbilityCooldowns();
    }

    private void PrintPosition(CCitadelPlayerController player)
    {
        var pawn = player.GetHeroPawn();
        if (pawn == null || !pawn.IsValid)
        {
            Chat.PrintToChat(player, _i18n.T(player, "chat.no_hero"));
            return;
        }

        var pos = GetEntityPos(pawn);
        var ang = pawn.EyeAngles;
        Chat.PrintToChat(player, $"[DoorTraining] Pos: ({pos.X:F1}, {pos.Y:F1}, {pos.Z:F1}) | Ang: ({ang.X:F1}, {ang.Y:F1}, {ang.Z:F1})");
    }

    private void HandleSpotCommand(CCitadelPlayerController player, string[] args)
    {
        if (args.Length == 0)
        {
            Chat.PrintToChat(player, _i18n.T(player, "chat.spot_usage"));
            return;
        }

        var action = args[0].ToLowerInvariant();
        if (action == "list")
        {
            if (_spotStore.All.Count == 0)
            {
                Chat.PrintToChat(player, _i18n.T(player, "chat.spot_list_empty"));
                return;
            }

            Chat.PrintToChat(player, _i18n.T(player, "chat.spot_list",
                ("count", _spotStore.All.Count),
                ("list", string.Join(", ", _spotStore.All.Select(s => s.Name)))));
            return;
        }

        if (action == "del" && args.Length > 1)
        {
            var spotName = args[1];
            Timer.NextTick(() =>
            {
                var removed = DeleteSpotSafe(spotName, customOnly: false, player);
                Chat.PrintToChat(player, _i18n.T(player, removed ? "chat.spot_deleted" : "chat.spot_not_found", ("name", spotName)));
            });
            return;
        }

        var pawn = player.GetHeroPawn();
        if (pawn == null || !pawn.IsValid)
        {
            Chat.PrintToChat(player, _i18n.T(player, "chat.spawn_first"));
            return;
        }

        var pos = GetEntityPos(pawn);
        var ang = pawn.EyeAngles;

        switch (action)
        {
            case "new":
                if (args.Length < 2)
                {
                    Chat.PrintToChat(player, _i18n.T(player, "chat.spot_name_required"));
                    return;
                }
                _draftSpot = new TrainingSpot
                {
                    Name = args[1],
                    PlayerPos = new Vec3Dto(pos),
                    PlayerAngles = new Vec3Dto(ang)
                };
                Chat.PrintToChat(player, _i18n.T(player, "chat.spot_draft_created", ("name", _draftSpot.Name)));
                break;

            case "player":
                EnsureDraft();
                _draftSpot!.PlayerPos = new Vec3Dto(pos);
                _draftSpot.PlayerAngles = new Vec3Dto(ang);
                Chat.PrintToChat(player, _i18n.T(player, "chat.spot_player_updated", ("name", _draftSpot.Name), ("pos", _draftSpot.PlayerPos)));
                break;

            case "target":
                EnsureDraft();
                _draftSpot!.TargetPos = new Vec3Dto(pos);
                Chat.PrintToChat(player, _i18n.T(player, "chat.spot_target_saved", ("name", _draftSpot.Name), ("pos", _draftSpot.TargetPos)));
                break;

            case "strafe":
                EnsureDraft();
                _draftSpot!.TargetStrafePos = new Vec3Dto(pos);
                Chat.PrintToChat(player, _i18n.T(player, "chat.spot_strafe_saved", ("name", _draftSpot.Name), ("pos", _draftSpot.TargetStrafePos)));
                break;

            case "zone":
                EnsureDraft();
                _draftSpot!.ExitZoneCenter = new Vec3Dto(pos);
                if (args.Length > 1 && float.TryParse(args[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var radius) && radius > 50f)
                {
                    _draftSpot.ExitZoneRadius = radius;
                }
                Chat.PrintToChat(player, _i18n.T(player, "chat.spot_zone_saved",
                    ("name", _draftSpot.Name),
                    ("pos", _draftSpot.ExitZoneCenter),
                    ("radius", _draftSpot.ExitZoneRadius.ToString("F0", CultureInfo.InvariantCulture))));
                break;

            case "save":
                if (_draftSpot == null)
                {
                    Chat.PrintToChat(player, _i18n.T(player, "chat.spot_no_draft"));
                    return;
                }
                _spotStore.SaveSpot(_draftSpot);
                Chat.PrintToChat(player, _i18n.T(player, "chat.spot_saved", ("name", _draftSpot.Name)));
                break;

            default:
                Chat.PrintToChat(player, _i18n.T(player, "chat.spot_unknown"));
                break;
        }
    }

    private void EnsureDraft()
    {
        _draftSpot ??= new TrainingSpot { Name = "custom1" };
    }

    private void HandleModeCommand(CCitadelPlayerController player, string[] args)
    {
        string lang = _i18n.GetPlayerLanguage(player);
        if (args.Length == 0)
        {
            Chat.PrintToChat(player, _i18n.T(lang, "chat.mode_current", ("mode", _mode)));
            return;
        }

        if (Enum.TryParse<TargetMode>(args[0], ignoreCase: true, out var parsed))
        {
            _mode = parsed;
            Chat.PrintToChat(player, _i18n.T(lang, "chat.mode_changed", ("behavior", DescribeBehavior(_mode, lang))));
            if (_roundActive) RestartRound();
        }
        else
        {
            Chat.PrintToChat(player, _i18n.T(lang, "chat.mode_invalid"));
        }
    }

    private void HandleZoneModeCommand(CCitadelPlayerController player, string[] args)
    {
        if (args.Length == 0)
        {
            Chat.PrintToChat(player, _i18n.T(player, "chat.zone_current", ("mode", _strictZone ? "strict" : "any")));
            return;
        }

        var v = args[0].ToLowerInvariant();
        if (v == "any")
        {
            _strictZone = false;
            Chat.PrintToChat(player, _i18n.T(player, "chat.zone_any"));
        }
        else if (v == "strict")
        {
            _strictZone = true;
            Chat.PrintToChat(player, _i18n.T(player, "chat.zone_strict"));
        }
        else
        {
            Chat.PrintToChat(player, _i18n.T(player, "chat.zone_invalid"));
        }
    }

    private void HandleKitCommand(CCitadelPlayerController player, string[] args)
    {
        if (args.Length == 0)
        {
            Chat.PrintToChat(player, _i18n.T(player, "chat.kit_current", ("kit", _laneKit ? "lane" : "full")));
            return;
        }

        var v = args[0].ToLowerInvariant();
        if (v == "lane")
        {
            _laneKit = true;
            SetupDoorman(player);
        }
        else if (v == "full")
        {
            _laneKit = false;
            SetupDoorman(player);
        }
        else
        {
            Chat.PrintToChat(player, _i18n.T(player, "chat.kit_invalid"));
        }
    }

    private void StartTraining(CCitadelPlayerController player, string? spotName)
    {
        TrainingSpot? spot = string.IsNullOrWhiteSpace(spotName)
            ? (_activeSpot ?? _spotStore.FirstOrDefault())
            : _spotStore.Get(spotName);

        if (spot == null)
        {
            Chat.PrintToChat(player, _i18n.T(player, "chat.spot_not_found_start"));
            return;
        }

        _trainer = player;
        _activeSpot = spot;
        _announcedSpotName = null;
        _attempts = 0;
        _successes = 0;
        _streak = 0;
        _bestStreak = 0;
        _totalSuccessTime = 0f;

        // Auto-grant Doorman kit if player just joined fresh (0 AP / low max HP) so they never get stuck before pressing [2]
        var pawn = player.GetHeroPawn();
        if (pawn != null && pawn.IsValid)
        {
            var ab2 = pawn.GetAbilityBySlot(EAbilitySlot.Signature2);
            bool isDoorman = ab2 != null && ab2.IsValid &&
                             (string.Equals(ab2.DesignerName, EntityNames.ability_doorman_doorway, StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(ab2.DesignerName, EntityNames.ability_doorman_doorway_trigger, StringComparison.OrdinalIgnoreCase));

            if (!isDoorman)
            {
                pawn.SwapOrReset(Heroes.Doorman, () =>
                {
                    var p = player.GetHeroPawn();
                    if (p != null && p.IsValid) GrantDoormanKit(p, _laneKit);
                    RestartRound();
                });
                return;
            }

            if (pawn.GetMaxHealth() < 900)
            {
                GrantDoormanKit(pawn, _laneKit);
            }
        }

        RestartRound();
    }

    private void StopTraining(bool silent)
    {
        _roundToken++;
        _roundActive = false;
        _roundCompleted = false;
        _awaitingChoice = false;
        _announcedSpotName = null;
        if (_trainer != null) _inGameMenu?.CloseResultChoice(_trainer);
        CleanupDoors(_trainer?.GetHeroPawn());
        CleanupZoneVisuals();
        RemoveAllTargetBots();
    }

    private TrainingSpot? GetNextSpot()
    {
        var ordered = _spotStore.All
            .OrderBy(s => TrainingSpot.GetCategoryOrder(s.Category))
            .ThenBy(s => s.Team)
            .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (ordered.Count == 0) return null;
        if (_activeSpot == null) return ordered[0];

        int idx = ordered.FindIndex(s => s.Name.Equals(_activeSpot.Name, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return ordered[0];
        return ordered[(idx + 1) % ordered.Count];
    }

    private void StartNextSpot(CCitadelPlayerController player)
    {
        var next = GetNextSpot();
        if (next == null)
        {
            Chat.PrintToChat(player, _i18n.T(player, "chat.no_spots"));
            return;
        }

        _trainer = player;
        _activeSpot = next;
        _announcedSpotName = null;
        _inGameMenu?.CloseResultChoice(player);
        RestartRound();
    }

    private void RestartRound()
    {
        if (_trainer == null || _activeSpot == null) return;

        var pawn = _trainer.GetHeroPawn();
        if (pawn == null || !pawn.IsValid)
        {
            Chat.PrintToChat(_trainer, _i18n.T(_trainer, "chat.no_hero_round"));
            return;
        }

        int token = ++_roundToken;
        _roundActive = true;
        _roundCompleted = true; // Temporarily pause detection during setup
        _awaitingChoice = false;
        _inGameMenu?.CloseResultChoice(_trainer);

        EnableTrainingSandbox();

        // Switch player team if this spot belongs to the opposite faction (Team 2 Amber / Team 3 Sapphire)
        int desiredTeam = _activeSpot.Team is 2 or 3 ? _activeSpot.Team : 2;
        if (pawn.TeamNum != desiredTeam)
        {
            _trainer.ChangeTeam(desiredTeam, keepHero: true);
            pawn = _trainer.GetHeroPawn() ?? pawn;
        }

        // Cleanly close all previous doors using native InputClose() (crash-safe!)
        CleanupDoors(pawn);
        DrawZoneVisuals(_activeSpot);

        // Apply or remove Vortex Web (Паутинный вихрь) depending on spot (non-T1 = grant, T1 = remove)
        SyncVortexWeb(pawn, _activeSpot.GrantVortexWeb);

        // Compute target spawn position
        var spawnPos = _activeSpot.TargetPos.ToVector3();
        if (_mode == TargetMode.Random)
        {
            var angle = (float)(_rng.NextDouble() * Math.PI * 2.0);
            var dist = (float)(_rng.NextDouble() * RandomSpawnRadius);
            spawnPos += new Vector3(MathF.Cos(angle) * dist, MathF.Sin(angle) * dist, 0f);
        }

        // Guarantee strictly ONE enemy bot on opposite team (fixes duplicate bot bug!)
        int enemyTeam = desiredTeam == 2 ? 3 : 2;
        EnsureSingleTargetBot(enemyTeam, spawnPos);

        // Native 1-tap Exit Door Assist: spawn facing the Exit Wall, tap [2] once -> instant teleport to combat spot!
        if (_activeSpot.ExitDoorCastPos != null && _activeSpot.ExitDoorCastAngles != null)
        {
            _waitingForExitDoor = true;
            _pendingBotSpawnPos = spawnPos;
            pawn.TeleportWithView(_activeSpot.ExitDoorCastPos.ToVector3(), _activeSpot.ExitDoorCastAngles.ToVector3());
            _trainer.SetCameraAngles(_activeSpot.ExitDoorCastAngles.ToVector3());
            pawn.Heal(99999f);
            pawn.SetStamina(10f);
            pawn.ResetAllAbilityCooldowns();
            RefillDoormanCharges();

            bool isFirstTryOnSpot = !string.Equals(_announcedSpotName, _activeSpot.Name, StringComparison.OrdinalIgnoreCase);
            if (isFirstTryOnSpot)
            {
                string lang = _i18n.GetPlayerLanguage(_trainer);
                string factionTag = DescribeFaction(_activeSpot.Team, lang);
                _trainer.HudAnnounce(
                    _i18n.T(lang, "announce.exit_door_title"),
                    _i18n.T(lang, "announce.exit_door_sub", ("spot", _activeSpot.Name), ("faction", factionTag)));
            }
        }
        else
        {
            _waitingForExitDoor = false;
            FinalizeRoundStart(_trainer, _activeSpot, spawnPos);
        }
    }

    private void FinalizeRoundStart(CCitadelPlayerController trainer, TrainingSpot spot, Vector3 botSpawnPos)
    {
        var pawn = trainer.GetHeroPawn();
        if (pawn == null || !pawn.IsValid) return;

        pawn.TeleportWithView(spot.PlayerPos.ToVector3(), spot.PlayerAngles.ToVector3());
        pawn.Heal(99999f);
        pawn.SetStamina(10f);
        // Reset 3rd skill & active items cooldowns without wiping the freshly placed Door #1 state
        pawn.ResetAbilityCooldown(EAbilitySlot.Signature1);
        pawn.ResetAbilityCooldown(EAbilitySlot.Signature3);
        pawn.ResetAbilityCooldown(EAbilitySlot.Signature4);
        pawn.ResetAbilityCooldown(EAbilitySlot.ActiveItem1);
        pawn.ResetAbilityCooldown(EAbilitySlot.ActiveItem2);
        pawn.ResetAbilityCooldown(EAbilitySlot.ActiveItem3);
        pawn.ResetAbilityCooldown(EAbilitySlot.ActiveItem4);

        if (_targetBot != null && _targetBot.IsValid)
        {
            _targetBot.Teleport(botSpawnPos, null, Vector3.Zero);
            _targetBot.Heal(99999f);
        }

        _targetStartPos = botSpawnPos;
        _lastTargetPos = botSpawnPos;
        _strafeHeadingToB = true;
        _nextAiDecisionTime = 0f;
        _aiStrafeSign = _rng.Next(2) == 0 ? 1f : -1f;
        _aiForwardSign = 0f;
        _aiPaused = false;
        _patrolIndex = 1;
        _patrolDir = 1;

        // Resolve concrete behavior for this round (in Random mode, randomly picks one of the 4 active behaviors!)
        _activeRoundBehavior = _mode == TargetMode.Random
            ? (new[] { TargetMode.Strafe, TargetMode.Retreat, TargetMode.Chase, TargetMode.Patrol })[_rng.Next(4)]
            : _mode;

        _roundStartTime = GlobalVars.CurTime;
        _cartSeenThisRound = false;
        _cartGoneTime = 0f;
        _roundCompleted = false;
        _attempts++;

        bool isFirstTryOnSpot = !string.Equals(_announcedSpotName, spot.Name, StringComparison.OrdinalIgnoreCase);
        if (isFirstTryOnSpot)
        {
            _announcedSpotName = spot.Name;
            string lang = _i18n.GetPlayerLanguage(trainer);
            string factionTag = DescribeFaction(spot.Team, lang);
            string kitTag = _i18n.T(lang, spot.GrantVortexWeb ? "announce.kit_vortex" : "announce.kit_basic");
            string behaviorTag = DescribeBehavior(_activeRoundBehavior, lang);
            trainer.HudAnnounce(
                _i18n.T(lang, "announce.round_title", ("spot", spot.Name), ("faction", factionTag)),
                _i18n.T(lang, "announce.round_sub", ("behavior", behaviorTag), ("kit", kitTag)));
        }
        UpdateMiniHud(trainer);
    }

    private string DescribeFaction(int team, string lang) =>
        _i18n.T(lang, team == 3 ? "faction.sapphire" : "faction.amber");

    private string DescribeBehavior(TargetMode m, string lang) => m switch
    {
        TargetMode.Static => _i18n.T(lang, "behavior.static"),
        TargetMode.Strafe => _i18n.T(lang, "behavior.strafe"),
        TargetMode.Retreat => _i18n.T(lang, "behavior.retreat"),
        TargetMode.Chase => _i18n.T(lang, "behavior.chase"),
        TargetMode.Patrol => _i18n.T(lang, "behavior.patrol"),
        TargetMode.Random => _i18n.T(lang, "behavior.random"),
        _ => m.ToString()
    };

    private static CBaseEntity? FindPlayerAbility(CCitadelPlayerPawn pawn, string designerName)
    {
        foreach (var slot in new[] { EAbilitySlot.Signature1, EAbilitySlot.Signature2, EAbilitySlot.Signature3, EAbilitySlot.Signature4, EAbilitySlot.Innate1, EAbilitySlot.Innate2, EAbilitySlot.Innate3 })
        {
            var ab = pawn.GetAbilityBySlot(slot);
            if (ab != null && ab.IsValid && string.Equals(ab.DesignerName, designerName, StringComparison.OrdinalIgnoreCase))
                return ab;
        }
        return Entities.ByDesignerName(designerName).FirstOrDefault(e => e.IsValid);
    }

    private void SyncVortexWeb(CCitadelPlayerPawn pawn, bool shouldHave)
    {
        try
        {
            if (shouldHave)
            {
                pawn.RemoveItem(ItemNames.upgrade_aoe_root);
                var item = pawn.AddItem(ItemNames.upgrade_aoe_root);
                Log($"[DoorTraining] Vortex Web ({ItemNames.upgrade_aoe_root}) granted -> {(item != null && item.IsValid ? "OK" : "FAILED")}");
            }
            else
            {
                pawn.RemoveItem(ItemNames.upgrade_aoe_root);
            }
        }
        catch (Exception ex)
        {
            Log($"[DoorTraining] SyncVortexWeb warning: {ex.Message}");
        }
    }

    private void EnsureSingleTargetBot(int enemyTeam, Vector3 spawnPos)
    {
        Bots.SetAiEnabled(false);

        // Collect all existing bot controllers on the server (even leftover ones from hot-reload!)
        var botControllers = new List<CCitadelPlayerController>();
        foreach (var ctrl in Players.GetAllControllers())
        {
            if (_trainer != null && ctrl.Slot == _trainer.Slot) continue;
            var p = ctrl.GetHeroPawn();
            bool looksLikeBot = (p != null && p.IsValid && p.IsBot) ||
                                (ctrl.PlayerName?.StartsWith("Bot", StringComparison.OrdinalIgnoreCase) ?? false);
            if (looksLikeBot)
            {
                botControllers.Add(ctrl);
            }
        }

        CCitadelPlayerPawn? keptBot = null;

        foreach (var ctrl in botControllers)
        {
            var p = ctrl.GetHeroPawn();
            if (keptBot == null && p != null && p.IsValid)
            {
                if (p.TeamNum != enemyTeam)
                {
                    ctrl.ChangeTeam(enemyTeam, keepHero: true);
                    p = ctrl.GetHeroPawn() ?? p;
                }
                keptBot = p;
                keptBot.Teleport(spawnPos, null, Vector3.Zero);
                keptBot.Heal(99999f);
            }
            else
            {
                // Kick/remove any extra or orphaned bots so we NEVER have 2 bots!
                try
                {
                    if (p != null && p.IsValid) p.Remove();
                    Server.Kick(ctrl.Slot, "DoorTraining cleanup duplicate bot", ENetworkDisconnectionReason.NetworkDisconnectKicked);
                }
                catch (Exception ex)
                {
                    Log($"[DoorTraining] Extra bot cleanup warning: {ex.Message}");
                }
            }
        }

        if (keptBot == null)
        {
            keptBot = Bots.Add(Heroes.Inferno, team: enemyTeam, spawnPos, BotDifficulty.Easy);
        }

        _targetBot = keptBot;
    }

    private void RemoveAllTargetBots()
    {
        foreach (var ctrl in Players.GetAllControllers())
        {
            if (_trainer != null && ctrl.Slot == _trainer.Slot) continue;
            var p = ctrl.GetHeroPawn();
            bool looksLikeBot = (p != null && p.IsValid && p.IsBot) ||
                                (ctrl.PlayerName?.StartsWith("Bot", StringComparison.OrdinalIgnoreCase) ?? false);
            if (!looksLikeBot) continue;

            try
            {
                if (p != null && p.IsValid) p.Remove();
                Server.Kick(ctrl.Slot, "DoorTraining stop", ENetworkDisconnectionReason.NetworkDisconnectKicked);
            }
            catch (Exception ex)
            {
                Log($"[DoorTraining] RemoveAllTargetBots warning: {ex.Message}");
            }
        }
        _targetBot = null;
    }

    public override void OnAbilityAttempt(AbilityAttemptEvent e)
    {
        if (!_pendingCloseDoors || _trainer == null || e.PlayerSlot != _trainer.Slot) return;

        var pawn = _trainer.GetHeroPawn();
        var slot2 = pawn?.GetAbilityBySlot(EAbilitySlot.Signature2);
        if (slot2 != null && slot2.IsValid &&
            string.Equals(slot2.DesignerName, EntityNames.ability_doorman_doorway_trigger, StringComparison.OrdinalIgnoreCase))
        {
            e.Force(InputButton.Ability2);
            _pendingCloseDoors = false;
            Log("[DoorTraining] Forced InputButton.Ability2 in OnAbilityAttempt to close doors!");
        }
        else
        {
            _pendingCloseDoors = false;
        }
    }

    public override void OnProcessUsercmds(ProcessUsercmdsEvent e)
    {
        if (_pendingCloseDoors && _trainer != null && e.Controller != null && e.Controller.Slot == _trainer.Slot)
        {
            var pawn = _trainer.GetHeroPawn();
            var slot2 = pawn?.GetAbilityBySlot(EAbilitySlot.Signature2);
            if (slot2 != null && slot2.IsValid &&
                string.Equals(slot2.DesignerName, EntityNames.ability_doorman_doorway_trigger, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var cmd in e.Usercmds)
                {
                    var baseCmd = cmd.Base ??= new CBaseUserCmdPB();
                    var btn = baseCmd.ButtonsPb ??= new CInButtonStatePB();
                    btn.Buttonstate1 |= (ulong)InputButton.Ability2;
                    btn.Buttonstate2 |= (ulong)InputButton.Ability2;
                }
            }
            else
            {
                _pendingCloseDoors = false;
            }
        }

        if (!_roundActive || _roundCompleted || _waitingForExitDoor) return;
        if (_activeRoundBehavior == TargetMode.Static) return;
        if (_activeSpot == null || _targetBot == null || !_targetBot.IsValid) return;

        var ctrlPawn = e.Controller?.GetHeroPawn();
        if (ctrlPawn == null || ctrlPawn.EntityHandle != _targetBot.EntityHandle) return;

        var botPos = _targetBot.Position;
        var trainerPawn = _trainer?.GetHeroPawn();
        var trainerPos = (trainerPawn != null && trainerPawn.IsValid) ? trainerPawn.Position : _activeSpot.PlayerPos.ToVector3();

        if (!TryComputeSmartBotGoal(botPos, trainerPos, out var goal, out var lookAt))
            return;

        foreach (var cmd in e.Usercmds)
        {
            Bots.SetMoveInput(cmd, _targetBot, goal, lookAt, jump: false);
        }
    }

    private bool TryComputeSmartBotGoal(Vector3 botPos, Vector3 trainerPos, out Vector3 goal, out Vector3? lookAt)
    {
        goal = botPos;
        lookAt = trainerPos;
        float now = GlobalVars.CurTime;

        switch (_activeRoundBehavior)
        {
            case TargetMode.Strafe:
            {
                // Organic lane strafing: randomized left/right intervals + slight spacing + short micro-pauses
                if (now >= _nextAiDecisionTime)
                {
                    _aiPaused = _rng.NextDouble() < 0.14;
                    _aiStrafeSign = _rng.NextDouble() < 0.72 ? -_aiStrafeSign : _aiStrafeSign;
                    _aiForwardSign = (float)(_rng.NextDouble() * 0.7 - 0.35);
                    _nextAiDecisionTime = now + (float)(0.45 + _rng.NextDouble() * 0.85);
                }

                if (_aiPaused) return false;

                var toTrainer = FlatNormalize(trainerPos - botPos);
                if (toTrainer == Vector3.Zero) toTrainer = Vector3.UnitY;
                var right = new Vector3(-toTrainer.Y, toTrainer.X, 0f);

                // Gently keep bot within ~380u of its starting lane area so it doesn't drift off the lane
                var toAnchor = _targetStartPos - botPos;
                toAnchor.Z = 0f;
                var anchorPull = toAnchor.Length() > 260f ? FlatNormalize(toAnchor) * 0.65f : Vector3.Zero;

                var desiredDir = FlatNormalize(right * _aiStrafeSign + toTrainer * _aiForwardSign + anchorPull);
                var clearDir = PickObstacleFreeDirection(botPos, desiredDir);
                goal = botPos + clearDir * 220f;
                lookAt = trainerPos;
                return true;
            }

            case TargetMode.Retreat:
            {
                // Enemy consciously retreats away from Doorman toward its own side with organic juking!
                var awayFromPlayer = FlatNormalize(botPos - trainerPos);
                float enemyBaseY = _targetBot!.TeamNum == 3 ? 1f : -1f;
                var towardOwnBase = new Vector3(0f, enemyBaseY, 0f);

                // Add natural juke weave so it doesn't run in a dead-straight line
                var perp = new Vector3(-awayFromPlayer.Y, awayFromPlayer.X, 0f);
                float weave = MathF.Sin(now * 2.6f) * 0.38f;

                var desiredDir = FlatNormalize(awayFromPlayer * 0.72f + towardOwnBase * 0.45f + perp * weave);
                var clearDir = PickObstacleFreeDirection(botPos, desiredDir);
                goal = botPos + clearDir * 260f;
                // Occasionally glance back at Doorman while retreating
                lookAt = MathF.Sin(now * 1.4f) > 0.35f ? trainerPos : (Vector3?)null;
                return true;
            }

            case TargetMode.Chase:
            {
                // Enemy aggressively chases / pressures Doorman!
                float distToTrainer = Vector2.Distance(new Vector2(botPos.X, botPos.Y), new Vector2(trainerPos.X, trainerPos.Y));
                var toTrainer = FlatNormalize(trainerPos - botPos);
                var perp = new Vector3(-toTrainer.Y, toTrainer.X, 0f);

                if (distToTrainer < 145f)
                {
                    // Orbit/pressure slightly at close range instead of clipping inside player
                    var orbitDir = PickObstacleFreeDirection(botPos, FlatNormalize(perp * _aiStrafeSign));
                    goal = botPos + orbitDir * 160f;
                }
                else
                {
                    float weave = MathF.Sin(now * 2.0f) * 0.18f;
                    var desiredDir = FlatNormalize(toTrainer + perp * weave);
                    var clearDir = PickObstacleFreeDirection(botPos, desiredDir);
                    goal = botPos + clearDir * 240f;
                }

                lookAt = trainerPos;
                return true;
            }

            case TargetMode.Patrol:
            {
                // Enemy follows its own 3D-verified route along the map (farming/rotating naturally!)
                var route = _activeSpot!.TargetRoute;
                if (route == null || route.Count < 2)
                {
                    // Fallback 2-point patrol if a custom spot has no route
                    var ptA = _activeSpot.TargetPos.ToVector3();
                    var ptB = _activeSpot.TargetStrafePos?.ToVector3() ?? (ptA + new Vector3(340f, 0f, 0f));
                    goal = _strafeHeadingToB ? ptB : ptA;
                    if (Vector2.Distance(new Vector2(botPos.X, botPos.Y), new Vector2(goal.X, goal.Y)) < 55f)
                    {
                        _strafeHeadingToB = !_strafeHeadingToB;
                        goal = _strafeHeadingToB ? ptB : ptA;
                    }
                    lookAt = null; // face direction of travel
                    return true;
                }

                if (_patrolIndex < 0 || _patrolIndex >= route.Count) _patrolIndex = 0;
                var wp = route[_patrolIndex].ToVector3();

                if (Vector2.Distance(new Vector2(botPos.X, botPos.Y), new Vector2(wp.X, wp.Y)) < 65f)
                {
                    _patrolIndex += _patrolDir;
                    if (_patrolIndex >= route.Count)
                    {
                        _patrolIndex = route.Count - 2;
                        _patrolDir = -1;
                    }
                    else if (_patrolIndex < 0)
                    {
                        _patrolIndex = 1;
                        _patrolDir = 1;
                    }
                    wp = route[Math.Clamp(_patrolIndex, 0, route.Count - 1)].ToVector3();
                }

                var toWp = FlatNormalize(wp - botPos);
                var clearDir = PickObstacleFreeDirection(botPos, toWp);
                goal = botPos + clearDir * 220f;
                lookAt = null; // Naturally looks where it's walking along its route
                return true;
            }

            default:
                return false;
        }
    }

    private static Vector3 PickObstacleFreeDirection(Vector3 botPos, Vector3 desiredDir)
    {
        if (desiredDir == Vector3.Zero) return Vector3.UnitX;

        var origin = botPos + new Vector3(0f, 0f, 44f);
        float[] testAngles = { 0f, 35f, -35f, 70f, -70f, 115f, -115f };

        Vector3 bestDir = desiredDir;
        float bestClearance = -1f;

        foreach (float deg in testAngles)
        {
            float rad = deg * (MathF.PI / 180f);
            float c = MathF.Cos(rad);
            float s = MathF.Sin(rad);
            var dir = new Vector3(desiredDir.X * c - desiredDir.Y * s, desiredDir.X * s + desiredDir.Y * c, 0f);

            var tr = SpotGenerator.TraceWorld(origin, origin + dir * 150f);
            float clearance = tr.DidHit ? tr.Fraction : 1.0f;

            // Immediate win if straight ahead is completely clear
            if (deg == 0f && clearance >= 0.85f) return dir;

            // Slight preference for staying closer to desiredDir
            float score = clearance - MathF.Abs(deg) * 0.002f;
            if (score > bestClearance)
            {
                bestClearance = score;
                bestDir = dir;
            }
        }

        return bestDir;
    }

    private static Vector3 FlatNormalize(Vector3 v)
    {
        var f = new Vector3(v.X, v.Y, 0f);
        float len = f.Length();
        return len > 0.001f ? f / len : Vector3.Zero;
    }

    public override void OnGameFrame(bool simulating, bool firstTick, bool lastTick)
    {
        _httpBridge?.PumpMainThread();

        if (!simulating || !_roundActive) return;

        // If waiting for the player to tap [2] on the Exit Wall, watch for native Door #1 creation!
        if (_waitingForExitDoor && _trainer != null && _activeSpot != null)
        {
            var doorway = GameEntities.OfType<Schema.CCitadel_Ability_Doorman_Doorway>().FirstOrDefault();
            bool hasDoor1 = doorway?.m_hDoor1 != null && doorway.m_hDoor1.IsValid;
            if (hasDoor1)
            {
                _waitingForExitDoor = false;
                Log($"[DoorTraining] Native Exit Door #1 placed by player on '{_activeSpot.Name}' -> teleporting to combat spot!");
                FinalizeRoundStart(_trainer, _activeSpot, _pendingBotSpawnPos);
            }
            return;
        }

        if (_roundCompleted) return;
        if (_trainer == null || _activeSpot == null || _targetBot == null || !_targetBot.IsValid) return;

        var currentPos = GetEntityPos(_targetBot);

        // Detect sudden portal teleportation (single-tick jump > PortalJumpThreshold)
        float tickJump = Vector3.Distance(currentPos, _lastTargetPos);
        if (tickJump >= PortalJumpThreshold)
        {
            OnTargetTeleported(currentPos);
            _lastTargetPos = currentPos;
            return;
        }

        _lastTargetPos = currentPos;

        // Track Doorman Luggage Cart (3) projectile: if it finishes without a successful portal kidnap -> auto-restart!
        bool cartActive = Entities.ByDesignerName(EntityNames.projectile_doorman_cart_projectile).Any(e => e.IsValid);
        if (cartActive)
        {
            _cartSeenThisRound = true;
            _cartGoneTime = 0f;
        }
        else if (_cartSeenThisRound)
        {
            if (_cartGoneTime <= 0f)
            {
                _cartGoneTime = GlobalVars.CurTime;
            }
            else if (GlobalVars.CurTime - _cartGoneTime >= 0.45f)
            {
                OnCartMissed();
            }
        }
    }

    private void OnCartMissed()
    {
        if (_trainer == null || _roundCompleted) return;

        _roundCompleted = true;
        _streak = 0;

        _trainer.HudAnnounce(
            _i18n.T(_trainer, "announce.miss_cart_title"),
            _i18n.T(_trainer, "announce.miss_cart_sub"));

        Timer.Once(0.8.Seconds(), () =>
        {
            if (_roundActive) RestartRound();
        });
    }

    private void OnTargetTeleported(Vector3 landedPos)
    {
        if (_trainer == null || _activeSpot == null) return;

        _roundCompleted = true;
        float elapsed = MathF.Max(0.01f, GlobalVars.CurTime - _roundStartTime);

        bool inZone;
        float distFromStart = Vector3.Distance(landedPos, _targetStartPos);
        if (_activeSpot.ExitZoneCenter != null)
        {
            var zoneCenter = _activeSpot.ExitZoneCenter.ToVector3();
            float distToZone = Vector3.Distance(landedPos, zoneCenter);
            float startDistToZone = Vector3.Distance(_targetStartPos, zoneCenter);

            if (_strictZone)
            {
                inZone = distToZone <= _activeSpot.ExitZoneRadius;
            }
            else
            {
                // Relaxed realistic check: either exited near the zone (generous wall radius)
                // OR teleported significantly closer to our side / deeper past the zone!
                inZone = distToZone <= MathF.Max(_activeSpot.ExitZoneRadius + 300f, 700f)
                      || (distFromStart >= 400f && distToZone < startDistToZone);
            }

            Log($"[DoorTraining] Portal detected! elapsed={elapsed:F2}s distFromStart={distFromStart:F0} distToZone={distToZone:F0} strict={_strictZone} success={inZone}");
        }
        else
        {
            inZone = distFromStart >= FallbackKidnapDistance;
            Log($"[DoorTraining] Portal detected! elapsed={elapsed:F2}s distFromStart={distFromStart:F0} success={inZone}");
        }

        if (inZone)
        {
            _successes++;
            _streak++;
            if (_streak > _bestStreak) _bestStreak = _streak;
            _totalSuccessTime += elapsed;

            string grade = CalculateGrade(elapsed);
            var nextSpot = GetNextSpot();
            _awaitingChoice = true;
            _lastSuccessGrade = grade;
            _lastSuccessTime = elapsed;
            _nextSpotPreview = nextSpot?.Name ?? _activeSpot.Name;

            string lang = _i18n.GetPlayerLanguage(_trainer);
            string elapsedStr = elapsed.ToString("F2", CultureInfo.InvariantCulture);
            _trainer.HudAnnounce(
                _i18n.T(lang, "announce.success_title", ("grade", grade), ("elapsed", elapsedStr)),
                _i18n.T(lang, "announce.success_sub", ("streak", _streak)));

            UpdateMiniHud(_trainer);
            _inGameMenu?.ShowResultChoice(
                _trainer,
                _activeSpot.Name,
                _nextSpotPreview,
                grade,
                elapsed,
                _streak,
                _bindStore.Current.RestartKey);
        }
        else
        {
            _streak = 0;
            string lang = _i18n.GetPlayerLanguage(_trainer);
            string elapsedStr = elapsed.ToString("F2", CultureInfo.InvariantCulture);
            _trainer.HudAnnounce(
                _i18n.T(lang, "announce.miss_zone_title"),
                _i18n.T(lang, "announce.miss_zone_sub", ("elapsed", elapsedStr)));

            Timer.Once(1.3.Seconds(), () =>
            {
                if (_roundActive && !_awaitingChoice) RestartRound();
            });
        }
    }

    private void PrintStats(CCitadelPlayerController player)
    {
        float rate = _attempts > 0 ? (_successes * 100f / _attempts) : 0f;
        float avgTime = _successes > 0 ? (_totalSuccessTime / _successes) : 0f;
        string rank = _successes > 0 ? CalculateSessionRank(rate, avgTime) : "-";
        string lang = _i18n.GetPlayerLanguage(player);

        Chat.PrintToChat(player, _i18n.T(lang, "chat.stats_header"));
        Chat.PrintToChat(player, _i18n.T(lang, "chat.stats_line1",
            ("successes", _successes),
            ("attempts", _attempts),
            ("rate", rate.ToString("F1", CultureInfo.InvariantCulture)),
            ("bestStreak", _bestStreak)));
        Chat.PrintToChat(player, _i18n.T(lang, "chat.stats_line2",
            ("avgTime", avgTime.ToString("F2", CultureInfo.InvariantCulture)),
            ("rank", rank)));
    }

    private static string CalculateGrade(float seconds) => seconds switch
    {
        <= 1.8f => "S+",
        <= 2.5f => "S",
        <= 3.5f => "A",
        <= 5.0f => "B",
        <= 7.0f => "C",
        _ => "D"
    };

    private static string CalculateSessionRank(float rate, float avgTime)
    {
        if (rate >= 90f && avgTime <= 2.2f) return "S+";
        if (rate >= 80f && avgTime <= 3.0f) return "S";
        if (rate >= 65f && avgTime <= 4.0f) return "A";
        if (rate >= 50f) return "B";
        if (rate >= 30f) return "C";
        return "D";
    }

    private static void RefillDoormanCharges()
    {
        foreach (var doorway in GameEntities.OfType<Schema.CCitadel_Ability_Doorman_Doorway>())
        {
            if (doorway.m_iRemainingCharges < 2)
                doorway.m_iRemainingCharges = 2;
        }
    }

    private void CleanupDoors(CCitadelPlayerPawn? pawn)
    {
        // 1. If Doorman currently has the "Close Doorways" sub-ability in Signature2 (ability_doorman_doorway_trigger),
        //    trigger it via InputButton.Ability2 on next usercmd so the engine closes BOTH portals natively!
        if (pawn != null && pawn.IsValid)
        {
            var slot2 = pawn.GetAbilityBySlot(EAbilitySlot.Signature2);
            if (slot2 != null && slot2.IsValid &&
                string.Equals(slot2.DesignerName, EntityNames.ability_doorman_doorway_trigger, StringComparison.OrdinalIgnoreCase))
            {
                _pendingCloseDoors = true;
                int closeRes = pawn.ExecuteAbilityBySlot(EAbilitySlot.Signature2);
                Log($"[DoorTraining] Closing doorways via ability_doorman_doorway_trigger (exec={closeRes}, queued InputButton.Ability2)");

                var trainerRef = _trainer;
                Timer.Once(0.15.Seconds(), () =>
                {
                    var p = trainerRef?.GetHeroPawn();
                    if (p != null && p.IsValid)
                    {
                        p.ResetAbilityCooldown(EAbilitySlot.Signature2);
                        RefillDoormanCharges();
                    }
                });
            }
        }

        // 2. Also call native InputClose() on any remaining open/unlinked portal (e.g. if only Door #1 was placed)
        foreach (var portal in GameEntities.OfType<Schema.CCitadel_DoorwayPortal>().ToList())
        {
            if (!portal.IsValid) continue;
            try { portal.InputClose(); } catch { }
        }

        if (pawn != null && pawn.IsValid)
        {
            try { pawn.RemoveModifier(ModifierNames.ability_doorman_doorway__doorway_timer_modifier); } catch { }
            try { pawn.ResetAbilityCooldown(EAbilitySlot.Signature2); } catch { }
        }

        RefillDoormanCharges();
    }

    private void CleanupTroopers()
    {
        foreach (var trooper in Entities.ByDesignerName("npc_trooper").ToList())
        {
            if (trooper.IsValid) trooper.Remove();
        }
    }

    private void DrawZoneVisuals(TrainingSpot spot)
    {
        CleanupZoneVisuals();
        if (spot.ExitZoneCenter == null) return;

        var center = spot.ExitZoneCenter.ToVector3();
        float radius = spot.ExitZoneRadius;
        const int segments = 24;
        var ringPoints = new List<Vector3>(segments);
        for (int i = 0; i < segments; i++)
        {
            float angle = (float)(2.0 * Math.PI * i / segments);
            ringPoints.Add(new Vector3(
                center.X + MathF.Cos(angle) * radius,
                center.Y + MathF.Sin(angle) * radius,
                center.Z + 18f));
        }

        _zoneBeams = CBeam.CreatePolyline(ringPoints, width: 6f, color: Color.FromArgb(255, 0, 255, 160), closed: true);
        string worldLabel = _i18n.T(_i18n.GetPlayerLanguage(_trainer), "world.exit_zone", ("spot", spot.Name));
        _zoneLabel = CPointWorldText.Create(
            worldLabel,
            center + new Vector3(0f, 0f, 110f),
            worldUnitsPerPx: 0.35f,
            fontSize: 64f,
            r: 0, g: 255, b: 160, a: 255);
    }

    private void CleanupZoneVisuals()
    {
        if (_zoneBeams.Count > 0)
        {
            CBeam.RemoveAll(_zoneBeams);
            _zoneBeams.Clear();
        }

        if (_zoneLabel != null && _zoneLabel.IsValid)
        {
            _zoneLabel.Remove();
        }
        _zoneLabel = null;
    }

    private void RemoveTargetBot()
    {
        try
        {
            if (_targetBot != null && _targetBot.IsValid)
            {
                _targetBot.Remove();
            }
        }
        catch (Exception ex)
        {
            Log($"[DoorTraining] RemoveTargetBot warning: {ex.Message}");
        }
        _targetBot = null;
    }

    private static Vector3 GetEntityPos(CBaseEntity entity)
    {
        return entity.Position;
    }

    private object? HandleHttpRequest(HttpListenerRequest req, string body)
    {
        var path = (req.Url?.AbsolutePath ?? "/").TrimEnd('/').ToLowerInvariant();
        if (string.IsNullOrEmpty(path)) path = "/";

        return (req.HttpMethod.ToUpperInvariant(), path) switch
        {
            ("GET", "/") or ("GET", "/health") => new
            {
                ok = true,
                plugin = Name,
                map = Server.MapName,
                curTime = GlobalVars.CurTime,
                spotsCount = _spotStore.All.Count
            },

            ("GET", "/state") => BuildStateSnapshot(),

            ("GET", "/abilities") => BuildAbilitiesSnapshot(),

            ("GET", "/debug/doorway") => DebugDoorwayState(),

            ("GET", "/entities") => QueryEntities(
                req.QueryString["filter"],
                int.TryParse(req.QueryString["limit"], out var lim) ? Math.Clamp(lim, 1, 200) : 50),

            ("GET", "/spots") => new
            {
                ok = true,
                spots = _spotStore.All
                    .OrderBy(s => TrainingSpot.GetCategoryOrder(s.Category))
                    .ThenBy(s => s.Team)
                    .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList()
            },

            ("GET", "/logs") => new { ok = true, logs = _recentLogs.ToArray() },

            ("POST", "/cmd") => ExecuteServerCmd(body),

            ("POST", "/setup") => SetupFirstHumanPlayer(),

            ("POST", "/spot") => SaveSpotFromHttp(body),

            ("POST", "/spot/capture") => CaptureSpotStepFromHttp(
                req.QueryString["step"],
                req.QueryString["name"],
                req.QueryString["radius"]),

            ("POST", "/spot/delete") => DeleteSpotFromHttp(req.QueryString["name"]),

            ("POST", "/spots/generate") => GenerateSpotsFromHttp(),

            ("POST", "/mode") => SetModeFromHttp(req.QueryString["value"]),

            ("POST", "/zone") => SetZoneFromHttp(req.QueryString["value"]),

            ("POST", "/kit") => SetKitFromHttp(req.QueryString["value"]),

            ("POST", "/start") => StartFromHttp(req.QueryString["spot"], req.QueryString["mode"]),

            ("POST", "/restart") => RestartFromHttp(),

            ("POST", "/next") => NextSpotFromHttp(),

            ("POST", "/stop") => StopFromHttp(),

            ("POST", "/menu") => ToggleMenuFromHttp(),

            ("POST", "/binds") => SetBindsFromHttp(req.QueryString["menu"], req.QueryString["restart"]),

            ("POST", "/lang") => SetLanguageFromHttp(req.QueryString["value"]),

            _ => new { ok = false, error = $"Unknown endpoint: {req.HttpMethod} {path}" }
        };
    }

    private object DebugDoorwayState()
    {
        var doorway = GameEntities.OfType<Schema.CCitadel_Ability_Doorman_Doorway>().FirstOrDefault();
        if (doorway == null) return new { ok = false, error = "No CCitadel_Ability_Doorman_Doorway found" };

        var d1 = doorway.m_hDoor1;
        return new
        {
            ok = true,
            upgradeInfo = doorway.m_nUpgradeInfo,
            remainingCharges = doorway.m_iRemainingCharges,
            canBeUpgraded = doorway.m_bCanBeUpgraded,
            hasDoor1 = d1 != null && d1.IsValid,
            door1Pos = d1 != null && d1.IsValid && d1.Entity != null ? new Vec3Dto(d1.Entity.Position) : null,
            lastRangeFailCast = doorway.m_flLastRangeFailCast,
            activeSpotExitCastPos = _activeSpot?.ExitDoorCastPos,
            activeSpotExitCastAng = _activeSpot?.ExitDoorCastAngles
        };
    }

    private object BuildAbilitiesSnapshot()
    {
        var human = FindFirstHumanController();
        var pawn = human?.GetHeroPawn();
        if (pawn == null || !pawn.IsValid) return new { ok = false, error = "No human pawn" };

        var slots = new List<object>();
        foreach (EAbilitySlot slot in Enum.GetValues<EAbilitySlot>())
        {
            if (slot == EAbilitySlot.Invalid || slot == EAbilitySlot.None) continue;
            var ab = pawn.GetAbilityBySlot(slot);
            if (ab == null || !ab.IsValid) continue;
            slots.Add(new
            {
                slot = slot.ToString(),
                designerName = ab.DesignerName,
                index = ab.EntityIndex
            });
        }
        return new { ok = true, hero = pawn.DesignerName, abilities = slots };
    }

    private object BuildStateSnapshot()
    {
        var players = new List<object>();
        foreach (var ctrl in Players.GetAllControllers())
        {
            var pawn = ctrl.GetHeroPawn();
            var pos = pawn != null && pawn.IsValid ? pawn.Position : Vector3.Zero;
            var ang = pawn != null && pawn.IsValid ? pawn.EyeAngles : Vector3.Zero;
            players.Add(new
            {
                slot = ctrl.Slot,
                name = ctrl.PlayerName,
                hasUiBootstrap = _inGameMenu?.HasBootstrap(ctrl.Slot) ?? false,
                isBot = pawn?.IsBot ?? false,
                team = pawn?.TeamNum ?? ctrl.TeamNum,
                hasPawn = pawn != null && pawn.IsValid,
                health = pawn != null && pawn.IsValid ? pawn.Health : 0,
                maxHealth = pawn != null && pawn.IsValid ? pawn.GetMaxHealth() : 0,
                pos = new Vec3Dto(pos),
                eyeAngles = new Vec3Dto(ang)
            });
        }

        float rate = _attempts > 0 ? (_successes * 100f / _attempts) : 0f;
        float avgTime = _successes > 0 ? (_totalSuccessTime / _successes) : 0f;
        string rank = _successes > 0 ? CalculateSessionRank(rate, avgTime) : "-";

        return new
        {
            ok = true,
            map = Server.MapName,
            curTime = GlobalVars.CurTime,
            training = new
            {
                active = _roundActive,
                completed = _roundCompleted,
                awaitingChoice = _awaitingChoice,
                lastGrade = _lastSuccessGrade,
                lastTime = _lastSuccessTime,
                nextSpot = _nextSpotPreview,
                spot = _activeSpot?.Name,
                mode = _mode.ToString(),
                activeBehavior = _activeRoundBehavior.ToString(),
                strictZone = _strictZone,
                laneKit = _laneKit,
                attempts = _attempts,
                successes = _successes,
                streak = _streak,
                bestStreak = _bestStreak,
                avgTime,
                rank
            },
            binds = new
            {
                menuKey = _bindStore.Current.MenuKey,
                restartKey = _bindStore.Current.RestartKey,
                command = _bindStore.BuildBindCommandString()
            },
            localization = new
            {
                language = _i18n.GetPlayerLanguage(FindFirstHumanController()),
                defaultLanguage = _i18n.DefaultLanguage,
                available = _i18n.AvailableLocales
            },
            players
        };
    }

    private static object QueryEntities(string? filter, int limit)
    {
        var results = new List<object>();
        foreach (var ent in Entities.All)
        {
            if (!ent.IsValid) continue;
            var dname = ent.DesignerName ?? "";
            if (!string.IsNullOrEmpty(filter) && !dname.Contains(filter, StringComparison.OrdinalIgnoreCase))
                continue;

            results.Add(new
            {
                index = ent.EntityIndex,
                designerName = dname,
                name = ent.Name,
                pos = new Vec3Dto(ent.Position)
            });
            if (results.Count >= limit) break;
        }

        return new { ok = true, count = results.Count, entities = results };
    }

    private object ExecuteServerCmd(string body)
    {
        string cmd = body.Trim();
        if (cmd.StartsWith('{'))
        {
            try
            {
                using var doc = JsonDocument.Parse(cmd);
                if (doc.RootElement.TryGetProperty("command", out var prop))
                {
                    cmd = prop.GetString() ?? "";
                }
            }
            catch { }
        }

        if (string.IsNullOrWhiteSpace(cmd))
            return new { ok = false, error = "Empty command" };

        var output = new List<string>();
        Server.ExecuteCommand(cmd, line => output.Add(line));
        Log($"[HTTP /cmd] {cmd}");
        return new { ok = true, command = cmd, output };
    }

    private object SetupFirstHumanPlayer()
    {
        var human = FindFirstHumanController();
        if (human == null) return new { ok = false, error = "No human player connected" };
        SetupDoorman(human);
        return new { ok = true, player = human.PlayerName };
    }

    private object SaveSpotFromHttp(string body)
    {
        var spot = JsonSerializer.Deserialize<TrainingSpot>(body, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (spot == null || string.IsNullOrWhiteSpace(spot.Name))
            return new { ok = false, error = "Invalid spot JSON" };

        _spotStore.SaveSpot(spot);
        Log($"[HTTP /spot] Saved spot '{spot.Name}'");
        return new { ok = true, spot };
    }

    private object StartFromHttp(string? spotName, string? modeStr)
    {
        var human = FindFirstHumanController();
        if (human == null) return new { ok = false, error = "No human player connected" };

        if (!string.IsNullOrWhiteSpace(modeStr) && Enum.TryParse<TargetMode>(modeStr, true, out var parsed))
        {
            _mode = parsed;
        }

        StartTraining(human, spotName);
        return new { ok = true, spot = _activeSpot?.Name, mode = _mode.ToString() };
    }

    private object RestartFromHttp()
    {
        _trainer ??= FindFirstHumanController();
        _activeSpot ??= _spotStore.All
            .OrderBy(s => TrainingSpot.GetCategoryOrder(s.Category))
            .ThenBy(s => s.Team)
            .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        RestartRound();
        return new { ok = true, attempts = _attempts, spot = _activeSpot?.Name };
    }

    private object NextSpotFromHttp()
    {
        var human = FindFirstHumanController();
        if (human == null) return new { ok = false, error = "No human player connected" };
        StartNextSpot(human);
        return new { ok = true, spot = _activeSpot?.Name };
    }

    private object StopFromHttp()
    {
        StopTraining(silent: false);
        return new { ok = true };
    }

    private object ToggleMenuFromHttp()
    {
        var human = FindFirstHumanController();
        if (human == null) return new { ok = false, error = "No human player connected" };
        ToggleInGameMenu(human);
        return new
        {
            ok = true,
            player = human.PlayerName,
            slot = human.Slot,
            hasBootstrap = _inGameMenu?.HasBootstrap(human.Slot) ?? false,
            isOpen = _inGameMenu?.IsOpen(human.Slot) ?? false
        };
    }

    private object SetBindsFromHttp(string? menuKey, string? restartKey)
    {
        var human = FindFirstHumanController();
        if (!string.IsNullOrWhiteSpace(menuKey)) _bindStore.SetMenuKey(menuKey);
        if (!string.IsNullOrWhiteSpace(restartKey)) _bindStore.SetRestartKey(restartKey);

        if (human != null)
        {
            try
            {
                Server.ClientCommand(human.Slot, $"bind {_bindStore.Current.MenuKey} \"say /dtm\"");
                Server.ClientCommand(human.Slot, $"bind {_bindStore.Current.RestartKey} \"say /dtr\"");
            }
            catch { }
            RefreshInGameMenu(human);
            UpdateMiniHud(human);
        }

        return new
        {
            ok = true,
            menuKey = _bindStore.Current.MenuKey,
            restartKey = _bindStore.Current.RestartKey,
            command = _bindStore.BuildBindCommandString()
        };
    }

    private object SetLanguageFromHttp(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || !_i18n.HasLanguage(value))
        {
            return new
            {
                ok = false,
                error = $"Unknown language '{value}'. Available: {_i18n.GetAvailableCodesText()}"
            };
        }

        var human = FindFirstHumanController();
        if (human != null)
        {
            ApplyLanguageChange(human, value, announceInChat: false);
        }
        else
        {
            _i18n.SetDefaultLanguage(value);
        }

        string activeCode = human != null ? _i18n.GetPlayerLanguage(human) : _i18n.DefaultLanguage;
        var meta = _i18n.GetMeta(activeCode);
        return new
        {
            ok = true,
            language = meta.Code,
            name = meta.Name,
            available = _i18n.AvailableLocales
        };
    }

    private object SetModeFromHttp(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || !Enum.TryParse<TargetMode>(value, true, out var parsed))
            return new { ok = false, error = "Invalid mode (static|strafe|random)" };

        _mode = parsed;
        Log($"[UI] Mode -> {_mode}");
        if (_roundActive) RestartRound();
        return new { ok = true, mode = _mode.ToString() };
    }

    private object SetZoneFromHttp(string? value)
    {
        var v = (value ?? "").ToLowerInvariant();
        if (v == "any") _strictZone = false;
        else if (v == "strict") _strictZone = true;
        else return new { ok = false, error = "Invalid zone mode (any|strict)" };

        Log($"[UI] Zone -> {(_strictZone ? "strict" : "any")}");
        return new { ok = true, strictZone = _strictZone };
    }

    private object SetKitFromHttp(string? value)
    {
        var v = (value ?? "").ToLowerInvariant();
        if (v == "lane") _laneKit = true;
        else if (v == "full") _laneKit = false;
        else return new { ok = false, error = "Invalid kit (lane|full)" };

        var human = FindFirstHumanController();
        if (human != null) SetupDoorman(human);
        Log($"[UI] Kit -> {(_laneKit ? "lane" : "full")}");
        return new { ok = true, laneKit = _laneKit };
    }

    private bool DeleteSpotSafe(string name, bool customOnly, CCitadelPlayerController? initiator)
    {
        var spot = _spotStore.Get(name);
        if (spot == null) return false;
        if (customOnly && !string.Equals(spot.Category, "custom", StringComparison.OrdinalIgnoreCase)) return false;

        if (!_spotStore.DeleteSpot(spot.Name)) return false;

        if (_activeSpot != null && _activeSpot.Name.Equals(spot.Name, StringComparison.OrdinalIgnoreCase))
        {
            _activeSpot = null;
            StopTraining(silent: true);
        }

        if (_draftSpot != null && _draftSpot.Name.Equals(spot.Name, StringComparison.OrdinalIgnoreCase))
        {
            _draftSpot = null;
            _draftStatusKey = "draft.idle";
            _draftStatusArgs = Array.Empty<(string, object?)>();
        }

        Log($"[DoorTraining] Deleted spot '{spot.Name}' (customOnly={customOnly})");

        var viewer = initiator ?? FindFirstHumanController();
        if (viewer != null)
        {
            RefreshInGameMenu(viewer);
            UpdateMiniHud(viewer);
        }

        return true;
    }

    private object DeleteSpotFromHttp(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return new { ok = false, error = "Spot name required" };
        var ok = DeleteSpotSafe(name, customOnly: false, initiator: null);
        return new { ok, error = ok ? null : "Spot not found" };
    }

    private object GenerateSpotsFromHttp()
    {
        var report = SpotGenerator.GenerateMidtownSpots();
        _spotStore.ReplaceAutoGeneratedSpots(report.Spots);
        Log($"[SpotGenerator] Generated {report.SpotsGenerated} spots (Amber={report.AmberSpots}, Sapphire={report.SapphireSpots}, CrossWalker={report.CrossWalkerSpots}, ExitDoor={report.SpotsWithExitDoor})");
        return new
        {
            ok = true,
            report.ObjectivesFound,
            report.RoadAnchorsFound,
            report.CandidatesTested,
            report.SpotsGenerated,
            report.AmberSpots,
            report.SapphireSpots,
            report.CrossWalkerSpots,
            report.PatronSpawnSpots,
            report.SpotsWithExitDoor,
            spotNames = report.Spots.Select(s => s.Name).ToList(),
            report.Notes
        };
    }

    private object CaptureSpotStepFromHttp(string? step, string? name, string? radiusStr)
    {
        var human = FindFirstHumanController();
        string lang = _i18n.GetPlayerLanguage(human);
        var pawn = human?.GetHeroPawn();
        if (human == null || pawn == null || !pawn.IsValid)
            return new { ok = false, error = _i18n.T(lang, "http.player_not_on_map") };

        var s = (step ?? "").ToLowerInvariant();
        var spotName = string.IsNullOrWhiteSpace(name) ? "custom1" : name.Trim();
        var pos = pawn.Position;
        var ang = pawn.EyeAngles;

        if (_draftSpot == null || !_draftSpot.Name.Equals(spotName, StringComparison.OrdinalIgnoreCase))
        {
            _draftSpot = _spotStore.Get(spotName) ?? new TrainingSpot { Name = spotName };
        }

        switch (s)
        {
            case "player":
                _draftSpot.PlayerPos = new Vec3Dto(pos);
                _draftSpot.PlayerAngles = new Vec3Dto(ang);
                return new { ok = true, message = _i18n.T(lang, "http.cap_player", ("name", spotName), ("pos", _draftSpot.PlayerPos)) };
            case "target":
                _draftSpot.TargetPos = new Vec3Dto(pos);
                return new { ok = true, message = _i18n.T(lang, "http.cap_target", ("name", spotName), ("pos", _draftSpot.TargetPos)) };
            case "strafe":
                _draftSpot.TargetStrafePos = new Vec3Dto(pos);
                return new { ok = true, message = _i18n.T(lang, "http.cap_strafe", ("name", spotName), ("pos", _draftSpot.TargetStrafePos)) };
            case "zone":
                _draftSpot.ExitZoneCenter = new Vec3Dto(pos);
                if (float.TryParse(radiusStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var r) && r > 50f) _draftSpot.ExitZoneRadius = r;
                return new { ok = true, message = _i18n.T(lang, "http.cap_zone", ("name", spotName), ("pos", _draftSpot.ExitZoneCenter), ("radius", _draftSpot.ExitZoneRadius.ToString("F0", CultureInfo.InvariantCulture))) };
            case "save":
                _spotStore.SaveSpot(_draftSpot);
                Log($"[UI] Saved spot '{_draftSpot.Name}'");
                return new { ok = true, message = _i18n.T(lang, "http.cap_saved", ("name", _draftSpot.Name)) };
            default:
                return new { ok = false, error = $"Unknown capture step: {s}" };
        }
    }

    private static CCitadelPlayerController? FindFirstHumanController()
    {
        foreach (var ctrl in Players.GetAllControllers())
        {
            var pawn = ctrl.GetHeroPawn();
            if (pawn != null && pawn.IsValid && !pawn.IsBot)
                return ctrl;
        }
        return Players.GetAllControllers().FirstOrDefault();
    }
}
