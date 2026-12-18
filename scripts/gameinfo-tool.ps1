param(
    [Parameter(Mandatory=$true)]
    [ValidateSet("enable", "disable", "status")]
    [string]$Action,
    [string]$DeadlockGameDir = "D:\Steam\steamapps\common\Deadlock\game"
)

$giPath = Join-Path $DeadlockGameDir "citadel\gameinfo.gi"
$bakPath = Join-Path $DeadlockGameDir "citadel\gameinfo.gi.doortraining.bak"

$startMarker = "// DoorTraining UI - Start"
$endMarker   = "// DoorTraining UI - End"

if (-not (Test-Path $giPath)) {
    Write-Error "gameinfo.gi not found at $giPath"
    exit 1
}

$content = Get-Content -Path $giPath -Raw

if ($Action -eq "status") {
    $hasBlock = $content.Contains($startMarker)
    $hasMods  = $content -match 'citadel/deadworks_mods'
    Write-Output "gameinfo.gi: $giPath"
    Write-Output "DoorTraining block present: $hasBlock"
    Write-Output "deadworks_mods mounted:     $hasMods"
    exit 0
}

# Remove any existing DoorTraining block first (idempotent)
$pattern = "(?ms)[ \t]*// DoorTraining UI - Start.*?// DoorTraining UI - End\r?\n?"
$cleaned = [regex]::Replace($content, $pattern, "")

if ($Action -eq "disable") {
    try {
        [System.IO.File]::WriteAllText($giPath, $cleaned, [System.Text.UTF8Encoding]::new($false))
        Write-Output "[DoorTraining] Removed HUD block from gameinfo.gi (vanilla restored)."
        exit 0
    } catch {
        Write-Error "[DoorTraining] Failed to write gameinfo.gi — close Deadlock and deadworks.exe first!"
        exit 1
    }
}

# Action == enable
if (-not (Test-Path $bakPath)) {
    Copy-Item -Path $giPath -Destination $bakPath
    Write-Output "[DoorTraining] Created backup: $bakPath"
}

# Ensure directories exist
New-Item -ItemType Directory -Force -Path (Join-Path $DeadlockGameDir "citadel\deadworks_mods") | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $DeadlockGameDir "citadel\deadworks_addons") | Out-Null

# Insert our block right before "Game				citadel" inside SearchPaths
$nl = if ($cleaned.Contains("`r`n")) { "`r`n" } else { "`n" }
$block = @(
    "`t`t`t$startMarker",
    "`t`t`tGame`t`t`t`tcitadel/deadworks_mods",
    "`t`t`tMod`t`t`t`t`tcitadel",
    "`t`t`tWrite`t`t`t`tcitadel",
    "`t`t`taddonroot`t`t`tcitadel/deadworks_addons",
    "`t`t`t$endMarker"
) -join $nl

$targetRegex = '([ \t]*Game[ \t]+citadel\r?\n)'
if ($cleaned -notmatch $targetRegex) {
    Write-Error "Could not locate 'Game citadel' inside SearchPaths in gameinfo.gi"
    exit 1
}

$patched = [regex]::Replace($cleaned, $targetRegex, "$block$nl`$1", 1)
try {
    [System.IO.File]::WriteAllText($giPath, $patched, [System.Text.UTF8Encoding]::new($false))
    Write-Output "[DoorTraining] Enabled Panorama HUD mount in gameinfo.gi (UTF-8 without BOM)! Now launch start-server.bat and Deadlock."
} catch {
    Write-Error "[DoorTraining] Failed to write gameinfo.gi — close Deadlock and deadworks.exe first, then run enable-hud.bat again!"
    exit 1
}
