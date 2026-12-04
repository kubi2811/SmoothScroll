using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace BrowserSmoothScroll;

/// <summary>
/// Maps what the wheel landed on to the browser family the extension would report.
/// The extension cannot see a process id and the app cannot see a page, so the two meet in the
/// middle on a family name ("opera", "chrome", "edge", ...).
/// </summary>
internal static class BrowserFamilies
{
    public const string Other = "other";

    public static string FromProcessName(string? processName) => (processName ?? string.Empty).ToLowerInvariant() switch
    {
        "opera" or "opera_gx" or "operagx" => "opera",
        "chrome" => "chrome",
        "msedge" => "edge",
        "brave" => "brave",
        "vivaldi" => "vivaldi",
        "vivaldi_proxy" => "vivaldi",
        _ => Other
    };

    /// <summary>The same mapping, from the extension's side of the fence (navigator.userAgent).</summary>
    public static string FromUserAgent(string? userAgent)
    {
        var ua = userAgent ?? string.Empty;
        if (ua.Contains("OPR/", StringComparison.Ordinal)) return "opera";
        if (ua.Contains("Edg/", StringComparison.Ordinal)) return "edge";
        if (ua.Contains("Brave", StringComparison.OrdinalIgnoreCase)) return "brave";
        if (ua.Contains("Vivaldi", StringComparison.OrdinalIgnoreCase)) return "vivaldi";
        if (ua.Contains("Chrome/", StringComparison.Ordinal)) return "chrome";
        return Other;
    }
}

/// <summary>
/// Loopback channel that lets the browser extension stand the Windows app down.
///
/// Both pieces smooth the wheel, and without a word between them one notch gets smoothed twice:
/// the app swallows it and injects a stream, the extension sees each injected event and smooths
/// that as well. The README used to just say "pick one". Now the extension announces itself —
/// a no-cors GET from the content script, once per focused tab every few seconds — and the app
/// hands the wheel straight through for that browser, so exactly one of them is scrolling.
///
/// Deliberately minimal: loopback only, no TLS, no files, no actions. The only thing a caller can
/// do is say "an extension is live in this browser", and the only consequence is that smoothing
/// stops for a few seconds. Nothing here can affect anything except this app's own scrolling, and
/// if the port is busy or the listener fails, the app simply carries on smoothing as before.
/// </summary>
internal sealed class ExtensionBridge : IDisposable
{
    public const int DefaultPort = 8757;
    public const int PingWindowMs = 6000;

    private static readonly byte[] Response = Encoding.ASCII.GetBytes(
        "HTTP/1.1 204 No Content\r\n" +
        "Access-Control-Allow-Origin: *\r\n" +
        "Cache-Control: no-store\r\n" +
        "Content-Length: 0\r\n" +
        "Connection: close\r\n\r\n");

    private readonly TcpListener _listener;
    private readonly int _port;
    private readonly Dictionary<string, long> _lastPingMs = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();
    private Thread? _thread;
    private bool _disposed;

    public ExtensionBridge(int port = DefaultPort)
    {
        _port = port;
        _listener = new TcpListener(IPAddress.Loopback, port);
    }

    public bool IsListening { get; private set; }

    /// <summary>Optional sink so ping arrivals and stand-downs show up in the debug log.</summary>
    public Action<string>? Log { get; set; }

    /// <summary>Port the extension should call; exposed so tests and the extension agree.</summary>
    public int Port => IsListening ? ((IPEndPoint)_listener.LocalEndpoint).Port : _port;

    public void Start()
    {
        try
        {
            _listener.Start();
            IsListening = true;
            _thread = new Thread(AcceptLoop)
            {
                IsBackground = true,
                Priority = ThreadPriority.BelowNormal,
                Name = "BSS_ExtensionBridge"
            };
            _thread.Start();
        }
        catch
        {
            // Port taken, or loopback sockets unavailable: the app keeps working exactly as before.
            IsListening = false;
        }
    }

    /// <summary>Records that the extension is alive in this browser family right now.</summary>
    public void Record(string family, long nowMs)
    {
        if (string.IsNullOrWhiteSpace(family) || family.Equals(BrowserFamilies.Other, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        lock (_lock)
        {
            _lastPingMs[family] = nowMs;
        }

        try
        {
            Log?.Invoke($"ping family={family}");
        }
        catch
        {
            // Logging must never break the bridge.
        }
    }

    public bool IsActive(string family, long nowMs, int windowMs = PingWindowMs)
    {
        if (string.IsNullOrWhiteSpace(family) || family.Equals(BrowserFamilies.Other, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        lock (_lock)
        {
            return _lastPingMs.TryGetValue(family, out var last) && nowMs - last <= windowMs;
        }
    }

    private void AcceptLoop()
    {
        while (!_disposed)
        {
            TcpClient client;
            try
            {
                client = _listener.AcceptTcpClient();
            }
            catch
            {
                return; // listener stopped or disposed
            }

            try
            {
                Serve(client);
            }
            catch
            {
                // A malformed or half-open request must never matter.
            }
            finally
            {
                try { client.Dispose(); } catch { /* ignore */ }
            }
        }
    }

    private void Serve(TcpClient client)
    {
        client.ReceiveTimeout = 500;
        using var stream = client.GetStream();

        // Only the start of the request is needed: "GET /ping?ua=opera HTTP/1.1".
        var buffer = new byte[2048];
        var read = stream.Read(buffer, 0, buffer.Length);
        if (read <= 0)
        {
            return;
        }

        var request = Encoding.ASCII.GetString(buffer, 0, read);
        var lineEnd = request.IndexOf('\r', StringComparison.Ordinal);
        var requestLine = lineEnd > 0 ? request[..lineEnd] : request;
        var parts = requestLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var target = parts.Length >= 2 ? parts[1] : string.Empty;

        if (target.Contains("/ping", StringComparison.OrdinalIgnoreCase))
        {
            var family = QueryFamily(target);
            Record(family, Environment.TickCount64);
        }

        try
        {
            stream.Write(Response, 0, Response.Length);
            stream.Flush();
        }
        catch
        {
            // The extension does not care about the response body.
        }
    }

    internal static string QueryFamily(string target)
    {
        var queryStart = target.IndexOf('?', StringComparison.Ordinal);
        if (queryStart < 0 || queryStart == target.Length - 1)
        {
            return BrowserFamilies.Other;
        }

        foreach (var pair in target[(queryStart + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = pair.IndexOf('=', StringComparison.Ordinal);
            if (equals <= 0)
            {
                continue;
            }

            if (pair[..equals].Equals("ua", StringComparison.OrdinalIgnoreCase))
            {
                return WebUtility.UrlDecode(pair[(equals + 1)..]).Trim().ToLowerInvariant();
            }
        }

        return BrowserFamilies.Other;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            _listener.Stop();
        }
        catch
        {
            // ignore
        }

        IsListening = false;
    }
}
