using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace SearchBrowser.Services;

internal enum NativeFilterDecision
{
    NoMatch = 0,
    Block = 1,
    Exception = 2
}

internal sealed record NativeFilterList(string Text, byte Permissions = 0);

internal sealed record NativeNetworkMatch(
    bool ShouldBlock,
    bool Exception,
    bool Important,
    string? Redirect,
    string? RewrittenUrl,
    string? Csp);

internal sealed record NativeCosmeticResources(
    string[] HideSelectors,
    string[] ProceduralActions,
    string[] Exceptions,
    string InjectedScript,
    bool Generichide,
    string[] GenericSelectors);

internal sealed class NativeAdBlockEngine : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    private readonly NativeHandle _handle;

    private NativeAdBlockEngine(NativeHandle handle)
    {
        _handle = handle;
    }

    public static NativeAdBlockEngine Create(IEnumerable<NativeFilterList> filterLists, string resourcesJson)
    {
        var rawHandle = NativeMethods.Create();
        if (rawHandle == IntPtr.Zero)
            throw new InvalidOperationException("Native ad-block engine creation failed.");

        var handle = new NativeHandle(rawHandle);
        try
        {
            foreach (var list in filterLists)
            {
                var utf8 = Encoding.UTF8.GetBytes(list.Text);
                if (NativeMethods.AddFilterListWithPermissions(handle, utf8, (nuint)utf8.Length, list.Permissions) != 0)
                    throw new InvalidOperationException("Native ad-block filter-list parsing failed.");
            }

            var resourceBytes = Encoding.UTF8.GetBytes(resourcesJson);
            if (NativeMethods.SetResources(handle, resourceBytes, (nuint)resourceBytes.Length) != 0)
                throw new InvalidOperationException("Native ad-block resource loading failed.");

            if (NativeMethods.Finish(handle) != 0)
                throw new InvalidOperationException("Native ad-block engine compilation failed.");

            return new NativeAdBlockEngine(handle);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    public NativeNetworkMatch Check(
        string requestUrl,
        string sourceUrl,
        FilterResourceType resourceType,
        string requestMethod)
    {
        var json = ReadOwnedJson(NativeMethods.CheckJson(
            _handle,
            requestUrl,
            sourceUrl,
            GetRequestType(resourceType),
            string.IsNullOrWhiteSpace(requestMethod) ? "GET" : requestMethod));
        return JsonSerializer.Deserialize<NativeNetworkMatch>(json, JsonOptions)
            ?? new NativeNetworkMatch(false, false, false, null, null, null);
    }

    public NativeCosmeticResources GetCosmetics(string url, IReadOnlyCollection<string>? classes = null, IReadOnlyCollection<string>? ids = null)
    {
        var classesJson = JsonSerializer.Serialize(classes ?? Array.Empty<string>());
        var idsJson = JsonSerializer.Serialize(ids ?? Array.Empty<string>());
        var json = ReadOwnedJson(NativeMethods.CosmeticsJson(_handle, url, classesJson, idsJson));
        return JsonSerializer.Deserialize<NativeCosmeticResources>(json, JsonOptions)
            ?? new NativeCosmeticResources([], [], [], string.Empty, false, []);
    }

    public void Dispose() => _handle.Dispose();

    private static string ReadOwnedJson(IntPtr value)
    {
        if (value == IntPtr.Zero)
            throw new InvalidOperationException("Native ad-block query failed.");

        try
        {
            return Marshal.PtrToStringUTF8(value)
                ?? throw new InvalidOperationException("Native ad-block result was empty.");
        }
        finally
        {
            NativeMethods.FreeString(value);
        }
    }

    private static string GetRequestType(FilterResourceType resourceType) => resourceType switch
    {
        FilterResourceType.Document => "document",
        FilterResourceType.Script => "script",
        FilterResourceType.Image => "image",
        FilterResourceType.Stylesheet => "stylesheet",
        FilterResourceType.XmlHttpRequest => "xmlhttprequest",
        FilterResourceType.Fetch => "fetch",
        FilterResourceType.Subdocument => "subdocument",
        FilterResourceType.Media => "media",
        FilterResourceType.Font => "font",
        FilterResourceType.Ping => "ping",
        FilterResourceType.WebSocket => "websocket",
        _ => "other"
    };

    private sealed class NativeHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public NativeHandle(IntPtr handle) : base(ownsHandle: true)
        {
            SetHandle(handle);
        }

        protected override bool ReleaseHandle()
        {
            NativeMethods.Destroy(handle);
            return true;
        }
    }

    private static class NativeMethods
    {
        private const string LibraryName = "search_browser_adblock";

        [DllImport(LibraryName, EntryPoint = "sb_adblock_create", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
        internal static extern IntPtr Create();

        [DllImport(LibraryName, EntryPoint = "sb_adblock_add_filter_list_with_permissions", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
        internal static extern int AddFilterListWithPermissions(NativeHandle handle, byte[] utf8, nuint length, byte permissions);

        [DllImport(LibraryName, EntryPoint = "sb_adblock_set_resources", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
        internal static extern int SetResources(NativeHandle handle, byte[] utf8, nuint length);

        [DllImport(LibraryName, EntryPoint = "sb_adblock_finish", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
        internal static extern int Finish(NativeHandle handle);

        [DllImport(LibraryName, EntryPoint = "sb_adblock_check_json", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
        internal static extern IntPtr CheckJson(
            NativeHandle handle,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string requestUrl,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string sourceUrl,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string requestType,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string requestMethod);

        [DllImport(LibraryName, EntryPoint = "sb_adblock_cosmetics_json", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
        internal static extern IntPtr CosmeticsJson(
            NativeHandle handle,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string url,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string classesJson,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string idsJson);

        [DllImport(LibraryName, EntryPoint = "sb_adblock_free_string", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
        internal static extern void FreeString(IntPtr value);

        [DllImport(LibraryName, EntryPoint = "sb_adblock_destroy", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
        internal static extern void Destroy(IntPtr handle);
    }
}
