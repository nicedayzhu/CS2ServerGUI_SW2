using System.Runtime.InteropServices;
using System.Reflection;
using SwiftlyS2.Shared.Misc;

namespace CS2ServerGUI.Services;

public sealed class NativeCore : IDisposable
{
    private static string? _dllPath;

    /// <summary>Call once before any NativeCore instantiation to set the native DLL path.</summary>
    public static void SetDllDirectory(string pluginDir)
    {
        if (_dllPath != null) return;
        _dllPath = Path.Combine(pluginDir, "CS2ServerGUISW2.dll");
        if (!File.Exists(_dllPath))
            throw new FileNotFoundException($"Native DLL not found: {_dllPath}");

        NativeLibrary.SetDllImportResolver(typeof(NativeCore).Assembly, (name, asm, path) =>
        {
            if (name == "CS2ServerGUISW2") return NativeLibrary.Load(_dllPath);
            return IntPtr.Zero;
        });
    }
    // ── Native callbacks (must match C++ side) ──────────────────────────
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ClientCallbackDelegate(int playerId, int msgId, nint pMessage);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ServerCallbackDelegate(int playerId, int msgId, nint pMessage);

    // ── Exported native functions ───────────────────────────────────────
    [DllImport("CS2ServerGUISW2", CallingConvention = CallingConvention.Cdecl)]
    private static extern bool CS2ServerGUISW2_Startup();

    [DllImport("CS2ServerGUISW2", CallingConvention = CallingConvention.Cdecl)]
    private static extern void CS2ServerGUISW2_Shutdown();

    [DllImport("CS2ServerGUISW2", CallingConvention = CallingConvention.Cdecl)]
    private static extern int CS2ServerGUISW2_GetCNetMessageSize();

