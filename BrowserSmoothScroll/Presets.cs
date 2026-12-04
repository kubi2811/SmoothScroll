namespace BrowserSmoothScroll;

/// <summary>
/// Shipped presets. Each one is a complete, tested tuning rather than a half-set, so a user
/// starting from a preset knows every value belongs to the same curve.
/// </summary>
internal static class Presets
{
    public sealed record Preset(
        string Name,
        int StepSize,
        int AnimationTimeMs,
        int AccelerationMax,
        int AccelerationDeltaMs,
        int TailToHeadRatio,
        int ArrowKeyStepSize);

    public static readonly Preset[] All =
    [
        // The reference tuning: 100 px per notch, 400 ms glide, gentle acceleration.
        new("Default", 100, 400, 3, 50, 4, 150),
        // Long, floaty glide for reading pages.
        new("iPhone", 120, 600, 3, 50, 3, 150),
        // Snappy: the glide ends almost as soon as it starts.
        new("Opera", 120, 120, 3, 50, 3, 150),
        // Very short glide for high-refresh input devices.
        new("IE", 120, 60, 3, 50, 3, 150),
    ];

    public static Preset Default => All[0];

    public static void Apply(AppSettings settings, Preset preset)
    {
        settings.StepSize = preset.StepSize;
        settings.AnimationTimeMs = preset.AnimationTimeMs;
        settings.AccelerationMax = preset.AccelerationMax;
        settings.AccelerationDeltaMs = preset.AccelerationDeltaMs;
        settings.TailToHeadRatio = preset.TailToHeadRatio;
        settings.ArrowKeyStepSize = preset.ArrowKeyStepSize;
    }
}
