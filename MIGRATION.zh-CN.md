# 迁移记录：CS2ServerGUI C++ → CS2ServerGUI_SW2 (SwiftlyS2 C#)

原项目：[Source2ZE/CS2ServerGUI](https://github.com/Source2ZE/CS2ServerGUI)

## 总览

| 项 | 原版 | 新版 |
|---|---|---|
| **语言** | C++20 | C# (.NET 10) |
| **加载器** | Metamod:Source (`ISmmPlugin`) | SwiftlyS2 (`BasePlugin`) |
| **GUI** | Dear ImGui + DirectX 9 (Win32 窗口) | 零依赖 TcpListener HTTP + Web 前端 |
| **构建** | xmake | 仅 `dotnet build`（无原生 DLL） |
| **钩子** | SourceHook 手动 DVP 钩子 | SwiftlyS2 raw net message hook（上游 PR） |
| **部署** | `csgo/addons/metamod/` | `csgo/addons/swiftlys2/plugins/CS2ServerGUI/` |

## 项目演进

迁移经历了两个阶段：

### 第一阶段：原生伴生 DLL（已移除）
- C++ 伴生 DLL（`CS2ServerGUICore.dll`），xmake 构建，依赖 `vendor/s2sdk`
- P/Invoke 桥接（`NativeCore.cs`）调用原生 vtable hook
- 依赖 protobuf 头文件 + xmake 工具链 + s2sdk git 子模块

### 第二阶段：纯 SwiftlyS2（当前）
- **移除**了原生伴生 DLL 及全部 C++ 源文件
- **移除**了 `vendor/s2sdk` git 子模块
- 向 SwiftlyS2 上游合入了 raw（无类型）net message hook：
  - `INetMessageService.HookClientMessageRaw` — 捕获**全部**客户端→服务端消息
  - `INetMessageService.HookServerMessageRaw` — 捕获**全部**服务端→客户端广播消息
  - `INetMessageService.GetMessageNameById` — 通过 ID 获取消息名称
- 插件仅需 **2 个 raw hook**（与原版 `FilterMessage` + `SendNetMessage` 架构一致）

## 功能对照

### 实体浏览器

**原版：** `CSchemaSystem` 运行时字段遍历 — 迭代 `m_DeclaredClasses`，通过 FNV1a 哈希解析字段偏移，通过 `SCHEMA_FIELD` 宏直接读取内存。

**新版：** `IEntitySystemService.GetAllEntities()` + .NET 反射遍历属性。精确字段偏移从 Impl 类 `_XXXOffset` 静态字段读取。联网字段通过 `XXXUpdated()` 伴随方法检测，标记 `[net]`。嵌套对象递归反射（深度 3）。VTable 类名通过 `GetObjectPtrVtableName` 获取。Designer 名通过 `CEntityIdentity.DesignerName` 获取。

### 玩家列表

**原版：** 强制转换实体索引为 `CBasePlayerController`，通过 Schema 字段读取 `steamID`、`playerName`。

**新版：** `IPlayerManagerService.GetAllPlayers()` 直接提供 `PlayerID`、`UserID`、`Name`、`SteamID`、`IsFakeClient`、`IsAuthorized`。

### 字符串表查看器

**原版：** `INetworkStringTableContainer::GetTable()`、`GetString()`。

**新版：** SwiftlyS2 `INetworkStringTableService` — 容器级全量遍历，与原版实现一致。

### 导出器（实体类 / ConVar / Command）

**原版：** `GameEntitySystem` 类注册 + `ICvar` 索引访问器（`ConVarRef((uint16)0)` 循环）。

**新版：** 实体类通过 `GetAllEntities()` HashSet 去重。ConVar/Command 通过 SwiftlyS2 原生桥接 `EnumerateConVars` / `EnumerateCommands`。标志位格式化为可读字符串。

### 事件日志

**原版：** SourceHook vtable 钩子挂载在 `CServerSideClient`：
- idx 0：`FilterMessage`（入站）
- idx 15：`SendNetMessage`（出站）
- `clc_Move`：通过 `ReadPBFromBuffer` 解析 `CSGOUserCmdPB.DebugString()`

**新版：** SwiftlyS2 raw net message hook：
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
- 环形缓冲（5000 条），WebSocket 实时推送
- `DebugProtobuf` 输出全部消息的可读 protobuf DebugString
- `CCLCMsg_Move` 通过 `Core.Memory.FormatMoveDetail` 特殊解析（基于 bf_read，与原版 `ReadPBFromBuffer` 一致）

### 操作（解锁命令/ConVar）

**原版：** 通过 `ConVarRef` 遍历 `ICvar`，清除 `FCVAR_HIDDEN | FCVAR_DEVELOPMENTONLY | FCVAR_DEFENSIVE`。

**新版：** SwiftlyS2 原生桥接全量遍历 `ConCommandRef` / `ConVarRefAbstract`，移除上述标志位，行为与原版一致。

## 与原版的破坏性变更

1. **GUI 访问方式：** Win32/DirectX → Web 浏览器（支持远程管理）
2. **移除 `gui` 控制台命令：** 插件加载时自动启动 GUI。访问 `http://localhost:27777`
3. **配置文件路径：** `addons/CS2ServerGUI/config.json` → `addons/swiftlys2/plugins/CS2ServerGUI/config.jsonc`
4. **插件 ID：** `cs2servergui`（SwiftlyS2 规范）vs `CS2ServerGUI`（Metamod 规范）
5. **地图名：** 原在 ImGui 菜单栏标题中；现在 Web 状态栏中

## 兼容性

- SwiftlyS2 API 最低版本：`1.1.0`（raw hook 需要上游 PR 合并）
- 测试环境：.NET 10.0、Windows、SwiftlyS2 最新版
- 零 ASP.NET Core / EmbedIO 依赖（内置 TcpListener）
- 无原生 DLL — `dotnet publish` 是唯一构建步骤
