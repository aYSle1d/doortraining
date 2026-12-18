param(
    [string]$DeadlockDir = "D:\Steam\steamapps\common\Deadlock",
    [int]$Port = 27067,
    [string]$Map = "dl_midtown"
)

$ErrorActionPreference = "Stop"
$projectRoot = Split-Path -Parent $PSScriptRoot
$gameDir     = Join-Path $DeadlockDir "game"
$win64Dir    = Join-Path $gameDir "bin\win64"
$cfgDir      = Join-Path $gameDir "citadel\cfg"
$pluginsDir  = Join-Path $win64Dir "managed\plugins"
$pluginDll   = Join-Path $pluginsDir "DoorTraining.dll"
$deadworksExe = Join-Path $win64Dir "deadworks.exe"

Write-Host "=========================================" -ForegroundColor Yellow
Write-Host "   DoorTraining — 1-Click Launcher" -ForegroundColor Yellow
Write-Host "=========================================" -ForegroundColor Yellow
Write-Host ""

# 1. Ensure plugin DLL is built & deployed
if (-not (Test-Path $pluginDll)) {
    Write-Host "[1/6] DoorTraining.dll not found — building plugin..." -ForegroundColor Cyan
    & dotnet build (Join-Path $projectRoot "src\DoorTraining\DoorTraining.csproj") -c Release
    if ($LASTEXITCODE -ne 0) { throw "Build failed!" }
} else {
    Write-Host "[1/6] Plugin DoorTraining.dll ready." -ForegroundColor Green
}

# 2. Skip autoexec.cfg (autoexec bind calls can crash client.dll during early boot);
#    instead we copy "exec doortraining_binds; connect 127.0.0.1:$Port" straight to clipboard!
Write-Host "[2/6] Keybinds config ready (cfg/doortraining_binds.cfg)." -ForegroundColor Green

# 3. If Deadlock is NOT running, stop any old stale deadworks.exe first so we start on a fresh clean map
$dlRunning = Get-Process -Name deadlock -ErrorAction SilentlyContinue
$dwRunning = Get-Process -Name deadworks -ErrorAction SilentlyContinue
if (-not $dlRunning -and $dwRunning) {
    Write-Host "[3/6] Stopping stale deadworks.exe (PID $($dwRunning.Id)) for a fresh session..." -ForegroundColor Cyan
    Stop-Process -Id $dwRunning.Id -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 1
    $dwRunning = $null
}

if (-not $dlRunning -and -not $dwRunning) {
    Write-Host "[3/6] Enabling Panorama HUD in gameinfo.gi..." -ForegroundColor Cyan
    & powershell -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot "gameinfo-tool.ps1") -Action enable -DeadlockGameDir $gameDir
} else {
    Write-Host "[3/6] Skipping gameinfo.gi patch (Deadlock already running)." -ForegroundColor DarkYellow
}

# 4. Start Deadworks dedicated server if not already running
if (-not $dwRunning) {
    if (-not (Test-Path $deadworksExe)) {
        throw "deadworks.exe not found at $deadworksExe"
    }
    Write-Host "[4/6] Starting Deadworks server ($Map, port $Port)..." -ForegroundColor Cyan
    $dwArgs = "-dedicated -console -dev -insecure -allow_no_lobby_connect -usercon +sv_hibernate_when_empty 0 +net_limit_sv_message_process_time_ms_drop_burst 5000 +net_limit_sv_message_process_time_ms_drop_rate 5000 +tv_citadel_auto_record 0 +spec_replay_enable 0 +tv_enable 0 +citadel_upload_replay_enabled 0 +hostport $Port +map $Map"
    Start-Process -FilePath $deadworksExe -ArgumentList $dwArgs -WorkingDirectory $win64Dir
} else {
    Write-Host "[4/6] Deadworks server already running (PID $($dwRunning.Id))." -ForegroundColor Green
}

# 5. Wait for HTTP bridge / plugin to come online (up to 45s)
Write-Host "[5/6] Waiting for DoorTraining server & plugin to initialize..." -ForegroundColor Cyan
$ready = $false
for ($i = 0; $i -lt 45; $i++) {
    try {
        $health = Invoke-RestMethod -Uri "http://127.0.0.1:27099/health" -TimeoutSec 2
        if ($health.ok) {
            Write-Host "      Server ONLINE! Map: $($health.map) | Spots: $($health.spotsCount)" -ForegroundColor Green
            $ready = $true
            break
        }
    } catch {
        Start-Sleep -Seconds 1
    }
}
if (-not $ready) {
    Write-Warning "Server did not respond on http://127.0.0.1:27099/health within 45s. Check the deadworks console window."
}

# 6. Start Hotkey Listener + connect Deadlock automatically (no browser web menu!)
Write-Host "[6/6] Starting DoorTraining Hotkey Listener & connecting Deadlock..." -ForegroundColor Cyan
$hotkeyScript = Join-Path $PSScriptRoot "hotkey-listener.ps1"
Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" | Where-Object { $_.CommandLine -like '*hotkey-listener.ps1*' } | ForEach-Object {
    Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue
}
Start-Process -FilePath "powershell.exe" -ArgumentList "-WindowStyle Minimized -ExecutionPolicy Bypass -File `"$hotkeyScript`"" -WindowStyle Minimized

$connectCmd = "connect 127.0.0.1:$Port"
Set-Clipboard -Value $connectCmd

Write-Host "      Connecting Deadlock automatically via steam://connect/127.0.0.1:$Port ..." -ForegroundColor Green
Start-Process "steam://connect/127.0.0.1:$Port"
Write-Host "      (Fallback copied to clipboard if needed: $connectCmd)" -ForegroundColor DarkGray

Write-Host ""
Write-Host "All set! In-game HUD menu: [M] | Quick restart: [V] (or your custom binds)." -ForegroundColor Green
