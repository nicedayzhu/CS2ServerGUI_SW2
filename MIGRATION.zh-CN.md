# 迁移记录：CS2ServerGUI C++ → SwiftlyS2 C#

原项目：[Source2ZE/CS2ServerGUI](https://github.com/Source2ZE/CS2ServerGUI)

## 总览

| 项 | 原版 | 新版 |
|---|---|---|
| **语言** | C++20 | C# (.NET 10) |
| **加载器** | Metamod:Source (`ISmmPlugin`) | SwiftlyS2 (`BasePlugin`) |
| **GUI** | Dear ImGui + DirectX 9 (Win32 窗口) | 零依赖 TcpListener HTTP + Web 前端 |
| **构建** | xmake | `dotnet build` |
| **钩子** | SourceHook 手动 DVP 钩子 | `ISwiftlyCore` API + `IMemoryService` |
| **部署** | `csgo/addons/metamod/` | `csgo/addons/swiftlys2/plugins/CS2ServerGUI/` |

## 功能对照

### 实体浏览器

**原版：** `CSchemaSystem` 运行时字段遍历 — 迭代 `m_DeclaredClasses`，通过 FNV1a 哈希解析字段偏移，通过 `SCHEMA_FIELD` 宏直接读取内存。支持嵌套类、数组、CUtlVector、指针解引用、枚举。

**新版：** `IEntitySystemService.GetAllEntities()` + .NET 反射遍历属性访问器。生成的 Schema 类提供对已知字段的强类型访问。嵌套对象递归反射（限制 20 个子对象以避免无限循环）。

**差异：** 动态 Schema 字段枚举（遍历任意实体类型的所有字段）在 C# API 中不直接可用。当前实现使用实体类型的反射属性。要达到完全对等，可以加载 SwiftlyS2 C++ 层启动时生成的 Schema JSON 转储文件（`sdk.json`、`entitysystem.json`），配合 `Schema.GetPropPtr(hash)` 进行原始字段访问。

### 玩家列表

**原版：** 将实体索引强制转换为 `CBasePlayerController`，通过 Schema 字段读取 `steamID`、`playerName`、连接状态。

**新版：** `IPlayerManagerService.GetAllPlayers()` 直接提供 `PlayerID`、`UserID`、`Name`、`SteamID`、`IsFakeClient`、`IsAuthorized`。API 更简洁，无需指针转换。

### 字符串表查看器

**原版：** `INetworkStringTableContainer::GetTable()`、`GetString()`。

**新版：** `IStringTableService.FindTable(name)`、`table.NumStrings`、`table.GetString(index)`。功能相同。缺少 `GetAllTables()` — 当前实现从硬编码的已知表名列表查询。后续改进：通过 `IMemoryService` 访问 `INetworkStringTableContainer` 实现完整枚举。

### 导出器（实体类 / ConVar / Command）

**原版实体类：** `GameEntitySystem` 类注册枚举。

**新版：** `GetAllEntities()` + HashSet 按 `DesignerName` 去重。

**原版 ConVar/Command：** `ICvar` 索引访问器（`ConVarRef((uint16)0)` 循环），直接操作标志位掩码。

**新版：** `IConVarService.FindAsString(name)` 查询已知名称。C# 层未暴露 `ICvar` 枚举 API。当前实现使用常见 CVar/Command 的硬编码列表。**要达到完全对等**，使用 `IMemoryService.GetInterfaceByName("VEngineCvar007")` + vtable 调用（gamedata 中的 `ICvar::FindConCommand` 偏移）遍历所有 ConVar/Command。

### 事件日志

**原版：** SourceHook vtable 钩子挂载在 `CServerSideClient`：
- idx 8：`FilterMessage`（入站，客户端 → 服务器）
- idx 15：`SendNetMessage`（出站，服务器 → 客户端）
通过原始 `CNetMessage*` + `NetMessageInfo_t::m_pBinding` 获取名称和字符串转换。

**新版：** `NetMessageLoggerService` 提供环形缓冲（5000 条事件）并支持 WebSocket 推送。实际消息拦截需要通过以下方式接入：
- `IMemoryService.GetVTableAddress("engine2", "CServerSideClient")` + `GetUnmanagedFunctionByVTable` 钩子相同的 vtable 索引
- 或使用原生 `NativeNetMessages.AddNetMessageClientHook` / `AddNetMessageServerHook` 调用（泛型，非按类型）

**差异：** C# 的 `INetMessageService` 公共 API 仅支持按类型的钩子（`HookClientMessage<T>`）。底层原生层支持泛型钩子。`NetMessageLoggerService.LogIncomingMessage()` / `LogOutgoingMessage()` 的钩子集成代码已就绪，但实际的 vtable 钩子连接需要游戏运行环境来验证偏移量。

### 操作（解锁命令/ConVar）

**原版：** 通过 `ConVarRef` 遍历 `ICvar`，对每个 command/convar 的标志位清除 `FCVAR_HIDDEN | FCVAR_DEVELOPMENTONLY | FCVAR_DEFENSIVE`。

**新版：** `IConVarService.FindAsString(name)` 查询已知名称，`convar.Flags &= ~(HIDDEN | DEVELOPMENT_ONLY)`。同样的标志位操作，限于已知 ConVar 列表。完全解锁存在同样的 `ICvar` 枚举差异。

### 欢迎弹窗

**原版：** ImGui 弹窗 + `config.json`（`WelcomeSeen` 布尔值）。

**新版：** HTML/CSS 弹窗 + `document.cookie` 持久化。

## API 差异与后续工作

| 领域 | 差异 | 解决方案路径 |
|---|---|---|
| 完整 ConVar 枚举 | C# API 无 `GetAllConVars()` | `IMemoryService.GetInterfaceByName("VEngineCvar007")` → vtable 调用 `FindConCommand` 进行索引迭代 |
| 动态 Schema 浏览 | `ISchemaClass<T>` 为强类型 | 读取磁盘上的 `gamedata/cs2/sdk.json` + `entitysystem.json` → `Schema.GetPropPtr(hash)` 原始读取 |
| 泛型网络消息钩子 | 公共 API 仅按类型 | `IMemoryService.GetUnmanagedFunctionByVTable` 挂载 `CServerSideClient` vtable idx 8/15，或使用本身即为泛型的原生 `NetMessages.AddNetMessageClientHook` |
| 全部字符串表枚举 | `IStringTableService` 无列出全部 | 同样通过 `sdk.json` 交叉引用或通过内存访问 `INetworkStringTableContainer` |

## 构建与部署

```powershell
# 构建
cd CS2ServerGUI_Plugin
dotnet publish -c Release

# 部署
# 将 build/publish/CS2ServerGUI/ 复制到：
#   <CS2 根目录>/game/csgo/addons/swiftlys2/plugins/CS2ServerGUI/
```

## 与原版的破坏性变更

1. **GUI 访问方式变更：** 原版需要本地桌面环境（Win32 + DirectX）。新版使用 Web 浏览器 — 支持远程管理。
2. **移除 `gui` 控制台命令：** GUI 随插件加载自动启动。改为访问 `http://localhost:27777`。
3. **ImGui INI 持久化替换：** 面板状态不在重启后保持（后续可用 localStorage 实现）。
4. **配置文件路径：** JSON 结构相同，路径从 `addons/CS2ServerGUI/config.json` 变为 `addons/swiftlys2/plugins/CS2ServerGUI/config.jsonc`。
5. **插件 ID：** `cs2servergui`（SwiftlyS2 规范），替代 `CS2ServerGUI`（Metamod 规范）。

## 兼容性

- SwiftlyS2 API 最低版本：`1.1.0`
- 测试环境：.NET 10.0、Windows、SwiftlyS2 最新版
- 零外部运行时依赖（无 ASP.NET Core、无 EmbedIO）
