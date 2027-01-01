using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace IdmClone.Core.Bridge;

public static class NativeMessagingBridge
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public static async Task<int> RunStdioBridgeAsync()
    {
        try
        {
            string? messageJson = await ReadNativeMessageAsync(Console.OpenStandardInput()).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(messageJson))
            {
                await WriteNativeMessageAsync(Console.OpenStandardOutput(), new { ok = false, error = "Empty native message" }).ConfigureAwait(false);
                return 0;
            }

            var bridgeInfo = await EnsureDesktopAppRunningAsync().ConfigureAwait(false);
            if (bridgeInfo == null)
            {
                await WriteNativeMessageAsync(Console.OpenStandardOutput(), new { ok = false, error = "Could not connect to or start IDM Clone desktop app" }).ConfigureAwait(false);
                return 0;
            }

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            using var req = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{bridgeInfo.Port}/capture");
            req.Headers.TryAddWithoutValidation("X-IdmClone-Token", bridgeInfo.Token);
            req.Content = new StringContent(messageJson, Encoding.UTF8, "application/json");

            using var resp = await http.SendAsync(req).ConfigureAwait(false);
            string respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);

            if (resp.IsSuccessStatusCode)
            {
                await WriteNativeMessageAsync(Console.OpenStandardOutput(), new { ok = true, bridgeResponse = respText }).ConfigureAwait(false);
            }
            else
            {
                await WriteNativeMessageAsync(Console.OpenStandardOutput(), new { ok = false, error = $"HTTP {(int)resp.StatusCode}: {respText}" }).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            try
            {
                await WriteNativeMessageAsync(Console.OpenStandardOutput(), new { ok = false, error = ex.Message }).ConfigureAwait(false);
            }
            catch
            {
            }
        }

        return 0;
    }

    private static async Task<string?> ReadNativeMessageAsync(Stream stdin)
    {
        byte[] lenBuf = new byte[4];
        int readLen = await ReadExactAsync(stdin, lenBuf, 0, 4).ConfigureAwait(false);
        if (readLen == 0)
            return null;
        if (readLen < 4)
            throw new EndOfStreamException("Incomplete native message length header.");

        int length = BinaryPrimitives.ReadInt32LittleEndian(lenBuf);
        if (length <= 0 || length > 4 * 1024 * 1024)
            throw new InvalidDataException($"Invalid native message length: {length}");

        byte[] payload = new byte[length];
        int payloadRead = await ReadExactAsync(stdin, payload, 0, length).ConfigureAwait(false);
        if (payloadRead < length)
            throw new EndOfStreamException("Incomplete native message body.");

        return Encoding.UTF8.GetString(payload);
    }

    private static async Task<int> ReadExactAsync(Stream stream, byte[] buffer, int offset, int count)
    {
        int totalRead = 0;
        while (totalRead < count)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(offset + totalRead, count - totalRead)).ConfigureAwait(false);
            if (n == 0)
                return totalRead;
            totalRead += n;
        }
        return totalRead;
    }

    private static async Task WriteNativeMessageAsync(Stream stdout, object payload)
    {
        string json = JsonSerializer.Serialize(payload, JsonOpts);
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        byte[] lenBuf = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(lenBuf, bytes.Length);

        await stdout.WriteAsync(lenBuf).ConfigureAwait(false);
        await stdout.WriteAsync(bytes).ConfigureAwait(false);
        await stdout.FlushAsync().ConfigureAwait(false);
    }

    private static async Task<BridgeInfo?> EnsureDesktopAppRunningAsync()
    {
        var bridgePath = LocalBridgeServer.GetDefaultBridgeInfoPath();
        var info = TryReadBridgeInfo(bridgePath);

        if (info != null && await IsHealthyAsync(info.Port).ConfigureAwait(false))
        {
            return info;
        }

        string? appExe = LocateDesktopAppExe();
        if (appExe == null)
            return null;

        var psi = new ProcessStartInfo
        {
            FileName = appExe,
            Arguments = "--minimized",
            UseShellExecute = false
        };
        string localDotnet = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft",
            "dotnet");
        if (Directory.Exists(localDotnet) && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DOTNET_ROOT")))
        {
            psi.Environment["DOTNET_ROOT"] = localDotnet;
        }
        Process.Start(psi);

        var deadline = DateTime.UtcNow.AddSeconds(6);
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(250).ConfigureAwait(false);
            info = TryReadBridgeInfo(bridgePath);
            if (info != null && await IsHealthyAsync(info.Port).ConfigureAwait(false))
                return info;
        }

        return null;
    }

    private static BridgeInfo? TryReadBridgeInfo(string path)
    {
        try
        {
            if (!File.Exists(path))
                return null;
            string json = File.ReadAllText(path, Encoding.UTF8);
            return JsonSerializer.Deserialize<BridgeInfo>(json, JsonOpts);
        }
        catch
        {
            return null;
        }
    }

    private static async Task<bool> IsHealthyAsync(int port)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMilliseconds(500) };
            using var resp = await http.GetAsync($"http://127.0.0.1:{port}/health").ConfigureAwait(false);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    private static string? LocateDesktopAppExe()
    {
        string baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, "IdmClone.App.exe"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "IdmClone.App", "IdmClone.App.exe")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "IdmClone.App", "bin", "Debug", "net8.0-windows", "IdmClone.App.exe")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "IdmClone.App", "bin", "Release", "net8.0-windows", "IdmClone.App.exe")),
            Environment.ProcessPath ?? string.Empty
        };

        return candidates.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p) && p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(p));
    }
}
