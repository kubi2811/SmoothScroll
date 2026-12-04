namespace BrowserSmoothScroll;

/// <summary>
/// Decides whether a wheel notch is smoothed by this app or handed to the target untouched.
///
/// Two kinds of wheel input must never be turned into a smooth stream. The first is zoom:
/// Ctrl+wheel (browser zoom), and Alt+wheel in apps that bind it. The second is a surface
/// that zooms instead of scrolling — a map, a canvas editor, an image viewer — which reacts
/// to every injected notch as its own discrete zoom step, so one notch becomes a dozen and
/// the view rockets past what the user asked for. Both are handled by pass-through, and any
/// scroll already in flight is flushed so nothing of ours lands while the user is zooming.
///
/// Kept free of hooks, timers and Win32 so the decision can be unit tested.
/// </summary>
internal static class WheelGate
{
    public const string ReasonDisabled = "pass-disabled";
    public const string ReasonCtrl = "modifier-zoom-passthrough";
    public const string ReasonAlt = "modifier-zoom-passthrough";
    public const string ReasonHold = "zoom-release-hold";
    public const string ReasonZone = "zoom-surface-passthrough";
    public const string ReasonExtension = "extension-handles-wheel";
    public const string ReasonSmooth = "smooth";

    /// <summary>True while a key that means "this wheel is a zoom" is down.</summary>
    public static bool IsPauseModifierHeld(bool ctrlHeld, bool altHeld, AppSettings settings)
    {
        return (settings.PauseWhileCtrlHeld && ctrlHeld)
            || (settings.PauseWhileAltHeld && altHeld);
    }

    /// <summary>
    /// Pushes the resume deadline out by the configured hold. The hold covers the tail of a
    /// zoom gesture: notches still in flight when the key comes up would otherwise start a
    /// fresh animation and be swallowed instead of zooming.
    /// </summary>
    public static long ExtendPauseWindow(long nowMs, long pauseUntilMs, int holdMs)
    {
        var candidate = nowMs + Math.Max(0, holdMs);
        return candidate > pauseUntilMs ? candidate : pauseUntilMs;
    }

    /// <summary>Whether a point is inside a known zoom-only surface, within tolerance.</summary>
    public static bool IsInsideZoomZone(
        int pointX,
        int pointY,
        IntPtr window,
        IntPtr zoneWindow,
        int zoneX,
        int zoneY,
        long expiresMs,
        long nowMs,
        int tolerancePx)
    {
        if (expiresMs == 0 || nowMs >= expiresMs)
        {
            return false;
        }

        if (zoneWindow != IntPtr.Zero && window != IntPtr.Zero && zoneWindow != window)
        {
            return false;
        }

        var dx = Math.Abs(pointX - zoneX);
        var dy = Math.Abs(pointY - zoneY);
        return dx <= tolerancePx && dy <= tolerancePx;
    }

    /// <summary>The whole decision, with the pause deadline it implies.</summary>
    public static WheelGateVerdict Decide(
        bool ctrlHeld,
        bool altHeld,
        bool inZoomZone,
        bool extensionActive,
        AppSettings settings,
        long nowMs,
        long pauseUntilMs)
    {
        if (!settings.Enabled)
        {
            return new WheelGateVerdict(true, ReasonDisabled, pauseUntilMs);
        }

        // The extension is running in the browser in front and does its own smoothing. Passing the
        // notch through untouched means one notch is smoothed once, by the extension, instead of
        // twice: this app's stream, then each injected event smoothed again by the content script.
        if (settings.RespectBrowserExtension && extensionActive)
        {
            return new WheelGateVerdict(true, ReasonExtension, pauseUntilMs);
        }

        if (IsPauseModifierHeld(ctrlHeld, altHeld, settings))
        {
            var reason = settings.PauseWhileCtrlHeld && ctrlHeld ? ReasonCtrl : ReasonAlt;
            return new WheelGateVerdict(
                true,
                reason,
                ExtendPauseWindow(nowMs, pauseUntilMs, settings.ZoomPauseReleaseHoldMs));
        }

        if (nowMs < pauseUntilMs)
        {
            return new WheelGateVerdict(true, ReasonHold, pauseUntilMs);
        }

        if (settings.DetectZoomSurfaces && inZoomZone)
        {
            return new WheelGateVerdict(true, ReasonZone, pauseUntilMs);
        }

        return new WheelGateVerdict(false, ReasonSmooth, pauseUntilMs);
    }
}

/// <summary>Outcome of one gate decision. <c>Reason</c> is what the debug log prints.</summary>
internal readonly record struct WheelGateVerdict(bool PassThrough, string Reason, long PauseUntilMs);
