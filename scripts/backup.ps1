param(
    [string]$ProjectRoot = "D:\Doortraining",
    [string]$BackupRoot  = "D:\Doortraining_Backups",
    [string]$DeadlockGameDir = "D:\Steam\steamapps\common\Deadlock\game"
)

$ErrorActionPreference = "Stop"
$stamp = Get-Date -Format "yyyy-MM-dd_HH-mm-ss"
$dest  = Join-Path $BackupRoot "backup_$stamp"

New-Item -ItemType Directory -Force -Path $dest | Out-Null

# 1. Copy docs, scripts, root batch files, .gitignore
foreach ($dir in @("docs", "scripts")) {
    $srcDir = Join-Path $ProjectRoot $dir
    if (Test-Path $srcDir) {
        Copy-Item -Path $srcDir -Destination (Join-Path $dest $dir) -Recurse -Force
    }
}

Get-ChildItem -Path $ProjectRoot -File | Where-Object { $_.Extension -in @('.bat', '.md', '.gitignore') -or $_.Name -eq '.gitignore' } | ForEach-Object {
    Copy-Item -Path $_.FullName -Destination $dest -Force
}

# 2. Copy src excluding bin/ and obj/
$srcRoot = Join-Path $ProjectRoot "src"
if (Test-Path $srcRoot) {
    Get-ChildItem -Path $srcRoot -Recurse -File | Where-Object {
        $_.FullName -notmatch '\\(bin|obj)\\'
    } | ForEach-Object {
        $rel = $_.FullName.Substring($ProjectRoot.Length).TrimStart('\')
        $targetFile = Join-Path $dest $rel
        $targetDir  = Split-Path -Parent $targetFile
        New-Item -ItemType Directory -Force -Path $targetDir | Out-Null
        Copy-Item -Path $_.FullName -Destination $targetFile -Force
    }
}

# 3. Copy live runtime data (verified spots JSON, binds JSON, cfg, compiled DLL)
$runtimeDest = Join-Path $dest "runtime_data"
New-Item -ItemType Directory -Force -Path $runtimeDest | Out-Null
$runtimeFiles = @(
    (Join-Path $DeadlockGameDir "bin\win64\DoorTraining.spots.json"),
    (Join-Path $DeadlockGameDir "bin\win64\DoorTraining.binds.json"),
    (Join-Path $DeadlockGameDir "bin\win64\managed\plugins\DoorTraining.dll"),
    (Join-Path $DeadlockGameDir "citadel\cfg\doortraining_binds.cfg"),
    (Join-Path $DeadlockGameDir "citadel\gameinfo.gi.doortraining.bak")
)
foreach ($rf in $runtimeFiles) {
    if (Test-Path $rf) {
        Copy-Item -Path $rf -Destination $runtimeDest -Force
    }
}

$count = (Get-ChildItem -Path $dest -Recurse -File).Count
$sizeKb = [math]::Round(((Get-ChildItem -Path $dest -Recurse -File | Measure-Object Length -Sum).Sum / 1KB), 1)
Write-Host "[DoorTraining Backup] Created: $dest ($count files, $sizeKb KB)" -ForegroundColor Green
