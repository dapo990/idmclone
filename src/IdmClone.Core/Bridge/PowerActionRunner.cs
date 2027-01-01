using System.Diagnostics;
using System.Runtime.InteropServices;
using IdmClone.Core.Models;

namespace IdmClone.Core.Bridge;

public static class PowerActionRunner
{
    public static CompletionPowerAction Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return CompletionPowerAction.None;

        return Enum.TryParse<CompletionPowerAction>(value.Trim(), ignoreCase: true, out var parsed)
            ? parsed
            : CompletionPowerAction.None;
    }

    public static string? BuildShutdownArguments(CompletionPowerAction action, bool force) => action switch
    {
        CompletionPowerAction.Shutdown => force ? "/s /f /t 0" : "/s /t 0",
        CompletionPowerAction.Restart => force ? "/r /f /t 0" : "/r /t 0",
        _ => null
    };

    public static string Execute(CompletionPowerAction action, bool force = false, bool dryRun = false)
    {
        if (action is CompletionPowerAction.None or CompletionPowerAction.ExitApp)
            return "NOOP";

        if (dryRun)
            return $"DRY_RUN:{action}:force={force}";

        switch (action)
        {
            case CompletionPowerAction.Shutdown:
            case CompletionPowerAction.Restart:
                string args = BuildShutdownArguments(action, force)!;
                Process.Start(new ProcessStartInfo("shutdown.exe", args)
                {
                    CreateNoWindow = true,
                    UseShellExecute = false
                });
                return $"EXECUTED:{action}:force={force}";

            case CompletionPowerAction.Sleep:
                SetSuspendState(hibernate: false, forceCritical: force, disableWakeEvent: false);
                return $"EXECUTED:{action}:force={force}";

            case CompletionPowerAction.Hibernate:
                SetSuspendState(hibernate: true, forceCritical: force, disableWakeEvent: false);
                return $"EXECUTED:{action}:force={force}";

            case CompletionPowerAction.Lock:
                LockWorkStation();
                return $"EXECUTED:{action}:force={force}";

            default:
                return "NOOP";
        }
    }

    [DllImport("powrprof.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetSuspendState(
        [MarshalAs(UnmanagedType.Bool)] bool hibernate,
        [MarshalAs(UnmanagedType.Bool)] bool forceCritical,
        [MarshalAs(UnmanagedType.Bool)] bool disableWakeEvent);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LockWorkStation();
}