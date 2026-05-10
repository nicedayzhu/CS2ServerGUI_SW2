using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Events;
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
    private NativeCore? _nativeCore;
    private ConVarDumperService? _conVarDumper;
    private UnlockService? _unlockService;
    public static string? CurrentMapName;

    public ILogger<CS2ServerGUIPlugin> Logger => Core.LoggerFactory.CreateLogger<CS2ServerGUIPlugin>();

    public PluginConfig Config { get; private set; } = new();

    public CS2ServerGUIPlugin(ISwiftlyCore core) : base(core)
    {
    }

    public override void Load(bool hotReload)
    {
        LoadConfig();

        Logger.LogInformation("CS2ServerGUI loading... (hotReload={HotReload})", hotReload);

        if (!Config.WelcomeSeen)
        {
            Logger.LogWarning("=======================================================");
            Logger.LogWarning("CS2ServerGUI: This plugin is a DEBUG/DEVELOPMENT tool.");
            Logger.LogWarning("Do NOT use it on production or public-facing servers.");
            Logger.LogWarning("=======================================================");
            Config.WelcomeSeen = true;
            SaveConfig();
        }

        _netMessageLogger = new NetMessageLoggerService(Core);
        _nativeCore = new NativeCore(Core, _netMessageLogger);
        _entityBrowser = new EntityBrowserService(Core, _nativeCore);
        _conVarDumper = new ConVarDumperService(Core, _nativeCore);
        _unlockService = new UnlockService(Core, _nativeCore);

        // Attempt to install native vtable hooks for real net message capture
        var hookInstalled = _nativeCore.Start();
        if (!hookInstalled)
            Logger.LogInformation("Native net hooks not installed (CS2ServerGUICore.dll not present or vtable not found); event logger will show SwiftlyS2 framework events only.");

        _conVarDumper.StartListening();

        Core.Event.OnClientConnected += (@event) =>
            _netMessageLogger!.LogIncomingMessage("player_connect", "playerId=" + @event.PlayerId, @event.PlayerId, "");
        Core.Event.OnClientPutInServer += (@event) =>
            _netMessageLogger!.LogIncomingMessage("player_join", "playerId=" + @event.PlayerId, @event.PlayerId, "");
        Core.Event.OnClientDisconnected += (@event) =>
            _netMessageLogger!.LogIncomingMessage("player_disconnect", "slot=" + @event.PlayerId, @event.PlayerId, "");

        Core.Event.OnMapLoad += (@event) => { CurrentMapName = @event.MapName; };
        Core.Event.OnMapUnload += (_) => { CurrentMapName = null; };

        _webServer = new WebServerService(
            Core,
            _entityBrowser,
            _netMessageLogger,
            _conVarDumper,
            _unlockService,
            _nativeCore,
            Config
        );

        _webServer.Start();

        RegisterCommands();

        Logger.LogInformation("CS2ServerGUI loaded. Web UI: http://{BindAddress}:{Port}",
            Config.BindAddress, Config.Port);
    }

    private void RegisterCommands()
    {
        Core.Command.RegisterCommand("cs2gui_reload", ctx =>
        {
            LoadConfig();
            ctx.Reply($"Config reloaded. Port: {Config.Port}");
        });

        Core.Command.RegisterCommand("cs2gui_clear_events", ctx =>
        {
            _netMessageLogger?.Clear();
            ctx.Reply("Event log cleared.");
        });

        // Equivalent to the original "gui" command — prints the web UI URL
        Core.Command.RegisterCommand("cs2gui_open", ctx =>
        {
            ctx.Reply($"CS2ServerGUI web UI: http://{Config.BindAddress}:{Config.Port}");
        });
    }

    public override void Unload()
    {
        Logger.LogInformation("CS2ServerGUI unloading...");

        _conVarDumper?.StopListening();
        _nativeCore?.Dispose();
        _webServer?.Stop();
        _netMessageLogger?.Dispose();

        Logger.LogInformation("CS2ServerGUI unloaded.");
    }

    private void LoadConfig()
    {
        var configPath = Path.Combine(Core.PluginPath, "config.jsonc");

        if (!File.Exists(configPath))
        {
            var templatePath = Path.Combine(Core.PluginPath, "resources", "templates", "config.jsonc");
            if (File.Exists(templatePath))
                File.Copy(templatePath, configPath);
        }
        try
        {
            if (File.Exists(configPath))
            {
                var json = File.ReadAllText(configPath);
                Config = JsonSerializer.Deserialize<PluginConfig>(json) ?? new PluginConfig();
            }
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Failed to load config, using defaults");
            Config = new PluginConfig();
        }
    }

    private void SaveConfig()
    {
        try
        {
            var configPath = Path.Combine(Core.PluginPath, "config.jsonc");
            var json = JsonSerializer.Serialize(Config, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(configPath, json);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Failed to save config");
        }
    }
}

public sealed class PluginConfig
{
    [JsonPropertyName("Port")]
    public int Port { get; set; } = 27777;

    [JsonPropertyName("BindAddress")]
    public string BindAddress { get; set; } = "localhost";

    [JsonPropertyName("Token")]
    public string Token { get; set; } = "";

    [JsonPropertyName("WelcomeSeen")]
    public bool WelcomeSeen { get; set; }
}
