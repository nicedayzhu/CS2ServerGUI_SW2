using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Misc;
using SwiftlyS2.Shared.Memory;

namespace CS2ServerGUI.Services;

public sealed class NetMessageHookService : IDisposable
{
    private readonly ISwiftlyCore _core;
    private readonly NetMessageLoggerService _logger;
    private readonly ILogger _log;

    private static readonly Dictionary<int, string> MsgIdToName = new();
    private static readonly HashSet<string> SkipMessages = new(StringComparer.OrdinalIgnoreCase)
    {
        "clc_Move", "CCLCMsg_ClientSounds", "CNETMsg_Tick", "CNETMsg_StringCmd",
    };

    private Guid? _clientHookId;
    private Guid? _serverHookId;
    private IUnmanagedFunction<SendNetMessageDelegate>? _sendNetFunc;
    private IUnmanagedFunction<FilterMessageDelegate>? _filterMsgFunc;

    [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
    private delegate bool SendNetMessageDelegate(nint pThis, nint pMessage, byte bufType);

    [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
    private delegate bool FilterMessageDelegate(nint pThis, nint pMessage, nint pPreFilter);

    public NetMessageHookService(ISwiftlyCore core, NetMessageLoggerService logger)
    {
        _core = core;
        _logger = logger;
        _log = core.LoggerFactory.CreateLogger("CS2ServerGUI.NetMessageHook");
    }

    static NetMessageHookService()
    {
        BuildMessageIdMap();
    }

    private static void BuildMessageIdMap()
    {
        try
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                foreach (var type in asm.GetTypes())
                {
                    foreach (var iface in type.GetInterfaces())
                    {
                        if (!iface.IsGenericType) continue;
                        if (iface.GetGenericTypeDefinition().Name != "INetMessage`1") continue;
                        try
                        {
                            var idProp = iface.GetProperty("MessageId", BindingFlags.Static | BindingFlags.Public | BindingFlags.FlattenHierarchy);
                            var nameProp = iface.GetProperty("MessageName", BindingFlags.Static | BindingFlags.Public | BindingFlags.FlattenHierarchy);
                            if (idProp == null || nameProp == null) continue;
                            var id = (int?)idProp.GetValue(null);
                            var name = (string?)nameProp.GetValue(null);
                            if (id.HasValue && !string.IsNullOrEmpty(name) && !MsgIdToName.ContainsKey(id.Value))
                                MsgIdToName[id.Value] = name;
                        }
                        catch { }
                    }
                }
            }
        }
        catch { }
        _log2($"Built msgId map: {MsgIdToName.Count} entries");
    }

    private static void _log2(string msg) { }

    public void Start()
    {
        try
        {
            // Try to hook CServerSideClient::SendNetMessage (outgoing)
            var vtSend = _core.Memory.GetVTableAddress("engine2", "CServerSideClient");
            if (vtSend.HasValue && _core.GameData.TryGetOffset("CServerSideClient::SendNetMessage", out nint sendIdx))
            {
                var entryPtr = Marshal.ReadIntPtr((IntPtr)(vtSend.Value + (int)sendIdx * 8));
                _sendNetFunc = _core.Memory.GetUnmanagedFunctionByAddress<SendNetMessageDelegate>(entryPtr);
                _serverHookId = _sendNetFunc.AddHook(next =>
                {
                    return new SendNetMessageDelegate((pThis, pMessage, bufType) =>
                    {
                        LogOutgoing(pMessage);
                        return next()(pThis, pMessage, bufType);
                    });
                });
                _log.LogInformation("SendNetMessage vtable hooked (idx={Idx})", sendIdx);
            }

            // Try to hook FilterMessage (incoming)
            if (_core.GameData.TryGetSignature("INetworkMessageProcessingPreFilter::FilterMessage", out var filterAddr))
            {
                _filterMsgFunc = _core.Memory.GetUnmanagedFunctionByAddress<FilterMessageDelegate>(filterAddr);
                _clientHookId = _filterMsgFunc.AddHook(next =>
                {
                    return new FilterMessageDelegate((pThis, pMessage, pPreFilter) =>
                    {
                        LogIncoming(pMessage, pPreFilter);
                        return next()(pThis, pMessage, pPreFilter);
                    });
                });
                _log.LogInformation("FilterMessage hooked (addr=0x{Addr:X})", (long)filterAddr);
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Net message hooks not available");
        }
    }

    private unsafe void LogOutgoing(nint pMessage)
    {
        try
        {
            var msgId = *(int*)(pMessage + 16); // m_MessageId offset in CNetMessage
            var name = GetMessageName(msgId);
            if (SkipMessages.Contains(name)) return;
            _logger.LogOutgoingMessage(name, $"[msgId={msgId}]", 0);
        }
        catch { }
    }

    private unsafe void LogIncoming(nint pMessage, nint pPreFilter)
    {
        try
        {
            var msgId = *(int*)(pMessage + 16);
            var name = GetMessageName(msgId);
            if (SkipMessages.Contains(name)) return;

            var senderName = "unknown";
            try
            {
                // Try to read client name from pre-filter interface
                var namePtr = Marshal.ReadIntPtr(pPreFilter + 64); // m_Name offset
                if (namePtr != IntPtr.Zero)
                {
                    var str = Marshal.PtrToStringAnsi(namePtr, 64);
                    if (!string.IsNullOrEmpty(str))
                    {
                        var nullIdx = str.IndexOf('\0');
                        if (nullIdx > 0) str = str[..nullIdx];
                        senderName = str;
                    }
                }
            }
            catch { }

            _logger.LogIncomingMessage(name, $"[msgId={msgId}]", 0, senderName);
        }
        catch { }
    }

    private static string GetMessageName(int msgId)
    {
        return MsgIdToName.TryGetValue(msgId, out var name) ? name : $"netmsg_{msgId}";
    }

    public void Stop()
    {
        try
        {
            if (_clientHookId.HasValue) _filterMsgFunc?.RemoveHook(_clientHookId.Value);
            if (_serverHookId.HasValue) _sendNetFunc?.RemoveHook(_serverHookId.Value);
        }
        catch { }
    }

    public void Dispose() => Stop();
}
