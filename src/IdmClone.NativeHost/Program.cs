using IdmClone.Core.Bridge;
using IdmClone.Core.Update;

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

        if (args.Length >= 4 && string.Equals(args[0], "--make-binpatch", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                BinaryDeltaPatcher.CreatePatch(args[1], args[2], args[3]);
                Console.WriteLine($"Created binary delta patch: {args[3]}");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Failed to create binary delta patch: {ex.Message}");
                return 1;
            }
        }

        return await NativeMessagingBridge.RunStdioBridgeAsync().ConfigureAwait(false);
    }
}
