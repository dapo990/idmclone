using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace IdmClone.Core.Bridge;

public static class NativeHostInstaller
{
    public const string HostName = "com.idmclone.host";
    public const string DefaultExtensionId = "kgakekdkkigdnfpdmdpmiieocibgpocn";

    public static string? LocateNativeHostExe()
    {
        string baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, "IdmClone.NativeHost.exe"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "IdmClone.NativeHost", "bin", "Debug", "net8.0", "IdmClone.NativeHost.exe")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "IdmClone.NativeHost", "bin", "Release", "net8.0", "IdmClone.NativeHost.exe"))
        };
        string? dedicated = candidates.FirstOrDefault(File.Exists);
        if (dedicated != null)
            return dedicated;

        // Single-file portable exe handles Native Messaging stdio directly via chrome-extension:// arg
        string? selfExe = Environment.ProcessPath;
        return !string.IsNullOrWhiteSpace(selfExe) &&
               selfExe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
               File.Exists(selfExe)
            ? selfExe
            : null;
    }

    public static bool TryAutoRegisterDefault(out string? manifestPath)
    {
        manifestPath = null;
        try
        {
            string? hostExe = LocateNativeHostExe();
            if (hostExe == null)
                return false;

            manifestPath = Register(hostExe, DefaultExtensionId);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsRegistered()
    {
        if (!OperatingSystem.IsWindows())
            return false;

        try
        {
            using var chromeKey = Registry.CurrentUser.OpenSubKey($@"Software\Google\Chrome\NativeMessagingHosts\{HostName}");
            if (chromeKey?.GetValue(null) is string path && File.Exists(path))
                return true;

            using var edgeKey = Registry.CurrentUser.OpenSubKey($@"Software\Microsoft\Edge\NativeMessagingHosts\{HostName}");
            if (edgeKey?.GetValue(null) is string ePath && File.Exists(ePath))
                return true;
        }
        catch
        {
        }
        return false;
    }

    public static string Register(string nativeHostExePath, string? extensionId = null)
    {
        if (string.IsNullOrWhiteSpace(nativeHostExePath) || !File.Exists(nativeHostExePath))
            throw new FileNotFoundException("IdmClone.NativeHost.exe not found.", nativeHostExePath);

        var origins = new List<string> { $"chrome-extension://{DefaultExtensionId}/" };
        if (!string.IsNullOrWhiteSpace(extensionId))
        {
            string cleanExtId = extensionId.Trim();
            string origin = $"chrome-extension://{cleanExtId}/";
            if (!origins.Contains(origin, StringComparer.OrdinalIgnoreCase))
            {
                origins.Add(origin);
            }
        }

        bool isDedicatedHost = string.Equals(
            Path.GetFileName(nativeHostExePath),
            "IdmClone.NativeHost.exe",
            StringComparison.OrdinalIgnoreCase);

        string dir = isDedicatedHost
            ? Path.GetDirectoryName(nativeHostExePath)!
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IdmClone");
        Directory.CreateDirectory(dir);
        string manifestPath = Path.Combine(dir, $"{HostName}.json");

        var manifest = new
        {
            name = HostName,
            description = "IDM Clone Native Messaging Host",
            path = Path.GetFullPath(nativeHostExePath),
            type = "stdio",
            allowed_origins = origins
        };

        string json = JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(manifestPath, json, new UTF8Encoding(false));

        if (OperatingSystem.IsWindows())
        {
            using (var chromeKey = Registry.CurrentUser.CreateSubKey($@"Software\Google\Chrome\NativeMessagingHosts\{HostName}"))
            {
                chromeKey?.SetValue(null, manifestPath);
            }

            using (var edgeKey = Registry.CurrentUser.CreateSubKey($@"Software\Microsoft\Edge\NativeMessagingHosts\{HostName}"))
            {
                edgeKey?.SetValue(null, manifestPath);
            }
        }

        return manifestPath;
    }
}
