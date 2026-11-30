using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace BrowserSmoothScroll;

/// <summary>
/// Telemetry logger. Everything that touches disk is queued and written by a dedicated
/// low-priority thread, so a debug-logging run never blocks the animation pump or the mouse
/// hook. Logging inline on the pump was measured as a multi-frame stall in the decay tail.
/// </summary>
internal sealed class ScrollDebugLogger : IDisposable
{
    private const int MaxQueuedLines = 200_000;

    private readonly object _sync = new();
    private readonly ConcurrentQueue<string> _queue = new();
    private readonly SemaphoreSlim _signal = new(0);
    private readonly string _logsDirectory;
    private Thread? _writerThread;
    private StreamWriter? _writer;
    private volatile bool _running;
    private bool _enabled;
    private bool _disposed;

    public ScrollDebugLogger(string logsDirectory)
    {
        _logsDirectory = logsDirectory;
    }

    public string LogsDirectory => _logsDirectory;

    public bool IsEnabled => _enabled;

    public void SetEnabled(bool enabled)
    {
        lock (_sync)
        {
            if (_disposed || enabled == _enabled)
            {
                return;
            }

            _enabled = enabled;

            if (_enabled)
            {
                OpenWriterLocked();
                StartWriterLocked();
                EnqueueLocked($"{Stamp()} SESSION START app={Application.ProductVersion}");
            }
            else
            {
                EnqueueLocked($"{Stamp()} SESSION STOP");
                StopWriterLocked();
            }
        }
    }

    public void LogImpulse(
        bool horizontal,
        int rawDelta,
        double targetDelta,
        double accelerationFactor,
        int durationMs,
        int combo,
        double comboRatio,
        long elapsedMs,
        double cadenceRatio)
    {
        if (!_enabled)
        {
            return;
        }

        var direction = horizontal ? "H" : "V";
        Enqueue(string.Create(
            CultureInfo.InvariantCulture,
            $"{Stamp()} IMPULSE dir={direction} raw={rawDelta} target={targetDelta:F3} accel={accelerationFactor:F3} durationMs={durationMs} combo={combo} comboRatio={comboRatio:F3} elapsedMs={elapsedMs} cadence={cadenceRatio:F3}"));
    }

    public void LogHookWheel(
        bool horizontal,
        int rawDelta,
        bool injected,
        bool selfInjected,
        uint pid,
        string action)
    {
        if (!_enabled)
        {
            return;
        }

        var direction = horizontal ? "H" : "V";
        var source = !injected
            ? "raw"
            : selfInjected
                ? "self-injected"
                : "external-injected";

        Enqueue(string.Create(
            CultureInfo.InvariantCulture,
            $"{Stamp()} HOOK action={action} dir={direction} raw={rawDelta} source={source} pid={pid}"));
    }

    /// <summary>
    /// Queues one frame record. <paramref name="timestamp"/> is the pump's own stopwatch
    /// value, so the recorded elapsed time reflects the frame, not the write.
    /// </summary>
    public void QueueTick(
        long timestamp,
        int outVertical,
        int outHorizontal,
        double residualVertical,
        double residualHorizontal,
        int activeVerticalImpulses,
        int activeHorizontalImpulses)
    {
        if (!_enabled)
        {
            return;
        }

        // QPC timestamp written before the line is queued, so the recorded time is the frame,
        // not the write. DateTime.Now was too coarse (15.6 ms) to see sub-millisecond stalls.
        Enqueue(string.Create(
            CultureInfo.InvariantCulture,
            $"{Stamp()} TICK outV={outVertical} outH={outHorizontal} resV={residualVertical:F3} resH={residualHorizontal:F3} activeV={activeVerticalImpulses} activeH={activeHorizontalImpulses} qpc={timestamp}"));
    }

    public void LogTick(
        int outVertical,
        int outHorizontal,
        double residualVertical,
        double residualHorizontal,
        int activeVerticalImpulses,
        int activeHorizontalImpulses)
    {
        QueueTick(
            Stopwatch.GetTimestamp(),
            outVertical,
            outHorizontal,
            residualVertical,
            residualHorizontal,
            activeVerticalImpulses,
            activeHorizontalImpulses);
    }

    public void LogSkippedWheel(string reason, uint pid, int rawDelta)
    {
        if (!_enabled)
        {
            return;
        }

        Enqueue(string.Create(
            CultureInfo.InvariantCulture,
            $"{Stamp()} SKIP reason={reason} pid={pid} raw={rawDelta}"));
    }

    private static string Stamp() => DateTime.Now.ToString("O", CultureInfo.InvariantCulture);

    private void Enqueue(string line)
    {
        if (!_enabled || _disposed)
        {
            return;
        }

        // Never block the caller: a full queue drops the line rather than stalling a frame.
        if (_queue.Count >= MaxQueuedLines)
        {
            return;
        }

        _queue.Enqueue(line);
        if (_signal.CurrentCount == 0)
        {
            _signal.Release();
        }
    }

    private void EnqueueLocked(string body)
    {
        _queue.Enqueue(body);
        if (_signal.CurrentCount == 0)
        {
            _signal.Release();
        }
    }

    private void OpenWriterLocked()
    {
        Directory.CreateDirectory(_logsDirectory);
        var fileName = $"scroll_debug_{DateTime.Now:yyyyMMdd_HHmmss}.log";
        var path = Path.Combine(_logsDirectory, fileName);
        _writer = new StreamWriter(
            new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read),
            Encoding.UTF8)
        {
            AutoFlush = false
        };
    }

    private void StartWriterLocked()
    {
        if (_writerThread is not null)
        {
            return;
        }

        _running = true;
        var thread = new Thread(WriterLoop)
        {
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
            Name = "BSS_LogWriter"
        };
        _writerThread = thread;
        thread.Start();
    }

    private void WriterLoop()
    {
        var batch = new StringBuilder(64 * 1024);

        while (_running || !_queue.IsEmpty)
        {
            _signal.Wait(50);

            while (batch.Length < 48 * 1024 && _queue.TryDequeue(out var line))
            {
                batch.AppendLine(line);
            }

            if (batch.Length == 0)
            {
                continue;
            }

            var writer = _writer;
            if (writer is not null)
            {
                try
                {
                    writer.Write(batch);
                    writer.Flush();
                }
                catch (IOException)
                {
                    // Disk hiccup: drop this batch rather than spin.
                }
            }

            batch.Clear();
        }
    }

    private void StopWriterLocked()
    {
        // Drain what is already queued, then close the file.
        _running = false;
        _signal.Release();
        var thread = _writerThread;
        _writerThread = null;

        if (thread is not null)
        {
            _ = thread.Join(TimeSpan.FromSeconds(3));
        }

        while (_queue.TryDequeue(out _))
        {
        }

        if (_writer is not null)
        {
            try
            {
                _writer.Flush();
            }
            catch (IOException)
            {
            }

            _writer.Dispose();
            _writer = null;
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            EnqueueLocked($"{Stamp()} SESSION FORCE-CLOSE");
            StopWriterLocked();
            _disposed = true;
            _enabled = false;
            _signal.Dispose();
        }
    }
}
