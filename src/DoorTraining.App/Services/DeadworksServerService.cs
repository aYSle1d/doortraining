using System.Diagnostics;
using System.IO;
using DoorTraining.App.Models;

namespace DoorTraining.App.Services;

public sealed class DeadworksServerService
{
    public event Action<string>? OnLog;

    public async Task<(bool Ok, string Message)> LaunchFullTrainingAsync(
        AppSettings settings,
        BridgeClient bridge,
        CancellationToken ct = default)
    {
        if (!AppSettingsService.IsValidDeadlockDir(settings.DeadlockDir))
        {
            return (false, "Deadlock folder is not configured or invalid.");
        }

        // 1. Ensure .NET 10 Runtime (required by deadworks.exe) & Deadworks + Plugin + UI Bootstrap are installed
        var env = PayloadDeployService.InspectEnvironment(settings.DeadlockDir);
        if (!env.DotNet10Installed)
        {
            return (false, AppLocalizationService.Instance["msg.dotnet10_missing"]);
        }

        if (!env.DeadworksInstalled || !env.PluginInstalled || !env.LocalesInstalled || !env.UiBootstrapInstalled)
        {
            Log("[1/5] Deploying Deadworks server, DoorTraining plugin & Panorama UI Bootstrap...");
            var (deployOk, deployLogs) = PayloadDeployService.DeployAll(settings.DeadlockDir);
            foreach (var l in deployLogs) Log("      " + l);
            if (!deployOk) return (false, "Failed to deploy Deadworks / DoorTraining files.");
        }
        else
        {
            Log("[1/5] Deadworks, DoorTraining plugin & UI Bootstrap ready.");
        }

        // 2. If Deadlock is NOT running, restart any stale deadworks.exe so we get a fresh clean session
        bool dlRunning = Process.GetProcessesByName("deadlock").Length > 0;
        var dwProcs = Process.GetProcessesByName("deadworks");
        if (!dlRunning && dwProcs.Length > 0)
        {
            Log("[2/5] Stopping stale deadworks.exe for a fresh clean map...");
            StopServerProcesses();
            await Task.Delay(1000, ct);
            dwProcs = Array.Empty<Process>();
        }

        // 3. Patch gameinfo.gi for Panorama HUD (only if Deadlock isn't running, otherwise gameinfo.gi is already loaded)
        if (!dlRunning)
        {
            Log("[3/5] Enabling Panorama HUD in gameinfo.gi...");
            var (hudOk, hudMsg) = GameInfoService.EnableHud(settings.DeadlockDir);
            Log("      " + hudMsg);
            if (!hudOk) return (false, hudMsg);
        }
        else
        {
            Log("[3/5] Deadlock is already running — keeping current gameinfo.gi.");
        }

        // 4. Start deadworks.exe if not running
        if (dwProcs.Length == 0)
        {
            string win64Dir = Path.Combine(settings.DeadlockDir, "game", "bin", "win64");
            string deadworksExe = Path.Combine(win64Dir, "deadworks.exe");
            if (!File.Exists(deadworksExe))
            {
                return (false, $"deadworks.exe not found at {deadworksExe}");
            }

            string map = string.IsNullOrWhiteSpace(settings.Map) ? "dl_midtown" : settings.Map.Trim();
            int port = settings.Port is >= 1024 and <= 65535 ? settings.Port : 27067;

            string args =
                $"-dedicated -console -dev -insecure -allow_no_lobby_connect -usercon " +
                $"+sv_hibernate_when_empty 0 " +
                $"+net_limit_sv_message_process_time_ms_drop_burst 5000 " +
                $"+net_limit_sv_message_process_time_ms_drop_rate 5000 " +
                $"+tv_citadel_auto_record 0 +spec_replay_enable 0 +tv_enable 0 +citadel_upload_replay_enabled 0 " +
                $"+hostport {port} +map {map}";

            Log($"[4/5] Starting Deadworks server ({map}, port {port})...");
            var psi = new ProcessStartInfo
            {
                FileName = deadworksExe,
                Arguments = args,
                WorkingDirectory = win64Dir,
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Minimized
            };
            Process.Start(psi);
        }
        else
        {
            Log("[4/5] Deadworks server already running.");
        }

        // 5. Wait for DoorTraining HTTP bridge (/health) up to 45s
        Log("[5/5] Waiting for DoorTraining server & plugin to initialize...");
        HealthResponse? health = null;
        for (int i = 0; i < 45; i++)
        {
            ct.ThrowIfCancellationRequested();
            health = await bridge.GetHealthAsync(ct);
            if (health is { Ok: true })
            {
                Log($"      Server ONLINE! Map: {health.Map} | Spots: {health.SpotsCount}");
                break;
            }
            await Task.Delay(1000, ct);
        }

        if (health is not { Ok: true })
        {
            return (false, "Server did not respond on http://127.0.0.1:27099/health within 45s. Check deadworks console.");
        }

        // Sync preferred language & binds from Desktop App into plugin
        if (!string.IsNullOrWhiteSpace(settings.Language))
        {
            await bridge.SetLanguageAsync(settings.Language, ct);
        }
        await bridge.SetBindsAsync(settings.MenuKey, settings.RestartKey, ct);

        // Auto-connect Deadlock via steam://connect
        ConnectDeadlock(settings.Port);
        return (true, $"Server ONLINE on port {settings.Port}.");
    }

    public void ConnectDeadlock(int port)
    {
        string connectCmd = $"connect 127.0.0.1:{port}";
        try
        {
            System.Windows.Clipboard.SetText(connectCmd);
        }
        catch { }

        Log($"Connecting Deadlock via steam://connect/127.0.0.1:{port} (fallback copied: {connectCmd})");
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = $"steam://connect/127.0.0.1:{port}",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Log($"Could not launch steam://connect URL: {ex.Message}");
        }
    }

    public (bool Ok, string Message) StopAndRestoreVanilla(string deadlockDir)
    {
        Log("Stopping Deadworks server...");
        StopServerProcesses();

        if (!AppSettingsService.IsValidDeadlockDir(deadlockDir))
            return (true, "Server stopped.");

        var (ok, msg) = GameInfoService.RestoreVanilla(deadlockDir);
        Log(msg);
        return (ok, msg);
    }

    public static void StopServerProcesses()
    {
        foreach (var proc in Process.GetProcessesByName("deadworks"))
        {
            try
            {
                proc.Kill(entireProcessTree: true);
                proc.WaitForExit(3000);
            }
            catch { }
            finally { proc.Dispose(); }
        }
    }

    private void Log(string msg) => OnLog?.Invoke($"{DateTime.Now:HH:mm:ss} [Launcher] {msg}");
}
