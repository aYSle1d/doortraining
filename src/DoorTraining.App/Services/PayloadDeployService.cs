using System.Diagnostics;
using System.IO;
using DoorTraining.App.Models;

namespace DoorTraining.App.Services;

public static class PayloadDeployService
{
    public static EnvironmentCheck InspectEnvironment(string deadlockDir)
    {
        bool validDir = AppSettingsService.IsValidDeadlockDir(deadlockDir);
        string win64 = validDir ? Path.Combine(deadlockDir, "game", "bin", "win64") : "";
        string plugins = validDir ? Path.Combine(win64, "managed", "plugins") : "";
        string modsVpk = validDir ? Path.Combine(deadlockDir, "game", "citadel", "deadworks_mods", "pak01_dir.vpk") : "";
        var giStatus = validDir ? GameInfoService.GetStatus(deadlockDir) : new GameInfoStatus();

        return new EnvironmentCheck
        {
            DeadlockFound = validDir,
            DotNet10Installed = IsDotNet10RuntimeInstalled(),
            DeadworksInstalled = validDir
                && File.Exists(Path.Combine(win64, "deadworks.exe"))
                && File.Exists(Path.Combine(win64, "managed", "DeadworksManaged.dll")),
            PluginInstalled = validDir && File.Exists(Path.Combine(plugins, "DoorTraining.dll")),
            LocalesInstalled = validDir
                && File.Exists(Path.Combine(plugins, "locales", "en.json"))
                && File.Exists(Path.Combine(plugins, "locales", "ru.json")),
            UiBootstrapInstalled = validDir && File.Exists(modsVpk),
            HudPatched = giStatus.HudEnabled,
            DeadlockRunning = Process.GetProcessesByName("deadlock").Length > 0,
            ServerRunning = Process.GetProcessesByName("deadworks").Length > 0
        };
    }

    public static bool IsDotNet10RuntimeInstalled()
    {
        try
        {
            var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var sharedDir = Path.Combine(pf, "dotnet", "shared", "Microsoft.NETCore.App");
            if (Directory.Exists(sharedDir) &&
                Directory.GetDirectories(sharedDir, "10.*").Length > 0)
            {
                return true;
            }
        }
        catch { }

        return false;
    }

