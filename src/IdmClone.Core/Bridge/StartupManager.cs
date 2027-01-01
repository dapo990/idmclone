using Microsoft.Win32;

namespace IdmClone.Core.Bridge;

public static class StartupManager
{
    public const string DefaultValueName = "IdmClone";
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupApprovedRunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    public static bool IsEnabled(string valueName = DefaultValueName)
    {
        if (!OperatingSystem.IsWindows())
            return false;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            if (key?.GetValue(valueName) is not string val || string.IsNullOrWhiteSpace(val))
                return false;

            using var approvedKey = Registry.CurrentUser.OpenSubKey(StartupApprovedRunKeyPath, writable: false);
            if (approvedKey?.GetValue(valueName) is byte[] bytes && bytes.Length > 0 && (bytes[0] & 0x01) == 0x01)
                return false;

            return true;
        }
        catch
        {
            return false;
        }
    }

    public static void SetEnabled(bool enabled, string? exePath = null, string valueName = DefaultValueName)
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
        if (key == null)
            return;

        if (enabled)
        {
            string resolvedExe = string.IsNullOrWhiteSpace(exePath)
                ? (Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "IdmClone.App.exe"))
                : Path.GetFullPath(exePath);

            if (resolvedExe.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                string exeCandidate = Path.ChangeExtension(resolvedExe, ".exe");
                if (File.Exists(exeCandidate))
                    resolvedExe = exeCandidate;
            }

            key.SetValue(valueName, $"\"{resolvedExe}\" --minimized");
            SetStartupApprovedEnabled(valueName);

            // Ensure user-level DOTNET_ROOT is set if .NET 8 SDK/runtime is installed user-locally
            string localDotnet = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft",
                "dotnet");
            if (File.Exists(Path.Combine(localDotnet, "dotnet.exe")) &&
                string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DOTNET_ROOT", EnvironmentVariableTarget.User)))
            {
                Environment.SetEnvironmentVariable("DOTNET_ROOT", localDotnet, EnvironmentVariableTarget.User);
            }
        }
        else
        {
            key.DeleteValue(valueName, throwOnMissingValue: false);
            try
            {
                using var approvedKey = Registry.CurrentUser.OpenSubKey(StartupApprovedRunKeyPath, writable: true);
                approvedKey?.DeleteValue(valueName, throwOnMissingValue: false);
            }
            catch
            {
            }
        }
    }

    private static void SetStartupApprovedEnabled(string valueName)
    {
        try
        {
            using var approvedKey = Registry.CurrentUser.CreateSubKey(StartupApprovedRunKeyPath);
            if (approvedKey == null)
                return;

            byte[] enabledState = new byte[12];
            enabledState[0] = 0x02;
            approvedKey.SetValue(valueName, enabledState, RegistryValueKind.Binary);
        }
        catch
        {
            // Ignore registry approval errors to avoid blocking startup toggle
        }
    }
}
