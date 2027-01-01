using Microsoft.Win32;

namespace IdmClone.Core.Bridge;

public static class StartupManager
{
    public const string DefaultValueName = "IdmClone";
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static bool IsEnabled(string valueName = DefaultValueName)
    {
        if (!OperatingSystem.IsWindows())
            return false;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(valueName) is string val && !string.IsNullOrWhiteSpace(val);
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
        }
    }
}
