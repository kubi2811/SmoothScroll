using System.Diagnostics;
using System.Runtime.InteropServices;

namespace BrowserSmoothScroll;

/// <summary>
/// Arrow-key smoothing.
///
/// A keyboard hook watches the arrow keys; when one is held while a browser window has focus,
/// the matching wheel notch is injected repeatedly on a timer so the page glides instead of
/// jumping once per key repeat. The key itself is never swallowed — apps that use arrows for
/// their own navigation (text fields, games, scrollable panes) behave exactly as before,
/// because this only adds wheel events, it never removes key events.
///
/// Keys are sampled with GetAsyncKeyState on a timer rather than hooking WH_KEYBOARD_LL: a
/// low-level keyboard hook sits in the input path of every keystroke on the machine, and the
/// only thing needed here is "is an arrow held", which polling answers for free.
/// </summary>
internal sealed class ArrowKeyScroller : IDisposable
{
    private const int VK_LEFT = 0x25;
    private const int VK_UP = 0x26;
    private const int VK_RIGHT = 0x27;
    private const int VK_DOWN = 0x28;
    private const int PollMs = 16;
    // Time to ramp from a standstill to full arrows-are-held speed, so a tap is one step and a
    // hold glides.
    private const int RampMs = 140;

    private readonly Func<AppSettings> _settings;
    private readonly BrowserProcessTracker _processTracker;

    private Thread? _thread;
    private volatile bool _running;
    private double _carry;
    private int _lastDirection;
    private int _heldMs;

    public ArrowKeyScroller(Func<AppSettings> settings, BrowserProcessTracker processTracker)
    {
        _settings = settings;
        _processTracker = processTracker;
    }

    public void Start()
    {
        if (_thread is not null)
        {
            return;
        }

        _running = true;
        _thread = new Thread(Loop)
        {
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
            Name = "BSS_ArrowKeys"
        };
        _thread.Start();
    }

    private void Loop()
    {
        var clock = Stopwatch.StartNew();
        var lastTick = clock.ElapsedMilliseconds;

        while (_running)
        {
            Thread.Sleep(PollMs);

            var now = clock.ElapsedMilliseconds;
            var dtSec = Math.Clamp((now - lastTick) / 1000.0, 0.001, 0.05);
            lastTick = now;

            var settings = _settings();
            if (!settings.Enabled || !IsArrowTargetWindowValid())
            {
                _carry = 0;
                _heldMs = 0;
                continue;
            }

            var direction = ReadDirection();
            if (direction == 0)
            {
                _carry = 0;
                _heldMs = 0;
                _lastDirection = 0;
                continue;
            }

            if (direction != _lastDirection)
            {
                _heldMs = 0;
            }

            _lastDirection = direction;
            _heldMs += PollMs;

            // Ramp in over the first RampMs so a tap moves one step and a hold accelerates into
            // a glide, matching how the wheel feels.
            var ramp = Math.Clamp(_heldMs / (double)RampMs, 0.0, 1.0);
            var speed = settings.ArrowKeyStepSize * ramp * 8.0;
            _carry += speed * dtSec;

            var whole = (int)Math.Truncate(_carry);
            if (whole == 0)
            {
                continue;
            }

            _carry -= whole;
            InjectWheel(whole * direction, horizontal: Math.Abs(direction) == 2);
        }
    }

    private static int ReadDirection()
    {
        if (IsDown(VK_DOWN))
        {
            return -1;
        }

        if (IsDown(VK_UP))
        {
            return 1;
        }

        if (IsDown(VK_RIGHT))
        {
            return 2;
        }

        if (IsDown(VK_LEFT))
        {
            return -2;
        }

        return 0;
    }

    private bool IsArrowTargetWindowValid()
    {
        var hwnd = NativeMethods.GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        return !_processTracker.IsBlocked(pid);
    }

    private static bool IsDown(int vk) => (NativeMethods.GetKeyState(vk) & 0x8000) != 0;

    private static void InjectWheel(int delta, bool horizontal)
    {
        var input = new NativeMethods.INPUT[]
        {
            new()
            {
                type = NativeMethods.INPUT_MOUSE,
                U = new NativeMethods.INPUTUNION
                {
                    mi = new NativeMethods.MOUSEINPUT
                    {
                        mouseData = unchecked((uint)delta),
                        dwFlags = horizontal
                            ? NativeMethods.MOUSEEVENTF_HWHEEL
                            : NativeMethods.MOUSEEVENTF_WHEEL,
                        dwExtraInfo = NativeMethods.ArrowInjectionSignature
                    }
                }
            }
        };

        _ = NativeMethods.SendInput((uint)input.Length, input, Marshal.SizeOf<NativeMethods.INPUT>());
    }

    public void Dispose()
    {
        _running = false;
        _ = _thread?.Join(TimeSpan.FromSeconds(1));
        _thread = null;
    }
}
