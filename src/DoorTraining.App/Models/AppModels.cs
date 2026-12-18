using System.Text.Json.Serialization;

namespace DoorTraining.App.Models;

public sealed class AppSettings
{
    public string DeadlockDir { get; set; } = "";
    public int Port { get; set; } = 27067;
    public string Map { get; set; } = "dl_midtown";
    public string Language { get; set; } = "";
    public string MenuKey { get; set; } = "m";
    public string RestartKey { get; set; } = "v";
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public bool AutoRestoreVanillaOnExit { get; set; } = false;
}

public sealed class SessionRecord
{
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public string SpotName { get; set; } = "";
    public string Mode { get; set; } = "Static";
    public int Attempts { get; set; }
    public int Successes { get; set; }
    public int BestStreak { get; set; }
    public float AvgTime { get; set; }
    public string Rank { get; set; } = "-";

    [JsonIgnore]
    public string LocalDateDisplay => TimestampUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");

    [JsonIgnore]
    public string WinRateDisplay => Attempts > 0 ? $"{(Successes * 100f / Attempts):F0}%" : "0%";

    [JsonIgnore]
    public string ScoreDisplay => $"{Successes}/{Attempts}";

    [JsonIgnore]
    public string AvgTimeDisplay => AvgTime > 0 ? $"{AvgTime:F2}s" : "-";
}

public sealed class Vec3Dto
{
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
}

public sealed class SpotDto
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public int Team { get; set; } = 2;
    public string Category { get; set; } = "custom";
    public bool GrantVortexWeb { get; set; }
    public Vec3Dto? PlayerPos { get; set; }
    public Vec3Dto? PlayerAngles { get; set; }
    public Vec3Dto? TargetPos { get; set; }
    public Vec3Dto? TargetStrafePos { get; set; }
    public List<Vec3Dto>? TargetRoute { get; set; }
    public Vec3Dto? ExitZoneCenter { get; set; }
    public float ExitZoneRadius { get; set; } = 450f;
    public Vec3Dto? ExitDoorCastPos { get; set; }
    public Vec3Dto? ExitDoorCastAngles { get; set; }

    [JsonIgnore]
    public bool IsCustom => string.Equals(Category, "custom", StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public string TeamCode => Team == 3 ? "SAP" : "AMB";

    [JsonIgnore]
    public string BadgesText
    {
        get
        {
            var parts = new List<string>();
            if (IsCustom) parts.Add("CUSTOM");
            if (GrantVortexWeb) parts.Add("+WEB");
            if (ExitDoorCastPos != null) parts.Add("+DOOR");
            return string.Join("  ", parts);
        }
    }

    public static int GetCategoryOrder(string? category) => (category ?? "").ToLowerInvariant() switch
    {
        "t1_front" => 0,
        "t1_behind" => 1,
        "walker_front" => 2,
        "walker_cross" => 3,
        "base" => 4,
        "patron_spawn" => 5,
        _ => 6
    };
}

public sealed class HealthResponse
{
    public bool Ok { get; set; }
    public string? Plugin { get; set; }
    public string? Map { get; set; }
    public float CurTime { get; set; }
    public int SpotsCount { get; set; }
}

public sealed class StateResponse
{
    public bool Ok { get; set; }
    public string? Map { get; set; }
    public float CurTime { get; set; }
    public TrainingStateDto? Training { get; set; }
    public BindsDto? Binds { get; set; }
    public LocalizationStateDto? Localization { get; set; }
    public List<PlayerDto>? Players { get; set; }
}

public sealed class TrainingStateDto
{
    public bool Active { get; set; }
    public bool Completed { get; set; }
    public bool AwaitingChoice { get; set; }
    public string? LastGrade { get; set; }
    public float LastTime { get; set; }
    public string? NextSpot { get; set; }
    public string? Spot { get; set; }
    public string? Mode { get; set; }
    public string? ActiveBehavior { get; set; }
    public bool StrictZone { get; set; }
    public bool LaneKit { get; set; }
    public int Attempts { get; set; }
    public int Successes { get; set; }
    public int Streak { get; set; }
    public int BestStreak { get; set; }
    public float AvgTime { get; set; }
    public string? Rank { get; set; }
}

public sealed class BindsDto
{
    public string MenuKey { get; set; } = "m";
    public string RestartKey { get; set; } = "v";
    public string Command { get; set; } = "";
}

public sealed class LocaleMetaDto
{
    public string Code { get; set; } = "en";
    public string Name { get; set; } = "English";
    public string ShortName { get; set; } = "EN";
}

public sealed class LocalizationStateDto
{
    public string? Language { get; set; }
    public string? DefaultLanguage { get; set; }
    public List<LocaleMetaDto>? Available { get; set; }
}

public sealed class PlayerDto
{
    public int Slot { get; set; }
    public string? Name { get; set; }
    public bool HasUiBootstrap { get; set; }
    public bool IsBot { get; set; }
    public int Team { get; set; }
    public bool HasPawn { get; set; }
}

public sealed class SpotsResponse
{
    public bool Ok { get; set; }
    public List<SpotDto>? Spots { get; set; }
}

public sealed class LogsResponse
{
    public bool Ok { get; set; }
    public List<string>? Logs { get; set; }
}

public sealed class CmdResponse
{
    public bool Ok { get; set; }
    public string? Command { get; set; }
    public List<string>? Output { get; set; }
    public string? Error { get; set; }
}

public sealed class GameInfoStatus
{
    public bool FileExists { get; set; }
    public bool HudEnabled { get; set; }
    public bool BackupExists { get; set; }
    public string FilePath { get; set; } = "";
}

public sealed class EnvironmentCheck
{
    public bool DeadlockFound { get; set; }
    public bool DotNet10Installed { get; set; }
    public bool DeadworksInstalled { get; set; }
    public bool PluginInstalled { get; set; }
    public bool LocalesInstalled { get; set; }
    public bool UiBootstrapInstalled { get; set; }
    public bool HudPatched { get; set; }
    public bool DeadlockRunning { get; set; }
    public bool ServerRunning { get; set; }
}
