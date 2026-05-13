using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Misc;
using SwiftlyS2.Shared.NetMessages;
using SwiftlyS2.Shared.Plugins;
using CS2ServerGUI.Web;
using CS2ServerGUI.Services;

namespace CS2ServerGUI;

[PluginMetadata(
    Id = "cs2servergui",
    Version = "1.0.0",
    Name = "CS2ServerGUI",
    Author = "Source2ZE (original), SwiftlyS2 port",
    Description = "Server debugging and development GUI tools for CS2 servers. Original: github.com/Source2ZE/CS2ServerGUI",
    MinimumAPIVersion = "1.1.0"
)]
public partial class CS2ServerGUIPlugin : BasePlugin
{
    private WebServerService? _webServer;
    private EntityBrowserService? _entityBrowser;
    private NetMessageLoggerService? _netMessageLogger;
    private ConVarDumperService? _conVarDumper;
    private UnlockService? _unlockService;
    private NativeCore? _native;
    private readonly List<Guid> _netHooks = new();
    public static string? CurrentMapName;

    // Known client→server message IDs that carry raw bytes needing special parse
    private const int CLC_MOVE_MSG_ID = 21;

    public ILogger<CS2ServerGUIPlugin> Logger => Core.LoggerFactory.CreateLogger<CS2ServerGUIPlugin>();
    public PluginConfig Config { get; private set; } = new();

    public CS2ServerGUIPlugin(ISwiftlyCore core) : base(core) { }

    public override void Load(bool hotReload)
    {
        LoadConfig();
        Logger.LogInformation("CS2ServerGUI loading... (hotReload={HotReload})", hotReload);

        if (!Config.WelcomeSeen) { Config.WelcomeSeen = true; SaveConfig(); }

        _netMessageLogger = new NetMessageLoggerService(Core);
        NativeCore.SetDllDirectory(Core.PluginPath);
        var icvarPtr = Core.Memory.GetInterfaceByName("VEngineCvar007") ?? IntPtr.Zero;
        _native = new NativeCore(icvarPtr);
        _entityBrowser = new EntityBrowserService(Core, _native);
        _conVarDumper = new ConVarDumperService(Core, _native);
        _unlockService = new UnlockService(_native);

        // Raw net message hooks — catch ALL messages (like original C++ FilterMessage / SendNetMessage)
        RegisterNetHooks();

        // High-level game events
        Core.Event.OnClientConnected   += e => LogIn("player_connect", $"slot={e.PlayerId}", e.PlayerId);
        Core.Event.OnClientPutInServer += e => LogIn("player_join", $"slot={e.PlayerId}", e.PlayerId);
        Core.Event.OnClientDisconnected += e => LogIn("player_disconnect", $"slot={e.PlayerId}", e.PlayerId);
        Core.Event.OnMapLoad   += e => { CurrentMapName = e.MapName; };
        Core.Event.OnMapUnload += _ => { CurrentMapName = null; };

        _webServer = new WebServerService(Core, _entityBrowser, _netMessageLogger, _conVarDumper, _unlockService, Config);
        _webServer.Start();
        RegisterCommands();

        Logger.LogInformation("CS2ServerGUI loaded. Web UI: http://{BindAddress}:{Port}", Config.BindAddress, Config.Port);
    }

    private void RegisterNetHooks()
    {
        try
        {
            // Incoming: Client → Server (like original Hook_FilterMessage)
            _native.HookClientRaw((playerId, msgId, pMessage) =>
            {
                var name = _native.GetMessageNameById(msgId);
                if (msgId == CLC_MOVE_MSG_ID)
                {
                    var data = _native.FormatMoveDetail(pMessage);
                    LogIn(name, data, playerId);
                }
                else
                {
                    var data = _native.DebugString(pMessage);
                    LogIn(name, data, playerId);
                }
                return HookResult.Continue;
            });

            // Outgoing: Server → Client (like original Hook_SendNetMessage)
            _native.HookServerRaw((pPlayerMask, msgId, pMessage) =>
            {
                var name = _native.GetMessageNameById(msgId);
                var data = _native.DebugString(pMessage);
                LogOut(name, data);
                return HookResult.Continue;
            });

            Logger.LogInformation("Raw net hooks registered (native DLL)");
        }
        catch (Exception ex) { Logger.LogWarning(ex, "Failed to register net hooks"); }
    }

    private void LogIn(string name, string data, int playerId)
        => _netMessageLogger?.LogIncomingMessage(name, data, playerId, GetPlayerName(playerId));
    private void LogOut(string name, string data)
        => _netMessageLogger?.LogOutgoingMessage(name, data, 0);

    private string GetPlayerName(int playerId)
        => Core.PlayerManager.GetPlayer(playerId)?.Name ?? $"#{playerId}";

    public override void Unload()
    {
        _native?.Dispose();
        _webServer?.Stop();
        _netMessageLogger?.Dispose();
        Logger.LogInformation("CS2ServerGUI unloaded.");
    }

    private void RegisterCommands()
    {
        Core.Command.RegisterCommand("cs2gui_reload", ctx => { LoadConfig(); ctx.Reply($"Config reloaded. Port: {Config.Port}"); });
        Core.Command.RegisterCommand("cs2gui_clear_events", ctx => { _netMessageLogger?.Clear(); ctx.Reply("Event log cleared."); });
        Core.Command.RegisterCommand("cs2gui_open", ctx => { ctx.Reply($"CS2ServerGUI web UI: http://{Config.BindAddress}:{Config.Port}"); });
    }

    private void LoadConfig()
    {
        var configPath = Path.Combine(Core.PluginPath, "config.jsonc");
        if (!File.Exists(configPath))
        {
            var templatePath = Path.Combine(Core.PluginPath, "resources", "templates", "config.jsonc");
            if (File.Exists(templatePath)) File.Copy(templatePath, configPath);
        }
        try { if (File.Exists(configPath)) Config = JsonSerializer.Deserialize<PluginConfig>(File.ReadAllText(configPath)) ?? new PluginConfig(); }
        catch (Exception ex) { Logger.LogWarning(ex, "Failed to load config"); Config = new PluginConfig(); }
    }

    private void SaveConfig()
    {
        try { File.WriteAllText(Path.Combine(Core.PluginPath, "config.jsonc"), JsonSerializer.Serialize(Config, new JsonSerializerOptions { WriteIndented = true })); }
        catch (Exception ex) { Logger.LogWarning(ex, "Failed to save config"); }
    }
}

public sealed class PluginConfig
{
    [JsonPropertyName("Port")] public int Port { get; set; } = 27777;
    [JsonPropertyName("BindAddress")] public string BindAddress { get; set; } = "localhost";
    [JsonPropertyName("Token")] public string Token { get; set; } = "";
    [JsonPropertyName("WelcomeSeen")] public bool WelcomeSeen { get; set; }
}
