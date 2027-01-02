using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using IdmClone.Core.Bridge;
using IdmClone.Core.Engine;
using IdmClone.Core.Models;

namespace IdmClone.Core.Tests;

public class FileNameDecodingTests
{
    [Fact]
    public void TryFixLatin1Utf8Mojibake_RecoversRealGoogleDriveVietnameseNames()
    {
        Assert.Equal(
            "Binh Lâm Thiên Hạ_DefendP.zip",
            HttpMetadataProber.TryFixLatin1Utf8Mojibake("Binh LÃ¢m ThiÃªn Háº¡_DefendP.zip"));

        Assert.Equal(
            "【Tam Quốc · Binh Lâm Thiên Hạ-Update T6-2026】.zip",
            HttpMetadataProber.TryFixLatin1Utf8Mojibake("ã\u0080\u0090Tam Quá»\u0091c Â· Binh LÃ¢m ThiÃªn Háº¡-Update T6-2026ã\u0080\u0091.zip"));
    }

    [Fact]
    public void TryFixLatin1Utf8Mojibake_PreservesValidUnicodeAndGenuineLatin1()
    {
        Assert.Equal(
            "Báo cáo tiếng Việt.pdf",
            HttpMetadataProber.TryFixLatin1Utf8Mojibake("Báo cáo tiếng Việt.pdf"));

        // Genuine Latin-1 'é' (0xE9) followed by '.' is invalid UTF-8 and must be preserved
        Assert.Equal(
            "caf\u00E9.txt",
            HttpMetadataProber.TryFixLatin1Utf8Mojibake("caf\u00E9.txt"));
    }

    [Fact]
    public void ExtractFileNameFromRawContentDisposition_HandlesRfc5987_Rfc2047_AndRawUtf8Mojibake()
    {
        Assert.Equal(
            "Binh Lâm Thiên Hạ.zip",
            HttpMetadataProber.ExtractFileNameFromRawContentDisposition(
                "attachment; filename=\"fallback.zip\"; filename*=UTF-8''Binh%20L%C3%A2m%20Thi%C3%AAn%20H%E1%BA%A1.zip"));

        string b64Name = Convert.ToBase64String(Encoding.UTF8.GetBytes("Binh Lâm Thiên Hạ.zip"));
        Assert.Equal(
            "Binh Lâm Thiên Hạ.zip",
            HttpMetadataProber.ExtractFileNameFromRawContentDisposition(
                $"attachment; filename=\"=?UTF-8?B?{b64Name}?=\""));

        Assert.Equal(
            "Báo cáo.pdf",
            HttpMetadataProber.ExtractFileNameFromRawContentDisposition(
                "attachment; filename=\"=?UTF-8?Q?B=C3=A1o_c=C3=A1o.pdf?=\""));

        Assert.Equal(
            "Binh Lâm Thiên Hạ_DefendP.zip",
            HttpMetadataProber.ExtractFileNameFromRawContentDisposition(
                "attachment; filename=\"Binh LÃ¢m ThiÃªn Háº¡_DefendP.zip\""));
    }

    [Fact]
    public void SanitizeFileName_NormalizesNfdVietnameseToNfc()
    {
        string nfd = "Tie\u0302\u0301ng Vie\u0323\u0302t.pdf";
        Assert.Equal("Tiếng Việt.pdf", HttpMetadataProber.SanitizeFileName(nfd));
    }

    [Theory]
    [InlineData("Binh Lâm Thiên Hạ_DefendP.zip")]
    [InlineData("【Tam Quốc · Binh Lâm Thiên Hạ-Update T6-2026】.zip")]
    public async Task ProbeAsync_DecodesRawUtf8ContentDispositionHeaderFromSocket(string expectedFileName)
    {
        using var server = new RawHeaderTcpServer(expectedFileName);
        var prober = new HttpMetadataProber();

        var result = await prober.ProbeAsync($"{server.BaseUrl}/download");

        Assert.Equal(expectedFileName, result.FileName);
    }

    [Fact]
    public async Task LocalBridgeServer_CaptureDecodesUtf8WithoutCharsetHeader()
    {
        int port = GetFreePort();
        string token = "test-utf8-token";
        string tempBridgePath = Path.Combine(Path.GetTempPath(), $"idmclone_bridge_{Guid.NewGuid():N}.json");
        var tcs = new TaskCompletionSource<CaptureRequest>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var bridge = new LocalBridgeServer(port, token, tempBridgePath);
        bridge.CaptureReceived += req => tcs.TrySetResult(req);
        bridge.Start();

        try
        {
            const string expectedName = "Binh Lâm Thiên Hạ_DefendP.zip";
            string json = JsonSerializer.Serialize(new
            {
                url = "https://example.com/file.zip",
                fileName = expectedName,
                autoStart = false
            });

            using var tcp = new TcpClient();
            await tcp.ConnectAsync(IPAddress.Loopback, port);
            await using var stream = tcp.GetStream();

            byte[] body = Encoding.UTF8.GetBytes(json);
            string requestHeaders =
                $"POST /capture HTTP/1.1\r\n" +
                $"Host: 127.0.0.1:{port}\r\n" +
                $"Content-Type: application/json\r\n" +
                $"X-IdmClone-Token: {token}\r\n" +
                $"Content-Length: {body.Length}\r\n" +
                $"Connection: close\r\n\r\n";
            byte[] headerBytes = Encoding.ASCII.GetBytes(requestHeaders);

            await stream.WriteAsync(headerBytes);
            await stream.WriteAsync(body);
            await stream.FlushAsync();

            using var reader = new StreamReader(stream, Encoding.UTF8);
            string response = await reader.ReadToEndAsync();
            Assert.Contains("200 OK", response);

            var captured = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(expectedName, captured.FileName);
        }
        finally
        {
            try { File.Delete(tempBridgePath); } catch { }
        }
    }

    private static int GetFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private sealed class RawHeaderTcpServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly string _rawUtf8FileName;
        private readonly Task _loopTask;

        public string BaseUrl { get; }

        public RawHeaderTcpServer(string rawUtf8FileName)
        {
            _rawUtf8FileName = rawUtf8FileName;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            int port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            BaseUrl = $"http://127.0.0.1:{port}";
            _loopTask = Task.Run(AcceptLoopAsync);
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_cts.Token);
                }
                catch
                {
                    break;
                }

                _ = Task.Run(() => HandleClientAsync(client));
            }
        }

        private async Task HandleClientAsync(TcpClient client)
        {
            using (client)
            await using (var stream = client.GetStream())
            {
                byte[] buf = new byte[4096];
                int n = await stream.ReadAsync(buf);
                if (n <= 0)
                    return;

                string headerText =
                    "HTTP/1.1 200 OK\r\n" +
                    "Content-Type: application/zip\r\n" +
                    "Accept-Ranges: bytes\r\n" +
                    $"Content-Disposition: attachment; filename=\"{_rawUtf8FileName}\"\r\n" +
                    "Content-Length: 4\r\n" +
                    "Connection: close\r\n\r\n";

                byte[] headerBytes = Encoding.UTF8.GetBytes(headerText);
                await stream.WriteAsync(headerBytes);
                if (!Encoding.ASCII.GetString(buf, 0, n).StartsWith("HEAD ", StringComparison.OrdinalIgnoreCase))
                {
                    await stream.WriteAsync(new byte[] { 1, 2, 3, 4 });
                }
                await stream.FlushAsync();
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            try { _loopTask.Wait(1000); } catch { }
            _cts.Dispose();
        }
    }
}