    /// <summary>
    /// Deploys Deadworks server runtime, DoorTraining.dll, locales, and initial spots JSON
    /// from either the portable "payload/" folder next to the exe OR the development repo structure.
    /// Never overwrites user's existing DoorTraining.spots.json / binds / lang files.
    /// </summary>
    public static (bool Ok, List<string> Logs) DeployAll(string deadlockDir)
    {
        var logs = new List<string>();
        if (!AppSettingsService.IsValidDeadlockDir(deadlockDir))
        {
            logs.Add($"Invalid Deadlock directory: '{deadlockDir}'");
            return (false, logs);
        }

        string gameDir = Path.Combine(deadlockDir, "game");
        string win64Dir = Path.Combine(gameDir, "bin", "win64");
        string pluginsDir = Path.Combine(win64Dir, "managed", "plugins");
        string localesDst = Path.Combine(pluginsDir, "locales");

        try
        {
            Directory.CreateDirectory(pluginsDir);
            Directory.CreateDirectory(localesDst);

            // 1. Deploy Deadworks runtime (deadworks.exe, managed/*.dll, citadel/cfg/deadworks_mem.jsonc)
            string? dwSource = FindFirstExistingDir(
                Path.Combine(AppContext.BaseDirectory, "payload", "deadworks", "game"),
                Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "vendor", "deadworks", "game"),
                Path.Combine(AppContext.BaseDirectory, "..", "vendor", "deadworks", "game"));

            if (dwSource != null)
            {
                int copied = CopyDirectoryRecursive(dwSource, gameDir, overwrite: true, skipLocked: true);
                logs.Add($"Synced Deadworks runtime ({copied} files) from '{dwSource}'.");
            }
            else
            {
                logs.Add("Deadworks payload folder not bundled (keeping existing installation).");
            }

            // 2. Deploy DoorTraining.dll (+ pdb if present)
            string? pluginDll = FindFirstExistingFile(
                Path.Combine(AppContext.BaseDirectory, "payload", "plugin", "DoorTraining.dll"),
                Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "DoorTraining", "bin", "Release", "net10.0", "DoorTraining.dll"),
                Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "DoorTraining", "bin", "Debug", "net10.0", "DoorTraining.dll"));

            if (pluginDll != null)
            {
                File.Copy(pluginDll, Path.Combine(pluginsDir, "DoorTraining.dll"), overwrite: true);
                var pdb = Path.ChangeExtension(pluginDll, ".pdb");
                if (File.Exists(pdb))
                {
                    try { File.Copy(pdb, Path.Combine(pluginsDir, "DoorTraining.pdb"), overwrite: true); } catch { }
                }
                logs.Add($"Deployed DoorTraining.dll to '{pluginsDir}'.");
            }
            else if (!File.Exists(Path.Combine(pluginsDir, "DoorTraining.dll")))
            {
                logs.Add("DoorTraining.dll not found in payload or build output!");
                return (false, logs);
            }

            // 3. Deploy locales/*.json
            string? localesSrc = FindFirstExistingDir(
                Path.Combine(AppContext.BaseDirectory, "payload", "plugin", "locales"),
                Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "DoorTraining", "Locales"));

            if (localesSrc != null)
            {
                int locCount = 0;
                foreach (var file in Directory.GetFiles(localesSrc, "*.json"))
                {
                    File.Copy(file, Path.Combine(localesDst, Path.GetFileName(file)), overwrite: true);
                    locCount++;
                }
                logs.Add($"Deployed {locCount} locale file(s) to '{localesDst}'.");
            }

            // 4. Deploy official Deadworks Panorama UI Bootstrap (pak01_dir.vpk) into citadel/deadworks_mods/
            string modsDir = Path.Combine(gameDir, "citadel", "deadworks_mods");
            Directory.CreateDirectory(modsDir);
            string vpkDst = Path.Combine(modsDir, "pak01_dir.vpk");
            if (!File.Exists(vpkDst))
            {
                string? vpkSrc = FindFirstExistingFile(
                    Path.Combine(AppContext.BaseDirectory, "payload", "deadworks_mods", "pak01_dir.vpk"),
                    Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "vendor", "deadworks_bootstrap", "pak01_dir.vpk"),
                    Path.Combine(AppContext.BaseDirectory, "..", "vendor", "deadworks_bootstrap", "pak01_dir.vpk"));

                if (vpkSrc != null)
                {
                    File.Copy(vpkSrc, vpkDst, overwrite: false);
                    logs.Add("Installed Deadworks Panorama UI Bootstrap (citadel/deadworks_mods/pak01_dir.vpk).");
                }
            }

            // 5. Deploy pre-verified default DoorTraining.spots.json ONLY if user doesn't have one yet
            string spotsDst = Path.Combine(win64Dir, "DoorTraining.spots.json");
            if (!File.Exists(spotsDst))
            {
                string? spotsSrc = FindFirstExistingFile(
                    Path.Combine(AppContext.BaseDirectory, "payload", "DoorTraining.spots.json"));
                if (spotsSrc != null)
                {
                    File.Copy(spotsSrc, spotsDst, overwrite: false);
                    logs.Add("Installed pre-verified 3D spots pack (DoorTraining.spots.json).");
                }
            }

            return (true, logs);
        }
        catch (Exception ex)
        {
            logs.Add($"Deploy error: {ex.Message}");
            return (false, logs);
        }
    }

    private static string? FindFirstExistingDir(params string[] paths)
    {
        foreach (var p in paths)
        {
            try
            {
                var full = Path.GetFullPath(p);
                if (Directory.Exists(full)) return full;
            }
            catch { }
        }
        return null;
    }

    private static string? FindFirstExistingFile(params string[] paths)
    {
        foreach (var p in paths)
        {
            try
            {
                var full = Path.GetFullPath(p);
                if (File.Exists(full)) return full;
            }
            catch { }
        }
        return null;
    }

    private static int CopyDirectoryRecursive(string srcDir, string dstDir, bool overwrite, bool skipLocked)
    {
        int count = 0;
        Directory.CreateDirectory(dstDir);

        foreach (var file in Directory.GetFiles(srcDir))
        {
            var dest = Path.Combine(dstDir, Path.GetFileName(file));
            try
            {
                if (overwrite || !File.Exists(dest))
                {
                    File.Copy(file, dest, overwrite: true);
                    count++;
                }
            }
            catch when (skipLocked && File.Exists(dest))
            {
                // Ignore if deadworks.exe is currently running and holding the lock
            }
        }

        foreach (var sub in Directory.GetDirectories(srcDir))
        {
            count += CopyDirectoryRecursive(sub, Path.Combine(dstDir, Path.GetFileName(sub)), overwrite, skipLocked);
        }

        return count;
    }
}
