# 迁移记录：CS2ServerGUI C++ → SwiftlyS2 C#

原项目：[Source2ZE/CS2ServerGUI](https://github.com/Source2ZE/CS2ServerGUI)

## 总览

| 项 | 原版 | 新版 |
|---|---|---|
| **语言** | C++20 | C# (.NET 10) + C++ 伴生 DLL |
| **加载器** | Metamod:Source (`ISmmPlugin`) | SwiftlyS2 (`BasePlugin`) |
| **GUI** | Dear ImGui + DirectX 9 (Win32 窗口) | 零依赖 TcpListener HTTP + Web 前端 |
| **构建** | xmake | `dotnet build` (C#) + `xmake build_native.bat` (C++) |
| **钩子** | SourceHook 手动 DVP 钩子 | C++ 伴生 DLL vtable 直写 → P/Invoke 回调 C# |
| **部署** | `csgo/addons/metamod/` | `csgo/addons/swiftlys2/plugins/CS2ServerGUI/` |

## 功能对照

### 实体浏览器

**原版：** `CSchemaSystem` 运行时字段遍历 — 迭代 `m_DeclaredClasses`，通过 FNV1a 哈希解析字段偏移，通过 `SCHEMA_FIELD` 宏直接读取内存。

**新版：** `IEntitySystemService.GetAllEntities()` + .NET 反射遍历属性。精确字段偏移从 Impl 类 `_XXXOffset` 静态字段读取。联网字段通过 `XXXUpdated()` 伴随方法检测，标记 `[net]`。嵌套对象递归反射（深度 3）。VTable 类名通过 `GetObjectPtrVtableName` 获取。Designer 名通过 `CEntityIdentity.DesignerName` 获取。

### 玩家列表

**原版：** 强制转换实体索引为 `CBasePlayerController`，通过 Schema 字段读取 `steamID`、`playerName`。

**新版：** `IPlayerManagerService.GetAllPlayers()` 直接提供 `PlayerID`、`UserID`、`Name`、`SteamID`、`IsFakeClient`、`IsAuthorized`。

### 字符串表查看器

**原版：** `INetworkStringTableContainer::GetTable()`、`GetString()`。

**新版：** C++ 伴生 DLL `EnumerateStringTables` / `GetTableStrings` — 直接走 `INetworkStringTableContainer::GetNumTables()` / `GetTable()` 全量遍历，与原版实现一致。

### 导出器（实体类 / ConVar / Command）

**原版：** `GameEntitySystem` 类注册 + `ICvar` 索引访问器（`ConVarRef((uint16)0)` 循环）。

**新版：** 实体类通过 `GetAllEntities()` HashSet 去重。ConVar/Command 通过 C++ 伴生 DLL `EnumerateConVars` / `EnumerateCommands` — vtable 调用 `ICvar::FindCommandBase`。标志位格式化为可读字符串。

### 事件日志

**原版：** SourceHook vtable 钩子挂载在 `CServerSideClient`：
- idx 0：`FilterMessage`（入站）
- idx 15：`SendNetMessage`（出站）
- `clc_Move`：解析 `CSGOUserCmdPB.DebugString()`

**新版：** C++ 伴生 DLL `InstallNetHooks` — 直接 vtable 修补（VirtualProtect）。通过 P/Invoke `NetMsgCallback` 委托回调到 C# `NetMessageLoggerService`。环形缓冲（5000 条）+ WebSocket 推送。消息名称和 `ToString()` 内容通过 s2sdk 头文件获取。`clc_Move` 特殊处理通过编译的 protobuf 源文件提供 `CSGOUserCmdPB.DebugString()`。支持按名称/数据/发送者搜索。

### 操作（解锁命令/ConVar）

**原版：** 通过 `ConVarRef` 遍历 `ICvar`，清除 `FCVAR_HIDDEN | FCVAR_DEVELOPMENTONLY | FCVAR_DEFENSIVE`。

**新版：** C++ 伴生 DLL 全量遍历 `ConCommandRef` / `ConVarRefAbstract`，移除 `FCVAR_HIDDEN | FCVAR_DEVELOPMENTONLY | FCVAR_DEFENSIVE`，行为与原版一致。

### 菜单栏

**原版：** ImGui 菜单栏显示地图名。

**新版：** HTML 状态栏显示地图名（来自 `OnMapLoad` 事件）、WebSocket 状态和事件计数。

### 欢迎弹窗

**原版：** ImGui 弹窗 + `config.json`（`WelcomeSeen` 布尔值）。

**新版：** HTML/CSS 弹窗 + `document.cookie` 持久化。

## 原生伴生 DLL 架构

```
CS2ServerGUICore.dll (xmake 构建，依赖 vendor/s2sdk)
  ├── InstallNetHooks / RemoveNetHooks   — CServerSideClient vtable
  ├── EnumerateConVars                    — 原版同款索引遍历
  ├── EnumerateCommands                   — 原版同款索引遍历
  ├── UnlockAllCommands / UnlockAllConVars — 原版同款全量解锁
  ├── EnumerateStringTables / GetTableStrings — 容器级全量表枚举
  └── Net message protobuf parsing        — `clc_Move` 等消息内容解析

C# NativeCore (P/Invoke)
  ├── 启动/停止钩子 + 回调委托
  ├── GetConVarsJson / GetCommandsJson
  ├── UnlockCommands / UnlockConVars
  └── Net hook callback bridge
```

## 构建与部署

```powershell
# 构建原生 DLL
cd CS2ServerGUI_Plugin
build_native.bat

# 构建并发布 C# 插件
dotnet publish -c Release

# 部署
# 将 build/publish/CS2ServerGUI/ 复制到：
#   <CS2 根目录>/game/csgo/addons/swiftlys2/plugins/CS2ServerGUI/
```

## 与原版的破坏性变更

1. **GUI 访问方式：** Win32/DirectX → Web 浏览器（支持远程管理）
2. **移除 `gui` 控制台命令：** 插件加载时自动启动 GUI。访问 `http://localhost:27777`
3. **配置文件路径：** `addons/CS2ServerGUI/config.json` → `addons/swiftlys2/plugins/CS2ServerGUI/config.jsonc`
4. **插件 ID：** `cs2servergui`（SwiftlyS2 规范）vs `CS2ServerGUI`（Metamod 规范）
5. **地图名：** 原在 ImGui 菜单栏标题中；现在 Web 状态栏中

## 兼容性

- SwiftlyS2 API 最低版本：`1.1.0`
- 测试环境：.NET 10.0、Windows、SwiftlyS2 最新版
- 零 ASP.NET Core / EmbedIO 依赖（内置 TcpListener）
- 原生 DLL 依赖 s2sdk git 子模块（protobuf + 引擎头文件）
