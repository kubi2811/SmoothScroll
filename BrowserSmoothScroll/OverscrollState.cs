using System;
using System.IO;
using System.Text.Json;

namespace BrowserSmoothScroll;

/// <summary>
/// Publishes the current boundary-overscroll to a small JSON file that the settings UI and
/// the benchmark harness can read. The wheel hook has no way to move a page by itself, so
/// the bounce is published as state rather than injected as input: the renderer that shows
/// it (the preview in Settings, or the diagnostics view) reads the same numbers.
/// </summary>
internal sealed class OverscrollState
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    private readonly object _sync = new();
    private readonly string _path;
    private double _vertical;
    private double _horizontal;
    private long _updatedMs;
    private bool _written;

    public OverscrollState(string path)
    {
        _path = path;
    }

    public void Set(double vertical, double horizontal)
    {
        lock (_sync)
        {
            _vertical = vertical;
            _horizontal = horizontal;
            _updatedMs = Environment.TickCount64;
            _written = true;
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            if (_vertical == 0 && _horizontal == 0 && !_written)
            {
                return;
            }

            _vertical = 0;
            _horizontal = 0;
            _updatedMs = Environment.TickCount64;
            _written = false;
        }
    }

    /// <summary>Flushes the current state. Called at a low rate, never per frame.</summary>
    public void Flush()
    {
        double vertical;
        double horizontal;
        long updatedMs;
        bool written;

        lock (_sync)
        {
            vertical = _vertical;
            horizontal = _horizontal;
            updatedMs = _updatedMs;
            written = _written;
        }

        if (!written && vertical == 0 && horizontal == 0)
        {
            return;
        }

        try
        {
            var payload = new OverscrollPayload
            {
                Vertical = Math.Round(vertical, 2),
                Horizontal = Math.Round(horizontal, 2),
                UpdatedMs = updatedMs
            };
            var json = JsonSerializer.Serialize(payload, JsonOptions);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, _path, overwrite: true);
        }
        catch (IOException)
        {
            // Diagnostics only; a locked file must never disturb scrolling.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    internal sealed class OverscrollPayload
    {
        public double Vertical { get; set; }
        public double Horizontal { get; set; }
        public long UpdatedMs { get; set; }
    }
}
