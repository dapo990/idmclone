namespace IdmClone.Core.Update;

public enum UpdateCheckStatus
{
    NotConfigured,
    UpToDate,
    UpdateAvailable,
    Error
}

public enum UpdateAssetKind
{
    Unknown,
    SetupPatchZip,
    PortableDeltaPatch,
    SetupInstallerExe,
    PortableFullExe
}

public sealed class UpdateAssetInfo
{
    public required string Name { get; init; }
    public required string DownloadUrl { get; init; }
    public long SizeBytes { get; init; }
    public UpdateAssetKind Kind { get; init; }
    public bool IsSetupInstaller => Kind == UpdateAssetKind.SetupInstallerExe;
    public bool IsPortableExe => Kind == UpdateAssetKind.PortableFullExe;
    public bool IsSetupPatchZip => Kind == UpdateAssetKind.SetupPatchZip;
    public bool IsPortableDeltaPatch => Kind == UpdateAssetKind.PortableDeltaPatch;
    public bool IsPatchPackage => Kind is UpdateAssetKind.SetupPatchZip or UpdateAssetKind.PortableDeltaPatch;
    public string? ExpectedSha256 { get; init; }
}

public sealed class UpdateReleaseInfo
{
    public required string TagName { get; init; }
    public required string Version { get; init; }
    public required string ReleaseName { get; init; }
    public string ReleaseNotes { get; init; } = string.Empty;
    public required string HtmlUrl { get; init; }
    public DateTimeOffset? PublishedAt { get; init; }
    public UpdateAssetInfo? PreferredAsset { get; init; }
    public UpdateAssetInfo? FallbackFullAsset { get; init; }
    public IReadOnlyList<UpdateAssetInfo> AllAssets { get; init; } = Array.Empty<UpdateAssetInfo>();
}

public sealed class UpdateCheckResult
{
    public required UpdateCheckStatus Status { get; init; }
    public required string CurrentVersion { get; init; }
    public UpdateReleaseInfo? LatestRelease { get; init; }
    public string? ErrorMessage { get; init; }
    public DateTimeOffset CheckedAtUtc { get; init; } = DateTimeOffset.UtcNow;
}

public readonly record struct UpdateDownloadProgress(long BytesReceived, long TotalBytes)
{
    public double Percentage => TotalBytes > 0
        ? Math.Clamp(BytesReceived * 100.0 / TotalBytes, 0.0, 100.0)
        : 0.0;
}
