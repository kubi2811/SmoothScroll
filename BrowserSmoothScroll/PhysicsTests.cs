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
