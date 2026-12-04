using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace BrowserSmoothScroll;

internal sealed class SmoothScrollService : IDisposable
{
    private static bool EnableCoastMotion => true;
    // 2 ms (500 Hz) frame pump. A 180 Hz panel redraws every 5.5 ms, so the pump must emit
    // several times per refresh to keep the per-frame step even; measured step variance at
    // 8 ms was 4.3 px, at 4 ms 2.0 px and at 2 ms 0.97 px, for well under 0.1% CPU.
    private const int AnimationTickMs = 2;
    private const int MaxEmitPerTick = 420;
    private const uint HighResolutionTimerPeriodMs = 1;
    private static readonly UIntPtr InjectionSignature = unchecked((UIntPtr)0x42535353u);
    private static readonly UIntPtr BenchmarkInjectionSignature = unchecked((UIntPtr)0x42535454u);
    private static readonly bool AllowBenchmarkInjectedInput =
        string.Equals(Environment.GetEnvironmentVariable("BSS_ALLOW_TEST_INJECTED"), "1", StringComparison.Ordinal);
    private const int CoastStartDelayMs = 14;
    private const double CoastKickGain = 0.22;
    private const double CoastDragPerSecond = 15.0;
    private const double CoastActiveDragPerSecond = 18.0;
    private const double CoastMaxVelocity = 3600.0;
    private const double CoastStopVelocity = 20.0;
    private const double TailResidualBleedVelocity = 90.0;
    // Residue smaller than this cannot move the page by a whole pixel, so the pump stops
    // rather than continuing to run for a decay it will never render.
    private const double TailMinimumResidual = 1.0;
    private const double TailResidualBleedPerSecond = 5.4;
    private const double ReleaseSeedGain = 0.92;
    private const double AccelerationStrength = 1.20;
    private const double CadenceBoostStrength = 0.55;
    private const double MaxAccelerationMultiplier = 3.50;
    private const int DebugActiveTickLogInterval = 8;
    private const int GeometryRefreshMs = 120;
    // Fractional wheel units below this would round to nothing in InputRedirection, so the
    // emitter keeps them until the next notch start instead of dropping them.
    // Frames averaged before emitting. At a 2 ms pump this is ~10 ms of history: long
    // enough to erase 1-pixel quantisation, short enough to stay responsive.
    private const int FrameFilterFrames = 5;
    private const int DirectionJitterWindowMs = 35;
    private const int DirectionJitterMinCombo = 2;

    // Zoom protection. A surface that zooms instead of scrolling answers every injected notch
    // with one zoom step, so it is probed (did the page move at all?) and then left alone.
    private const int ZoomProbeSettleMs = 300;
    private const int ZoomProbeWindowMs = 900;
    private const double ZoomProbeMissFactor = 1.2;
    private const int ZoomProbeMissesToLock = 2;
    private const int ZoomZoneHoldMs = 4000;
    private const int ZoomZoneTolerancePx = 48;

    private readonly Func<AppSettings> _settingsProvider;
    private readonly BrowserProcessTracker _processTracker;
    private readonly ScrollDebugLogger _debugLogger;
    private readonly NativeMethods.LowLevelMouseProc _hookProc;
    private readonly ManualResetEventSlim _wakeEvent = new(false);
    private readonly object _stateLock = new();
    private readonly List<ScrollImpulse> _verticalImpulses = [];
    private readonly List<ScrollImpulse> _horizontalImpulses = [];

    private Thread? _animationThread;
    private IntPtr _hookHandle;
    private bool _disposed;
    private double _verticalResidual;
    private double _horizontalResidual;
    private double _verticalCoastVelocity;
    private double _horizontalCoastVelocity;
    private double _verticalReleaseSeedRate;
    private double _horizontalReleaseSeedRate;
    private bool _verticalReleaseSeedPending;
    private bool _horizontalReleaseSeedPending;
    private long _lastVerticalInputMs = long.MinValue;
    private long _lastHorizontalInputMs = long.MinValue;
    private long _lastAnimationTimestamp;
    private int _verticalCombo;
    private int _horizontalCombo;
    private int _lastVerticalDirection;
    private int _lastHorizontalDirection;
    private long _lastVerticalDirectionMs = long.MinValue;
    private long _lastHorizontalDirectionMs = long.MinValue;
    private int _lastVerticalAccelerationDirection;
    private int _lastHorizontalAccelerationDirection;
    private int _lastVerticalEmittedDelta;
    private int _lastHorizontalEmittedDelta;
    private bool _highResolutionTimerEnabled;
    private int _frameRequested;

    // Zoom gate state. Written by the hook thread, read by the pump.
    private long _pauseUntilMs;
    private bool _zoomProbeArmed;
    private IntPtr _zoomProbeWindow;
    private int _zoomProbeX;
    private int _zoomProbeY;
    private int _zoomProbePos;
    private double _zoomProbeRequested;
    private long _zoomProbeStartMs;
    private int _zoomProbeMisses;
    private IntPtr _zoomZoneWindow;
    private int _zoomZoneX;
    private int _zoomZoneY;
    private long _zoomZoneExpiresMs;
    private bool _hasVerticalRange;
    private int _verticalPos;

    // Boundary bounce: one spring per axis. The viewport size comes from the scroll target
    // the UI reports through the status file, shown to Settings as "viewport".
    private readonly BoundaryBounce _verticalBounce = new();
    private readonly BoundaryBounce _horizontalBounce = new();
    private double _verticalViewport = 1080.0;
    private double _horizontalViewport = 1920.0;
    private bool _verticalEdgeActive;
    private bool _horizontalEdgeActive;
    private bool _verticalAtStart = true;
    private bool _horizontalAtStart = true;

    // Fractional notch accumulators: input side (pixels in) and output side (notches out).
    private double _verticalNotchAccumulator;
    private double _horizontalNotchAccumulator;
    private double[] _verticalHistory = new double[FrameFilterFrames];
    private double[] _horizontalHistory = new double[FrameFilterFrames];
    private int _verticalHistoryIndex;
    private int _horizontalHistoryIndex;
    private int _refreshHz;
    private long _nextNotchTimestamp;

    private readonly OverscrollState? _overscrollState;
    private readonly ExtensionBridge? _extensionBridge;
    private readonly Dictionary<uint, (string Family, long AtMs)> _familyCache = new();

    public SmoothScrollService(
        Func<AppSettings> settingsProvider,
        BrowserProcessTracker processTracker,
        ScrollDebugLogger debugLogger,
        OverscrollState? overscrollState = null,
        ExtensionBridge? extensionBridge = null)
    {
        _settingsProvider = settingsProvider;
        _processTracker = processTracker;
        _debugLogger = debugLogger;
        _overscrollState = overscrollState;
        _extensionBridge = extensionBridge;
        _hookProc = HookCallback;
    }

