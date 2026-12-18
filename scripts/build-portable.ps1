param(
    [switch]$SelfContained = $true,
    [switch]$CreateZip = $true,
    [string]$DeadlockDir = "D:\Steam\steamapps\common\Deadlock"
)

$ErrorActionPreference = "Stop"
$root       = Split-Path -Parent $PSScriptRoot
$pluginProj = Join-Path $root "src\DoorTraining\DoorTraining.csproj"
$appProj    = Join-Path $root "src\DoorTraining.App\DoorTraining.App.csproj"
$distRoot   = Join-Path $root "dist"
$outDir     = Join-Path $distRoot "DoorTraining-Portable"
$payloadDir = Join-Path $outDir "payload"

Write-Host "=========================================" -ForegroundColor Yellow
Write-Host "  DoorTraining — Portable App Packager" -ForegroundColor Yellow
Write-Host "=========================================" -ForegroundColor Yellow

# 1. Clean previous output
if (Test-Path $outDir) {
    Remove-Item -Path $outDir -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

# 2. Build DoorTraining C# Plugin (Release)
Write-Host "[1/5] Building DoorTraining plugin..." -ForegroundColor Cyan
& dotnet build $pluginProj -c Release
if ($LASTEXITCODE -ne 0) { throw "Plugin build failed!" }

# 3. Publish DoorTraining.App (Single-file WPF executable)
$scFlag = if ($SelfContained) { "true" } else { "false" }
Write-Host "[2/5] Publishing DoorTraining.App (SelfContained=$scFlag, SingleFile=true)..." -ForegroundColor Cyan
& dotnet publish $appProj -c Release -r win-x64 `
    --self-contained $scFlag `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -o $outDir
if ($LASTEXITCODE -ne 0) { throw "Desktop app publish failed!" }

# 4. Bundle payload: Deadworks runtime + DoorTraining plugin + Locales + Pre-verified spots
Write-Host "[3/5] Bundling Deadworks runtime, plugin & locales..." -ForegroundColor Cyan
$dwSrc = Join-Path $root "vendor\deadworks\game"
$dwDst = Join-Path $payloadDir "deadworks\game"
if (Test-Path $dwSrc) {
    New-Item -ItemType Directory -Force -Path $dwDst | Out-Null
    Copy-Item -Path (Join-Path $dwSrc "*") -Destination $dwDst -Recurse -Force
    # Strip large XML docs from portable bundle
    Get-ChildItem -Path $dwDst -Filter "*.xml" -Recurse | Remove-Item -Force -ErrorAction SilentlyContinue
}

$pluginDst  = Join-Path $payloadDir "plugin"
$localesDst = Join-Path $pluginDst "locales"
New-Item -ItemType Directory -Force -Path $localesDst | Out-Null

Copy-Item -Path (Join-Path $root "src\DoorTraining\bin\Release\net10.0\DoorTraining.dll") -Destination $pluginDst -Force
Copy-Item -Path (Join-Path $root "src\DoorTraining\Locales\*.json") -Destination $localesDst -Force

# Bundle official Deadworks Panorama UI Bootstrap (pak01_dir.vpk) for clean PCs
$bootstrapSrc = Join-Path $root "vendor\deadworks_bootstrap\pak01_dir.vpk"
if (Test-Path $bootstrapSrc) {
    $modsDst = Join-Path $payloadDir "deadworks_mods"
    New-Item -ItemType Directory -Force -Path $modsDst | Out-Null
    Copy-Item -Path $bootstrapSrc -Destination (Join-Path $modsDst "pak01_dir.vpk") -Force
    Write-Host "      Bundled official Deadworks Panorama UI Bootstrap (pak01_dir.vpk)." -ForegroundColor Green
}

# Bundle pre-verified non-custom spots pack if available on this PC
$spotsSrc = Join-Path $DeadlockDir "game\bin\win64\DoorTraining.spots.json"
if (Test-Path $spotsSrc) {
    try {
        $allSpots = Get-Content $spotsSrc -Raw -Encoding UTF8 | ConvertFrom-Json
        $builtinSpots = @($allSpots | Where-Object { $_.Category -ne "custom" })
        if ($builtinSpots.Count -gt 0) {
            $json = $builtinSpots | ConvertTo-Json -Depth 10
            [System.IO.File]::WriteAllText((Join-Path $payloadDir "DoorTraining.spots.json"), $json, [System.Text.UTF8Encoding]::new($false))
            Write-Host "      Bundled $($builtinSpots.Count) pre-verified built-in spots." -ForegroundColor Green
        }
    } catch {
        Write-Warning "Could not filter spots pack: $_"
    }
}

# 5. Create concise README inside portable folder
Write-Host "[4/5] Writing portable quickstart README..." -ForegroundColor Cyan
$readme = @"
DoorTraining — Doorman 2+3 Desktop Trainer (Portable)
=====================================================

Quick Start:
0. Make sure .NET 10 Runtime (x64) is installed (required by deadworks.exe):
   https://dotnet.microsoft.com/en-us/download/dotnet/10.0
1. Run DoorTraining.App.exe
2. The app auto-detects your Steam Deadlock folder (or set it in Settings).
3. Click "LAUNCH TRAINING" — it automatically installs Deadworks + DoorTraining plugin
   + Panorama UI Bootstrap (pak01_dir.vpk), enables HUD in gameinfo.gi (with backup),
   starts the local 0ms server, and connects Deadlock.
4. In-game controls:
   - [M] Open/Close Panorama HUD Menu (switch EN/RU in top-right header)
   - [V] Quick Restart round (customizable in Settings or in-game Binds tab)
5. When done training, click "STOP & RESTORE VANILLA" before playing normal matchmaking.

Adding new languages:
Drop any <code >.json file into Deadlock\game\bin\win64\managed\plugins\locales\
"@
[System.IO.File]::WriteAllText((Join-Path $outDir "README.txt"), $readme, [System.Text.UTF8Encoding]::new($false))

# 6. Optional ZIP archive for sharing with friends
if ($CreateZip) {
    Write-Host "[5/5] Creating shareable ZIP archive..." -ForegroundColor Cyan
    $zipPath = Join-Path $distRoot "DoorTraining-Portable.zip"
    if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
    Compress-Archive -Path (Join-Path $outDir "*") -DestinationPath $zipPath -CompressionLevel Optimal
    $zipMb = [math]::Round((Get-Item $zipPath).Length / 1MB, 1)
    Write-Host "      Created: $zipPath ($zipMb MB)" -ForegroundColor Green
} else {
    Write-Host "[5/5] Skipping ZIP archive." -ForegroundColor DarkGray
}

$exeMb = [math]::Round((Get-Item (Join-Path $outDir "DoorTraining.App.exe")).Length / 1MB, 1)
Write-Host ""
Write-Host "DONE! Portable app ready at:" -ForegroundColor Green
Write-Host "  $outDir\DoorTraining.App.exe ($exeMb MB)" -ForegroundColor White
