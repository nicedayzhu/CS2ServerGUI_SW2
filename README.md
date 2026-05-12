# CS2ServerGUI_SW2

A CS2 server debugging and inspection toolkit — SwiftlyS2 port of the original
[CS2ServerGUI](https://github.com/Source2ZE/CS2ServerGUI) by **Poggu / Source2ZE**.

> **SW2** stands for **SwiftlyS2**. This port replaces the original C++ Metamod:Source
> architecture with a pure C# plugin running on the SwiftlyS2 framework, and replaces the
> Dear ImGui / DirectX 9 Win32 GUI with a zero-dependency HTTP + Web frontend.

![Screenshot](https://raw.githubusercontent.com/nicedayzhu/CS2ServerGUI_SW2/master/web_img.png)

## Features

| Panel | Description |
|---|---|
| **Event Logger** | Real-time capture of **all** network messages (inbound & outbound) via raw net message hooks — protobuf content, search filter, pause, ring buffer (5000 events) |
| **Entity Browser** | Inspect all game entities — schema property viewer with precise offsets, `[net]` markers, nested drill-down |
| **Player List** | View connected players — slot, UserID, name, SteamID64, connection status |
| **String Table Viewer** | Browse network string tables and their entries |
| **Exporter** | Dump entity classes / ConVars / Commands as JSON or Markdown |
| **Actions** | Unlock all commands / ConVars by removing `FCVAR_HIDDEN \| FCVAR_DEVELOPMENTONLY \| FCVAR_DEFENSIVE` |

## Architecture

No native companion DLL — everything runs through SwiftlyS2 APIs and the upstream
[raw net message hook](https://github.com/swiftly-solution/swiftlys2) contribution.

```
CS2 Server Process
┌────────────────────────────────────────┐
│  SwiftlyS2 (.NET host)                 │
│  ┌────────────────────────────────────┐ │
│  │  CS2ServerGUI_SW2 (C# plugin)      │ │
│  │  ┌──────────────────────────────┐  │ │
│  │  │  TcpListener HTTP (:27777)   │  │ │
│  │  │  ├─ REST API (/api/*)        │  │ │
│  │  │  └─ WebSocket (/ws/events)   │  │ │
│  │  ├──────────────────────────────┤  │ │
│  │  │  Services (ISwiftlyCore API) │  │ │
│  │  │  ├─ Raw net message hooks    │  │ │
│  │  │  ├─ Entity / Player queries  │  │ │
│  │  │  ├─ ConVar/Command enum      │  │ │
│  │  │  └─ String table viewer      │  │ │
│  │  └──────────────────────────────┘  │ │
│  └────────────────────────────────────┘ │
│  SwiftlyS2 C++ native layer             │
└────────────────────────────────────────┘
```

## Project Structure

```
CS2ServerGUI_SW2/
├── CS2ServerGUI.csproj
├── build_and_deploy.bat
├── src/
│   ├── Plugin.cs                     # Entry point, raw net hooks, game events
│   ├── Models/Models.cs              # Data models
│   ├── Services/
│   │   ├── EntityBrowserService.cs   # Schema field walker
│   │   ├── PlayerService.cs          # Player queries
│   │   ├── StringTableViewerService.cs
│   │   ├── ConVarDumperService.cs    # ConVar/Command enumeration
│   │   ├── NetMessageLoggerService.cs # Ring buffer event logger
│   │   └── UnlockService.cs          # ConVar/Command unlock
│   └── Web/
│       └── WebServerService.cs       # Built-in HTTP + WebSocket server
├── wwwroot/
│   ├── index.html
│   ├── css/dark.css
│   └── js/app.js
└── resources/templates/
    └── config.jsonc
```

## Prerequisites

- CS2 dedicated server with [SwiftlyS2](https://github.com/swiftly-solution/swiftlys2) installed
- .NET 10.0 SDK (for building from source)

## Quick Start

```powershell
# Edit CS2_SERVER_PATH in build_and_deploy.bat, then:
.\build_and_deploy.bat
```

Or manually:

```powershell
dotnet publish CS2ServerGUI.csproj -c Release
# Copy build/publish/CS2ServerGUI/ to:
#   <cs2>/game/csgo/addons/swiftlys2/plugins/CS2ServerGUI/
```

## Usage

1. Start your CS2 server with SwiftlyS2 loaded
2. Open `http://localhost:27777` in a browser
3. If Token is configured, append `?token=your_token`
4. Use the **Tools** menu to switch panels
5. Use the **Actions** menu to unlock commands / convars

### Console Commands

| Command | Description |
|---|---|
| `cs2gui_reload` | Reload config from disk |
| `cs2gui_clear_events` | Clear the event log buffer |
| `cs2gui_open` | Show the Web UI URL |

### Configuration

`resources/templates/config.jsonc` is copied to the plugin directory on first run:

```jsonc
{
  "Port": 27777,
  "BindAddress": "localhost",
  "Token": "",
  "WelcomeSeen": false
}
```

| Field | Description |
|---|---|
| `Port` | Web server port |
| `BindAddress` | `localhost` for local only, `0.0.0.0` for LAN access |
| `Token` | Access password. Empty = no auth. When set, API/WebSocket require `?token=xxx` |

## Differences from Original

| | Original CS2ServerGUI | CS2ServerGUI_SW2 |
|---|---|---|
| **Language** | C++20 | C# (.NET 10) |
| **Loader** | Metamod:Source (`ISmmPlugin`) | SwiftlyS2 (`BasePlugin`) |
| **GUI** | Dear ImGui + DirectX 9 (Win32) | HTTP + Web browser |
| **Net hooks** | SourceHook vtable patches | SwiftlyS2 raw net message hooks (upstream) |
| **Build** | xmake | `dotnet build` only |
| **Deploy** | `csgo/addons/metamod/` | `csgo/addons/swiftlys2/plugins/CS2ServerGUI/` |
| **Platform** | Windows only | Any SwiftlyS2-supported platform |

## Acknowledgements

- **[Poggu / Source2ZE](https://github.com/Source2ZE)** — original CS2ServerGUI author.
  The `FilterMessage` / `SendNetMessage` vtable hook architecture and `bf_read`-based
  `CCLCMsg_Move` parsing (`ReadPBFromBuffer`) were directly inspired by the original.
- **[SwiftlyS2](https://github.com/swiftly-solution/swiftlys2)** — the framework that
  makes this port possible.

## License

GPL-3.0-or-later — same as the original CS2ServerGUI. See [LICENSE](LICENSE).
