using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace IdmClone.Core.Tests;

internal sealed class TestHttpServer : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loopTask;

    public int Port { get; }
    public string BaseUrl => $"http://127.0.0.1:{Port}";
    public byte[] Payload { get; }
    public string ExpectedSha256 { get; }

    public bool SupportRanges { get; set; } = true;
    public bool OmitContentLength { get; set; }
    public int DelayFirstRangeChunkMs { get; set; }
    public int PerChunkDelayMs { get; set; }
    public bool StallLastRangeNearEndOnce { get; set; }
    public bool TruncateFirstRangeOnce { get; set; }

    private int _stalledOnce;
    private int _truncatedOnce;

    public TestHttpServer(int sizeBytes)
    {
        Payload = new byte[sizeBytes];
        RandomNumberGenerator.Fill(Payload);
        ExpectedSha256 = Convert.ToHexString(SHA256.HashData(Payload));

        Port = GetFreeTcpPort();
        _listener.Prefixes.Add($"{BaseUrl}/");
        _listener.Start();
        _loopTask = Task.Run(AcceptLoopAsync);
    }

    private static int GetFreeTcpPort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested && _listener.IsListening)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await _listener.GetContextAsync().ConfigureAwait(false);
            }
            catch
            {
                break;
            }
            _ = Task.Run(() => HandleAsync(ctx));
        }
    }

    private async Task HandleAsync(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        var resp = ctx.Response;

        try
        {
            resp.Headers["Content-Disposition"] = "attachment; filename=\"test-payload.bin\"";
            resp.ContentType = "application/octet-stream";

            if (SupportRanges)
            {
                resp.Headers["Accept-Ranges"] = "bytes";
            }

            if (string.Equals(req.HttpMethod, "HEAD", StringComparison.OrdinalIgnoreCase))
            {
                resp.StatusCode = 200;
                if (!OmitContentLength)
                    resp.ContentLength64 = Payload.Length;
                else
                    resp.SendChunked = true;
                resp.Close();
                return;
            }

            string? rangeHeader = req.Headers["Range"];
            if (SupportRanges && !string.IsNullOrWhiteSpace(rangeHeader) && rangeHeader.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
            {
                var parts = rangeHeader["bytes=".Length..].Split('-');
                long start = long.Parse(parts[0]);
                long end = parts.Length > 1 && long.TryParse(parts[1], out var parsedEnd)
                    ? Math.Min(parsedEnd, Payload.Length - 1)
                    : Payload.Length - 1;

                long len = end - start + 1;
                resp.StatusCode = 206;
                resp.Headers["Content-Range"] = $"bytes {start}-{end}/{Payload.Length}";
                resp.ContentLength64 = len;

                if (StallLastRangeNearEndOnce && end == Payload.Length - 1 && len > 8192 &&
                    Interlocked.CompareExchange(ref _stalledOnce, 1, 0) == 0)
                {
                    // Write almost all bytes of the last segment, then stall indefinitely without closing TCP
                    int almostAll = (int)len - 4096;
                    await WriteChunkedAsync(resp.OutputStream, (int)start, almostAll, 0).ConfigureAwait(false);
                    await resp.OutputStream.FlushAsync(_cts.Token).ConfigureAwait(false);
                    await Task.Delay(TimeSpan.FromSeconds(30), _cts.Token).ConfigureAwait(false);
                    resp.Abort();
                    return;
                }

                if (TruncateFirstRangeOnce && start == 0 && len > 65_536 &&
                    Interlocked.CompareExchange(ref _truncatedOnce, 1, 0) == 0)
                {
                    // Write half of the requested range, then abruptly abort the connection
                    await WriteChunkedAsync(resp.OutputStream, (int)start, (int)(len / 2), 0).ConfigureAwait(false);
                    await resp.OutputStream.FlushAsync(_cts.Token).ConfigureAwait(false);
                    resp.Abort();
                    return;
                }

                await WriteChunkedAsync(resp.OutputStream, (int)start, (int)len, start == 0 ? DelayFirstRangeChunkMs : PerChunkDelayMs).ConfigureAwait(false);
                resp.Close();
                return;
            }

            resp.StatusCode = 200;
            if (!OmitContentLength)
                resp.ContentLength64 = Payload.Length;
            else
                resp.SendChunked = true;
            await WriteChunkedAsync(resp.OutputStream, 0, Payload.Length, PerChunkDelayMs).ConfigureAwait(false);
            resp.Close();
        }
        catch
        {
            try { resp.Abort(); } catch { }
        }
    }

    private async Task WriteChunkedAsync(Stream output, int offset, int count, int delayMs)
    {
        const int chunk = 32_768;
        int written = 0;
        while (written < count && !_cts.IsCancellationRequested)
        {
            if (delayMs > 0)
                await Task.Delay(delayMs, _cts.Token).ConfigureAwait(false);

            int toWrite = Math.Min(chunk, count - written);
            await output.WriteAsync(Payload.AsMemory(offset + written, toWrite), _cts.Token).ConfigureAwait(false);
            written += toWrite;
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        try { _listener.Close(); } catch { }
        _cts.Dispose();
    }
}
