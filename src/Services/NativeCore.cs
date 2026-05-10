using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.NetMessages;

namespace CS2ServerGUI.Services;

public sealed unsafe class NativeCore : IDisposable
{
    private static readonly Dictionary<int, string> MsgIdToName = new();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void NetMsgCallback(int direction, int msgId, IntPtr namePtr, IntPtr dataPtr, int playerId, IntPtr senderNamePtr);

    [DllImport("CS2ServerGUICore.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int InstallNetHooks(IntPtr filterVTable, IntPtr sendNetVTable, NetMsgCallback callback);

    [DllImport("CS2ServerGUICore.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern void RemoveNetHooks();

    [DllImport("CS2ServerGUICore.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int EnumerateConVars(IntPtr icvarPtr, IntPtr buffer, int bufferSize);

    [DllImport("CS2ServerGUICore.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int EnumerateCommands(IntPtr icvarPtr, IntPtr buffer, int bufferSize);

    [DllImport("CS2ServerGUICore.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int UnlockAll(IntPtr icvarPtr);

    [DllImport("CS2ServerGUICore.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int EnumerateStringTables(IntPtr containerPtr, IntPtr buffer, int bufferSize);

    private readonly ISwiftlyCore _core;
    private readonly NetMessageLoggerService _logger;
    private readonly ILogger _log;
    private bool _installed;
    private NetMsgCallback? _callbackDelegate;

    public bool IsInstalled => _installed;

    static NativeCore() { BuildMessageMap(); }

    private static void BuildMessageMap()
    {
        try
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                foreach (var type in asm.GetTypes())
                {
                    foreach (var iface in type.GetInterfaces())
                    {
                        if (!iface.IsGenericType || iface.GetGenericTypeDefinition() != typeof(INetMessage<>)) continue;
                        try
                        {
                            var idProp = iface.GetProperty("MessageId", BindingFlags.Static | BindingFlags.Public | BindingFlags.FlattenHierarchy);
                            var nameProp = iface.GetProperty("MessageName", BindingFlags.Static | BindingFlags.Public | BindingFlags.FlattenHierarchy);
                            var id = (int?)idProp?.GetValue(null);
                            var name = (string?)nameProp?.GetValue(null);
                            if (id.HasValue && !string.IsNullOrEmpty(name) && !MsgIdToName.ContainsKey(id.Value))
                                MsgIdToName[id.Value] = name;
                        }
                        catch { }
                    }
                }
            }
        }
        catch { }
    }

    public NativeCore(ISwiftlyCore core, NetMessageLoggerService logger)
    {
        _core = core; _logger = logger;
        _log = core.LoggerFactory.CreateLogger("CS2ServerGUI.NativeCore");
    }

    public bool Start()
    {
        try
        {
            var vtable = _core.Memory.GetVTableAddress("engine2", "CServerSideClient");
            if (vtable == null) { _log.LogWarning("CServerSideClient vtable not found"); return false; }
            _callbackDelegate = OnMessage;
            var result = InstallNetHooks((IntPtr)vtable.Value, (IntPtr)vtable.Value, _callbackDelegate);
            _installed = result != 0;
            _log.LogInformation("Native hooks installed={Installed} (msg map: {Count})", _installed, MsgIdToName.Count);
            return _installed;
        }
        catch (Exception ex) { _log.LogWarning(ex, "Native hooks failed"); return false; }
    }

    public void Stop() { try { if (_installed) RemoveNetHooks(); } catch { } _installed = false; }
    public void Dispose() => Stop();

    private void OnMessage(int direction, int msgId, IntPtr namePtr, IntPtr dataPtr, int playerId, IntPtr senderNamePtr)
    {
        try
        {
            var name = namePtr != IntPtr.Zero ? Marshal.PtrToStringAnsi(namePtr) ?? "" : MsgIdToName.TryGetValue(msgId, out var nm) ? nm : $"netmsg_{msgId}";
            var data = dataPtr != IntPtr.Zero ? Marshal.PtrToStringAnsi(dataPtr) ?? $"[msgId={msgId}]" : $"[msgId={msgId}]";
            var sender = senderNamePtr != IntPtr.Zero ? Marshal.PtrToStringAnsi(senderNamePtr) ?? "" : "";
            if (direction == 0)
                _logger.LogIncomingMessage(name, data, playerId, sender);
            else
                _logger.LogOutgoingMessage(name, data, playerId);
        }
        catch { }
    }

    public string? GetConVarsJson()
    {
        try
        {
            var p = _core.Memory.GetInterfaceByName("VEngineCvar007");
            if (p == null) return null;
            var buf = Marshal.AllocHGlobal(65536);
            try { var len = EnumerateConVars((IntPtr)p.Value, buf, 65535); return len > 0 ? Marshal.PtrToStringAnsi(buf, len) : "[]"; }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch { return null; }
    }

    public string? GetCommandsJson()
    {
        try
        {
            var p = _core.Memory.GetInterfaceByName("VEngineCvar007");
            if (p == null) return null;
            var buf = Marshal.AllocHGlobal(65536);
            try { var len = EnumerateCommands((IntPtr)p.Value, buf, 65535); return len > 0 ? Marshal.PtrToStringAnsi(buf, len) : "[]"; }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch { return null; }
    }

    public int UnlockAllConVars()
    {
        try
        {
            var p = _core.Memory.GetInterfaceByName("VEngineCvar007");
            if (p == null) return 0;
            return UnlockAll((IntPtr)p.Value);
        }
        catch { return 0; }
    }

    public string? GetStringTablesJson()
    {
        try
        {
            var p = _core.Memory.GetInterfaceByName("Source2EngineToServerStringTable001");
            if (p == null) return null;
            var buf = Marshal.AllocHGlobal(65536);
            try { var len = EnumerateStringTables((IntPtr)p.Value, buf, 65535); return len > 0 ? Marshal.PtrToStringAnsi(buf, len) : "[]"; }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch { return null; }
    }
}
