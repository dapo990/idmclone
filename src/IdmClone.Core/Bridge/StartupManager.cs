using Microsoft.Win32;

namespace IdmClone.Core.Bridge;

public static class StartupManager
{
    public const string DefaultValueName = "IdmClone";
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupApprovedRunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    public static string? ExtractExecutablePath(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
            return null;

        string trimmed = commandLine.Trim();
        if (trimmed.StartsWith('"'))
        {
            int closingQuote = trimmed.IndexOf('"', 1);
            if (closingQuote <= 1)
                return null;

            string quotedPath = trimmed.Substring(1, closingQuote - 1).Trim();
            return string.IsNullOrWhiteSpace(quotedPath) ? null : quotedPath;
        }

        // Unquoted path: support paths containing spaces when followed by args after .exe
        int exeIndex = trimmed.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exeIndex >= 0)
        {
            int endOfExe = exeIndex + 4;
            if (endOfExe == trimmed.Length || char.IsWhiteSpace(trimmed[endOfExe]))
            {
                string candidate = trimmed.Substring(0, endOfExe).Trim();
                return string.IsNullOrWhiteSpace(candidate) ? null : candidate;
            }
        }

        int firstSpace = trimmed.IndexOfAny([' ', '\t']);
        string unquotedPath = firstSpace > 0 ? trimmed.Substring(0, firstSpace) : trimmed;
        return string.IsNullOrWhiteSpace(unquotedPath) ? null : unquotedPath;
    }

    public static string? GetRegisteredExecutablePath(string valueName = DefaultValueName)
    {
        if (!OperatingSystem.IsWindows())
            return null;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            if (key?.GetValue(valueName) is not string val || string.IsNullOrWhiteSpace(val))
                return null;

            return ExtractExecutablePath(val);
        }
        catch
        {
            return null;
        }
    }

    public static bool IsApprovedInTaskManager(string valueName = DefaultValueName)
    {
        if (!OperatingSystem.IsWindows())
            return true;

        try
        {
            using var approvedKey = Registry.CurrentUser.OpenSubKey(StartupApprovedRunKeyPath, writable: false);
            if (approvedKey?.GetValue(valueName) is byte[] bytes && bytes.Length > 0 && (bytes[0] & 0x01) == 0x01)
                return false;

            return true;
        }
        catch
        {
            return true;
        }
    }

    public static bool IsEnabled(string valueName = DefaultValueName)
    {
        if (!OperatingSystem.IsWindows())
            return false;

        try
        {
            string? exePath = GetRegisteredExecutablePath(valueName);
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                return false;

            return IsApprovedInTaskManager(valueName);
        }
        catch
        {
            return false;
        }
    }

    public static bool SyncIfEnabled(bool settingEnabled, string? currentExePath = null, string valueName = DefaultValueName)
    {
        if (!OperatingSystem.IsWindows())
            return false;

        try
        {
            string resolvedExe = ResolveExecutablePath(currentExePath);
            if (string.IsNullOrWhiteSpace(resolvedExe) || !File.Exists(resolvedExe))
                return false;

            string fileName = Path.GetFileName(resolvedExe);
            if (string.Equals(fileName, "dotnet.exe", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fileName, "testhost.exe", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (!IsApprovedInTaskManager(valueName))
                return false;

            string? registeredExe = GetRegisteredExecutablePath(valueName);
            bool needsSync;
            if (settingEnabled)
            {
                needsSync = string.IsNullOrWhiteSpace(registeredExe) ||
                            !File.Exists(registeredExe) ||
                            !string.Equals(Path.GetFullPath(registeredExe), resolvedExe, StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                needsSync = !string.IsNullOrWhiteSpace(registeredExe) && !File.Exists(registeredExe);
            }

            if (!needsSync)
                return false;

            SetEnabled(true, resolvedExe, valueName);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string ResolveExecutablePath(string? exePath)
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

        return resolvedExe;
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
            string resolvedExe = ResolveExecutablePath(exePath);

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
        if (!OperatingSystem.IsWindows())
            return;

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
