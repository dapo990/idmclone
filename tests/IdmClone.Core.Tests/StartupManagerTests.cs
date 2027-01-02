using IdmClone.Core.Bridge;
using Microsoft.Win32;

namespace IdmClone.Core.Tests;

public class StartupManagerTests
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupApprovedRunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    [Theory]
    [InlineData("\"D:\\IDM clone\\dist\\IdmClone-v2.0.14-win-x64-portable.exe\" --minimized", @"D:\IDM clone\dist\IdmClone-v2.0.14-win-x64-portable.exe")]
    [InlineData("\"C:\\Program Files\\IDM Clone\\IdmClone.App.exe\"", @"C:\Program Files\IDM Clone\IdmClone.App.exe")]
    [InlineData("D:\\IDM clone\\IdmClone.App.exe --minimized", @"D:\IDM clone\IdmClone.App.exe")]
    [InlineData(@"C:\Tools\IdmClone.App.exe", @"C:\Tools\IdmClone.App.exe")]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void ExtractExecutablePath_ParsesQuotedAndUnquotedCommandLines(string? commandLine, string? expected)
    {
        Assert.Equal(expected, StartupManager.ExtractExecutablePath(commandLine));
    }

    [Fact]
    public void StartupRegistry_VerifiesExistence_SelfHealsStalePath_AndRespectsTaskManagerDisable()
    {
        if (!OperatingSystem.IsWindows())
            return;

        string valueName = $"IdmClone_Test_{Guid.NewGuid():N}";
        string tempDir = Path.Combine(Path.GetTempPath(), $"idmclone_startup_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string tempExe1 = Path.Combine(tempDir, "IdmClone-v2.0.13-win-x64-portable.exe");
        string tempExe2 = Path.Combine(tempDir, "IdmClone-v2.0.14-win-x64-portable.exe");
        File.WriteAllText(tempExe1, "v13");
        File.WriteAllText(tempExe2, "v14");

        try
        {
            // Initially disabled
            Assert.False(StartupManager.IsEnabled(valueName));

            // Enable pointing to tempExe1
            StartupManager.SetEnabled(true, tempExe1, valueName);
            Assert.True(StartupManager.IsEnabled(valueName));
            Assert.Equal(Path.GetFullPath(tempExe1), StartupManager.GetRegisteredExecutablePath(valueName));

            // Delete tempExe1 -> IsEnabled must report false
            File.Delete(tempExe1);
            Assert.False(StartupManager.IsEnabled(valueName));

            // SyncIfEnabled(true, tempExe2) -> updates registry to tempExe2 and returns true
            Assert.True(StartupManager.SyncIfEnabled(true, tempExe2, valueName));
            Assert.Equal(Path.GetFullPath(tempExe2), StartupManager.GetRegisteredExecutablePath(valueName));
            Assert.True(StartupManager.IsEnabled(valueName));

            // Already synced -> returns false
            Assert.False(StartupManager.SyncIfEnabled(true, tempExe2, valueName));

            // Simulate Task Manager disable (0x03 in StartupApproved\Run)
            using (var approvedKey = Registry.CurrentUser.CreateSubKey(StartupApprovedRunKeyPath))
            {
                byte[] disabledState = new byte[12];
                disabledState[0] = 0x03;
                approvedKey!.SetValue(valueName, disabledState, RegistryValueKind.Binary);
            }

            Assert.False(StartupManager.IsApprovedInTaskManager(valueName));
            Assert.False(StartupManager.IsEnabled(valueName));
            Assert.False(StartupManager.SyncIfEnabled(true, tempExe2, valueName));
            Assert.False(StartupManager.IsApprovedInTaskManager(valueName));

            // Re-enable approval and point Run key to a deleted exe -> SyncIfEnabled(false, tempExe2) self-heals stale entry
            using (var approvedKey = Registry.CurrentUser.CreateSubKey(StartupApprovedRunKeyPath))
            {
                byte[] enabledState = new byte[12];
                enabledState[0] = 0x02;
                approvedKey!.SetValue(valueName, enabledState, RegistryValueKind.Binary);
            }
            using (var runKey = Registry.CurrentUser.CreateSubKey(RunKeyPath))
            {
                runKey!.SetValue(valueName, $"\"{tempExe1}\" --minimized");
            }

            Assert.False(StartupManager.IsEnabled(valueName));
            Assert.True(StartupManager.SyncIfEnabled(false, tempExe2, valueName));
            Assert.Equal(Path.GetFullPath(tempExe2), StartupManager.GetRegisteredExecutablePath(valueName));
            Assert.True(StartupManager.IsEnabled(valueName));

            // Disable removes both Run and StartupApproved\Run values
            StartupManager.SetEnabled(false, valueName: valueName);
            Assert.False(StartupManager.IsEnabled(valueName));
            using (var runKey = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false))
            {
                Assert.Null(runKey?.GetValue(valueName));
            }
            using (var approvedKey = Registry.CurrentUser.OpenSubKey(StartupApprovedRunKeyPath, writable: false))
            {
                Assert.Null(approvedKey?.GetValue(valueName));
            }
        }
        finally
        {
            StartupManager.SetEnabled(false, valueName: valueName);
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
