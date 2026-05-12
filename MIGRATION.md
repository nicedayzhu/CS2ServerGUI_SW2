# Migration Record: CS2ServerGUI C++ → CS2ServerGUI_SW2 (SwiftlyS2 C#)

Original project: [Source2ZE/CS2ServerGUI](https://github.com/Source2ZE/CS2ServerGUI)

## Overview

| | Original | New |
|---|---|---|
| **Language** | C++20 | C# (.NET 10) |
| **Loader** | Metamod:Source (`ISmmPlugin`) | SwiftlyS2 (`BasePlugin`) |
| **GUI** | Dear ImGui + DirectX 9 (Win32 window) | Zero-dep TcpListener HTTP + Web frontend |
| **Build** | xmake | `dotnet build` only (no native DLL) |
| **Hooking** | SourceHook manual DVP hooks | SwiftlyS2 raw net message hooks (upstream PR) |
| **Deploy** | `csgo/addons/metamod/` | `csgo/addons/swiftlys2/plugins/CS2ServerGUI/` |

## Project Evolution

The migration went through two phases:

### Phase 1: Native companion DLL (removed)
- C++ companion DLL (`CS2ServerGUICore.dll`) built with xmake against `vendor/s2sdk`
- P/Invoke bridge (`NativeCore.cs`) calling into native vtable hooks
- Required protobuf headers + xmake toolchain + s2sdk git submodule

### Phase 2: Pure SwiftlyS2 (current)
- **Removed** the native companion DLL and all C++ source files
- **Removed** the `vendor/s2sdk` git submodule
- **Added** raw (untyped) net message hooks to SwiftlyS2 upstream:
  - `INetMessageService.HookClientMessageRaw` — catches **all** client→server messages
  - `INetMessageService.HookServerMessageRaw` — catches **all** server→client broadcasts
  - `INetMessageService.GetMessageNameById` — resolves message name from ID
- Plugin now uses only 2 raw hooks (matching the original's `FilterMessage` + `SendNetMessage`)

## Feature Mapping

### Entity Browser

**Original:** `CSchemaSystem` runtime field walking — iterated `m_DeclaredClasses`, resolved field offsets via FNV1a hash, read memory directly through `SCHEMA_FIELD` macros.

**New:** `IEntitySystemService.GetAllEntities()` + .NET reflection over property accessors. Precise field offsets from Impl class `_XXXOffset` static fields. Networked fields detected via `XXXUpdated()` companion methods, marked `[net]`. Nested objects reflected recursively (depth 3). VTable class names via `GetObjectPtrVtableName`. Designer names via `CEntityIdentity.DesignerName`.

### Player List

**Original:** Cast entity index to `CBasePlayerController`, read `steamID`, `playerName` via schema fields.

**New:** `IPlayerManagerService.GetAllPlayers()` directly provides `PlayerID`, `UserID`, `Name`, `SteamID`, `IsFakeClient`, `IsAuthorized`.

### String Table Viewer

**Original:** `INetworkStringTableContainer::GetTable()`, `GetString()`.

**New:** SwiftlyS2 `INetworkStringTableService` — full container-level iteration, matching the original implementation.

### Dumper (Entity Classes / ConVars / Commands)

**Original:** `GameEntitySystem` class registration + `ICvar` indexed accessors (`ConVarRef((uint16)0)` loop).

**New:** Entity classes via `GetAllEntities()` HashSet deduplication. ConVars/Commands via SwiftlyS2 native `EnumerateConVars` / `EnumerateCommands` bridge. Flags formatted as human-readable strings.

### Event Logger

**Original:** SourceHook vtable hooks on `CServerSideClient`:
- idx 0: `FilterMessage` (incoming client → server)
- idx 15: `SendNetMessage` (outgoing server → client)
- `clc_Move`: parsed `CSGOUserCmdPB.DebugString()` via `ReadPBFromBuffer`

**New:** SwiftlyS2 raw net message hooks:
```csharp
Core.NetMessage.HookClientMessageRaw((pid, msgId, pMessage) => {
    var name = Core.NetMessage.GetMessageNameById(msgId);
    var data = Core.Memory.DebugProtobuf(pMessage);
    LogIn(name, data, pid);
    return HookResult.Continue;
});
Core.NetMessage.HookServerMessageRaw((mask, msgId, pMessage) => {
    var name = Core.NetMessage.GetMessageNameById(msgId);
    var data = Core.Memory.DebugProtobuf(pMessage);
    LogOut(name, data);
    return HookResult.Continue;
});
```
- Ring buffer (5000 events) with WebSocket push
- `DebugProtobuf` outputs readable protobuf `DebugString` for all messages
- `ccLCMsg_Move` special parsing via `Core.Memory.FormatMoveDetail` (bf_read-based, matching original `ReadPBFromBuffer`)

### Actions (Unlock Commands/ConVars)

**Original:** Iterate `ICvar` via `ConVarRef`, mask out `FCVAR_HIDDEN | FCVAR_DEVELOPMENTONLY | FCVAR_DEFENSIVE`.

**New:** SwiftlyS2 native bridge fully iterates `ConCommandRef` / `ConVarRefAbstract` and removes the flags, matching original behavior.

## Breaking Changes from Original

1. **GUI access method:** Win32/DirectX → Web browser (enables remote management)
2. **No `gui` console command:** GUI auto-starts with plugin. Use `http://localhost:27777`
3. **Config path:** `addons/CS2ServerGUI/config.json` → `addons/swiftlys2/plugins/CS2ServerGUI/config.jsonc`
4. **Plugin ID:** `cs2servergui` (SwiftlyS2 convention) vs `CS2ServerGUI` (Metamod convention)
5. **Map name:** Previously in ImGui menu bar title; now in web status bar

## Compatibility

- SwiftlyS2 API minimum version: `1.1.0` (raw hooks require upstream PR)
- Tested on: .NET 10.0, Windows, SwiftlyS2 latest
- Zero ASP.NET Core / EmbedIO dependency (built-in TcpListener)
- No native DLL — `dotnet publish` is the only build step
