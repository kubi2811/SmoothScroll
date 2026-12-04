using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace BrowserSmoothScroll;

/// <summary>
/// Self-contained physics tests, run with <c>BrowserSmoothScroll.exe --runtests</c>.
/// No test framework: the app is a single-file WinExe and a dependency-free runner keeps
/// the release build free of test assemblies. Exit code is the number of failures.
/// </summary>
internal static class PhysicsTests
{
    private static int _passed;
    private static readonly List<string> Failures = [];

    public static int Run()
    {
        TestRubberIsMonotonicAndBounded();
        TestRubberIsInvertible();
        TestRubberScalesWithViewport();
        TestBounceIsDrivenByBoundaryPixels();
        TestBounceReleasesBackToZero();
        TestBounceNeverExceedsLimit();
        TestBounceIsFrameRateIndependent();
        TestBounceIgnoresInwardMovement();
        TestGatePassesModifierZoom();
        TestGateHonoursReleaseHold();
        TestGatePassesZoomSurfaces();
        TestGateResumesWhenClear();
        TestGateExtensionNeverShortens();
        TestGateZoomZoneMatching();
        TestGateYieldsToExtension();
        TestBridgeOnlyMatchesItsOwnBrowser();
        TestBridgeFamilyMapping();

        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"physics tests: {_passed} passed, {Failures.Count} failed"));
        foreach (var failure in Failures)
        {
            Console.WriteLine($"  FAIL {failure}");
        }

        return Failures.Count;
    }

    private static void Check(bool condition, string name)
    {
        if (condition)
        {
            _passed++;
        }
        else
        {
            Failures.Add(name);
        }
    }

    private static void TestRubberIsMonotonicAndBounded()
    {
        const double viewport = 1000;
        var previous = 0.0;
        var monotonic = true;
        for (var raw = 1.0; raw <= 20000.0; raw *= 1.4)
        {
            var compressed = BoundaryBounce.Rubber(raw, viewport);
            if (compressed <= previous || compressed >= viewport * 0.16 + 0.001)
            {
                monotonic = false;
            }

            previous = compressed;
        }

        Check(monotonic, "rubber: strictly increasing and never reaches the limit");
        Check(BoundaryBounce.Rubber(0, viewport) == 0, "rubber: zero input maps to zero");
        Check(
            Math.Abs(BoundaryBounce.Rubber(-500, viewport) + BoundaryBounce.Rubber(500, viewport)) < 1e-9,
            "rubber: symmetric for negative overscroll");
    }

    private static void TestRubberIsInvertible()
    {
        const double viewport = 800;
        var worst = 0.0;
        foreach (var raw in new[] { 5.0, 25.0, 80.0, 200.0 })
        {
            var roundTrip = BoundaryBounce.Unrubber(BoundaryBounce.Rubber(raw, viewport), viewport);
            worst = Math.Max(worst, Math.Abs(roundTrip - raw));
        }

        Check(worst < 0.01, $"rubber: round trip error {worst:F4} px is under 0.01");
    }

    private static void TestRubberScalesWithViewport()
    {
        // A taller window may be pulled further: the limit is a fraction of the viewport.
        var small = BoundaryBounce.Rubber(400, 600);
        var large = BoundaryBounce.Rubber(400, 1200);
        Check(large > small, "rubber: limit scales with the viewport height");
    }

    private static void TestBounceIsDrivenByBoundaryPixels()
    {
        var bounce = new BoundaryBounce();
        const double dt = 1.0 / 500.0;
        double peak = 0;
        for (var i = 0; i < 200; i++)
        {
            peak = Math.Max(peak, Math.Abs(bounce.Step(2.0, 1080, dt)));
        }

        Check(peak > 0.5, $"bounce: sustained input produces a visible pull (peak {peak:F2} px)");
    }

    private static void TestBounceReleasesBackToZero()
    {
        var bounce = new BoundaryBounce();
        const double dt = 1.0 / 500.0;
        for (var i = 0; i < 120; i++)
        {
            bounce.Step(3.0, 1080, dt);
        }

        var pulled = Math.Abs(bounce.Offset);
        for (var i = 0; i < 600; i++)
        {
            bounce.Step(0, 1080, dt);
        }

        Check(pulled > 1.0, $"bounce: pull reached {pulled:F1} px before release");
        Check(bounce.IsAtRest, "bounce: settles at rest after release");
        Check(Math.Abs(bounce.Offset) < 0.01, "bounce: returns exactly to zero");
    }

    private static void TestBounceNeverExceedsLimit()
    {
        var bounce = new BoundaryBounce();
        const double dt = 1.0 / 500.0;
        const double viewport = 1080;
        var worst = 0.0;
        for (var i = 0; i < 4000; i++)
        {
            worst = Math.Max(worst, Math.Abs(bounce.Step(40.0, viewport, dt)));
        }

        Check(worst <= viewport * 0.16 + 0.01, $"bounce: pull bounded at {worst:F1} px");
    }

    private static void TestBounceIsFrameRateIndependent()
    {
        // Same wall-clock input at two frame rates must land close together.
        var fast = new BoundaryBounce();
        var slow = new BoundaryBounce();
        for (var i = 0; i < 500; i++)
        {
            fast.Step(110.0 / 500.0, 1080, 1.0 / 500.0);
        }

        for (var i = 0; i < 60; i++)
        {
            slow.Step(110.0 / 60.0, 1080, 1.0 / 60.0);
        }

        var delta = Math.Abs(fast.Offset - slow.Offset);
        Check(delta < 4.0, $"bounce: 500 Hz and 60 Hz agree within 4 px (delta {delta:F2})");
    }

    private static void TestGatePassesModifierZoom()
    {
        var settings = new AppSettings();
        const long now = 100_000;

        var ctrl = WheelGate.Decide(true, false, false, extensionActive: false, settings, now, 0);
        var alt = WheelGate.Decide(false, true, false, extensionActive: false, settings, now, 0);
        Check(ctrl.PassThrough, "gate: ctrl+wheel passes through untouched");
        Check(alt.PassThrough, "gate: alt+wheel passes through untouched");
        Check(ctrl.PauseUntilMs > now, "gate: zoom key arms the release hold");
        Check(
            WheelGate.IsPauseModifierHeld(true, false, settings) &&
            WheelGate.IsPauseModifierHeld(false, true, settings),
            "gate: both modifiers pause the pump");

        var disabled = new AppSettings { PauseWhileCtrlHeld = false, PauseWhileAltHeld = false };
        Check(
            !WheelGate.Decide(true, false, false, extensionActive: false, disabled, now, 0).PassThrough,
            "gate: turning the protection off restores smoothing under ctrl");
    }

    private static void TestGateHonoursReleaseHold()
    {
        var settings = new AppSettings { ZoomPauseReleaseHoldMs = 200 };
        const long now = 500_000;

        var held = WheelGate.Decide(true, false, false, extensionActive: false, settings, now, 0);
        Check(
            held.PauseUntilMs == now + 200,
            $"gate: hold set to release+200ms (got {held.PauseUntilMs - now}ms)");

        var tail = WheelGate.Decide(false, false, false, extensionActive: false, settings, now + 50, held.PauseUntilMs);
        Check(tail.PassThrough, "gate: notches in the zoom tail still pass through");

        var resumed = WheelGate.Decide(false, false, false, extensionActive: false, settings, now + 201, held.PauseUntilMs);
        Check(!resumed.PassThrough, "gate: smoothing resumes once the hold expires");
    }

    private static void TestGatePassesZoomSurfaces()
    {
        var settings = new AppSettings();
        var inZone = WheelGate.Decide(false, false, true, extensionActive: false, settings, 1_000, 0);
        Check(inZone.PassThrough, "gate: a detected zoom surface passes the wheel through");

        var off = new AppSettings { DetectZoomSurfaces = false };
        Check(
            !WheelGate.Decide(false, false, true, extensionActive: false, off, 1_000, 0).PassThrough,
            "gate: surface detection can be switched off");
    }

    private static void TestGateResumesWhenClear()
    {
        var settings = new AppSettings();
        var plain = WheelGate.Decide(false, false, false, extensionActive: false, settings, 7_000, 6_000);
        Check(!plain.PassThrough, "gate: a plain wheel notch is smoothed");
        Check(plain.Reason == WheelGate.ReasonSmooth, "gate: plain notch reports smooth");

        var disabled = new AppSettings { Enabled = false };
        Check(
            WheelGate.Decide(false, false, false, extensionActive: false, disabled, 7_000, 0).PassThrough,
            "gate: disabled app passes everything through");
    }

    private static void TestGateExtensionNeverShortens()
    {
        Check(WheelGate.ExtendPauseWindow(1_000, 5_000, 200) == 5_000, "gate: hold never shortens an existing window");
        Check(WheelGate.ExtendPauseWindow(1_000, 900, 200) == 1_200, "gate: hold extends from now when longer");
        Check(WheelGate.ExtendPauseWindow(1_000, 900, 0) == 1_000, "gate: a zero hold adds nothing");
    }

    private static void TestGateZoomZoneMatching()
    {
        var window = (IntPtr)42;
        const int tolerance = 48;
        const long now = 10_000;

        Check(
            WheelGate.IsInsideZoomZone(500, 300, window, window, 510, 310, now + 500, now, tolerance),
            "gate: a point on the surface is inside the zone");
        Check(
            !WheelGate.IsInsideZoomZone(900, 300, window, window, 510, 310, now + 500, now, tolerance),
            "gate: a point elsewhere is outside the zone");
        Check(
            !WheelGate.IsInsideZoomZone(500, 300, window, window, 510, 310, now - 1, now, tolerance),
            "gate: an expired zone no longer matches");
        Check(
            !WheelGate.IsInsideZoomZone(500, 300, (IntPtr)7, window, 510, 310, now + 500, now, tolerance),
            "gate: a different window is never matched");
    }

    private static void TestGateYieldsToExtension()
    {
        var settings = new AppSettings();
        const long now = 20_000;

        var yielded = WheelGate.Decide(false, false, false, extensionActive: true, settings, now, 0);
        Check(yielded.PassThrough, "gate: the extension in front wins the wheel");
        Check(yielded.Reason == WheelGate.ReasonExtension, "gate: extension reason reported");

        var ignored = new AppSettings { RespectBrowserExtension = false };
        Check(
            !WheelGate.Decide(false, false, false, extensionActive: true, ignored, now, 0).PassThrough,
            "gate: the extension override can be switched off");
    }

    private static void TestBridgeOnlyMatchesItsOwnBrowser()
    {
        var bridge = new ExtensionBridge(0); // no listener started
        const long now = 50_000;

        Check(!bridge.IsActive("opera", now), "bridge: silent until the extension pings");

        bridge.Record("opera", now);
        Check(bridge.IsActive("opera", now + 1000), "bridge: a ping from opera stands the app down in opera");
        Check(!bridge.IsActive("chrome", now + 1000), "bridge: a ping from opera does not affect chrome");
        Check(!bridge.IsActive("opera", now + ExtensionBridge.PingWindowMs + 1), "bridge: the ping goes stale");

        bridge.Record(BrowserFamilies.Other, now);
        Check(!bridge.IsActive("other", now), "bridge: unknown families are never matched");
    }

    private static void TestBridgeFamilyMapping()
    {
        Check(BrowserFamilies.FromProcessName("opera") == "opera", "family: opera.exe maps to opera");
        Check(BrowserFamilies.FromProcessName("msedge") == "edge", "family: msedge maps to edge");
        Check(BrowserFamilies.FromProcessName("explorer") == BrowserFamilies.Other, "family: non-browsers map to other");
        Check(BrowserFamilies.FromUserAgent("Mozilla/5.0 Chrome/143.0.0.0 Safari/537.36 OPR/127.0.0.0") == "opera", "family: Opera UA");
        Check(BrowserFamilies.FromUserAgent("Mozilla/5.0 Chrome/143.0.0.0 Safari/537.36 Edg/143.0.0.0") == "edge", "family: Edge UA");
        Check(BrowserFamilies.FromUserAgent("Mozilla/5.0 Chrome/143.0.0.0 Safari/537.36") == "chrome", "family: Chrome UA");
        Check(ExtensionBridge.QueryFamily("/ping?ua=opera") == "opera", "bridge: query parsed");
        Check(ExtensionBridge.QueryFamily("/ping") == BrowserFamilies.Other, "bridge: missing query is other");
        Check(ExtensionBridge.QueryFamily("/ping?x=1&ua=edge%20") == "edge", "bridge: query decoded and trimmed");
    }

    private static void TestBounceIgnoresInwardMovement()
    {
        var bounce = new BoundaryBounce();
        for (var i = 0; i < 10; i++)
        {
            bounce.Step(0, 1080, 1.0 / 500.0);
        }

        Check(bounce.IsAtRest && bounce.Offset == 0, "bounce: no pull without boundary input");
    }
}
