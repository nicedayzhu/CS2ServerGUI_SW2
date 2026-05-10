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
    private static extern int EnumerateStringTables(IntPtr containerPtr, IntPtr buffer, int bufferSize);

    [DllImport("CS2ServerGUICore", CallingConvention = CallingConvention.Cdecl)]
    private static extern int GetTableStrings(IntPtr containerPtr, int tableIndex, IntPtr buffer, int bufferSize);

    [DllImport("CS2ServerGUICore", CallingConvention = CallingConvention.Cdecl)]
    private static extern int GetEntitySchemaFields(IntPtr entityPtr, IntPtr buffer, int bufferSize);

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
            var vt = _core.Memory.GetVTableAddress("engine2", "CServerSideClient");
            if (vt == null) { _log.LogWarning("CServerSideClient vtable not found"); return false; }
            _cb = OnMessage;
            _installed = InstallNetHooks(vt.Value, vt.Value, _cb) != 0;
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

    public string? GetStringTablesJson()
    {
        try
        {
            var p = _core.Memory.GetInterfaceByName("Source2EngineToServerStringTable001");
            if (p == null) return null;
            var buf = Marshal.AllocHGlobal(JsonBufferSize);
            try { var len = EnumerateStringTables((IntPtr)p.Value, buf, JsonBufferSize - 1); return len > 0 ? Marshal.PtrToStringAnsi(buf, len) : "[]"; }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch { return null; }
    }

    public string? GetTableStringsJson(int tableIndex)
    {
        try
        {
            var p = _core.Memory.GetInterfaceByName("Source2EngineToServerStringTable001");
            if (p == null) return null;
            var buf = Marshal.AllocHGlobal(JsonBufferSize);
            try { var len = GetTableStrings((IntPtr)p.Value, tableIndex, buf, JsonBufferSize - 1); return len > 0 ? Marshal.PtrToStringAnsi(buf, len) : "[]"; }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch { return null; }
    }

    public string? GetEntitySchemaJson(IntPtr entityPtr)
    {
        try
        {
            var buf = Marshal.AllocHGlobal(JsonBufferSize);
            try { var len = GetEntitySchemaFields(entityPtr, buf, JsonBufferSize - 1); return len > 0 ? Marshal.PtrToStringAnsi(buf, len) : "[]"; }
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
