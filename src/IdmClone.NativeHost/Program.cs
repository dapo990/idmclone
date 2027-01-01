using IdmClone.Core.Bridge;

namespace IdmClone.NativeHost;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args.Length >= 2 && string.Equals(args[0], "--register", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                string exePath = Environment.ProcessPath ?? AppContext.BaseDirectory;
                string manifestPath = NativeHostInstaller.Register(exePath, args[1]);
                Console.WriteLine($"Registered Native Messaging Host: {manifestPath}");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Registration failed: {ex.Message}");
                return 1;
            }
        }

        return await NativeMessagingBridge.RunStdioBridgeAsync().ConfigureAwait(false);
    }
}
