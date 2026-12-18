using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using DoorTraining.App.Models;

namespace DoorTraining.App.Services;

public static class GameInfoService
{
    private const string StartMarker = "// DoorTraining UI - Start";
    private const string EndMarker = "// DoorTraining UI - End";

    private static readonly Regex BlockRegex = new(
        @"(?ms)[ \t]*// DoorTraining UI - Start.*?// DoorTraining UI - End\r?\n?",
        RegexOptions.Compiled);

    private static readonly Regex TargetRegex = new(
        @"([ \t]*Game[ \t]+citadel\r?\n)",
        RegexOptions.Compiled);

    public static GameInfoStatus GetStatus(string deadlockDir)
    {
        var giPath = GetGameInfoPath(deadlockDir);
        var bakPath = giPath + ".doortraining.bak";

        if (string.IsNullOrWhiteSpace(deadlockDir) || !File.Exists(giPath))
        {
            return new GameInfoStatus { FileExists = false, FilePath = giPath };
        }

        try
        {
            var content = File.ReadAllText(giPath, Encoding.UTF8);
            return new GameInfoStatus
            {
                FileExists = true,
                FilePath = giPath,
                HudEnabled = content.Contains(StartMarker, StringComparison.Ordinal),
                BackupExists = File.Exists(bakPath)
            };
        }
        catch
        {
            return new GameInfoStatus { FileExists = true, FilePath = giPath };
        }
    }

    public static (bool Ok, string Message) EnableHud(string deadlockDir)
    {
        var giPath = GetGameInfoPath(deadlockDir);
        if (!File.Exists(giPath))
            return (false, $"gameinfo.gi not found at {giPath}");

        try
        {
            var bakPath = giPath + ".doortraining.bak";
            if (!File.Exists(bakPath))
            {
                File.Copy(giPath, bakPath, overwrite: false);
            }

            var gameDir = Path.Combine(deadlockDir, "game");
            Directory.CreateDirectory(Path.Combine(gameDir, "citadel", "deadworks_mods"));
            Directory.CreateDirectory(Path.Combine(gameDir, "citadel", "deadworks_addons"));

            var content = File.ReadAllText(giPath, Encoding.UTF8);
            var cleaned = BlockRegex.Replace(content, "");

            var nl = cleaned.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            var block = string.Join(nl,
                $"\t\t\t{StartMarker}",
                "\t\t\tGame\t\t\t\tcitadel/deadworks_mods",
                "\t\t\tMod\t\t\t\t\tcitadel",
                "\t\t\tWrite\t\t\t\tcitadel",
                "\t\t\taddonroot\t\t\tcitadel/deadworks_addons",
                $"\t\t\t{EndMarker}");

            if (!TargetRegex.IsMatch(cleaned))
                return (false, "Could not locate 'Game citadel' inside SearchPaths in gameinfo.gi");

            var patched = TargetRegex.Replace(cleaned, $"{block}{nl}$1", 1);

            // CRITICAL: Always UTF-8 WITHOUT BOM — Source 2 KeyValues parser crashes on BOM!
            File.WriteAllText(giPath, patched, new UTF8Encoding(false));
            return (true, "Panorama HUD mount enabled in gameinfo.gi (UTF-8 without BOM).");
        }
        catch (Exception ex)
        {
            return (false, $"Failed to write gameinfo.gi (close Deadlock & deadworks.exe first): {ex.Message}");
        }
    }

    public static (bool Ok, string Message) RestoreVanilla(string deadlockDir)
    {
        var giPath = GetGameInfoPath(deadlockDir);
        if (!File.Exists(giPath))
            return (false, $"gameinfo.gi not found at {giPath}");

        try
        {
            var content = File.ReadAllText(giPath, Encoding.UTF8);
            var cleaned = BlockRegex.Replace(content, "");
            File.WriteAllText(giPath, cleaned, new UTF8Encoding(false));
            return (true, "Removed DoorTraining HUD block from gameinfo.gi (vanilla restored).");
        }
        catch (Exception ex)
        {
            return (false, $"Failed to restore gameinfo.gi (close Deadlock & deadworks.exe first): {ex.Message}");
        }
    }

    private static string GetGameInfoPath(string deadlockDir) =>
        string.IsNullOrWhiteSpace(deadlockDir)
            ? ""
            : Path.Combine(deadlockDir, "game", "citadel", "gameinfo.gi");
}
