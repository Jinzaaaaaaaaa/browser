using System.Runtime.InteropServices;
using SearchBrowser.Services;

namespace Xer.Mobile.Platforms.Android;

internal static class AndroidNativeAdBlockBootstrap
{
    private static int _registered;

    internal static void EnsureInitialized()
    {
        if (Interlocked.Exchange(ref _registered, 1) == 1)
            return;

        NativeLibrary.SetDllImportResolver(typeof(NativeAdBlockEngine).Assembly, (libraryName, _, _) =>
        {
            if (string.Equals(libraryName, "search_browser_adblock", StringComparison.OrdinalIgnoreCase))
            {
                if (NativeLibrary.TryLoad("libsearch_browser_adblock.so", out var handle))
                    return handle;
                if (NativeLibrary.TryLoad("search_browser_adblock", out handle))
                    return handle;
            }
            return IntPtr.Zero;
        });
    }
}
