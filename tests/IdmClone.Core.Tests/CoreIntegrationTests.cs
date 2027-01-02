using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IdmClone.Core.Bridge;
using IdmClone.Core.Engine;
using IdmClone.Core.Models;
using IdmClone.Core.Persistence;

namespace IdmClone.Core.Tests;

public sealed class CoreIntegrationTests : IDisposable
{
    private readonly string _workDir;

    public CoreIntegrationTests()
    {
        _workDir = Path.Combine(Path.GetTempPath(), "IdmCloneTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_workDir);
    }

    public void Dispose()
    {
        SqliteDownloadRepository? dummy = null;
        dummy?.Dispose();
        try
        {
            if (Directory.Exists(_workDir))
                Directory.Delete(_workDir, recursive: true);
        }
        catch { }
    }

    private static string ComputeFileSha256(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs));
    }

    [Fact]
    public async Task MultiSegmentDownload_8Connections_4MB_MatchesSha256()
    {
        using var server = new TestHttpServer(4 * 1024 * 1024);
        var saveDir = Path.Combine(_workDir, "dl1");
        var tempDir = Path.Combine(_workDir, "tmp1");

        var prober = new HttpMetadataProber();
        var probe = await prober.ProbeAsync($"{server.BaseUrl}/payload.bin");
        Assert.True(probe.SupportsRange);
        Assert.Equal(server.Payload.Length, probe.TotalBytes);

        var item = new DownloadItem
        {
            Url = $"{server.BaseUrl}/payload.bin",
            FinalUrl = probe.FinalUrl,
            FileName = probe.FileName,
            SaveDirectory = saveDir,
            TotalBytes = probe.TotalBytes,
            SupportsRange = probe.SupportsRange,
            MaxConnections = 8
        };

        var downloader = new MultiSegmentDownloader(tempRootDirectory: tempDir);
        await downloader.DownloadAsync(item, null, null, null, CancellationToken.None);

        Assert.Equal(DownloadStatus.Completed, item.Status);
        Assert.True(item.Segments.Count >= 8);
        Assert.True(File.Exists(item.FullPath));
        Assert.Equal(server.ExpectedSha256, ComputeFileSha256(item.FullPath));
    }

    [Fact]
    public async Task DynamicSegmentSplitting_ThrottledFirstRange_CreatesExtraSegmentsAndMatchesSha256()
    {
        // Delay range starting at byte 0 so other 3 workers finish first and dynamically split segment 0
        using var server = new TestHttpServer(4 * 1024 * 1024)
        {
            DelayFirstRangeChunkMs = 25
        };

        var saveDir = Path.Combine(_workDir, "dl2");
        var tempDir = Path.Combine(_workDir, "tmp2");

        var item = new DownloadItem
        {
            Url = $"{server.BaseUrl}/split.bin",
            FinalUrl = $"{server.BaseUrl}/split.bin",
            FileName = "split.bin",
            SaveDirectory = saveDir,
            TotalBytes = server.Payload.Length,
            SupportsRange = true,
            MaxConnections = 4
        };

        var downloader = new MultiSegmentDownloader(tempRootDirectory: tempDir);
        await downloader.DownloadAsync(item, null, null, null, CancellationToken.None);

        Assert.Equal(DownloadStatus.Completed, item.Status);
        Assert.True(item.Segments.Count > 4, $"Expected dynamic splitting to create > 4 segments, got {item.Segments.Count}");
        Assert.Equal(server.ExpectedSha256, ComputeFileSha256(item.FullPath));
    }

    [Fact]
    public async Task PauseAndResume_ReusesPartialSegmentsAndMatchesSha256()
    {
        using var server = new TestHttpServer(2 * 1024 * 1024)
        {
            PerChunkDelayMs = 15
        };

        var saveDir = Path.Combine(_workDir, "dl3");
        var tempDir = Path.Combine(_workDir, "tmp3");

        var item = new DownloadItem
        {
            Url = $"{server.BaseUrl}/resume.bin",
            FinalUrl = $"{server.BaseUrl}/resume.bin",
            FileName = "resume.bin",
            SaveDirectory = saveDir,
            TotalBytes = server.Payload.Length,
            SupportsRange = true,
            MaxConnections = 4
        };

        var downloader = new MultiSegmentDownloader(tempRootDirectory: tempDir);
        using var cts = new CancellationTokenSource();

        await downloader.DownloadAsync(item, null, null, progress =>
        {
            if (progress.DownloadedBytes >= 256 * 1024)
                cts.Cancel();
        }, cts.Token);

        Assert.Equal(DownloadStatus.Paused, item.Status);
        Assert.True(item.DownloadedBytes > 0);
        long bytesBeforeResume = item.DownloadedBytes;

        server.PerChunkDelayMs = 0;
        await downloader.DownloadAsync(item, null, null, null, CancellationToken.None);

        Assert.Equal(DownloadStatus.Completed, item.Status);
        Assert.True(item.DownloadedBytes > bytesBeforeResume);
        Assert.Equal(server.ExpectedSha256, ComputeFileSha256(item.FullPath));
    }

    [Fact]
    public async Task NonRangeServerFallback_SingleStream_MatchesSha256()
    {
        using var server = new TestHttpServer(1024 * 1024)
        {
            SupportRanges = false
        };

        var saveDir = Path.Combine(_workDir, "dl4");
        var tempDir = Path.Combine(_workDir, "tmp4");

        var prober = new HttpMetadataProber();
        var probe = await prober.ProbeAsync($"{server.BaseUrl}/norange.bin");
        Assert.False(probe.SupportsRange);

        var item = new DownloadItem
        {
            Url = $"{server.BaseUrl}/norange.bin",
            FinalUrl = probe.FinalUrl,
            FileName = "norange.bin",
            SaveDirectory = saveDir,
            TotalBytes = probe.TotalBytes,
            SupportsRange = probe.SupportsRange,
            MaxConnections = 8
        };

        var downloader = new MultiSegmentDownloader(tempRootDirectory: tempDir);
        await downloader.DownloadAsync(item, null, null, null, CancellationToken.None);

        Assert.Equal(DownloadStatus.Completed, item.Status);
        Assert.Single(item.Segments);
        Assert.Equal(server.ExpectedSha256, ComputeFileSha256(item.FullPath));
    }

    [Fact]
    public async Task SpeedLimiter_200KBps_Throttles500KBTransfer()
    {
        using var server = new TestHttpServer(500 * 1024);
        var saveDir = Path.Combine(_workDir, "dl5");
        var tempDir = Path.Combine(_workDir, "tmp5");

        var item = new DownloadItem
        {
            Url = $"{server.BaseUrl}/throttled.bin",
            FinalUrl = $"{server.BaseUrl}/throttled.bin",
            FileName = "throttled.bin",
            SaveDirectory = saveDir,
            TotalBytes = server.Payload.Length,
            SupportsRange = true,
            MaxConnections = 4
        };

        var throttler = new SpeedThrottler(200 * 1024);
        var downloader = new MultiSegmentDownloader(tempRootDirectory: tempDir);

        var sw = Stopwatch.StartNew();
        await downloader.DownloadAsync(item, null, throttler, null, CancellationToken.None);
        sw.Stop();

        Assert.Equal(DownloadStatus.Completed, item.Status);
        Assert.True(sw.Elapsed.TotalSeconds >= 1.5, $"Expected throttled download >= 1.5s, elapsed {sw.Elapsed.TotalSeconds:F2}s");
        Assert.Equal(server.ExpectedSha256, ComputeFileSha256(item.FullPath));
    }

    [Fact]
    public void SqlitePersistence_RoundTripsDownloadsSegmentsAndSettings()
    {
        string dbPath = Path.Combine(_workDir, "test.db");

        var item = new DownloadItem
        {
            Url = "https://example.com/archive.zip",
            FinalUrl = "https://cdn.example.com/archive.zip",
            FileName = "archive.zip",
            SaveDirectory = @"C:\Downloads",
            Category = DownloadCategory.Compressed,
            TotalBytes = 10_000_000,
            DownloadedBytes = 2_500_000,
            Status = DownloadStatus.Downloading,
            SupportsRange = true,
            MaxConnections = 8,
            Description = "Test Archive",
            Headers = new Dictionary<string, string> { ["Referer"] = "https://example.com" },
            Segments =
            {
                new DownloadSegment { Index = 0, StartByte = 0, EndByte = 4_999_999, DownloadedBytes = 2_500_000, Status = SegmentStatus.Receiving, TempFilePath = "part_0.tmp" },
                new DownloadSegment { Index = 1, StartByte = 5_000_000, EndByte = 9_999_999, DownloadedBytes = 0, Status = SegmentStatus.Pending, TempFilePath = "part_1.tmp" }
            }
        };

        using (var repo1 = new SqliteDownloadRepository(dbPath))
        {
            repo1.UpsertDownload(item);
            var settings = repo1.LoadSettings();
            settings.Theme = "Dark";
            settings.Language = "en";
            settings.StartWithWindows = true;
            settings.MainWindowWidth = 1200;
            settings.MainWindowHeight = 760;
            settings.SidebarWidth = 240;
            settings.DefaultMaxConnections = 12;
            repo1.SaveSettings(settings);
        }

        using var repo2 = new SqliteDownloadRepository(dbPath);
        var loaded = repo2.LoadAllDownloads();
        Assert.Single(loaded);
        var restored = loaded[0];
        Assert.Equal(item.Id, restored.Id);
        Assert.Equal(item.FileName, restored.FileName);
        Assert.Equal(DownloadStatus.Paused, restored.Status); // Active normalized to Paused on reload
        Assert.Equal(2, restored.Segments.Count);
        Assert.Equal(2_500_000, restored.Segments[0].DownloadedBytes);
        Assert.Equal("https://example.com", restored.Headers["Referer"]);

        var restoredSettings = repo2.LoadSettings();
        Assert.Equal("Dark", restoredSettings.Theme);
        Assert.Equal("en", restoredSettings.Language);
        Assert.True(restoredSettings.StartWithWindows);
        Assert.Equal(1200, restoredSettings.MainWindowWidth);
        Assert.Equal(760, restoredSettings.MainWindowHeight);
        Assert.Equal(240, restoredSettings.SidebarWidth);
        Assert.Equal(12, restoredSettings.DefaultMaxConnections);
    }

    [Fact]
    public void StartupManager_EnableCheckDisable_RoundTripsCleanly()
    {
        const string testValueName = "IdmClone_UnitTest_Temp";
        string tempExe = Path.Combine(Path.GetTempPath(), $"IdmClone_RoundTrip_{Guid.NewGuid():N}.exe");
        File.WriteAllText(tempExe, "test");
        try
        {
            StartupManager.SetEnabled(false, valueName: testValueName);
            Assert.False(StartupManager.IsEnabled(testValueName));

            StartupManager.SetEnabled(true, tempExe, testValueName);
            Assert.True(StartupManager.IsEnabled(testValueName));

            StartupManager.SetEnabled(false, valueName: testValueName);
            Assert.False(StartupManager.IsEnabled(testValueName));
        }
        finally
        {
            StartupManager.SetEnabled(false, valueName: testValueName);
            try { File.Delete(tempExe); } catch { }
        }
    }

    [Fact]
    public void DefaultExtensionId_MatchesManifestPublicKey()
    {
        string? repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string manifestPath = Path.Combine(repoRoot, "extension", "manifest.json");
        Assert.True(File.Exists(manifestPath));

        using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
        string keyB64 = doc.RootElement.GetProperty("key").GetString()!;
        byte[] der = Convert.FromBase64String(keyB64);
        byte[] hash = SHA256.HashData(der);

        var sb = new StringBuilder(32);
        for (int i = 0; i < 16; i++)
        {
            sb.Append((char)('a' + ((hash[i] >> 4) & 0xF)));
            sb.Append((char)('a' + (hash[i] & 0xF)));
        }

        Assert.Equal(32, NativeHostInstaller.DefaultExtensionId.Length);
        Assert.Equal(NativeHostInstaller.DefaultExtensionId, sb.ToString());
    }

    [Fact]
    public void FfmpegManager_ResolveFfmpegPath_FindsLocalTool()
    {
        string fakeAppDir = Path.Combine(_workDir, "appdir");
        string toolsDir = Path.Combine(fakeAppDir, "tools");
        Directory.CreateDirectory(toolsDir);
        string fakeFfmpeg = Path.Combine(toolsDir, "ffmpeg.exe");
        File.WriteAllBytes(fakeFfmpeg, new byte[] { 0x4D, 0x5A });

        string? resolved = FfmpegManager.ResolveFfmpegPath("ffmpeg", fakeAppDir);
        Assert.Equal(Path.GetFullPath(fakeFfmpeg), resolved);
    }

    [Fact]
    public async Task LocalBridgeServer_HealthAuthAndCapture_Works()
    {
        int port;
        using (var l = new TcpListener(IPAddress.Loopback, 0))
        {
            l.Start();
            port = ((IPEndPoint)l.LocalEndpoint).Port;
        }

        string bridgeJson = Path.Combine(_workDir, "bridge.json");
        const string token = "secret-test-token";

        using var bridge = new LocalBridgeServer(port, token, bridgeJson);
        CaptureRequest? captured = null;
        var tcs = new TaskCompletionSource<CaptureRequest>();
        bridge.CaptureReceived += req =>
        {
            captured = req;
            tcs.TrySetResult(req);
        };

        bridge.Start();
        Assert.True(File.Exists(bridgeJson));

        using var http = new HttpClient();
        var healthResp = await http.GetAsync($"http://127.0.0.1:{port}/health");
        Assert.Equal(HttpStatusCode.OK, healthResp.StatusCode);

        // Unauthorized capture should return 401
        using var unauthReq = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{port}/capture")
        {
            Content = new StringContent("{\"url\":\"https://example.com/file.zip\"}", Encoding.UTF8, "application/json")
        };
        var unauthResp = await http.SendAsync(unauthReq);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthResp.StatusCode);

        // Authorized capture should trigger event
        var payload = new CaptureRequest
        {
            Url = "https://example.com/video.mp4",
            FileName = "video.mp4",
            Referrer = "https://example.com/",
            AutoStart = true
        };
        using var authReq = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{port}/capture")
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };
        authReq.Headers.Add("X-IdmClone-Token", token);

        var authResp = await http.SendAsync(authReq);
        Assert.Equal(HttpStatusCode.OK, authResp.StatusCode);

        var result = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.NotNull(captured);
        Assert.Equal("https://example.com/video.mp4", result.Url);
        Assert.Equal("video.mp4", result.FileName);
        Assert.True(result.AutoStart);
    }

    [Fact]
    public async Task RemoveDownloadAsync_KeepsFileByDefault_AndDeletesFileWhenChecked()
    {
        string dbPath = Path.Combine(_workDir, "delete_opt.db");
        string saveDir = Path.Combine(_workDir, "downloads");
        string tempDir = Path.Combine(_workDir, "temp");
        Directory.CreateDirectory(saveDir);

        string fileKeep = Path.Combine(saveDir, "keep_me.zip");
        string fileDelete = Path.Combine(saveDir, "delete_me.zip");
        await File.WriteAllBytesAsync(fileKeep, new byte[] { 1, 2, 3, 4 });
        await File.WriteAllBytesAsync(fileDelete, new byte[] { 5, 6, 7, 8 });

        using var repo = new SqliteDownloadRepository(dbPath);
        var itemKeep = new DownloadItem
        {
            Id = "keep1",
            Url = "https://example.com/keep_me.zip",
            FileName = "keep_me.zip",
            SaveDirectory = saveDir,
            Status = DownloadStatus.Completed,
            TotalBytes = 4,
            DownloadedBytes = 4
        };
        var itemDel = new DownloadItem
        {
            Id = "del1",
            Url = "https://example.com/delete_me.zip",
            FileName = "delete_me.zip",
            SaveDirectory = saveDir,
            Status = DownloadStatus.Completed,
            TotalBytes = 4,
            DownloadedBytes = 4
        };
        repo.UpsertDownload(itemKeep);
        repo.UpsertDownload(itemDel);

        using var mgr = new IdmClone.Core.Manager.DownloadManager(repo, tempRootDirectory: tempDir);

        // 1. Default (unchecked -> deleteDownloadedFile: false): removes from list, preserves file on disk
        await mgr.RemoveDownloadAsync("keep1", deleteDownloadedFile: false);
        Assert.True(File.Exists(fileKeep));
        Assert.DoesNotContain(repo.LoadAllDownloads(), d => d.Id == "keep1");

        // 2. Checked (deleteDownloadedFile: true): removes from list AND deletes file from disk
        await mgr.RemoveDownloadAsync("del1", deleteDownloadedFile: true);
        Assert.False(File.Exists(fileDelete));
        Assert.DoesNotContain(repo.LoadAllDownloads(), d => d.Id == "del1");
    }

    [Fact]
    public async Task CompletionOptions_PersistAcrossRestarts_AndApplyToSubsequentDownloads()
    {
        string dbPath = Path.Combine(_workDir, "completion_sync.db");
        string tempDir = Path.Combine(_workDir, "temp_sync");

        using (var repo1 = new SqliteDownloadRepository(dbPath))
        using (var mgr1 = new IdmClone.Core.Manager.DownloadManager(repo1, tempRootDirectory: tempDir))
        {
            var first = await mgr1.AddDownloadAsync("https://example.com/a.zip", "a.zip", startImmediately: false);
            Assert.False(first.OpenFolderOnComplete);
            Assert.False(first.OpenFileOnComplete);

            int notified = 0;
            mgr1.SettingsChanged += _ => notified++;

            // User checks "Open folder" & "Open file" while first download is in progress
            mgr1.UpdateCompletionSettings(s =>
            {
                s.OpenFolderOnComplete = true;
                s.OpenFileOnComplete = true;
                s.ShowCompleteDialog = false;
                s.PreferredPowerAction = CompletionPowerAction.Sleep;
                s.PowerActionOnCompleteEnabled = true;
                s.WaitForAllDownloadsBeforePowerAction = false;
                s.ForcePowerAction = true;
            });

            Assert.Equal(1, notified);
            // Existing active/queued item is immediately synced
            Assert.True(first.OpenFolderOnComplete);
            Assert.True(first.OpenFileOnComplete);
            Assert.Equal(CompletionPowerAction.Sleep, first.PowerActionOnComplete);
            Assert.False(first.WaitForAllDownloadsBeforePowerAction);
            Assert.True(first.ForcePowerAction);

            // Second download automatically inherits the checked options without re-checking!
            var second = await mgr1.AddDownloadAsync("https://example.com/b.zip", "b.zip", startImmediately: false);
            Assert.True(second.OpenFolderOnComplete);
            Assert.True(second.OpenFileOnComplete);
            Assert.Equal(CompletionPowerAction.Sleep, second.PowerActionOnComplete);
        }

        // Restarting app reloads persisted completion preferences from SQLite for third download
        using var repo2 = new SqliteDownloadRepository(dbPath);
        using var mgr2 = new IdmClone.Core.Manager.DownloadManager(repo2, tempRootDirectory: tempDir);
        Assert.True(mgr2.Settings.OpenFolderOnComplete);
        Assert.True(mgr2.Settings.OpenFileOnComplete);
        Assert.False(mgr2.Settings.ShowCompleteDialog);
        Assert.Equal(CompletionPowerAction.Sleep, mgr2.Settings.PreferredPowerAction);

        var third = await mgr2.AddDownloadAsync("https://example.com/c.zip", "c.zip", startImmediately: false);
        Assert.True(third.OpenFolderOnComplete);
        Assert.True(third.OpenFileOnComplete);
    }

    [Fact]
    public async Task StalledTailSegment_AutoRecoversAndMatchesSha256()
    {
        // Reproduces the 100%-stuck bug where 1 segment stalls near the end in Receiving state
        using var server = new TestHttpServer(2 * 1024 * 1024)
        {
            StallLastRangeNearEndOnce = true
        };

        var saveDir = Path.Combine(_workDir, "dl_stall");
        var tempDir = Path.Combine(_workDir, "tmp_stall");

        var item = new DownloadItem
        {
            Url = $"{server.BaseUrl}/stalled.bin",
            FinalUrl = $"{server.BaseUrl}/stalled.bin",
            FileName = "stalled.bin",
            SaveDirectory = saveDir,
            TotalBytes = server.Payload.Length,
            SupportsRange = true,
            MaxConnections = 4
        };

        var downloader = new MultiSegmentDownloader(
            tempRootDirectory: tempDir,
            segmentReadTimeout: TimeSpan.FromMilliseconds(400));

        await downloader.DownloadAsync(item, null, null, null, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(DownloadStatus.Completed, item.Status);
        Assert.All(item.Segments, s => Assert.Equal(SegmentStatus.Completed, s.Status));
        Assert.Contains(item.Segments, s => s.RetryCount >= 1);
        Assert.Equal(server.ExpectedSha256, ComputeFileSha256(item.FullPath));
    }

    [Fact]
    public async Task PrematureStreamEof_ResumesRangeAndMatchesSha256()
    {
        using var server = new TestHttpServer(2 * 1024 * 1024)
        {
            TruncateFirstRangeOnce = true
        };

        var saveDir = Path.Combine(_workDir, "dl_trunc");
        var tempDir = Path.Combine(_workDir, "tmp_trunc");

        var item = new DownloadItem
        {
            Url = $"{server.BaseUrl}/truncated.bin",
            FinalUrl = $"{server.BaseUrl}/truncated.bin",
            FileName = "truncated.bin",
            SaveDirectory = saveDir,
            TotalBytes = server.Payload.Length,
            SupportsRange = true,
            MaxConnections = 4
        };

        var downloader = new MultiSegmentDownloader(tempRootDirectory: tempDir);
        await downloader.DownloadAsync(item, null, null, null, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(DownloadStatus.Completed, item.Status);
        Assert.Equal(server.ExpectedSha256, ComputeFileSha256(item.FullPath));
    }

    [Fact]
    public async Task ZeroByteFile_CompletesCleanly()
    {
        using var server = new TestHttpServer(0);
        var saveDir = Path.Combine(_workDir, "dl_zero");
        var tempDir = Path.Combine(_workDir, "tmp_zero");

        var item = new DownloadItem
        {
            Url = $"{server.BaseUrl}/empty.bin",
            FinalUrl = $"{server.BaseUrl}/empty.bin",
            FileName = "empty.bin",
            SaveDirectory = saveDir,
            TotalBytes = 0,
            SupportsRange = false,
            MaxConnections = 4
        };

        var downloader = new MultiSegmentDownloader(tempRootDirectory: tempDir);
        await downloader.DownloadAsync(item, null, null, null, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(DownloadStatus.Completed, item.Status);
        Assert.True(File.Exists(item.FullPath));
        Assert.Equal(0, new FileInfo(item.FullPath).Length);
    }

    [Fact]
    public async Task UnknownContentLength_DownloadsAndMatchesSha256()
    {
        using var server = new TestHttpServer(512 * 1024)
        {
            SupportRanges = false,
            OmitContentLength = true
        };
        var saveDir = Path.Combine(_workDir, "dl_chunked");
        var tempDir = Path.Combine(_workDir, "tmp_chunked");

        var item = new DownloadItem
        {
            Url = $"{server.BaseUrl}/stream.bin",
            FinalUrl = $"{server.BaseUrl}/stream.bin",
            FileName = "stream.bin",
            SaveDirectory = saveDir,
            TotalBytes = null,
            SupportsRange = false,
            MaxConnections = 8
        };

        var downloader = new MultiSegmentDownloader(tempRootDirectory: tempDir);
        await downloader.DownloadAsync(item, null, null, null, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(DownloadStatus.Completed, item.Status);
        Assert.Equal(server.Payload.Length, item.TotalBytes);
        Assert.Equal(server.ExpectedSha256, ComputeFileSha256(item.FullPath));
    }

    [Fact]
    public async Task MultiSegmentDownload_16Connections_8MB_MatchesSha256()
    {
        using var server = new TestHttpServer(8 * 1024 * 1024);
        var saveDir = Path.Combine(_workDir, "dl_16conn");
        var tempDir = Path.Combine(_workDir, "tmp_16conn");

        var item = new DownloadItem
        {
            Url = $"{server.BaseUrl}/big16.bin",
            FinalUrl = $"{server.BaseUrl}/big16.bin",
            FileName = "big16.bin",
            SaveDirectory = saveDir,
            TotalBytes = server.Payload.Length,
            SupportsRange = true,
            MaxConnections = 16
        };

        var downloader = new MultiSegmentDownloader(tempRootDirectory: tempDir);
        await downloader.DownloadAsync(item, null, null, null, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal(DownloadStatus.Completed, item.Status);
        Assert.True(item.Segments.Count >= 16);
        Assert.All(item.Segments, s => Assert.Equal(SegmentStatus.Completed, s.Status));
        Assert.Equal(server.ExpectedSha256, ComputeFileSha256(item.FullPath));
    }
}
