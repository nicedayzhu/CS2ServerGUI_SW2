using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;

namespace CS2ServerGUI.Services;

/// <summary>
/// Provides native vtable hooks for global network message interception.
/// ConVar/Schema enumeration now uses SwiftlyS2 native APIs.
/// </summary>
public sealed unsafe class NativeCore : IDisposable
{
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
    }

    public bool Start()
    {
        try
        {
            var serverSideClientVTable = _core.Memory.GetVTableAddress("engine2", "CServerSideClient");
            if (serverSideClientVTable == null) { _log.LogWarning("CServerSideClient vtable not found"); return false; }

            var filterVTable = _core.Memory.GetVTableAddress("engine2", "CServerSideClient::INetworkMessageProcessingPreFilterCustom");
            if (filterVTable == null) { _log.LogWarning("INetworkMessageProcessingPreFilterCustom vtable not found"); return false; }

            _cb = OnMessage;
            _installed = InstallNetHooks(filterVTable.Value, serverSideClientVTable.Value, _cb) != 0;
            _log.LogInformation("Net hooks installed={I}", _installed);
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
            var name = namePtr != IntPtr.Zero ? (Marshal.PtrToStringAnsi(namePtr) ?? $"netmsg_{msgId}") : $"netmsg_{msgId}";
            var data = dataPtr != IntPtr.Zero ? Marshal.PtrToStringAnsi(dataPtr) ?? "" : "";
            var sender = senderNamePtr != IntPtr.Zero ? Marshal.PtrToStringAnsi(senderNamePtr) ?? "" : "";
            if (direction == 0) _logger.LogIncomingMessage(name, data, playerId, sender);
            else _logger.LogOutgoingMessage(name, data, playerId);
        }
        catch { }
    }
}
