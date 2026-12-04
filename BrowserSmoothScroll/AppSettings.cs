using System.Text.Json.Serialization;

namespace BrowserSmoothScroll;

internal sealed class AppSettings
{
    public bool Enabled { get; set; } = true;
    public bool AutoStartOnLogin { get; set; } = true;
    public bool EnableForAllAppsByDefault { get; set; } = true;
    public int StepSize { get; set; } = 120;
    public int AnimationTimeMs { get; set; } = 550;
    public int AccelerationDeltaMs { get; set; } = 70;
    public int AccelerationMax { get; set; } = 7;
    public int TailToHeadRatio { get; set; } = 3;
    public bool AnimationEasing { get; set; } = true;
    public bool BoundaryBounce { get; set; } = true;
    public int ArrowKeyStepSize { get; set; } = 50;
    public bool ShiftKeyHorizontalScrolling { get; set; } = true;
    public bool HorizontalSmoothness { get; set; } = true;
    public bool ReverseWheelDirection { get; set; } = false;
    public bool DebugMode { get; set; } = false;

    // Zoom protection. Ctrl/Alt+wheel is one discrete zoom step per notch, and a surface that
    // zooms instead of scrolling (map, canvas editor, image viewer) treats every injected
    // notch as a step too, so smoothing turns one notch into a dozen zoom levels. While a
    // pause modifier is held - or the pointer is on a surface that ignored our scroll - the
    // wheel is handed to the target untouched and anything already in flight is flushed.
    public bool PauseWhileCtrlHeld { get; set; } = true;
    public bool PauseWhileAltHeld { get; set; } = true;
    public bool DetectZoomSurfaces { get; set; } = true;

    // The extension and this app both smooth the wheel. The extension announces itself on
    // loopback, and when it is live in the browser in front the app stands down for that browser
    // so one notch is only ever smoothed once.
    public bool RespectBrowserExtension { get; set; } = true;

    // Notches arriving this soon after the key is released still pass through, so the tail of
    // a zoom gesture cannot be swallowed into a new glide.
    public int ZoomPauseReleaseHoldMs { get; set; } = 200;
    public string ProcessAllowList { get; set; } = "chrome,msedge";
    public string ProcessBlockList { get; set; } = "";

    [JsonIgnore]
    public string[] AllowedProcessNames =>
        ProcessAllowList
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(static name => name.ToLowerInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    [JsonIgnore]
    public string[] BlockedProcessNames =>
        ProcessBlockList
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(static name => name.ToLowerInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    public AppSettings Clone() =>
        new()
        {
            Enabled = Enabled,
            AutoStartOnLogin = AutoStartOnLogin,
            EnableForAllAppsByDefault = EnableForAllAppsByDefault,
            StepSize = StepSize,
            AnimationTimeMs = AnimationTimeMs,
            AccelerationDeltaMs = AccelerationDeltaMs,
            AccelerationMax = AccelerationMax,
            TailToHeadRatio = TailToHeadRatio,
            AnimationEasing = AnimationEasing,
            BoundaryBounce = BoundaryBounce,
            ArrowKeyStepSize = ArrowKeyStepSize,
            ShiftKeyHorizontalScrolling = ShiftKeyHorizontalScrolling,
            HorizontalSmoothness = HorizontalSmoothness,
            ReverseWheelDirection = ReverseWheelDirection,
            DebugMode = DebugMode,
            PauseWhileCtrlHeld = PauseWhileCtrlHeld,
            PauseWhileAltHeld = PauseWhileAltHeld,
            DetectZoomSurfaces = DetectZoomSurfaces,
            RespectBrowserExtension = RespectBrowserExtension,
            ZoomPauseReleaseHoldMs = ZoomPauseReleaseHoldMs,
            ProcessAllowList = ProcessAllowList,
            ProcessBlockList = ProcessBlockList
        };

    public void Normalize()
    {
        StepSize = Math.Clamp(StepSize, 20, 600);
        AnimationTimeMs = Math.Clamp(AnimationTimeMs, 40, 2000);
        AccelerationDeltaMs = Math.Clamp(AccelerationDeltaMs, 0, 500);
        AccelerationMax = Math.Clamp(AccelerationMax, 1, 20);
        TailToHeadRatio = Math.Clamp(TailToHeadRatio, 1, 10);
        ArrowKeyStepSize = Math.Clamp(ArrowKeyStepSize, 10, 1000);
        ZoomPauseReleaseHoldMs = Math.Clamp(ZoomPauseReleaseHoldMs, 0, 1000);
        ProcessAllowList = string.Join(
            ",",
            AllowedProcessNames.Where(static name => !string.IsNullOrWhiteSpace(name)));
        ProcessBlockList = string.Join(
            ",",
            BlockedProcessNames.Where(static name => !string.IsNullOrWhiteSpace(name)));

        if (string.IsNullOrWhiteSpace(ProcessAllowList))
        {
            ProcessAllowList = "chrome,msedge";
        }
    }
}
