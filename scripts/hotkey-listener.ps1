param(
    [string]$BaseUrl = "http://127.0.0.1:27099"
)

Add-Type @"
using System;
using System.Runtime.InteropServices;

public static class NativeHotkeys
{
    [DllImport("user32.dll")]
    public static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
}
"@

function Resolve-VirtualKey([string]$keyName) {
    if ([string]::IsNullOrWhiteSpace($keyName)) { return 0 }
    $k = $keyName.Trim().ToLowerInvariant()

    if ($k.Length -eq 1) {
        $ch = [int][char]$k.ToUpperInvariant()[0]
        if (($ch -ge 0x41 -and $ch -le 0x5A) -or ($ch -ge 0x30 -and $ch -le 0x39)) {
            return $ch
        }
    }

    switch ($k) {
        "f1"        { return 0x70 }
        "f2"        { return 0x71 }
        "f3"        { return 0x72 }
        "f4"        { return 0x73 }
        "f5"        { return 0x74 }
        "f6"        { return 0x75 }
        "f7"        { return 0x76 }
        "f8"        { return 0x77 }
        "f9"        { return 0x78 }
        "f10"       { return 0x79 }
        "f11"       { return 0x7A }
        "f12"       { return 0x7B }
        "ins"       { return 0x2D }
        "insert"    { return 0x2D }
        "home"      { return 0x24 }
        "end"       { return 0x23 }
        "pgup"      { return 0x21 }
        "pgdn"      { return 0x22 }
        "backspace" { return 0x08 }
        "tab"       { return 0x09 }
        default     { return 0 }
    }
}

function Test-DeadlockFocused {
    $hwnd = [NativeHotkeys]::GetForegroundWindow()
    if ($hwnd -eq [IntPtr]::Zero) { return $false }
    [uint32]$fgPid = 0
    [void][NativeHotkeys]::GetWindowThreadProcessId($hwnd, [ref]$fgPid)
    if ($fgPid -eq 0) { return $false }
    try {
        $proc = [System.Diagnostics.Process]::GetProcessById([int]$fgPid)
        return $proc.ProcessName -ieq "deadlock"
    } catch {
        return $false
    }
}

$menuKeyName = "m"
$restartKeyName = "v"
$menuVk = Resolve-VirtualKey $menuKeyName
$restartVk = Resolve-VirtualKey $restartKeyName

$menuWasDown = $false
$restartWasDown = $false
$lastSync = [DateTime]::MinValue
$failCount = 0

Write-Host "[DoorTraining Hotkeys] Active! Watching Deadlock window for [$($menuKeyName.ToUpper())] Menu and [$($restartKeyName.ToUpper())] Restart..." -ForegroundColor Cyan

while ($true) {
    $now = [DateTime]::UtcNow

    # Sync latest chosen keybinds from DoorTraining server every 2 seconds
    if (($now - $lastSync).TotalSeconds -ge 2.0) {
        $lastSync = $now
        try {
            $st = Invoke-RestMethod -Uri "$BaseUrl/state" -TimeoutSec 2
            if ($st.ok -and $st.binds) {
                $failCount = 0
                if ($st.binds.menuKey -and $st.binds.menuKey -ne $menuKeyName) {
                    $menuKeyName = $st.binds.menuKey
                    $menuVk = Resolve-VirtualKey $menuKeyName
                    Write-Host "[DoorTraining Hotkeys] Menu key updated -> [$($menuKeyName.ToUpper())] (VK=0x$($menuVk.ToString('X')))" -ForegroundColor Green
                }
                if ($st.binds.restartKey -and $st.binds.restartKey -ne $restartKeyName) {
                    $restartKeyName = $st.binds.restartKey
                    $restartVk = Resolve-VirtualKey $restartKeyName
                    Write-Host "[DoorTraining Hotkeys] Restart key updated -> [$($restartKeyName.ToUpper())] (VK=0x$($restartVk.ToString('X')))" -ForegroundColor Green
                }
            }
        } catch {
            $failCount++
            # If deadworks server has been gone for > 30s (15 checks), exit cleanly
            if ($failCount -ge 15) {
                Write-Host "[DoorTraining Hotkeys] Server offline, exiting." -ForegroundColor Yellow
                break
            }
        }
    }

    if (Test-DeadlockFocused) {
        if ($menuVk -gt 0) {
            $down = (([NativeHotkeys]::GetAsyncKeyState($menuVk) -band 0x8000) -ne 0)
            if ($down -and -not $menuWasDown) {
                try { Invoke-RestMethod -Method Post -Uri "$BaseUrl/menu" -TimeoutSec 2 | Out-Null } catch {}
            }
            $menuWasDown = $down
        }

        if ($restartVk -gt 0) {
            $down = (([NativeHotkeys]::GetAsyncKeyState($restartVk) -band 0x8000) -ne 0)
            if ($down -and -not $restartWasDown) {
                try { Invoke-RestMethod -Method Post -Uri "$BaseUrl/restart" -TimeoutSec 2 | Out-Null } catch {}
            }
            $restartWasDown = $down
        }
    } else {
        $menuWasDown = $false
        $restartWasDown = $false
    }

    Start-Sleep -Milliseconds 35
}
