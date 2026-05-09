using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;

namespace CS2ServerGUI.Services;

public sealed unsafe class NativeCore : IDisposable
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void NetMsgCallback(int direction, int msgId, IntPtr namePtr, IntPtr dataPtr, int playerId, IntPtr senderNamePtr);

    [DllImport("CS2ServerGUICore.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int InstallNetHooks(IntPtr filterVTable, IntPtr sendNetVTable, NetMsgCallback callback);

    [DllImport("CS2ServerGUICore.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern void RemoveNetHooks();

    private readonly ISwiftlyCore _core;
    private readonly NetMessageLoggerService _logger;
    private readonly ILogger _log;
    private bool _installed;
    private NetMsgCallback? _callbackDelegate;

    public bool IsInstalled => _installed;

    public NativeCore(ISwiftlyCore core, NetMessageLoggerService logger)
    {
        _core = core;
        _logger = logger;
        _log = core.LoggerFactory.CreateLogger("CS2ServerGUI.NativeCore");
    }

    public bool Start()
    {
        try
        {
            var vtable = _core.Memory.GetVTableAddress("engine2", "CServerSideClient");
            if (vtable == null)
            {
                _log.LogWarning("CServerSideClient vtable not found");
                return false;
            }

            _callbackDelegate = OnMessage;
            var result = InstallNetHooks((IntPtr)vtable.Value, (IntPtr)vtable.Value, _callbackDelegate);
            _installed = result != 0;
            _log.LogInformation("Native hooks installed={Installed}", _installed);
            return _installed;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Native hooks failed");
            return false;
        }
    }

    public void Stop()
    {
        try { if (_installed) RemoveNetHooks(); } catch { }
        _installed = false;
    }

    private void OnMessage(int direction, int msgId, IntPtr namePtr, IntPtr dataPtr, int playerId, IntPtr senderNamePtr)
    {
        try
        {
            var data = dataPtr != IntPtr.Zero ? Marshal.PtrToStringAnsi(dataPtr) ?? "" : "";
            var dir = direction == 0 ? "incoming" : "outgoing";
            var sender = senderNamePtr != IntPtr.Zero ? Marshal.PtrToStringAnsi(senderNamePtr) ?? "" : "";

            if (dir == "incoming")
                _logger.LogIncomingMessage($"netmsg_{msgId}", data, playerId, sender);
            else
                _logger.LogOutgoingMessage($"netmsg_{msgId}", data, playerId);
        }
        catch { }
    }

    public void Dispose() => Stop();
}
