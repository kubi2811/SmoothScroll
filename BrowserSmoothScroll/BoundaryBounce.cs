using System;

namespace BrowserSmoothScroll;

/// <summary>
/// Phone-style boundary bounce.
///
/// When the scroll runs past the start or end of the content it keeps moving, but the
/// distance is compressed (<see cref="Rubber"/>), so the overscroll is a short springy
/// pull rather than a hard stop. Releasing the wheel lets the spring snap back, which is
/// what reads as the iOS/Android rebound.
///
/// The model is a damped spring in compressed (visual) space: critically damped while the
/// wheel is still turning so the pull stays bolted to the wheel and cannot wobble, and
/// softer with one soft overshoot once released. The maths is pure and frame-rate
/// independent, so identical inputs always produce identical outputs and the behaviour can
/// be unit-tested without a window or a browser.
/// </summary>
internal sealed class BoundaryBounce
{
    private const double PullStiffness = 900.0;
    private const double PullDampingRatio = 1.0;
    private const double ReleaseStiffness = 420.0;
    private const double ReleaseDampingRatio = 0.62;

    private const double RestOffset = 0.05;
    private const double RestVelocity = 2.0;
    private const double MaxRubberFraction = 0.16;
    private const double MaxDtSec = 0.032;

    private double _offset;
    private double _velocity;
    // Raw distance demanded past the edge, before the rubber curve compresses it.
    private double _demand;

    public double Offset => _offset;

    public bool IsAtRest => Math.Abs(_offset) < RestOffset && Math.Abs(_velocity) < RestVelocity;

    public void Reset()
    {
        _offset = 0;
        _velocity = 0;
        _demand = 0;
    }

    /// <summary>
    /// Advances the spring one frame and returns the overscroll to draw this frame, already
    /// compressed. <paramref name="boundaryPixels"/> is the raw scroll distance that wanted
    /// to happen past the edge; 0 when nothing is driving it.
    /// </summary>
    public double Step(double boundaryPixels, double viewportSize, double dtSec)
    {
        dtSec = Math.Clamp(dtSec, 0.0005, MaxDtSec);
        var driven = Math.Abs(boundaryPixels) > 0.0001;

        double target = 0;
        if (driven)
        {
            // Accumulate the raw distance the wheel keeps demanding past the edge, then
            // compress it: the spring pulls toward that target, so the pull grows while the
            // user keeps scrolling and stops growing exactly as the curve saturates.
            _demand += boundaryPixels;
            target = Rubber(_demand, viewportSize);
        }

        var stiffness = driven ? PullStiffness : ReleaseStiffness;
        var ratio = driven ? PullDampingRatio : ReleaseDampingRatio;
        var omega = Math.Sqrt(stiffness);

        // Damped spring toward the target (zero on release), integrated semi-implicitly.
        var accel = (-stiffness * (_offset - target)) - (2.0 * ratio * omega * _velocity);
        _velocity += accel * dtSec;
        _offset += _velocity * dtSec;

        // Hard-bound the visual pull so a stuck spring can never park the view off-page.
        var limit = LimitFor(viewportSize);
        _offset = Math.Clamp(_offset, -limit, limit);

        if (!driven)
        {
            // Release: the demand unwinds with the spring so the next pull starts clean.
            _demand *= Math.Max(0.0, 1.0 - (12.0 * dtSec));
            if (Math.Abs(_demand) < 0.5)
            {
                _demand = 0;
            }

            if (IsAtRest && _demand == 0)
            {
                Reset();
            }
        }

        return _offset;
    }

    private static double LimitFor(double viewportSize) => Math.Max(1.0, viewportSize * MaxRubberFraction);

    /// <summary>
    /// Compresses an overscroll distance so it asymptotes instead of running away: roughly
    /// linear for small pulls, saturating near the limit for large ones. This is why a phone
    /// bounce never scrolls off into space however hard you flick.
    /// </summary>
    public static double Rubber(double rawOverscroll, double viewportSize)
    {
        if (rawOverscroll == 0)
        {
            return 0;
        }

        var limit = LimitFor(viewportSize);
        var sign = Math.Sign(rawOverscroll);
        var magnitude = Math.Abs(rawOverscroll);
        return sign * limit * (1.0 - (1.0 / (1.0 + (magnitude / limit))));
    }

    /// <summary>Inverse of <see cref="Rubber"/>; saturates just below the limit.</summary>
    public static double Unrubber(double compressed, double viewportSize)
    {
        if (compressed == 0)
        {
            return 0;
        }

        var limit = LimitFor(viewportSize);
        var sign = Math.Sign(compressed);
        var magnitude = Math.Clamp(Math.Abs(compressed), 0.0, limit * 0.98);
        return sign * (magnitude / (1.0 - (magnitude / limit)));
    }
}
