# CS2ServerGUI — SwiftlyS2 C# Plugin

CS2 server debugging and development GUI tools, migrated from the original [Metamod:Source C++ plugin](https://github.com/Source2ZE/CS2ServerGUI) to a **SwiftlyS2 C# plugin** with a C++ companion DLL.

## Features

| Panel | Description |
|---|---|
| **Entity Browser** | Browse all game entities with schema field inspection (precise offsets, `[net]` markers, nested drill-down) |
| **Player List** | View all connected players — slot, UserID, name, SteamID64, connection state |
| **String Tables** | Inspect network string tables and their string contents (native container-level full enumeration) |
| **Dumper** | Export entity classes / ConVars / Commands as JSON or Markdown (native ICvar vtable enumeration) |
| **Event Logger** | Real-time network message monitor with WebSocket push (protobuf content, `clc_Move` CSGOUserCmdPB parsing, search filter, up to 5000 events) |
| **Actions** | Unlock all commands/convars — native full iteration removes `FCVAR_HIDDEN | FCVAR_DEVELOPMENTONLY | FCVAR_DEFENSIVE` |

## Requirements

- CS2 dedicated server with [SwiftlyS2](https://github.com/swiftly-solution/swiftlys2) framework installed
- .NET 10.0 runtime (bundled with SwiftlyS2)
- Git submodule support (for `vendor/s2sdk`)

**Build tools (needed for development / custom modifications):**

- .NET 10.0 SDK
- [xmake](https://xmake.io) 3.0+ (for compiling the native companion DLL)
- Visual Studio 2022/2026 with MSVC v143+ toolchain (CMake component also required for protobuf)

## Installation (build from source)

```powershell
# 1. Clone with submodules
git clone --recursive <repo>
cd CS2ServerGUI_Plugin

# 2. One-click build + deploy (edit CS2_SERVER_PATH in build_and_deploy.bat first)
build_and_deploy.bat
```

`build_and_deploy.bat` will automatically:
1. `dotnet restore` restore C# dependencies
2. `dotnet publish` compile and publish the plugin
3. Copy to `CS2_SERVER_PATH\game\csgo\addons\swiftlys2\plugins\CS2ServerGUI\`

If you modify native C++ code (`native/src/core.cpp`), run `build_native.bat` first to recompile the companion DLL, then `build_and_deploy.bat --no-build` for deployment only.

```powershell
# Manual step-by-step build
build_native.bat                        # compile native DLL
dotnet publish -c Release               # compile & publish plugin
# Manually copy build/publish/CS2ServerGUI/ to the plugin directory
```

## Configuration

Edit `config.jsonc` in the plugin directory:

```jsonc
{
  "Port": 27777,
  "BindAddress": "0.0.0.0",
  "Token": "",
  "WelcomeSeen": false
}
```

| Field | Description |
|---|---|
| `Port` | Web server port |
| `BindAddress` | Bind address: `localhost` for local-only, `0.0.0.0` to allow LAN access |
| `Token` | Access password, no auth when empty. When set, access via `http://IP:27777/?token=yourpassword` |

## Usage

1. Start the CS2 server with SwiftlyS2 loaded
2. Open `http://localhost:27777` in a browser
3. If Token is configured, append `?token=yourpassword` to the URL
4. Use the **Tools** menu to toggle panels
5. Use the **Actions** menu to unlock commands/convars

### Console Commands

| Command | Description |
|---|---|
| `cs2gui_reload` | Reload config file |
| `cs2gui_clear_events` | Clear event log buffer |

## Architecture

```
CS2 Server Process
┌────────────────────────────────────────────┐
│  SwiftlyS2 (.NET Host)                     │
│  ┌────────────────────────────────────────┐│
│  │  CS2ServerGUI Plugin (C#)              ││
│  │  ┌──────────────────────────────────┐  ││
│  │  │  TcpListener HTTP (:27777)       │  ││
│  │  │  ├─ REST API (/api/*)            │  ││
│  │  │  └─ WebSocket (/ws/events)       │  ││
│  │  ├──────────────────────────────────┤  ││
│  │  │  NativeCore (P/Invoke)           │  ││
│  │  │  ├─ Net hooks (vtable)           │  ││
│  │  │  ├─ ConVar enumeration (ICvar)   │  ││
│  │  │  └─ String table enumeration     │  ││
│  │  ├──────────────────────────────────┤  ││
│  │  │  Services (ISwiftlyCore API)     │  ││
│  │  └──────────────────────────────────┘  ││
│  ├────────────────────────────────────────┤│
│  │  CS2ServerGUICore.dll (C++ native)     ││
│  │  ├─ CServerSideClient vtable hooks     ││
│  │  ├─ ICvar enumeration + unlock         ││
│  │  ├─ StringTable enumeration            ││
│  │  └─ clc_Move protobuf parsing          ││
│  │  SDK: vendor/s2sdk (git submodule)     ││
│  └────────────────────────────────────────┘│
│  SwiftlyS2 C++ Native Layer                │
└────────────────────────────────────────────┘
```

## Project Structure

```
CS2ServerGUI/
├── CS2ServerGUI.csproj
├── build_native.bat             # Native DLL build script
├── src/
│   ├── Plugin.cs
│   ├── Models/Models.cs
│   ├── Services/
│   │   ├── EntityBrowserService.cs
│   │   ├── PlayerService.cs
│   │   ├── StringTableViewerService.cs
│   │   ├── ConVarDumperService.cs
│   │   ├── NetMessageLoggerService.cs
│   │   ├── NativeCore.cs        # P/Invoke wrapper
│   │   └── UnlockService.cs
│   └── Web/
│       └── WebServerService.cs
├── native/                      # C++ companion DLL
│   ├── xmake.lua
│   └── src/core.cpp
├── vendor/
│   └── s2sdk/                   # git submodule (swiftly-solution/s2sdk)
├── wwwroot/
│   ├── index.html
│   ├── css/dark.css
│   └── js/app.js
└── resources/templates/
    └── config.jsonc
```

## Browser Support

Zero external runtime dependencies. The HTTP server is built entirely on .NET built-in `TcpListener` + `System.Net.WebSockets`. Frontend uses vanilla HTML/CSS/JS with no framework dependencies.

## Known Differences

- The UI is now a browser-based Web UI instead of the original in-game Dear ImGui window, so there is no direct `gui` popup command equivalent.
- The entity browser currently reflects SwiftlyS2 exposed properties rather than using the original low-level `CSchemaSystem` field walker.

## Credits

This project is a SwiftlyS2 C# port of the original **[CS2ServerGUI](https://github.com/Source2ZE/CS2ServerGUI)** by [Source2ZE](https://github.com/Source2ZE) — a Metamod:Source C++ plugin that pioneered the ImGui-based server debugging toolset for Counter-Strike 2.

## License

GPL-3.0-or-later — see [LICENSE](LICENSE)
