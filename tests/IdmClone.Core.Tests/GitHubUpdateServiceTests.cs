using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IdmClone.Core.Update;
using Xunit;

namespace IdmClone.Core.Tests;

public sealed class GitHubUpdateServiceTests
{
    [Theory]
    [InlineData("owner/repo", "owner/repo")]
    [InlineData("  owner/repo  ", "owner/repo")]
    [InlineData("https://github.com/owner/repo", "owner/repo")]
    [InlineData("https://github.com/owner/repo/", "owner/repo")]
    [InlineData("https://github.com/owner/repo.git", "owner/repo")]
    [InlineData("https://github.com/owner/repo/releases/latest", "owner/repo")]
    [InlineData("github.com/my-org/idm-clone", "my-org/idm-clone")]
    [InlineData("", null)]
    [InlineData("not-a-repo", null)]
    [InlineData("https://gitlab.com/owner/repo", null)]
    public void NormalizeRepoSlug_ParsesExpectedValues(string input, string? expected)
    {
        Assert.Equal(expected, GitHubUpdateService.NormalizeRepoSlug(input));
    }

    [Theory]
    [InlineData("2.0.5", "v2.0.6", true)]
    [InlineData("2.0.5", "2.1.0", true)]
    [InlineData("2.0.5", "3.0.0", true)]
    [InlineData("2.0.5", "v2.0.5", false)]
    [InlineData("2.0.5", "2.0.4", false)]
    [InlineData("2.0.5", "v1.9.9", false)]
    [InlineData("2.0.5", "v2.0.6-rc1", true)]
    public void IsNewerVersion_ComparesSemVerCorrectly(string current, string latest, bool expectedNewer)
    {
        Assert.Equal(expectedNewer, GitHubUpdateService.IsNewerVersion(current, latest));
    }

    [Fact]
    public void SelectBestAsset_IgnoresRustAssets_AndPrefersMatchingDistribution()
    {
        var assets = new List<UpdateAssetInfo>
        {
            new()
            {
                Name = "IdmClone-Rust-v2.0.6-win-x64-setup.exe",
                DownloadUrl = "https://example.invalid/rust-setup.exe",
                IsSetupInstaller = true
            },
            new()
            {
                Name = "IdmClone-v2.0.6-win-x64-portable.exe",
                DownloadUrl = "https://example.invalid/portable.exe",
                IsPortableExe = true
            },
            new()
            {
                Name = "IdmClone-v2.0.6-win-x64-setup.exe",
                DownloadUrl = "https://example.invalid/setup.exe",
                IsSetupInstaller = true
            }
        };

        var setupPick = GitHubUpdateService.SelectBestAsset(assets, preferSetup: true);
        var portablePick = GitHubUpdateService.SelectBestAsset(assets, preferSetup: false);

        Assert.NotNull(setupPick);
        Assert.Equal("IdmClone-v2.0.6-win-x64-setup.exe", setupPick!.Name);
        Assert.NotNull(portablePick);
        Assert.Equal("IdmClone-v2.0.6-win-x64-portable.exe", portablePick!.Name);
    }

    [Fact]
    public void ExtractSha256FromNotes_MatchesBuildReleaseFormat()
    {
        const string hash = "A1B2C3D4E5F60718293A4B5C6D7E8F90A1B2C3D4E5F60718293A4B5C6D7E8F90";
        string notes = $"""
            ## Release v2.0.6
            File  : IdmClone-v2.0.6-win-x64-setup.exe
            Size  : 51.9 MB
            SHA256: {hash.ToLowerInvariant()}
            """;

        string? extracted = GitHubUpdateService.ExtractSha256FromNotes(notes, "IdmClone-v2.0.6-win-x64-setup.exe");
        Assert.Equal(hash, extracted);
    }

    [Fact]
    public async Task CheckForUpdateAndDownloadAsync_WorksEndToEndWithSha256Verification()
    {
        byte[] payload = Encoding.UTF8.GetBytes("FAKE-EXE-BINARY-CONTENT-FOR-UPDATER-TEST-V2.0.6");
        string payloadHash = Convert.ToHexString(SHA256.HashData(payload));

        int port = GetFreeTcpPort();
        string baseUrl = $"http://127.0.0.1:{port}";

        using var listener = new HttpListener();
        listener.Prefixes.Add(baseUrl + "/");
        listener.Start();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var serverTask = Task.Run(async () =>
        {
            for (int i = 0; i < 2; i++)
            {
                var ctx = await listener.GetContextAsync();
                string path = ctx.Request.Url?.AbsolutePath ?? "";
                if (path == "/repos/demo/idm-clone/releases/latest")
                {
                    var json = JsonSerializer.Serialize(new
                    {
                        tag_name = "v2.0.6",
                        name = "IDM Clone v2.0.6",
                        body = $"Bug fixes & updater.\nFile: IdmClone-v2.0.6-win-x64-setup.exe\nSHA256: {payloadHash}",
                        html_url = "https://github.com/demo/idm-clone/releases/tag/v2.0.6",
                        published_at = "2027-01-01T00:00:00Z",
                        assets = new[]
                        {
                            new
                            {
                                name = "IdmClone-v2.0.6-win-x64-setup.exe",
                                browser_download_url = $"{baseUrl}/download/IdmClone-v2.0.6-win-x64-setup.exe",
                                size = payload.Length
                            }
                        }
                    });
                    byte[] bytes = Encoding.UTF8.GetBytes(json);
                    ctx.Response.ContentType = "application/json";
                    ctx.Response.ContentLength64 = bytes.Length;
                    await ctx.Response.OutputStream.WriteAsync(bytes);
                    ctx.Response.Close();
                }
                else if (path == "/download/IdmClone-v2.0.6-win-x64-setup.exe")
                {
                    ctx.Response.ContentType = "application/octet-stream";
                    ctx.Response.ContentLength64 = payload.Length;
                    await ctx.Response.OutputStream.WriteAsync(payload);
                    ctx.Response.Close();
                }
                else
                {
                    ctx.Response.StatusCode = 404;
                    ctx.Response.Close();
                }
            }
        }, cts.Token);

        string tempDir = Path.Combine(Path.GetTempPath(), "IdmCloneUpdaterTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            using var service = new GitHubUpdateService(apiBaseUrl: baseUrl);
            var check = await service.CheckForUpdateAsync("demo/idm-clone", "2.0.5", preferSetup: true, cancellationToken: cts.Token);

            Assert.Equal(UpdateCheckStatus.UpdateAvailable, check.Status);
            Assert.NotNull(check.LatestRelease);
            Assert.Equal("2.0.6", check.LatestRelease!.Version);
            Assert.NotNull(check.LatestRelease.PreferredAsset);
            Assert.Equal(payloadHash, check.LatestRelease.PreferredAsset!.ExpectedSha256);

            double lastPct = 0;
            var progress = new Progress<UpdateDownloadProgress>(p => lastPct = p.Percentage);
            string downloaded = await service.DownloadAssetAsync(check.LatestRelease.PreferredAsset, tempDir, progress, cts.Token);

            Assert.True(File.Exists(downloaded));
            Assert.Equal(payload, await File.ReadAllBytesAsync(downloaded, cts.Token));
            Assert.True(lastPct >= 99.9);

            await serverTask;
        }
        finally
        {
            listener.Stop();
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    private static int GetFreeTcpPort()
    {
        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        return ((IPEndPoint)tcp.LocalEndpoint).Port;
    }
}
