using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;

namespace CS2ServerGUI.Services;

public sealed unsafe class NativeCore : IDisposable
{
    private const int JsonBufferSize = 1024 * 1024;
    private static string? _pluginPath;

    static NativeCore()
    {
        NativeLibrary.SetDllImportResolver(Assembly.GetExecutingAssembly(), (name, asm, path) =>
        {
            if (name == "CS2ServerGUICore" && _pluginPath != null)
            {
                var full = Path.Combine(_pluginPath, "CS2ServerGUICore.dll");
                if (File.Exists(full))
                    return NativeLibrary.Load(full);
            }
            return IntPtr.Zero;
        });
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void NetMsgCallback(int direction, int msgId, IntPtr namePtr, IntPtr dataPtr, int playerId, IntPtr senderNamePtr);

    [DllImport("CS2ServerGUICore", CallingConvention = CallingConvention.Cdecl)]
    private static extern int InstallNetHooks(IntPtr filterVTable, IntPtr sendNetVTable, NetMsgCallback callback);

    [DllImport("CS2ServerGUICore", CallingConvention = CallingConvention.Cdecl)]
    private static extern void RemoveNetHooks();

    [DllImport("CS2ServerGUICore", CallingConvention = CallingConvention.Cdecl)]
    private static extern int EnumerateAllConVars(IntPtr icvarPtr, IntPtr buffer, int bufferSize);

    [DllImport("CS2ServerGUICore", CallingConvention = CallingConvention.Cdecl)]
    private static extern int EnumerateAllCommands(IntPtr icvarPtr, IntPtr buffer, int bufferSize);

    [DllImport("CS2ServerGUICore", CallingConvention = CallingConvention.Cdecl)]
    private static extern int UnlockAllCommands(IntPtr icvarPtr);

    [DllImport("CS2ServerGUICore", CallingConvention = CallingConvention.Cdecl)]
    private static extern int UnlockAllConVars(IntPtr icvarPtr);

    [DllImport("CS2ServerGUICore", CallingConvention = CallingConvention.Cdecl)]
    private static extern int GetEntitySchemaFields(IntPtr entityPtr, [MarshalAs(UnmanagedType.LPStr)] string? className, IntPtr schemaSystemPtr, IntPtr buffer, int bufferSize);

    private readonly ISwiftlyCore _core;
    private readonly NetMessageLoggerService _logger;
    private readonly ILogger _log;
    private bool _installed;
    private NetMsgCallback? _cb;

    public NativeCore(ISwiftlyCore core, NetMessageLoggerService logger)
    {
        _core = core; _logger = logger;
        _log = core.LoggerFactory.CreateLogger("CS2ServerGUI.NativeCore");
        _pluginPath = core.PluginPath;
        _log.LogInformation("Native DLL search path: {Path}", _pluginPath);
    }

    public bool Start()
    {
        try
        {
            // Get the main CServerSideClient vtable (offset 0) — used for SendNetMessage hook
            var serverSideClientVTable = _core.Memory.GetVTableAddress("engine2", "CServerSideClient");
            if (serverSideClientVTable == null) { _log.LogWarning("CServerSideClient vtable not found"); return false; }

            // The INetworkMessageProcessingPreFilterCustom vtable is the sub-vtable embedded in CServerSideClient
            // at RTTI offset 8 (second base class). In the original C++:
            //   engineModule.FindVirtualTable("CServerSideClient", 8)
            // In SwiftlyS2, GetVTableAddress("engine2", "CServerSideClient::INetworkMessageProcessingPreFilterCustom")
            // calls s2binlib_find_vtable_nested_2 which performs the same RTTI scan and returns the exact vtable.
            var filterVTable = _core.Memory.GetVTableAddress("engine2", "CServerSideClient::INetworkMessageProcessingPreFilterCustom");
            if (filterVTable == null)
            {
                _log.LogError("CServerSideClient::INetworkMessageProcessingPreFilterCustom vtable not found. Net hooks cannot be installed.");
                return false;
            }

            _cb = OnMessage;
            _installed = InstallNetHooks(filterVTable.Value, serverSideClientVTable.Value, _cb) != 0;
            _log.LogInformation("Net hooks installed={I}", _installed);
            return _installed;
        }
        catch (Exception ex) { _log.LogWarning(ex, "Hook install failed"); return false; }
    }

    public void Stop() { try { if (_installed) RemoveNetHooks(); } catch { } _installed = false; }
    public void Dispose() => Stop();

    public string? GetAllConVarsJson()
    {
        try
        {
            var p = _core.Memory.GetInterfaceByName("VEngineCvar007");
            if (p == null) return null;
            var buf = Marshal.AllocHGlobal(JsonBufferSize);
            try { var len = EnumerateAllConVars((IntPtr)p.Value, buf, JsonBufferSize - 1); return len > 0 ? Marshal.PtrToStringAnsi(buf, len) : "[]"; }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch { return null; }
    }

    public string? GetAllCommandsJson()
    {
        try
        {
            var p = _core.Memory.GetInterfaceByName("VEngineCvar007");
            if (p == null) return null;
            var buf = Marshal.AllocHGlobal(JsonBufferSize);
            try { var len = EnumerateAllCommands((IntPtr)p.Value, buf, JsonBufferSize - 1); return len > 0 ? Marshal.PtrToStringAnsi(buf, len) : "[]"; }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch { return null; }
    }

    public int? UnlockCommands()
    {
        try
        {
            var p = _core.Memory.GetInterfaceByName("VEngineCvar007");
            return p == null ? null : UnlockAllCommands((IntPtr)p.Value);
        }
        catch { return null; }
    }

    public int? UnlockConVars()
    {
        try
        {
            var p = _core.Memory.GetInterfaceByName("VEngineCvar007");
            return p == null ? null : UnlockAllConVars((IntPtr)p.Value);
        }
        catch { return null; }
    }

    public string? GetEntitySchemaJson(IntPtr entityPtr, string? className = null)
    {
        try
        {
            var schemaPtr = (IntPtr)(_core.Memory.GetInterfaceByName("SchemaSystem_001") ?? 0);
            var buf = Marshal.AllocHGlobal(JsonBufferSize);
            try { var len = GetEntitySchemaFields(entityPtr, className, schemaPtr, buf, JsonBufferSize - 1); return len > 0 ? Marshal.PtrToStringAnsi(buf, len) : "[]"; }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch { return null; }
    }

    private void OnMessage(int direction, int msgId, IntPtr namePtr, IntPtr dataPtr, int playerId, IntPtr senderNamePtr)
    {
        try
        {
            var name = namePtr != IntPtr.Zero ? (Marshal.PtrToStringAnsi(namePtr) ?? $"netmsg_{msgId}") : $"netmsg_{msgId}";
            var data = dataPtr != IntPtr.Zero ? Marshal.PtrToStringAnsi(dataPtr) ?? "" : "";
            var sender = senderNamePtr != IntPtr.Zero ? Marshal.PtrToStringAnsi(senderNamePtr) ?? "" : "";
            if (direction == 0)
                _logger.LogIncomingMessage(name, data, playerId, sender);
            else
                _logger.LogOutgoingMessage(name, data, playerId);
        }
        catch { }
    }
}
