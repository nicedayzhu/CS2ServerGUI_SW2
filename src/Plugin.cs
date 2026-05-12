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
        _entityBrowser = new EntityBrowserService(Core);
        _conVarDumper = new ConVarDumperService(Core);
        _unlockService = new UnlockService(Core);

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
            _netHooks.Add(Core.NetMessage.HookClientMessageRaw((playerId, msgId, pMessage) =>
            {
                var name = Core.NetMessage.GetMessageNameById(msgId);
                // clc_Move carries CSGOUserCmdPB in raw bytes — use special parser
                if (msgId == CLC_MOVE_MSG_ID)
                {
                    var data = Core.Memory.FormatMoveDetail(pMessage);
                    LogIn(name, data, playerId);
                }
                else
                {
                    var data = Core.Memory.DebugProtobuf(pMessage);
                    LogIn(name, data, playerId);
                }
                return HookResult.Continue;
            }));

            // Outgoing: Server → Client (like original Hook_SendNetMessage)
            _netHooks.Add(Core.NetMessage.HookServerMessageRaw((pPlayerMask, msgId, pMessage) =>
            {
                var name = Core.NetMessage.GetMessageNameById(msgId);
                var data = Core.Memory.DebugProtobuf(pMessage);
                LogOut(name, data);
                return HookResult.Continue;
            }));

            Logger.LogInformation("Raw net hooks registered: {Count}", _netHooks.Count);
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
        foreach (var id in _netHooks) Core.NetMessage.Unhook(id);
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
