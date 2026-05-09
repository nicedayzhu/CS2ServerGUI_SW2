# CS2ServerGUI — SwiftlyS2 C# Plugin

CS2 server debugging and development GUI tools, migrated from the original [Metamod:Source C++ plugin](https://github.com/Source2ZE/CS2ServerGUI) to a **SwiftlyS2 C# plugin**.

## Features

| Panel | Description |
|---|---|
| **Entity Browser** | Browse all game entities with real-time property inspection via .NET reflection |
| **Player List** | View all connected players — slot, UserID, name, SteamID64, connection state |
| **String Tables** | Inspect network string tables and their string contents |
| **Dumper** | Export entity classes / ConVars / Commands as JSON or Markdown |
| **Event Logger** | Real-time network message monitor with WebSocket push (ring buffer, up to 5000 events) |
| **Actions** | Unlock `FCVAR_HIDDEN` / `FCVAR_DEVELOPMENT_ONLY` flags on commands and convars |

## Requirements

- CS2 dedicated server with [SwiftlyS2](https://github.com/swiftly-solution/swiftlys2) framework installed
- .NET 10.0 runtime (bundled with SwiftlyS2)

## Installation

```powershell
# 1. Build the plugin
cd CS2ServerGUI_Plugin
dotnet publish -c Release

# 2. Copy to the SwiftlyS2 plugins directory
#    <CS2_ROOT>/game/csgo/addons/swiftlys2/plugins/CS2ServerGUI/
```

### Manual build

```powershell
git clone <repo>
cd CS2ServerGUI_Plugin
dotnet restore
dotnet build -c Release
dotnet publish -c Release
```

## Configuration

Edit `config.jsonc` in the plugin directory:

```jsonc
{
  "Port": 27777,           // HTTP server port
  "BindAddress": "localhost", // "0.0.0.0" for remote access
  "Token": "",             // Optional auth token (not yet enforced)
  "WelcomeSeen": false     // Auto-set after first visit
}
```

## Usage

1. Start the CS2 server with SwiftlyS2 loaded
2. Open `http://localhost:27777` in a browser
3. Use the **Tools** menu to toggle panels
4. Use the **Actions** menu to unlock commands/convars

### Console Commands

| Command | Description |
|---|---|
| `cs2gui_reload` | Reload config file |
| `cs2gui_clear_events` | Clear event log buffer |

## Project Structure

```
CS2ServerGUI/
├── CS2ServerGUI.csproj
├── src/
│   ├── Plugin.cs              # Main plugin (BasePlugin)
│   ├── Models/Models.cs       # Data transfer objects
│   ├── Services/              # Business logic
│   │   ├── EntityBrowserService.cs
│   │   ├── PlayerService.cs
│   │   ├── StringTableViewerService.cs
│   │   ├── ConVarDumperService.cs
│   │   ├── NetMessageLoggerService.cs
│   │   └── UnlockService.cs
│   └── Web/
│       └── WebServerService.cs  # Zero-dep HTTP + WebSocket (TcpListener)
├── wwwroot/                   # Frontend (HTML/CSS/JS)
│   ├── index.html
│   ├── css/dark.css
│   └── js/app.js
└── resources/templates/
    └── config.jsonc
```

## Architecture

```
CS2 Server Process
┌─────────────────────────────────────────┐
│  SwiftlyS2 (.NET Host)                  │
│  ┌─────────────────────────────────────┐│
│  │  CS2ServerGUI Plugin (C#)           ││
│  │  ┌───────────────────────────────┐  ││
│  │  │  TcpListener HTTP (:27777)     │  ││
│  │  │  ├─ REST API (/api/*)           │  ││
│  │  │  └─ WebSocket (/ws/events)      │  ││
│  │  ├───────────────────────────────┤  ││
│  │  │  Services (ISwiftlyCore API)  │  ││
│  │  └───────────────────────────────┘  ││
│  └─────────────────────────────────────┘│
│  SwiftlyS2 C++ Native Layer             │
│  (engine hooks, memory ops, net msgs)   │
└─────────────────────────────────────────┘
```

## Browser Support

Zero external runtime dependencies. The HTTP server is built entirely on .NET built-in `TcpListener` + `System.Net.WebSockets`.

## Credits

This project is a SwiftlyS2 C# port of the original **[CS2ServerGUI](https://github.com/Source2ZE/CS2ServerGUI)** by [Source2ZE](https://github.com/Source2ZE) — a Metamod:Source C++ plugin that pioneered the ImGui-based server debugging toolset for Counter-Strike 2.

## License

GPL-3.0-or-later — see [LICENSE](LICENSE)