    [DllImport("CS2ServerGUISW2", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr CS2ServerGUISW2_GetMessageNameById(out int outSize, int msgId);

    [DllImport("CS2ServerGUISW2", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr CS2ServerGUISW2_DebugString(out int outSize, nint pCNetMsg);

    [DllImport("CS2ServerGUISW2", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr CS2ServerGUISW2_FormatMoveDetail(out int outSize, nint pCNetMsg);

    [DllImport("CS2ServerGUISW2", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr CS2ServerGUISW2_EnumerateConVars(out int outSize, nint icvarPtr);

    [DllImport("CS2ServerGUISW2", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr CS2ServerGUISW2_EnumerateCommands(out int outSize, nint icvarPtr);

    [DllImport("CS2ServerGUISW2", CallingConvention = CallingConvention.Cdecl)]
    private static extern int CS2ServerGUISW2_UnlockAllConVars(nint icvarPtr);

    [DllImport("CS2ServerGUISW2", CallingConvention = CallingConvention.Cdecl)]
    private static extern int CS2ServerGUISW2_UnlockAllCommands(nint icvarPtr);

    [DllImport("CS2ServerGUISW2", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr CS2ServerGUISW2_GetEntityFields(out int outSize, nint entityPtr, string className);

    [DllImport("CS2ServerGUISW2", CallingConvention = CallingConvention.Cdecl)]
    private static extern ulong CS2ServerGUISW2_RegisterClientCallback(nint fn);

    [DllImport("CS2ServerGUISW2", CallingConvention = CallingConvention.Cdecl)]
    private static extern ulong CS2ServerGUISW2_RegisterServerCallback(nint fn);

    [DllImport("CS2ServerGUISW2", CallingConvention = CallingConvention.Cdecl)]
    private static extern ulong CS2ServerGUISW2_RegisterServerInternalCallback(nint fn);

    [DllImport("CS2ServerGUISW2", CallingConvention = CallingConvention.Cdecl)]
    private static extern void CS2ServerGUISW2_UnregisterCallback(ulong id);

    // ── String helper ──────────────────────────────────────────────────
    private static string ReadNativeString(Func<IntPtr> fetch)
    {
        var ptr = fetch();
        if (ptr == IntPtr.Zero) return "";
        var str = Marshal.PtrToStringAnsi(ptr) ?? "";
        Marshal.FreeCoTaskMem(ptr);
        return str;
    }

    // ── Active hooks ────────────────────────────────────────────────────
    private readonly List<HookEntry> _hooks = new();
    private static bool _started = false;
    private static readonly Type? NativeNetMessagesType = Type.GetType("SwiftlyS2.Core.Natives.NativeNetMessages, SwiftlyS2.CS2", false);
    private static readonly MethodInfo? AddClientHookMethod = NativeNetMessagesType?.GetMethod("AddNetMessageClientHook", BindingFlags.Public | BindingFlags.Static);
    private static readonly MethodInfo? AddServerInternalHookMethod = NativeNetMessagesType?.GetMethod("AddNetMessageServerHookInternal", BindingFlags.Public | BindingFlags.Static);
    private static readonly MethodInfo? RemoveClientHookMethod = NativeNetMessagesType?.GetMethod("RemoveNetMessageClientHook", BindingFlags.Public | BindingFlags.Static);
    private static readonly MethodInfo? RemoveServerInternalHookMethod = NativeNetMessagesType?.GetMethod("RemoveNetMessageServerHookInternal", BindingFlags.Public | BindingFlags.Static);

    public int CNetMessageSize => CS2ServerGUISW2_GetCNetMessageSize();

    private nint _icvarPtr;

    public NativeCore(nint icvarPtr)
    {
        _icvarPtr = icvarPtr;
        if (!_started)
        {
            CS2ServerGUISW2_Startup();
            _started = true;
        }
    }

    // ── Public API ──────────────────────────────────────────────────────

    public string GetMessageNameById(int msgId)
        => ReadNativeString(() => CS2ServerGUISW2_GetMessageNameById(out _, msgId));

    public string DebugString(nint cNetMsgPtr)
        => ReadNativeString(() => CS2ServerGUISW2_DebugString(out _, cNetMsgPtr));

    public string FormatMoveDetail(nint cNetMsgPtr)
        => ReadNativeString(() => CS2ServerGUISW2_FormatMoveDetail(out _, cNetMsgPtr));

    public string EnumerateConVars()
    {
        if (_icvarPtr == IntPtr.Zero) return "[]";
        try { return ReadNativeString(() => CS2ServerGUISW2_EnumerateConVars(out _, _icvarPtr)); }
        catch { return "[]"; }
    }

    public string EnumerateCommands()
    {
        if (_icvarPtr == IntPtr.Zero) return "[]";
        try { return ReadNativeString(() => CS2ServerGUISW2_EnumerateCommands(out _, _icvarPtr)); }
        catch { return "[]"; }
    }

    public int UnlockAllConVars()
    {
        if (_icvarPtr == IntPtr.Zero) return 0;
        try { return CS2ServerGUISW2_UnlockAllConVars(_icvarPtr); }
        catch { return 0; }
    }

    public int UnlockAllCommands()
    {
        if (_icvarPtr == IntPtr.Zero) return 0;
        try { return CS2ServerGUISW2_UnlockAllCommands(_icvarPtr); }
        catch { return 0; }
    }

    public string GetEntityFields(nint entityPtr, string className)
        => ReadNativeString(() => CS2ServerGUISW2_GetEntityFields(out _, entityPtr, className));

    // ── Hook registration ──────────────────────────────────────────────

    public Guid HookClientRaw(Func<int, int, nint, HookResult> handler)
    {
        var entry = new HookEntry();
        entry.ClientDelegate = (pid, msgId, pMsg) => (int)handler(pid, msgId, pMsg);
        entry.ClientPtr = Marshal.GetFunctionPointerForDelegate(entry.ClientDelegate);
        entry.NativeId = RegisterSwiftlyHook(AddClientHookMethod, entry.ClientPtr, () => CS2ServerGUISW2_RegisterClientCallback(entry.ClientPtr));
        entry.IsClient = true;
        _hooks.Add(entry);
        return entry.Guid;
    }

    public Guid HookServerRaw(Func<int, int, nint, HookResult> handler)
    {
        var entry = new HookEntry();
        entry.ServerDelegate = (playerId, msgId, pMsg) => (int)handler(playerId, msgId, pMsg);
        entry.ServerPtr = Marshal.GetFunctionPointerForDelegate(entry.ServerDelegate);
        entry.NativeId = RegisterSwiftlyHook(AddServerInternalHookMethod, entry.ServerPtr, () => CS2ServerGUISW2_RegisterServerInternalCallback(entry.ServerPtr));
        entry.IsClient = false;
        _hooks.Add(entry);
        return entry.Guid;
    }

    public void Unhook(Guid guid)
    {
        var e = _hooks.Find(h => h.Guid == guid);
        if (e == null) return;
        UnregisterHook(e);
        _hooks.Remove(e);
    }

    public void Dispose()
    {
        foreach (var h in _hooks.ToList())
            UnregisterHook(h);
        _hooks.Clear();
    }

    private static ulong RegisterSwiftlyHook(MethodInfo? swiftlyMethod, nint callbackPtr, Func<ulong> fallback)
    {
        try
        {
            if (swiftlyMethod?.Invoke(null, [callbackPtr]) is ulong id)
                return id;
        }
        catch
        {
        }

        return fallback();
    }

    private static void UnregisterHook(HookEntry entry)
    {
        try
        {
            var removeMethod = entry.IsClient ? RemoveClientHookMethod : RemoveServerInternalHookMethod;
            if (removeMethod != null)
            {
                removeMethod.Invoke(null, [entry.NativeId]);
                return;
            }
        }
        catch
        {
        }

        CS2ServerGUISW2_UnregisterCallback(entry.NativeId);
    }

    private sealed class HookEntry
    {
        public Guid Guid = Guid.NewGuid();
        public ClientCallbackDelegate? ClientDelegate;
        public ServerCallbackDelegate? ServerDelegate;
        public nint ClientPtr;
        public nint ServerPtr;
        public ulong NativeId;
        public bool IsClient;
    }
}
