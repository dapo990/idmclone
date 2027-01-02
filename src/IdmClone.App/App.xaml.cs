using System.Threading;
using System.Windows;
using System.Windows.Threading;
using IdmClone.App.Helpers;
using IdmClone.App.Localization;
using IdmClone.App.Themes;
using IdmClone.Core.Bridge;
using IdmClone.Core.Manager;

namespace IdmClone.App;

public partial class App : System.Windows.Application
{
    public static bool DryRunPower { get; private set; }

    static App()
    {
        DryRunPower = Environment.GetCommandLineArgs().Any(a => string.Equals(a, "--dry-run-power", StringComparison.OrdinalIgnoreCase));
        if (Environment.GetCommandLineArgs().Any(a => string.Equals(a, "--snapshot-dir", StringComparison.OrdinalIgnoreCase)))
        {
            AppContext.SetSwitch("Switch.System.Windows.Media.ShouldRenderEvenWhenNoDisplayDevicesAreAvailable", true);
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        }
    }

    private Mutex? _singleInstanceMutex;
    private DownloadManager? _downloadManager;
    private LocalBridgeServer? _bridgeServer;
    private MainWindow? _mainWindow;
    private DispatcherTimer? _snapshotTimer;

    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Any(a => a.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(a, "--native-host", StringComparison.OrdinalIgnoreCase)))
        {
            NativeMessagingBridge.RunStdioBridgeAsync().GetAwaiter().GetResult();
            Environment.Exit(0);
            return;
        }

        if (e.Args.Any(a => string.Equals(a, "--snapshot-dir", StringComparison.OrdinalIgnoreCase)))
        {
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        }

        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(true, @"Local\IdmClone_SingleInstance_v1", out bool createdNew);
        if (!createdNew)
        {
            System.Windows.MessageBox.Show(
                "IDM Clone is already running (check the system tray).",
                "IDM Clone",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown(0);
            return;
        }

        _downloadManager = new DownloadManager();
        LocalizationManager.Apply(_downloadManager.Settings.Language);
        string activeTheme = _downloadManager.Settings.Theme;
        int themeIdx = Array.FindIndex(e.Args, a => string.Equals(a, "--theme", StringComparison.OrdinalIgnoreCase));
        if (themeIdx >= 0 && themeIdx + 1 < e.Args.Length)
        {
            activeTheme = e.Args[themeIdx + 1];
        }
        ThemeManager.Apply(activeTheme);
        NativeHostInstaller.TryAutoRegisterDefault(out _);
        StartupManager.SyncIfEnabled(_downloadManager.Settings.StartWithWindows);
        IdmClone.App.Views.OptionsWindow.SyncEmbeddedExtensionToLocalAppData();

        _bridgeServer = new LocalBridgeServer(
            _downloadManager.Settings.BridgePort,
            _downloadManager.Settings.BridgeToken);

        _mainWindow = new MainWindow(_downloadManager, _bridgeServer);
        MainWindow = _mainWindow;

        try
        {
            _bridgeServer.Start();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(
                $"Warning: Could not start local browser bridge on port {_downloadManager.Settings.BridgePort}: {ex.Message}",
                "IDM Clone",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }

        bool startMinimized = e.Args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));
        if (startMinimized)
        {
            _mainWindow.HideToTray();
        }
        else
        {
            _mainWindow.Show();
        }

        if (e.Args.Any(a => string.Equals(a, "--open-scheduler", StringComparison.OrdinalIgnoreCase)))
        {
            Dispatcher.BeginInvoke(() => _mainWindow.OpenSchedulerWindow());
        }

        int snapIdx = Array.FindIndex(e.Args, a => string.Equals(a, "--snapshot-dir", StringComparison.OrdinalIgnoreCase));
        if (snapIdx >= 0 && snapIdx + 1 < e.Args.Length)
        {
            string snapDir = e.Args[snapIdx + 1];
            int ticks = 0;
            _snapshotTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _snapshotTimer.Tick += (_, _) =>
            {
                ticks++;
                if (ticks > 30)
                {
                    _snapshotTimer.Stop();
                    return;
                }
                try { WindowSnapshotHelper.CaptureOpenWindows(snapDir); } catch { }
            };
            _snapshotTimer.Start();
        }
    }

    public async Task ShutdownApplicationAsync()
    {
        _snapshotTimer?.Stop();
        if (_bridgeServer != null)
        {
            _bridgeServer.Dispose();
            _bridgeServer = null;
        }

        if (_downloadManager != null)
        {
            await _downloadManager.ShutdownAsync();
            _downloadManager.Dispose();
            _downloadManager = null;
        }

        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        _singleInstanceMutex = null;

        Shutdown(0);
    }
}
