using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DoorTraining.App.Models;
using Microsoft.Win32;

namespace DoorTraining.App.Services;

public sealed class AppSettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public string DataDirectory { get; }
    private readonly string _settingsPath;

    public AppSettings Current { get; private set; } = new();

    public AppSettingsService()
    {
        DataDirectory = ResolveWritableDataDirectory();
        _settingsPath = Path.Combine(DataDirectory, "app_settings.json");
        Load();
    }

    public void Load()
    {
        if (File.Exists(_settingsPath))
        {
            try
            {
                var json = File.ReadAllText(_settingsPath, Encoding.UTF8);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded != null) Current = loaded;
            }
            catch { }
        }

        if (string.IsNullOrWhiteSpace(Current.DeadlockDir) || !IsValidDeadlockDir(Current.DeadlockDir))
        {
            var detected = AutoDetectDeadlockDir();
            if (!string.IsNullOrEmpty(detected))
            {
                Current.DeadlockDir = detected;
            }
        }

        if (Current.Port is < 1024 or > 65535) Current.Port = 27067;
        if (string.IsNullOrWhiteSpace(Current.Map)) Current.Map = "dl_midtown";
        if (string.IsNullOrWhiteSpace(Current.MenuKey)) Current.MenuKey = "m";
        if (string.IsNullOrWhiteSpace(Current.RestartKey)) Current.RestartKey = "v";

        if (string.IsNullOrWhiteSpace(Current.Language))
        {
            Current.Language = AppLocalizationService.Instance.DetectSystemLanguage();
        }

        AppLocalizationService.Instance.SetLanguage(Current.Language);
        Save();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(DataDirectory);
            File.WriteAllText(_settingsPath, JsonSerializer.Serialize(Current, JsonOptions), new UTF8Encoding(false));
        }
        catch { }
    }

    public static bool IsValidDeadlockDir(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return false;
        return File.Exists(Path.Combine(dir, "game", "citadel", "gameinfo.gi"))
            || File.Exists(Path.Combine(dir, "game", "bin", "win64", "deadlock.exe"));
    }

    public static string? AutoDetectDeadlockDir()
    {
        var candidates = new List<string>();

        // 1. Check Steam Registry
        string? steamPath = null;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            steamPath = key?.GetValue("SteamPath") as string ?? key?.GetValue("SteamExe") as string;
            if (!string.IsNullOrEmpty(steamPath) && steamPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                steamPath = Path.GetDirectoryName(steamPath);
            }
        }
        catch { }

        if (!string.IsNullOrWhiteSpace(steamPath))
        {
            steamPath = steamPath.Replace('/', '\\');
            candidates.Add(Path.Combine(steamPath, "steamapps", "common", "Deadlock"));

            // Parse libraryfolders.vdf for additional Steam library drives
            var vdfPath = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdfPath))
            {
                try
                {
                    var text = File.ReadAllText(vdfPath, Encoding.UTF8);
                    foreach (Match m in Regex.Matches(text, "\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase))
                    {
                        var libPath = m.Groups[1].Value.Replace(@"\\", @"\").Replace('/', '\\');
                        candidates.Add(Path.Combine(libPath, "steamapps", "common", "Deadlock"));
                    }
                }
                catch { }
            }
        }

        // 2. Common fallback paths across drives
        foreach (var drive in new[] { "C", "D", "E", "F", "G" })
        {
            candidates.Add($@"{drive}:\Steam\steamapps\common\Deadlock");
            candidates.Add($@"{drive}:\SteamLibrary\steamapps\common\Deadlock");
            candidates.Add($@"{drive}:\Program Files (x86)\Steam\steamapps\common\Deadlock");
            candidates.Add($@"{drive}:\Games\Steam\steamapps\common\Deadlock");
        }

        foreach (var c in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (IsValidDeadlockDir(c)) return c;
        }

        return null;
    }

    private static string ResolveWritableDataDirectory()
    {
        // Prefer portable "data" folder next to executable if writable
        var portableDir = Path.Combine(AppContext.BaseDirectory, "data");
        try
        {
            Directory.CreateDirectory(portableDir);
            var probe = Path.Combine(portableDir, ".write_test");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return portableDir;
        }
        catch
        {
            var appData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "DoorTraining");
            Directory.CreateDirectory(appData);
            return appData;
        }
    }
}
