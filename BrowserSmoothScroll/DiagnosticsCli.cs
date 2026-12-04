using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace BrowserSmoothScroll;

/// <summary>
/// Command-line diagnostics, so smoothness can be measured instead of argued about.
///
///   BrowserSmoothScroll.exe --selftest  PATH   analyse a debug log, print the frame report
///   BrowserSmoothScroll.exe --bounce            step the boundary spring, print the trace
///
/// Both modes are read-only and exit immediately; they never install a hook.
/// </summary>
internal static class DiagnosticsCli
{
    public static bool TryRun(string[] args)
    {
        if (args.Length == 0)
        {
            return false;
        }

        switch (args[0])
        {
            case "--selftest":
                if (args.Length < 2)
                {
                    Console.Error.WriteLine("usage: --selftest <log path> [--tick ms]");
                    return true;
                }

                var tick = 4;
                for (var i = 2; i < args.Length - 1; i++)
                {
                    if (args[i] == "--tick" && int.TryParse(args[i + 1], out var parsed))
                    {
                        tick = parsed;
                    }
                }

                RunSelfTest(args[1], tick);
                return true;

            case "--bounce":
                RunBounceTrace();
                return true;

            case "--gate":
                RunGateTable();
                return true;

            case "--runtests":
                Environment.ExitCode = PhysicsTests.Run();
                return true;

            default:
                return false;
        }
    }

    private static void RunSelfTest(string logPath, int targetTickMs)
    {
        var frames = new List<(long Ticks, int OutV, int OutH)>();
        var injected = new List<(long Ticks, int Delta)>();
        var events = 0;

        foreach (var line in File.ReadLines(logPath))
        {
            var sep = line.IndexOf(' ');
            if (sep <= 0)
            {
                continue;
            }

            if (!DateTimeOffset.TryParse(line[..sep], CultureInfo.InvariantCulture, DateTimeStyles.None, out var stamp))
            {
                continue;
            }

            // The logger stamps each line with DateTime.Now; its UtcTicks preserve the
            // interval between frames exactly, which is all the analysis needs.
            var ticks = stamp.UtcTicks;

            if (line.Contains("TICK outV=", StringComparison.Ordinal))
            {
                var v = ReadInt(line, "outV=");
                var h = ReadInt(line, "outH=");
                // Prefer the pump's own QPC stamp: DateTime.Now is 15.6 ms granular and cannot
                // resolve a 2 ms pump.
                var qpc = ReadLong(line, "qpc=");
                frames.Add((qpc > 0 ? qpc : ticks, v, h));
            }
            else if (line.Contains("HOOK action=recv", StringComparison.Ordinal) &&
                     !line.Contains("source=raw", StringComparison.Ordinal))
            {
                events++;
                // Wheel units actually handed to the window, which is what scrolls it.
                injected.Add((ticks, ReadInt(line, "raw=")));
            }
        }

        var report = FrameTiming.Analyze(frames, targetTickMs, events, injected);
        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        Console.WriteLine(json);
    }

    private static long ReadLong(string line, string key)
    {
        var start = line.IndexOf(key, StringComparison.Ordinal);
        if (start < 0)
        {
            return 0;
        }

        start += key.Length;
        var end = start;
        while (end < line.Length && char.IsDigit(line[end]))
        {
            end++;
        }

        return long.TryParse(line[start..end], NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : 0;
    }

    private static int ReadInt(string line, string key)
    {
        var start = line.IndexOf(key, StringComparison.Ordinal);
        if (start < 0)
        {
            return 0;
        }

        start += key.Length;
        var end = start;
        while (end < line.Length && (char.IsDigit(line[end]) || line[end] == '-'))
        {
            end++;
        }

        return int.TryParse(line[start..end], NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : 0;
    }

    private static void RunBounceTrace()
    {
        var sb = new StringBuilder();
        var bounce = new BoundaryBounce();
        const double viewport = 1080.0;
        const double dt = 1.0 / 240.0;

        // 12 notches past the edge, then release and let it settle.
        for (var frame = 0; frame < 720; frame++)
        {
            var driving = frame < 240;
            var boundary = driving ? 100.0 / 60.0 : 0.0;
            var offset = bounce.Step(boundary, viewport, dt);
            if (frame % 8 == 0)
            {
                sb.AppendLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"t={frame * dt * 1000,7:F1}ms driving={driving,-5} offset={offset,8:F2}"));
            }
        }

        Console.WriteLine(sb.ToString());
    }

    /// <summary>
    /// Prints the zoom gate's truth table, so the pass-through rules can be read without
    /// scrolling a browser and guessing.
    /// </summary>
    private static void RunGateTable()
    {
        var settings = new AppSettings();
        const long now = 10_000;

        (string Name, bool Ctrl, bool Alt, bool Zone, long PauseUntil)[] cases =
        [
            ("plain wheel",                 false, false, false, 0),
            ("ctrl held",                   true,  false, false, 0),
            ("alt held",                    false, true,  false, 0),
            ("zoomed surface",              false, false, true,  0),
            ("ctrl, just released (hold)",  false, false, false, now + 150),
            ("ctrl released, hold expired", false, false, false, now - 1),
            ("ctrl + zone",                 true,  false, true,  0),
        ];

        Console.WriteLine("gate (PauseWhileCtrlHeld/PauseWhileAltHeld/DetectZoomSurfaces = true)");
        foreach (var (name, ctrl, alt, zone, pauseUntil) in cases)
        {
            var verdict = WheelGate.Decide(ctrl, alt, zone, extensionActive: false, settings, now, pauseUntil);
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"  {name,-28} -> {(verdict.PassThrough ? "PASS THROUGH" : "smooth"),-13} {verdict.Reason}"));
        }

        var ctrlOff = new AppSettings { PauseWhileCtrlHeld = false };
        var off = WheelGate.Decide(true, false, false, extensionActive: false, ctrlOff, now, 0);
        var offName = "ctrl held, protection off";
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"  {offName,-28} -> {(off.PassThrough ? "PASS THROUGH" : "smooth"),-13} {off.Reason}"));
    }
}
