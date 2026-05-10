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

    [DllImport("CS2ServerGUICore", CallingConvention = CallingConvention.Cdecl)]
    private static extern int InstallNetHooks(IntPtr filterVTable, IntPtr sendNetVTable, NetMsgCallback callback);

    [DllImport("CS2ServerGUICore", CallingConvention = CallingConvention.Cdecl)]
    private static extern void RemoveNetHooks();

    private readonly ISwiftlyCore _core;
    private readonly NetMessageLoggerService _logger;
    private readonly ILogger _log;
    private bool _installed;
    private NetMsgCallback? _cb;

    static NativeCore() { BuildMessageMap(); }

    private static void BuildMessageMap()
    {
        try
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                foreach (var t in asm.GetTypes())
                    foreach (var iface in t.GetInterfaces())
                    {
                        if (!iface.IsGenericType || iface.GetGenericTypeDefinition() != typeof(INetMessage<>)) continue;
                        try
                        {
                            var id = (int?)iface.GetProperty("MessageId", BindingFlags.Static | BindingFlags.Public)?.GetValue(null);
                            var name = (string?)iface.GetProperty("MessageName", BindingFlags.Static | BindingFlags.Public)?.GetValue(null);
                            if (id.HasValue && !string.IsNullOrEmpty(name) && !MsgIdToName.ContainsKey(id.Value))
                                MsgIdToName[id.Value] = name;
                        }
                        catch { }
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
            var vt = _core.Memory.GetVTableAddress("engine2", "CServerSideClient");
            if (vt == null) { _log.LogWarning("CServerSideClient vtable not found"); return false; }
            _cb = OnMessage;
            _installed = InstallNetHooks(vt.Value, vt.Value, _cb) != 0;
            _log.LogInformation("Net hooks installed={I} (msg map: {N})", _installed, MsgIdToName.Count);
            return _installed;
        }
        catch (Exception ex) { _log.LogWarning(ex, "Hook install failed"); return false; }
    }

    public void Stop() { try { if (_installed) RemoveNetHooks(); } catch { } _installed = false; }
    public void Dispose() => Stop();

    private void OnMessage(int direction, int msgId, IntPtr namePtr, IntPtr dataPtr, int playerId, IntPtr senderNamePtr)
    {
        try
        {
            var msgName = MsgIdToName.TryGetValue(msgId, out var n) ? n : $"netmsg_{msgId}";
            var sender = senderNamePtr != IntPtr.Zero ? Marshal.PtrToStringAnsi(senderNamePtr) ?? "" : "";
            var data = $"[msgId={msgId}]";
            if (direction == 0)
                _logger.LogIncomingMessage(msgName, data, playerId, sender);
            else
                _logger.LogOutgoingMessage(msgName, data, playerId);
        }
        catch { }
    }
}
