using System.Net;
using System.Text;
using System.Text.Json;
using IdmClone.Core.Models;

namespace IdmClone.Core.Bridge;

public sealed class BridgeInfo
{
    public int Port { get; set; }
    public string Token { get; set; } = string.Empty;
}

public sealed class LocalBridgeServer : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    private readonly int _port;
    private readonly string _token;
    private readonly string _bridgeInfoPath;
    private readonly HttpListener _listener = new();
    private CancellationTokenSource? _cts;
    private Task? _acceptLoopTask;

    public int Port => _port;
    public string Token => _token;
    public bool IsListening { get; private set; }

    public event Action<CaptureRequest>? CaptureReceived;

    public LocalBridgeServer(int port, string token, string? bridgeInfoPath = null)
    {
        _port = port;
        _token = token;
        _bridgeInfoPath = bridgeInfoPath ?? GetDefaultBridgeInfoPath();
    }

    public static string GetDefaultBridgeInfoPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "IdmClone",
        "bridge.json");

    public void Start()
    {
        if (IsListening)
            return;

        _listener.Prefixes.Clear();
        _listener.Prefixes.Add($"http://127.0.0.1:{_port}/");
        _listener.Start();
        IsListening = true;

        WriteBridgeInfo();

        _cts = new CancellationTokenSource();
        _acceptLoopTask = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    private void WriteBridgeInfo()
    {
        var dir = Path.GetDirectoryName(_bridgeInfoPath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        var info = new BridgeInfo { Port = _port, Token = _token };
        File.WriteAllText(_bridgeInfoPath, JsonSerializer.Serialize(info, JsonOpts), new UTF8Encoding(false));
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener.IsListening)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await _listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (HttpListenerException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            _ = Task.Run(() => HandleContextAsync(ctx), ct);
        }
    }

    private async Task HandleContextAsync(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        var resp = ctx.Response;

        try
        {
            resp.Headers["Access-Control-Allow-Origin"] = "*";
            resp.Headers["Access-Control-Allow-Headers"] = "Content-Type, X-IdmClone-Token";
            resp.Headers["Access-Control-Allow-Methods"] = "GET, POST, OPTIONS";

            if (string.Equals(req.HttpMethod, "OPTIONS", StringComparison.OrdinalIgnoreCase))
            {
                resp.StatusCode = 204;
                resp.Close();
                return;
            }

            string path = req.Url?.AbsolutePath ?? "/";

            if (string.Equals(req.HttpMethod, "GET", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(path, "/health", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonAsync(resp, 200, new { ok = true, version = "2.0.11", port = _port }).ConfigureAwait(false);
                return;
            }

            if (string.Equals(req.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(path, "/capture", StringComparison.OrdinalIgnoreCase))
            {
                string? providedToken = req.Headers["X-IdmClone-Token"];
                if (!string.Equals(providedToken, _token, StringComparison.Ordinal))
                {
                    await WriteJsonAsync(resp, 401, new { ok = false, error = "Unauthorized" }).ConfigureAwait(false);
                    return;
                }

                using var reader = new StreamReader(req.InputStream, req.ContentEncoding ?? Encoding.UTF8);
                string body = await reader.ReadToEndAsync().ConfigureAwait(false);
                var capture = JsonSerializer.Deserialize<CaptureRequest>(body, JsonOpts);

                if (capture == null || string.IsNullOrWhiteSpace(capture.Url))
                {
                    await WriteJsonAsync(resp, 400, new { ok = false, error = "Invalid capture payload" }).ConfigureAwait(false);
                    return;
                }

                CaptureReceived?.Invoke(capture);
                await WriteJsonAsync(resp, 200, new { ok = true, accepted = true }).ConfigureAwait(false);
                return;
            }

            await WriteJsonAsync(resp, 404, new { ok = false, error = "Not Found" }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            try
            {
                await WriteJsonAsync(resp, 500, new { ok = false, error = ex.Message }).ConfigureAwait(false);
            }
            catch { }
        }
    }

    private static async Task WriteJsonAsync(HttpListenerResponse resp, int statusCode, object payload)
    {
        resp.StatusCode = statusCode;
        resp.ContentType = "application/json; charset=utf-8";
        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, JsonOpts));
        resp.ContentLength64 = bytes.Length;
        await resp.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        resp.Close();
    }

    public void Stop()
    {
        IsListening = false;
        _cts?.Cancel();
        try
        {
            if (_listener.IsListening)
                _listener.Stop();
        }
        catch { }
    }

    public void Dispose()
    {
        Stop();
        _listener.Close();
        _cts?.Dispose();
    }
}
