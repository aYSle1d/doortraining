using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DoorTraining.App.Services;

public sealed class GlobalHotkeyService : IDisposable
{
    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    private readonly BridgeClient _bridge;
    private readonly CancellationTokenSource _cts = new();
    private Task? _loopTask;

    private volatile int _menuVk;
    private volatile int _restartVk;
    private volatile bool _enabled = true;

    public string MenuKey { get; private set; } = "m";
    public string RestartKey { get; private set; } = "v";
    public bool Enabled { get => _enabled; set => _enabled = value; }

    public event Action<string>? OnHotkeyTriggered;

    public GlobalHotkeyService(BridgeClient bridge, string menuKey, string restartKey)
    {
        _bridge = bridge;
        UpdateKeys(menuKey, restartKey);
    }

    public void UpdateKeys(string? menuKey, string? restartKey)
    {
        if (!string.IsNullOrWhiteSpace(menuKey))
        {
            MenuKey = menuKey.Trim().ToLowerInvariant();
            _menuVk = ResolveVirtualKey(MenuKey);
        }
        if (!string.IsNullOrWhiteSpace(restartKey))
        {
            RestartKey = restartKey.Trim().ToLowerInvariant();
            _restartVk = ResolveVirtualKey(RestartKey);
        }
    }

    public void Start()
    {
        if (_loopTask != null) return;
        _loopTask = Task.Run(() => PollLoopAsync(_cts.Token));
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        bool menuWasDown = false;
        bool restartWasDown = false;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (_enabled && IsDeadlockFocused())
                {
                    int mVk = _menuVk;
                    if (mVk > 0)
                    {
                        bool down = (GetAsyncKeyState(mVk) & 0x8000) != 0;
                        if (down && !menuWasDown)
                        {
                            OnHotkeyTriggered?.Invoke($"Menu [{MenuKey.ToUpperInvariant()}]");
                            _ = _bridge.ToggleMenuAsync(ct);
                        }
                        menuWasDown = down;
                    }

                    int rVk = _restartVk;
                    if (rVk > 0)
                    {
                        bool down = (GetAsyncKeyState(rVk) & 0x8000) != 0;
                        if (down && !restartWasDown)
                        {
                            OnHotkeyTriggered?.Invoke($"Restart [{RestartKey.ToUpperInvariant()}]");
                            _ = _bridge.RestartRoundAsync(ct);
                        }
                        restartWasDown = down;
                    }
                }
                else
                {
                    menuWasDown = false;
                    restartWasDown = false;
                }

                await Task.Delay(35, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                await Task.Delay(100, ct);
            }
        }
    }

    private static bool IsDeadlockFocused()
    {
        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return false;
        _ = GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0) return false;
        try
        {
            using var proc = Process.GetProcessById((int)pid);
            return proc.ProcessName.Equals("deadlock", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static int ResolveVirtualKey(string? keyName)
    {
        if (string.IsNullOrWhiteSpace(keyName)) return 0;
        var k = keyName.Trim().ToLowerInvariant();

        if (k.Length == 1)
        {
            char c = char.ToUpperInvariant(k[0]);
            if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'))
                return c;
        }

        return k switch
        {
            "f1" => 0x70,
            "f2" => 0x71,
            "f3" => 0x72,
            "f4" => 0x73,
            "f5" => 0x74,
            "f6" => 0x75,
            "f7" => 0x76,
            "f8" => 0x77,
            "f9" => 0x78,
            "f10" => 0x79,
            "f11" => 0x7A,
            "f12" => 0x7B,
            "ins" or "insert" => 0x2D,
            "home" => 0x24,
            "end" => 0x23,
            "pgup" => 0x21,
            "pgdn" => 0x22,
            "backspace" => 0x08,
            "tab" => 0x09,
            _ => 0
        };
    }

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { }
        try { _loopTask?.Wait(300); } catch { }
        _cts.Dispose();
    }
}
