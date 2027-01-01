using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace IdmClone.Core.Models;

public sealed class AppSettings
{
    public string DefaultSaveDirectory { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "Downloads",
        "IdmClone");

    public int DefaultMaxConnections { get; set; } = 8;
    public long? GlobalSpeedLimitBytesPerSec { get; set; }
    public int MaxConcurrentDownloads { get; set; } = 3;
    public string Theme { get; set; } = "Light";
    public string Language { get; set; } = "vi";
    public bool StartWithWindows { get; set; }
    public bool ShowCompleteDialog { get; set; } = true;
    public bool OpenFolderOnComplete { get; set; }
    public bool OpenFileOnComplete { get; set; }
    public bool ExitAppOnComplete { get; set; }
    public bool PowerActionOnCompleteEnabled { get; set; }
    public CompletionPowerAction PreferredPowerAction { get; set; } = CompletionPowerAction.Shutdown;
    public bool WaitForAllDownloadsBeforePowerAction { get; set; } = true;
    public bool ForcePowerAction { get; set; }
    public int BridgePort { get; set; } = 19742;
    public string BridgeToken { get; set; } = GenerateToken();
    public string FfmpegPath { get; set; } = "ffmpeg";
    public double MainWindowWidth { get; set; } = 1060;
    public double MainWindowHeight { get; set; } = 640;
    public double? MainWindowLeft { get; set; }
    public double? MainWindowTop { get; set; }
    public bool MainWindowMaximized { get; set; }
    public double SidebarWidth { get; set; } = 215;

    // Auto-updater (GitHub Releases)
    public bool AutoCheckUpdates { get; set; } = true;
    public string UpdateGitHubRepo { get; set; } = "dapo990/idmclone";
    public string SkippedUpdateVersion { get; set; } = string.Empty;
    public DateTimeOffset? LastUpdateCheckUtc { get; set; }

    [JsonIgnore]
    public CompletionPowerAction EffectiveCompletionPowerAction =>
        PowerActionOnCompleteEnabled && PreferredPowerAction is not CompletionPowerAction.None and not CompletionPowerAction.ExitApp
            ? PreferredPowerAction
            : ExitAppOnComplete
                ? CompletionPowerAction.ExitApp
                : CompletionPowerAction.None;

    public static string GenerateToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
}
