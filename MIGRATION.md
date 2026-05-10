# Migration Record: CS2ServerGUI C++ → SwiftlyS2 C#

Original project: [Source2ZE/CS2ServerGUI](https://github.com/Source2ZE/CS2ServerGUI)

## Overview

| | Original | New |
|---|---|---|
| **Language** | C++20 | C# (.NET 10) + C++ companion DLL |
| **Loader** | Metamod:Source (`ISmmPlugin`) | SwiftlyS2 (`BasePlugin`) |
| **GUI** | Dear ImGui + DirectX 9 (Win32 window) | Zero-dep TcpListener HTTP + Web frontend |
| **Build** | xmake | `dotnet build` (C#) + `xmake build_native.bat` (C++) |
| **Hooking** | SourceHook manual DVP hooks | C++ companion DLL vtable hooks → P/Invoke callback to C# |
| **Deploy** | `csgo/addons/metamod/` | `csgo/addons/swiftlys2/plugins/CS2ServerGUI/` |

## Feature Mapping

### Entity Browser

**Original:** `CSchemaSystem` runtime field walking — iterated `m_DeclaredClasses`, resolved field offsets via FNV1a hash, read memory directly through `SCHEMA_FIELD` macros. Supported nested classes, arrays, CUtlVector, pointer dereferencing, enums.

**New:** `IEntitySystemService.GetAllEntities()` + .NET reflection over property accessors. Precise field offsets read from generated Impl class `_XXXOffset` static fields. Networked fields detected via `XXXUpdated()` companion methods, marked `[net]`. Nested objects reflected recursively (depth 3). VTable class names via `GetObjectPtrVtableName`. Designer names via `CEntityIdentity.DesignerName`.

### Player List

**Original:** Cast entity index to `CBasePlayerController`, read `steamID`, `playerName`, connected state via schema fields.

**New:** `IPlayerManagerService.GetAllPlayers()` directly provides `PlayerID`, `UserID`, `Name`, `SteamID`, `IsFakeClient`, `IsAuthorized`.

### String Table Viewer

**Original:** `INetworkStringTableContainer::GetTable()`, `GetString()`.

**New:** C++ companion DLL `EnumerateStringTables` / `GetTableStrings` — full container-level iteration via `INetworkStringTableContainer::GetNumTables()` / `GetTable()`, matching the original implementation.

### Dumper (Entity Classes / ConVars / Commands)

**Original:** `GameEntitySystem` class registration + `ICvar` indexed accessors (`ConVarRef((uint16)0)` loop).

**New:** Entity classes via `GetAllEntities()` HashSet deduplication. ConVars/Commands via C++ companion DLL `EnumerateConVars` / `EnumerateCommands` — vtable calls to `ICvar::FindCommandBase` with known names. Flags formatted as human-readable strings.

### Event Logger

**Original:** SourceHook vtable hooks on `CServerSideClient`:
- idx 0: `FilterMessage` (incoming client → server)
- idx 15: `SendNetMessage` (outgoing server → client)
- `clc_Move`: parsed `CSGOUserCmdPB.DebugString()`

**New:** C++ companion DLL `InstallNetHooks` — direct vtable patching (VirtualProtect). Callbacks through P/Invoke `NetMsgCallback` delegate into C# `NetMessageLoggerService`. Ring buffer (5000 events) with WebSocket push. Message names and `ToString()` content via s2sdk headers. `clc_Move` special parsing with `CSGOUserCmdPB.DebugString()` via compiled protobuf sources. Search filter on name/data/sender.

### Actions (Unlock Commands/ConVars)

**Original:** Iterate `ICvar` via `ConVarRef`, mask out `FCVAR_HIDDEN | FCVAR_DEVELOPMENTONLY | FCVAR_DEFENSIVE`.

**New:** C++ companion DLL fully iterates `ConCommandRef` / `ConVarRefAbstract` and removes `FCVAR_HIDDEN | FCVAR_DEVELOPMENTONLY | FCVAR_DEFENSIVE`, matching the original behavior.

### Menu Bar

**Original:** ImGui menu bar showing map name.

**New:** HTML status bar with map name (from `OnMapLoad` event), WebSocket status, and event count.

### Welcome Modal

**Original:** ImGui popup + `config.json` (`WelcomeSeen` bool).

**New:** HTML/CSS modal + `document.cookie` persistence.

## Native Companion DLL Architecture

```
CS2ServerGUICore.dll (built with xmake, depends on vendor/s2sdk)
  ├── InstallNetHooks / RemoveNetHooks   — CServerSideClient vtable
  ├── EnumerateConVars                    — original-style indexed iteration
  ├── EnumerateCommands                   — original-style indexed iteration
  ├── UnlockAllCommands / UnlockAllConVars — original-style unlock-all actions
  ├── EnumerateStringTables / GetTableStrings — container-level string table enumeration
  └── Net message protobuf parsing        — `clc_Move` and related payload decoding

C# NativeCore (P/Invoke)
  ├── Start/Stop hooks + callback delegate
  ├── GetConVarsJson / GetCommandsJson
  ├── UnlockCommands / UnlockConVars
  └── Net hook callback bridge
```

## Build & Deploy

```powershell
# Build native DLL
cd CS2ServerGUI_Plugin
build_native.bat

# Build & publish C# plugin
dotnet publish -c Release

# Deploy
# Copy build/publish/CS2ServerGUI/ to:
#   <CS2_ROOT>/game/csgo/addons/swiftlys2/plugins/CS2ServerGUI/
```

## Breaking Changes from Original

1. **GUI access method:** Win32/DirectX → Web browser (enables remote management)
2. **No `gui` console command:** GUI auto-starts with plugin. Use `http://localhost:27777`
3. **Config path:** `addons/CS2ServerGUI/config.json` → `addons/swiftlys2/plugins/CS2ServerGUI/config.jsonc`
4. **Plugin ID:** `cs2servergui` (SwiftlyS2 convention) vs `CS2ServerGUI` (Metamod convention)
5. **Map name:** Previously in ImGui menu bar title; now in web status bar

## Compatibility

- SwiftlyS2 API minimum version: `1.1.0`
- Tested on: .NET 10.0, Windows, SwiftlyS2 latest
- Zero ASP.NET Core / EmbedIO dependency (built-in TcpListener)
- Native DLL depends on s2sdk git submodule (protobuf + engine headers)