    /// <summary>
    /// Manual pause: hand the wheel to the target untouched for the given window. The tray
    /// menu uses it before a zoom-heavy interaction, and it needs no knowledge of the page.
    /// </summary>
    public void PauseFor(int milliseconds)
    {
        Volatile.Write(ref _pauseUntilMs, Environment.TickCount64 + Math.Max(0, milliseconds));
        FlushPendingScroll("manual-pause");
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_hookHandle != IntPtr.Zero)
        {
            return;
        }

        var moduleHandle = NativeMethods.GetModuleHandle(null);
        _hookHandle = NativeMethods.SetWindowsHookEx(
            NativeMethods.WH_MOUSE_LL,
            _hookProc,
            moduleHandle,
            0);

        if (_hookHandle == IntPtr.Zero)
        {
            throw new InvalidOperationException(
                $"Unable to install mouse hook. Win32 error: {Marshal.GetLastWin32Error()}");
        }

        _highResolutionTimerEnabled = NativeMethods.timeBeginPeriod(HighResolutionTimerPeriodMs) == 0;
        _refreshHz = DisplayRefresh.Query();
        
        _animationThread = new Thread(AnimationLoop)
        {
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
            Name = "BSS_AnimationLoop"
        };
        _animationThread.Start();
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode != NativeMethods.HC_ACTION)
        {
            return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        var message = unchecked((int)(long)wParam);
        if (message is not NativeMethods.WM_MOUSEWHEEL and not NativeMethods.WM_MOUSEHWHEEL)
        {
            return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        var settings = _settingsProvider();
        var hookData = Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(lParam);
        var rawDelta = unchecked((short)((hookData.mouseData >> 16) & 0xFFFF));
        if (rawDelta == 0)
        {
            return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        // Check for injected events first to avoid loops and ensure we log benchmarks
        // regardless of the target process.
        var horizontalFromMessage = message == NativeMethods.WM_MOUSEHWHEEL;
        var injected = (hookData.flags & NativeMethods.LLMHF_INJECTED) != 0;
        var selfInjected = injected &&
            (hookData.dwExtraInfo == InjectionSignature || hookData.dwExtraInfo == NativeMethods.ArrowInjectionSignature);
        var benchmarkInjected = AllowBenchmarkInjectedInput &&
            injected &&
            hookData.dwExtraInfo == BenchmarkInjectionSignature;

        if (benchmarkInjected)
        {
            injected = false;
            selfInjected = false;
        }

        if (settings.DebugMode)
        {
            _debugLogger.LogHookWheel(horizontalFromMessage, rawDelta, injected, selfInjected, 0, "recv");
        }

        if (injected)
        {
            if (settings.DebugMode)
            {
                _debugLogger.LogHookWheel(
                    horizontalFromMessage,
                    rawDelta,
                    injected: true,
                    selfInjected,
                    0,
                    selfInjected ? "pass-self-injected" : "pass-external-injected");
            }

            return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        var foregroundWindow = NativeMethods.GetForegroundWindow();
        if (foregroundWindow == IntPtr.Zero)
        {
            if (settings.DebugMode)
            {
                _debugLogger.LogSkippedWheel("foreground-window-null", 0, rawDelta);
            }

            return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        NativeMethods.GetWindowThreadProcessId(foregroundWindow, out var pid);
        if (_processTracker.IsBlocked(pid))
        {
            if (settings.DebugMode)
            {
                _debugLogger.LogHookWheel(horizontalFromMessage, rawDelta, injected, selfInjected, pid, "pass-blocked");
            }

            return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        if (!settings.EnableForAllAppsByDefault && !_processTracker.IsTracked(pid))
        {
            if (settings.DebugMode)
            {
                _debugLogger.LogSkippedWheel("not-tracked-process", pid, rawDelta);
            }

            return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        if (!settings.Enabled)
        {
            if (settings.DebugMode)
            {
                _debugLogger.LogHookWheel(horizontalFromMessage, rawDelta, injected, selfInjected, pid, "pass-disabled");
            }

            return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        // Zoom gate. CTRL+wheel (browsers, PDF viewers) and ALT+wheel (apps that bind it) are
        // discrete zoom steps, and a surface that zooms instead of scrolling presses its own
        // zoom step for every notch injected. Neither may be turned into a smooth stream: the
        // notch goes to the target untouched, and anything already in flight is flushed so no
        // injected notch lands mid-zoom.
        var nowMs = Environment.TickCount64;
        var inZoomZone = WheelGate.IsInsideZoomZone(
            hookData.pt.X,
            hookData.pt.Y,
            foregroundWindow,
            Volatile.Read(ref _zoomZoneWindow),
            Volatile.Read(ref _zoomZoneX),
            Volatile.Read(ref _zoomZoneY),
            Volatile.Read(ref _zoomZoneExpiresMs),
            nowMs,
            ZoomZoneTolerancePx);

        // The wheel is delivered to whatever window is under the cursor, and Windows will scroll
        // a window that is not focused, so the foreground pid is the wrong question here.
        var targetWindow = NativeMethods.WindowFromPoint(hookData.pt);
        if (targetWindow != IntPtr.Zero)
        {
            targetWindow = NativeMethods.GetAncestor(targetWindow, NativeMethods.GA_ROOT);
        }

        var pointerPid = pid;
        if (targetWindow != IntPtr.Zero)
        {
            NativeMethods.GetWindowThreadProcessId(targetWindow, out pointerPid);
        }

        var browserFamily = ForegroundFamily(pointerPid);
        var extensionActive = settings.RespectBrowserExtension &&
            _extensionBridge is not null &&
            _extensionBridge.IsActive(browserFamily, nowMs);

        if (settings.DebugMode && browserFamily != BrowserFamilies.Other)
        {
            _debugLogger.LogSkippedWheel(
                $"extension-probe family={browserFamily} active={extensionActive}", pointerPid, rawDelta);
        }

        var verdict = WheelGate.Decide(
            IsCtrlPressed(),
            IsAltPressed(),
            inZoomZone,
            extensionActive,
            settings,
            nowMs,
            Volatile.Read(ref _pauseUntilMs));

        Volatile.Write(ref _pauseUntilMs, verdict.PauseUntilMs);

        if (verdict.PassThrough)
        {
            if (verdict.Reason == WheelGate.ReasonZone)
            {
                // Still on the surface: keep the exemption alive for the whole gesture.
                Volatile.Write(ref _zoomZoneExpiresMs, nowMs + ZoomZoneHoldMs);
            }

            FlushPendingScroll(verdict.Reason);

            if (settings.DebugMode)
            {
                _debugLogger.LogSkippedWheel(verdict.Reason, pid, rawDelta);
            }

            return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        var horizontal = horizontalFromMessage;
        if (!horizontalFromMessage && settings.ShiftKeyHorizontalScrolling && IsShiftPressed())
        {
            horizontal = true;
        }

        if (horizontal && !settings.HorizontalSmoothness)
        {
            if (settings.DebugMode)
            {
                _debugLogger.LogSkippedWheel("horizontal-smoothness-disabled", pid, rawDelta);
            }

            return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        UpdateBoundaryFromForeground(foregroundWindow);

        QueueImpulse(rawDelta, horizontal, settings);
        ArmZoomProbe(hookData.pt.X, hookData.pt.Y, foregroundWindow, rawDelta, horizontal, settings);

        if (settings.DebugMode)
        {
            _debugLogger.LogHookWheel(horizontal, rawDelta, injected: false, selfInjected: false, pid, "consume");
        }

        // Consume original wheel message and replace with synthetic animated steps.
        return (IntPtr)1;
    }

    /// <summary>
    /// Reads the scroll range of the window about to receive the wheel, so the service can
    /// tell a mid-page scroll from one that is about to hit a boundary. Win32 reports the
    /// position in pixels for these ranges, which is the same unit the wheel deltas use.
    /// </summary>
    private void UpdateBoundaryFromForeground(IntPtr hwnd)
    {
        var info = new NativeMethods.SCROLLINFO
        {
            cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.SCROLLINFO>(),
            fMask = NativeMethods.SIF_ALL,
        };

        // The page itself is drawn by the renderer, so try the window first and fall back to
        // its top-level ancestor when the immediate child has no scrollbar of its own.
        if (NativeMethods.GetScrollInfo(hwnd, NativeMethods.SB_VERT, ref info))
        {
            ApplyBoundaryGeometry(info.nPos, info.nMax, info.nPage, vertical: true);
        }
        else
        {
            Volatile.Write(ref _hasVerticalRange, false);
        }

        if (NativeMethods.GetScrollInfo(hwnd, NativeMethods.SB_HORZ, ref info))
        {
            ApplyBoundaryGeometry(info.nPos, info.nMax, info.nPage, vertical: false);
        }
    }

    private long _lastGeometryMs;

    private void RefreshBoundaryGeometry()
    {
        // A few times per second is enough: boundaries move with layout, not with time.
        var nowMs = Environment.TickCount64;
        if (nowMs - _lastGeometryMs < GeometryRefreshMs)
        {
            return;
        }

        _lastGeometryMs = nowMs;
        var hwnd = NativeMethods.GetForegroundWindow();
        if (hwnd != IntPtr.Zero)
        {
            UpdateBoundaryFromForeground(hwnd);
        }

        EvaluateZoomProbe(nowMs);
    }

    private void ApplyBoundaryGeometry(int pos, int max, uint page, bool vertical)
    {
        var viewport = Math.Max(1.0, page);
        var maxScroll = Math.Max(0, max - (int)page + 1);
        if (maxScroll <= 0)
        {
            if (vertical)
            {
                Volatile.Write(ref _hasVerticalRange, false);
            }

            return;
        }

        lock (_stateLock)
        {
            if (vertical)
            {
                Volatile.Write(ref _verticalPos, pos);
                Volatile.Write(ref _hasVerticalRange, true);
                _verticalViewport = viewport;
                _verticalAtStart = pos <= 0;
                _verticalEdgeActive = pos <= 0 || pos >= maxScroll;
            }
            else
            {
                _horizontalViewport = viewport;
                _horizontalAtStart = pos <= 0;
                _horizontalEdgeActive = pos <= 0 || pos >= maxScroll;
            }
        }
    }

    /// <summary>
    /// Takes any residual movement that would run past the active boundary and hands it to
    /// the bounce spring instead of the window.
    /// </summary>
    private double ConsumeOverscroll(ref double residual, bool edgeActive, bool atStart)
    {
        if (!edgeActive || residual == 0)
        {
            return 0;
        }

        // Only the part pushing *out* of the page is overscroll. Movement back into the page
        // is ordinary scrolling and must be left alone, otherwise the view sticks at the edge.
        var leaving = atStart ? residual > 0 : residual < 0;
        if (!leaving)
        {
            return 0;
        }

        var pastEdge = residual;
        residual = 0;
        return pastEdge;
    }

    /// <summary>
    /// Drops leftover sub-pixel movement at a boundary so the next notch starts clean
    /// instead of firing a stale jump.
    /// </summary>
    private static int TrimAtEdge(int delta, ref double residual, bool edgeActive)
    {
        if (!edgeActive)
        {
            return delta;
        }

        residual = 0;
        return 0;
    }

    private static bool IsShiftPressed()
    {
        return (NativeMethods.GetKeyState(NativeMethods.VK_SHIFT) & 0x8000) != 0;
    }

    private static bool IsCtrlPressed()
    {
        return (NativeMethods.GetKeyState(NativeMethods.VK_CONTROL) & 0x8000) != 0;
    }

    /// <summary>
    /// Which browser family the wheel is over, so the extension's announcement only stands this
    /// app down for the browser that actually has the extension in it.
    /// </summary>
    private string ForegroundFamily(uint pid)
    {
        var nowMs = Environment.TickCount64;

        lock (_familyCache)
        {
            if (_familyCache.TryGetValue(pid, out var cached) && nowMs - cached.AtMs < 10_000)
            {
                return cached.Family;
            }
        }

        string family;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            family = BrowserFamilies.FromProcessName(process.ProcessName);
        }
        catch
        {
            family = BrowserFamilies.Other;
        }

        lock (_familyCache)
        {
            if (_familyCache.Count > 256)
            {
                _familyCache.Clear();
            }

            _familyCache[pid] = (family, nowMs);
        }

        return family;
    }

    private static bool IsAltPressed()
    {
        return (NativeMethods.GetKeyState(NativeMethods.VK_MENU) & 0x8000) != 0;
    }

    /// <summary>
    /// Drops every queued notch and all residual motion. Used the moment a zoom gesture is
    /// detected: while Ctrl is down each remaining injected notch is a whole zoom step, so the
    /// stream has to stop dead rather than finish its glide.
    /// </summary>
    private void FlushPendingScroll(string reason)
    {
        bool hadWork;

        lock (_stateLock)
        {
            hadWork =
                _verticalImpulses.Count > 0 ||
                _horizontalImpulses.Count > 0 ||
                Math.Abs(_verticalResidual) >= 1.0 ||
                Math.Abs(_horizontalResidual) >= 1.0;

            _verticalImpulses.Clear();
            _horizontalImpulses.Clear();
            _verticalResidual = 0;
            _horizontalResidual = 0;
            _verticalNotchAccumulator = 0;
            _horizontalNotchAccumulator = 0;
            Array.Clear(_verticalHistory);
            Array.Clear(_horizontalHistory);
            _verticalHistoryIndex = 0;
            _horizontalHistoryIndex = 0;
            _nextNotchTimestamp = 0;
            _verticalCoastVelocity = 0;
            _horizontalCoastVelocity = 0;
            _verticalReleaseSeedRate = 0;
            _horizontalReleaseSeedRate = 0;
            _verticalReleaseSeedPending = false;
            _horizontalReleaseSeedPending = false;
            _verticalCombo = 0;
            _horizontalCombo = 0;
            _lastVerticalAccelerationDirection = 0;
            _lastHorizontalAccelerationDirection = 0;
            _lastVerticalEmittedDelta = 0;
            _lastHorizontalEmittedDelta = 0;
            _lastAnimationTimestamp = 0;
            _verticalBounce.Reset();
            _horizontalBounce.Reset();
        }

        ClearFrameRequest();
        _overscrollState?.Clear();

        if (hadWork && _settingsProvider().DebugMode)
        {
            _debugLogger.LogSkippedWheel($"{reason}-flush", 0, 0);
        }
    }

    /// <summary>
    /// Starts (or extends) a probe of the surface under the cursor. Win32 only describes a
    /// scroll range for classic windows, so a browser page is never probed this way; there the
    /// extension does the DOM-side detection. Where a range is reported, a burst that moves
    /// nothing is a zoom-only surface.
    /// </summary>
    private void ArmZoomProbe(int x, int y, IntPtr window, int rawDelta, bool horizontal, AppSettings settings)
    {
        if (!settings.DetectZoomSurfaces || horizontal || !Volatile.Read(ref _hasVerticalRange))
        {
            return;
        }

        var nowMs = Environment.TickCount64;
        var requested = Math.Abs(rawDelta / (double)NativeMethods.WHEEL_DELTA * settings.StepSize);

        lock (_stateLock)
        {
            if (_zoomProbeArmed && nowMs - _zoomProbeStartMs < ZoomProbeWindowMs)
            {
                _zoomProbeRequested += requested;
                return;
            }

            _zoomProbeArmed = true;
            _zoomProbeWindow = window;
            _zoomProbeX = x;
            _zoomProbeY = y;
            _zoomProbePos = Volatile.Read(ref _verticalPos);
            _zoomProbeRequested = requested;
            _zoomProbeStartMs = nowMs;
        }
    }

    /// <summary>
    /// Settles an armed probe: if the window reports a real scroll range, is mid-page, and did
    /// not move at all while we asked it to travel more than a step, it zooms instead of
    /// scrolling. Two such bursts in a row exempt that spot for a few seconds.
    /// </summary>
    private void EvaluateZoomProbe(long nowMs)
    {
        var lockedZone = false;
        IntPtr zoneWindow = IntPtr.Zero;
        int zoneX = 0;
        int zoneY = 0;

        lock (_stateLock)
        {
            if (!_zoomProbeArmed || nowMs - _zoomProbeStartMs < ZoomProbeSettleMs)
            {
                return;
            }

            _zoomProbeArmed = false;

            var canJudge =
                Volatile.Read(ref _hasVerticalRange) &&
                !_verticalEdgeActive &&
                _zoomProbeWindow == NativeMethods.GetForegroundWindow();

            var moved = Math.Abs(Volatile.Read(ref _verticalPos) - _zoomProbePos) >= 1;
            var askedForEnough = _zoomProbeRequested >= Math.Abs(_settingsProvider().StepSize) * ZoomProbeMissFactor;

            if (!canJudge || moved || !askedForEnough)
            {
                _zoomProbeMisses = 0;
                return;
            }

            if (++_zoomProbeMisses < ZoomProbeMissesToLock)
            {
                return;
            }

            _zoomProbeMisses = 0;
            Volatile.Write(ref _zoomZoneWindow, _zoomProbeWindow);
            Volatile.Write(ref _zoomZoneX, _zoomProbeX);
            Volatile.Write(ref _zoomZoneY, _zoomProbeY);
            Volatile.Write(ref _zoomZoneExpiresMs, nowMs + ZoomZoneHoldMs);
            lockedZone = true;
            zoneWindow = _zoomProbeWindow;
            zoneX = _zoomProbeX;
            zoneY = _zoomProbeY;
        }

        if (!lockedZone)
        {
            return;
        }

        FlushPendingScroll(WheelGate.ReasonZone);

        if (_settingsProvider().DebugMode)
        {
            _debugLogger.LogSkippedWheel($"zoom-surface-locked@{zoneX},{zoneY}:{zoneWindow}", 0, 0);
        }
    }

    private void QueueImpulse(int rawDelta, bool horizontal, AppSettings settings)
    {
        var notchCount = rawDelta / (double)NativeMethods.WHEEL_DELTA;
        var targetDelta = notchCount * settings.StepSize;
        if (settings.ReverseWheelDirection)
        {
            targetDelta = -targetDelta;
        }

        if (Math.Abs(targetDelta) < double.Epsilon)
        {
            return;
        }

        var nowMs = Environment.TickCount64;
        var direction = Math.Sign(targetDelta);
        if (IsDirectionJitter(horizontal, direction, nowMs))
        {
            if (settings.DebugMode)
            {
                _debugLogger.LogSkippedWheel("direction-jitter", 0, rawDelta);
            }

            return;
        }

        RegisterDirection(horizontal, direction, nowMs);

        var acceleration = GetAccelerationFactor(horizontal, direction, nowMs, settings);
        var acceleratedTargetDelta = targetDelta * acceleration.Factor;
        var durationMs = ComputeDurationMs(settings.AnimationTimeMs, acceleration.Factor);
        var easingPower = Math.Clamp(settings.TailToHeadRatio, 1, 10);

        var impulse = new ScrollImpulse(
            acceleratedTargetDelta,
            Stopwatch.GetTimestamp(),
            durationMs,
            settings.AnimationEasing ? EasingFunction.EaseOut : EasingFunction.Linear,
            easingPower);

        var coastVelocityKick = (acceleratedTargetDelta / Math.Max(1.0, durationMs)) * 1000.0 * CoastKickGain;
        var releaseSeedRate = Math.Abs(acceleratedTargetDelta) / Math.Max(1.0, durationMs) * 1000.0;

        if (settings.DebugMode)
        {
            _debugLogger.LogImpulse(
                horizontal,
                rawDelta,
                acceleratedTargetDelta,
                acceleration.Factor,
                durationMs,
                acceleration.Combo,
                acceleration.ComboRatio,
                acceleration.ElapsedMs,
                acceleration.CadenceRatio);
        }

        lock (_stateLock)
        {
            if (horizontal)
            {
                _horizontalImpulses.Add(impulse);
                if (EnableCoastMotion)
                {
                    _horizontalCoastVelocity = ClampAbs(_horizontalCoastVelocity + coastVelocityKick, CoastMaxVelocity);
                    _horizontalReleaseSeedRate = Math.Clamp(
                        (_horizontalReleaseSeedRate * 0.45) + (releaseSeedRate * 0.55),
                        0.0,
                        CoastMaxVelocity);
                    _horizontalReleaseSeedPending = true;
                }
            }
            else
            {
                _verticalImpulses.Add(impulse);
                if (EnableCoastMotion)
                {
                    _verticalCoastVelocity = ClampAbs(_verticalCoastVelocity + coastVelocityKick, CoastMaxVelocity);
                    _verticalReleaseSeedRate = Math.Clamp(
                        (_verticalReleaseSeedRate * 0.45) + (releaseSeedRate * 0.55),
                        0.0,
                        CoastMaxVelocity);
                    _verticalReleaseSeedPending = true;
                }
            }
            
            RequestFrame();
        }
    }

    private void RequestFrame()
    {
        // Set the latch first: the pump resets it *after* finding no work, so a notch that
        // lands in that window could otherwise be wiped and the pump would sit parked until
        // the next notch arrived (the 10/16/22 ms gaps at the end of a scroll).
        Volatile.Write(ref _frameRequested, 1);
        _wakeEvent.Set();
    }

    private void ClearFrameRequest()
    {
        Volatile.Write(ref _frameRequested, 0);
        _wakeEvent.Reset();
    }

    private bool IsDirectionJitter(bool horizontal, int direction, long nowMs)
    {
        if (direction == 0)
        {
            return false;
        }

        if (horizontal)
        {
            var elapsed = _lastHorizontalDirectionMs == long.MinValue
                ? long.MaxValue
                : nowMs - _lastHorizontalDirectionMs;

            var flipDetected = _lastHorizontalDirection != 0 && direction != _lastHorizontalDirection;
            return flipDetected && elapsed <= DirectionJitterWindowMs && _horizontalCombo >= DirectionJitterMinCombo;
        }

        var verticalElapsed = _lastVerticalDirectionMs == long.MinValue
            ? long.MaxValue
            : nowMs - _lastVerticalDirectionMs;

        var verticalFlipDetected = _lastVerticalDirection != 0 && direction != _lastVerticalDirection;
        return verticalFlipDetected && verticalElapsed <= DirectionJitterWindowMs && _verticalCombo >= DirectionJitterMinCombo;
    }

    private void RegisterDirection(bool horizontal, int direction, long nowMs)
    {
        if (horizontal)
        {
            _lastHorizontalDirection = direction;
            _lastHorizontalDirectionMs = nowMs;
            return;
        }

        _lastVerticalDirection = direction;
        _lastVerticalDirectionMs = nowMs;
    }

    private AccelerationMetrics GetAccelerationFactor(bool horizontal, int direction, long nowMs, AppSettings settings)
    {
        // A window of 0 means every notch stands alone. It has to break out before the combo
        // maths, otherwise each notch still floors to the 1.2x combo boost and the distance
        // stops matching the step size the user dialled in.
        if (settings.AccelerationDeltaMs <= 0)
        {
            return AccelerationMetrics.NoAcceleration;
        }

        if (horizontal)
        {
            if (_lastHorizontalAccelerationDirection != 0 && direction != _lastHorizontalAccelerationDirection)
            {
                _horizontalCombo = 0;
            }

            var elapsed = _lastHorizontalInputMs == long.MinValue
                ? long.MaxValue
                : nowMs - _lastHorizontalInputMs;

            if (elapsed <= settings.AccelerationDeltaMs)
            {
                _horizontalCombo = Math.Min(_horizontalCombo + 1, settings.AccelerationMax);
            }
            else
            {
                _horizontalCombo = 0;
            }

            _lastHorizontalInputMs = nowMs;
            _lastHorizontalAccelerationDirection = direction;
            return ComputeAcceleration(_horizontalCombo, elapsed, settings.AccelerationDeltaMs, settings.AccelerationMax);
        }

        if (_lastVerticalAccelerationDirection != 0 && direction != _lastVerticalAccelerationDirection)
        {
            _verticalCombo = 0;
        }

        var verticalElapsed = _lastVerticalInputMs == long.MinValue
            ? long.MaxValue
            : nowMs - _lastVerticalInputMs;

        if (verticalElapsed <= settings.AccelerationDeltaMs)
        {
            _verticalCombo = Math.Min(_verticalCombo + 1, settings.AccelerationMax);
        }
        else
        {
            _verticalCombo = 0;
        }

        _lastVerticalInputMs = nowMs;
        _lastVerticalAccelerationDirection = direction;
        return ComputeAcceleration(_verticalCombo, verticalElapsed, settings.AccelerationDeltaMs, settings.AccelerationMax);
    }

    private static AccelerationMetrics ComputeAcceleration(int combo, long elapsedMs, int accelerationWindowMs, int accelerationMax)
    {
        var safeWindow = Math.Max(1, accelerationWindowMs);
        var clampedElapsed = Math.Clamp(elapsedMs, 0, safeWindow);
        var cadenceRatio = 1.0 - (clampedElapsed / (double)safeWindow);
        var comboRatio = combo / (double)Math.Max(1, accelerationMax);
        var comboBoost = Math.Pow(Math.Clamp(comboRatio, 0.0, 1.0), 0.45) * AccelerationStrength;
        var cadenceBoost = cadenceRatio * CadenceBoostStrength;
        var factor = Math.Clamp(1.0 + comboBoost + cadenceBoost, 1.0, Math.Min(MaxAccelerationMultiplier, Math.Max(1.0, accelerationMax)));
        return new AccelerationMetrics(factor, combo, clampedElapsed, comboRatio, cadenceRatio);
    }

    private static int ComputeDurationMs(int baseDurationMs, double accelFactor)
    {
        var normalizedBase = Math.Clamp(baseDurationMs, 40, 2000);
        var accelerationImpact = Math.Max(0.0, accelFactor - 1.0);
        var shortenRatio = Math.Min(0.45, accelerationImpact * 0.11);
        var scaled = normalizedBase * (1.0 - shortenRatio);
        return Math.Max(80, (int)Math.Round(scaled));
    }

    private void AnimationLoop()
    {
        long targetTicks = 0;
        long tickIntervalTicks = (long)(Stopwatch.Frequency * AnimationTickMs / 1000.0);

        while (!_disposed)
        {
            _wakeEvent.Wait();
            if (_disposed) break;

            var startTimestamp = Stopwatch.GetTimestamp();
            if (targetTicks == 0 || startTimestamp > targetTicks + tickIntervalTicks)
            {
                targetTicks = startTimestamp;
            }

            // Execute the frame
            var hasWork = ProcessFrame(startTimestamp);

            if (!hasWork)
            {
                ClearFrameRequest();
                targetTicks = 0;

                // A notch may have arrived while this frame was running; without re-checking,
                // the pump would sleep until the *next* notch instead of continuing now.
                if (Volatile.Read(ref _frameRequested) != 0)
                {
                    _wakeEvent.Set();
                }

                continue;
            }

            // Calculate next target
            targetTicks += tickIntervalTicks;
            var currentTimestamp = Stopwatch.GetTimestamp();

            // Busy wait if close, sleep otherwise
            while (currentTimestamp < targetTicks)
            {
                var diffTicks = targetTicks - currentTimestamp;
                var diffMs = (diffTicks * 1000) / Stopwatch.Frequency;
                
                if (diffMs > 1)
                {
                    Thread.Sleep(1);
                }
                else
                {
                    Thread.SpinWait(10);
                }

                currentTimestamp = Stopwatch.GetTimestamp();
            }
        }
    }

    private bool ProcessFrame(long now)
    {
        var nowMs = Environment.TickCount64;
        var gateSettings = _settingsProvider();

        // Zoom key down: stop injecting this instant. The queue is dropped, not paused, because
        // a paused stream would burst through the moment the key came up — in the middle of a
        // zoom gesture, which is exactly the over-zoom this guards against.
        if (WheelGate.IsPauseModifierHeld(IsCtrlPressed(), IsAltPressed(), gateSettings))
        {
            Volatile.Write(
                ref _pauseUntilMs,
                WheelGate.ExtendPauseWindow(
                    nowMs, Volatile.Read(ref _pauseUntilMs), gateSettings.ZoomPauseReleaseHoldMs));
            FlushPendingScroll(WheelGate.ReasonCtrl);
            return false;
        }

        int verticalDeltaToSend;
        int horizontalDeltaToSend;
        int activeVerticalImpulses;
        int activeHorizontalImpulses;
        double residualVerticalSnapshot;
        double residualHorizontalSnapshot;
        double verticalOverscrollOut = 0;
        double horizontalOverscrollOut = 0;

        var bounceEnabled = gateSettings.BoundaryBounce;

        RefreshBoundaryGeometry();

        lock (_stateLock)
        {
            var dtSec = ComputeDeltaSeconds(now);
            _verticalResidual += ConsumeImpulseProgress(_verticalImpulses, now);
            _horizontalResidual += ConsumeImpulseProgress(_horizontalImpulses, now);
            var verticalHasActiveImpulse = _verticalImpulses.Count > 0;
            var horizontalHasActiveImpulse = _horizontalImpulses.Count > 0;
            if (EnableCoastMotion)
            {
                ApplyCoastMotion(
                    ref _verticalResidual,
                    ref _verticalCoastVelocity,
                    ref _verticalReleaseSeedPending,
                    ref _verticalReleaseSeedRate,
                    verticalHasActiveImpulse,
                    _lastVerticalDirection,
                    _lastVerticalInputMs,
                    nowMs,
                    dtSec);
                ApplyCoastMotion(
                    ref _horizontalResidual,
                    ref _horizontalCoastVelocity,
                    ref _horizontalReleaseSeedPending,
                    ref _horizontalReleaseSeedRate,
                    horizontalHasActiveImpulse,
                    _lastHorizontalDirection,
                    _lastHorizontalInputMs,
                    nowMs,
                    dtSec);
            }
            else
            {
                _verticalCoastVelocity = 0;
                _horizontalCoastVelocity = 0;
                _verticalReleaseSeedRate = 0;
                _horizontalReleaseSeedRate = 0;
                _verticalReleaseSeedPending = false;
                _horizontalReleaseSeedPending = false;
            }

            if (bounceEnabled)
            {
                // Past-edge movement drives the spring; whatever the spring settles on is the
                // overscroll the renderer shows this frame.
                verticalOverscrollOut = _verticalBounce.Step(
                    ConsumeOverscroll(ref _verticalResidual, _verticalEdgeActive, _verticalAtStart),
                    _verticalViewport,
                    dtSec);
                horizontalOverscrollOut = _horizontalBounce.Step(
                    ConsumeOverscroll(ref _horizontalResidual, _horizontalEdgeActive, _horizontalAtStart),
                    _horizontalViewport,
                    dtSec);
            }

            verticalDeltaToSend = TakeIntegral(ref _verticalResidual);
            horizontalDeltaToSend = TakeIntegral(ref _horizontalResidual);
            // Never park a partial window on the boundary: that leftover is what fires as a
            // jump on the next notch instead of easing out.
            verticalDeltaToSend = TrimAtEdge(verticalDeltaToSend, ref _verticalResidual, _verticalEdgeActive);
            horizontalDeltaToSend = TrimAtEdge(horizontalDeltaToSend, ref _horizontalResidual, _horizontalEdgeActive);
            ApplyPerTickCap(ref verticalDeltaToSend, ref _verticalResidual);
            ApplyPerTickCap(ref horizontalDeltaToSend, ref _horizontalResidual);
            ApplyDeltaSlewLimit(ref verticalDeltaToSend, ref _verticalResidual, ref _lastVerticalEmittedDelta);
            ApplyDeltaSlewLimit(ref horizontalDeltaToSend, ref _horizontalResidual, ref _lastHorizontalEmittedDelta);
            activeVerticalImpulses = _verticalImpulses.Count;
            activeHorizontalImpulses = _horizontalImpulses.Count;
            residualVerticalSnapshot = _verticalResidual;
            residualHorizontalSnapshot = _horizontalResidual;

            var hasPendingCoastWork =
                EnableCoastMotion &&
                (Math.Abs(_verticalCoastVelocity) >= CoastStopVelocity ||
                 Math.Abs(_horizontalCoastVelocity) >= CoastStopVelocity);

            // Sub-pixel residue alone does not justify another frame: it cannot move the page,
            // and pumping on it is what kept the tail alive for a full second after the scroll
            // had visibly stopped.
            var hasPendingWork =
                activeVerticalImpulses > 0 ||
                activeHorizontalImpulses > 0 ||
                hasPendingCoastWork ||
                !_verticalBounce.IsAtRest ||
                !_horizontalBounce.IsAtRest ||
                Math.Abs(_verticalResidual) >= TailMinimumResidual ||
                Math.Abs(_horizontalResidual) >= TailMinimumResidual;

            if (!hasPendingWork)
            {
                _lastAnimationTimestamp = 0;
                _verticalBounce.Reset();
                _horizontalBounce.Reset();
                _verticalCombo = 0;
                _horizontalCombo = 0;
                _lastVerticalAccelerationDirection = 0;
                _lastHorizontalAccelerationDirection = 0;
                _lastVerticalEmittedDelta = 0;
                _lastHorizontalEmittedDelta = 0;
                return false;
            }
        }

        if (_debugLogger.IsEnabled)
        {
            // The pump must not block on disk I/O, so the logger queues and writes on its own
            // thread. Logging inline was measured as a multi-frame stall in the decay tail.
            _debugLogger.QueueTick(
                now,
                verticalDeltaToSend,
                horizontalDeltaToSend,
                residualVerticalSnapshot,
                residualHorizontalSnapshot,
                activeVerticalImpulses,
                activeHorizontalImpulses);
        }

        // Pixels to notches, paced at the display's refresh rate. Emitting one notch per
        // frame lets the browser interpolate fractionally, which is what makes a 180 Hz
        // panel show a continuous glide instead of a 1-pixel ratchet.
        verticalDeltaToSend = EmitSubNotch(
            now, verticalDeltaToSend, ref _verticalNotchAccumulator, ref _verticalHistory, ref _verticalHistoryIndex, horizontal: false);
        horizontalDeltaToSend = EmitSubNotch(
            now, horizontalDeltaToSend, ref _horizontalNotchAccumulator, ref _horizontalHistory, ref _horizontalHistoryIndex, horizontal: true);

        if (verticalOverscrollOut != 0 || horizontalOverscrollOut != 0)
        {
            EmitOverscroll(verticalOverscrollOut, horizontalOverscrollOut);
        }
        else
        {
            ClearOverscrollIfSet();
        }

        return true;
    }

    private double ComputeDeltaSeconds(long nowTimestamp)
    {
        if (_lastAnimationTimestamp == 0)
        {
            _lastAnimationTimestamp = nowTimestamp;
            return AnimationTickMs / 1000.0;
        }

        var dtSec = (nowTimestamp - _lastAnimationTimestamp) / (double)Stopwatch.Frequency;
        _lastAnimationTimestamp = nowTimestamp;
        return Math.Clamp(dtSec, 0.001, 0.05);
    }

    private static void ApplyCoastMotion(
        ref double residual,
        ref double velocity,
        ref bool releaseSeedPending,
        ref double releaseSeedRate,
        bool hasActiveImpulses,
        int preferredDirection,
        long lastInputMs,
        long nowMs,
        double dtSec)
    {
        if (Math.Abs(velocity) < CoastStopVelocity)
        {
            velocity = 0;
            return;
        }

        var sinceInputMs = lastInputMs == long.MinValue
            ? long.MaxValue
            : Math.Max(0, nowMs - lastInputMs);

        var coasting = sinceInputMs >= CoastStartDelayMs && !hasActiveImpulses;
        var drag = coasting ? CoastDragPerSecond : CoastActiveDragPerSecond;

        if (!hasActiveImpulses && releaseSeedPending)
        {
            var seed = Math.Clamp(releaseSeedRate * ReleaseSeedGain, 0.0, CoastMaxVelocity);
            if (seed > 0)
            {
                var direction = preferredDirection != 0
                    ? preferredDirection
                    : Math.Sign(velocity);

                if (direction == 0)
                {
                    direction = 1;
                }

                var candidate = direction * seed;
                if (Math.Abs(candidate) > Math.Abs(velocity))
                {
                    velocity = candidate;
                }
            }

            releaseSeedPending = false;
            releaseSeedRate = 0;
        }

        if (!hasActiveImpulses)
        {
            residual += velocity * dtSec;

            // Prevent endless 1-2 delta trickle once inertia gets very low.
            if (Math.Abs(velocity) <= TailResidualBleedVelocity && Math.Abs(residual) < 2.0)
            {
                residual *= Math.Exp(-TailResidualBleedPerSecond * dtSec);
            }

            // Once the coast is slower than the stop threshold it is no longer motion, it is
            // residue: it trickled 1 px frames for a second after the scroll had visibly
            // finished, which stretched the pump (and the last frames of the stream) for no
            // visible benefit. Kill anything that cannot make a real pixel this frame.
            if (Math.Abs(residual) < 1.0 && Math.Abs(velocity) < CoastStopVelocity)
            {
                residual = 0;
            }
        }

        velocity *= Math.Exp(-drag * dtSec);
        if (Math.Abs(velocity) < CoastStopVelocity)
        {
            velocity = 0;
        }
    }

    private static double ClampAbs(double value, double maxAbs)
    {
        return Math.Clamp(value, -maxAbs, maxAbs);
    }

    private static double ConsumeImpulseProgress(List<ScrollImpulse> impulses, long now)
    {
        var emitted = 0.0;

        for (var i = impulses.Count - 1; i >= 0; i--)
        {
            emitted += impulses[i].TakeIncrement(now);

            if (impulses[i].IsCompleted)
            {
                impulses.RemoveAt(i);
            }
        }

        return emitted;
    }

    private static int TakeIntegral(ref double value)
    {
        var whole = (int)Math.Truncate(value);
        value -= whole;
        return whole;
    }

    private static void ApplyPerTickCap(ref int deltaToSend, ref double residual)
    {
        if (deltaToSend == 0)
        {
            return;
        }

        var capped = Math.Clamp(deltaToSend, -MaxEmitPerTick, MaxEmitPerTick);
        var spill = deltaToSend - capped;
        if (spill == 0)
        {
            return;
        }

        deltaToSend = capped;
        residual += spill;
    }

    private static void ApplyDeltaSlewLimit(ref int deltaToSend, ref double residual, ref int previousDelta)
    {
        if (deltaToSend == 0)
        {
            previousDelta = 0;
            return;
        }

        if (previousDelta == 0 || Math.Sign(deltaToSend) != Math.Sign(previousDelta))
        {
            previousDelta = deltaToSend;
            return;
        }

        var baseMagnitude = Math.Max(4, Math.Abs(previousDelta));
        // Allow rapid acceleration (60% increase per tick) for flings, but dampen noise.
        // No hard cap (like 18) to prevent "stalling" feeling on fast scrolls.
        var maxStep = Math.Max(2, (int)Math.Round(baseMagnitude * 0.60));
        var minAllowed = previousDelta - maxStep;
        var maxAllowed = previousDelta + maxStep;
        var limited = Math.Clamp(deltaToSend, minAllowed, maxAllowed);
        var spill = deltaToSend - limited;

        if (spill != 0)
        {
            residual += spill;
        }

        deltaToSend = limited;
        previousDelta = deltaToSend;
    }

    private void EmitOverscroll(double vertical, double horizontal)
    {
        _overscrollState?.Set(vertical, horizontal);
    }

    private static int TakeWhole(ref double accumulator)
    {
        var whole = (int)Math.Truncate(accumulator);
        accumulator -= whole;
        return whole;
    }

    private static int TakeRounded(ref double accumulator)
    {
        var rounded = (int)Math.Round(accumulator, MidpointRounding.AwayFromZero);
        accumulator -= rounded;
        return rounded;
    }

    /// <summary>
    /// Smooths and paces the wheel stream handed to the window.
    ///
    /// Windows only scrolls in 120-unit notches, but apps that understand fractional input
    /// (Chromium, Firefox, WebView2) interpolate 1600 position units per notch, which is what
    /// lets a 180 Hz panel render sub-pixel motion. The pixels are first converted to wheel
    /// units and then averaged over the last few frames: truncating a falling curve straight
    /// to whole pixels emitted "1,1,0,1,1,0", a ratchet the eye reads as judder, while a
    /// moving average of the same curve emits a smoothly changing fraction every frame.
    /// Emits stay paced to the display refresh and a partial unit is carried, never dropped,
    /// so total travel stays exact.
    /// </summary>
    private int EmitSubNotch(
        long now,
        int pixels,
        ref double carry,
        ref double[] history,
        ref int historyIndex,
        bool horizontal)
    {
        var hz = _refreshHz > 0 ? _refreshHz : 60;
        var slotTicks = (long)(Stopwatch.Frequency / (double)hz);

        if (_nextNotchTimestamp == 0)
        {
            _nextNotchTimestamp = now;
        }

        // Boxcar filter: same total travel, without the per-frame quantisation steps.
        history[historyIndex % FrameFilterFrames] = pixels;
        historyIndex++;
        var filled = Math.Min(historyIndex, FrameFilterFrames);
        var sum = 0.0;
        for (var i = 0; i < filled; i++)
        {
            sum += history[i];
        }

        carry += sum / filled;

        if (now < _nextNotchTimestamp)
        {
            return 0;
        }

        // Skip whole slots if the pump fell behind, so the cadence never bunches up.
        while (now >= _nextNotchTimestamp + slotTicks)
        {
            _nextNotchTimestamp += slotTicks;
        }

        _nextNotchTimestamp += slotTicks;

        var amount = TakeRounded(ref carry);
        if (amount == 0)
        {
            return 0;
        }

        // Whole wheel units only (100 units = 120 px); the renderer converts them to its own
        // 1600-unit accumulator, giving sub-pixel precision.
        InjectWheelDelta(amount, horizontal);
        return amount;
    }

    private void ClearOverscrollIfSet()
    {
        _overscrollState?.Clear();
    }

    private static void InjectWheelDelta(int delta, bool horizontal)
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
                        dwExtraInfo = InjectionSignature
                    }
                }
            }
        };

        _ = NativeMethods.SendInput((uint)input.Length, input, Marshal.SizeOf<NativeMethods.INPUT>());
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _wakeEvent.Set(); // Wake up thread to exit
        
        lock (_stateLock)
        {
            _lastAnimationTimestamp = 0;
            _verticalCoastVelocity = 0;
            _horizontalCoastVelocity = 0;
            _verticalReleaseSeedRate = 0;
            _horizontalReleaseSeedRate = 0;
            _verticalReleaseSeedPending = false;
            _horizontalReleaseSeedPending = false;
            _lastVerticalEmittedDelta = 0;
            _lastHorizontalEmittedDelta = 0;
            _verticalImpulses.Clear();
            _horizontalImpulses.Clear();
        }

        if (_hookHandle != IntPtr.Zero)
        {
            _ = NativeMethods.UnhookWindowsHookEx(_hookHandle);
            _hookHandle = IntPtr.Zero;
        }

        if (_highResolutionTimerEnabled)
        {
            _ = NativeMethods.timeEndPeriod(HighResolutionTimerPeriodMs);
            _highResolutionTimerEnabled = false;
        }
        
        _wakeEvent.Dispose();
    }

    private enum EasingFunction
    {
        Linear,
        EaseOut,
        EaseIn,
        EaseInOut
    }

    private record struct AccelerationMetrics(
        double Factor,
        int Combo,
        long ElapsedMs,
        double ComboRatio,
        double CadenceRatio)
    {
        public static readonly AccelerationMetrics NoAcceleration = new(1.0, 0, 0, 0, 0);
    }

    private sealed class ScrollImpulse
    {
        private readonly double _totalDelta;
        private readonly long _creationTimestamp;
        private readonly double _durationMs;
        private readonly EasingFunction _easingFunction;
        private readonly double _easingPower;
        private double _emittedDelta;

        public ScrollImpulse(
            double totalDelta,
            long creationTimestamp,
            int durationMs,
            EasingFunction easingFunction,
            double easingPower)
        {
            _totalDelta = totalDelta;
            _creationTimestamp = creationTimestamp;
            _durationMs = durationMs;
            _easingFunction = easingFunction;
            _easingPower = easingPower;
        }

        public bool IsCompleted => Math.Abs(_emittedDelta - _totalDelta) < 0.001;

        public double TakeIncrement(long now)
        {
            if (IsCompleted)
            {
                return 0;
            }

            var elapsedMs = (now - _creationTimestamp) / (double)Stopwatch.Frequency * 1000.0;
            var progress = Math.Clamp(elapsedMs / _durationMs, 0.0, 1.0);
            var easedProgress = ApplyEasing(progress, _easingFunction, _easingPower);
            var targetEmitted = _totalDelta * easedProgress;
            var increment = targetEmitted - _emittedDelta;

            _emittedDelta = targetEmitted;
            return increment;
        }

        private static double ApplyEasing(double t, EasingFunction function, double power)
        {
            return function switch
            {
                EasingFunction.Linear => t,
                EasingFunction.EaseOut => 1.0 - Math.Pow(1.0 - t, power),
                EasingFunction.EaseIn => Math.Pow(t, power),
                EasingFunction.EaseInOut => t < 0.5
                    ? 0.5 * Math.Pow(2 * t, power)
                    : 1.0 - 0.5 * Math.Pow(2 * (1 - t), power),
                _ => t
            };
        }
    }
}
