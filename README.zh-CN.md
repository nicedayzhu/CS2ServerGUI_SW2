# CS2ServerGUI — SwiftlyS2 C# 插件

CS2 服务器调试与开发 GUI 工具，从原版 [Metamod:Source C++ 插件](https://github.com/Source2ZE/CS2ServerGUI) 迁移为 **SwiftlyS2 C# 插件** + C++ 伴生 DLL。

## 功能

| 面板 | 说明 |
|---|---|
| **实体浏览器** | 浏览所有游戏实体，Schema 属性查看（精确偏移量、`[net]` 网络标记、嵌套钻取） |
| **玩家列表** | 查看所有已连接玩家 — 槽位、UserID、名称、SteamID64、连接状态 |
| **字符串表** | 查看网络字符串表及其内容（原生容器级全量枚举） |
| **导出器** | 导出实体类 / ConVar / Command 为 JSON 或 Markdown（原生 ICvar vtable 遍历） |
| **事件日志** | 实时网络消息监视（protobuf 内容、`clc_Move` CSGOUserCmdPB 解析、搜索过滤、最多 5000 条） |
| **操作** | 解锁全部命令/ConVar — 原生全量遍历并移除 `FCVAR_HIDDEN \| FCVAR_DEVELOPMENTONLY \| FCVAR_DEFENSIVE` |

## 环境要求

- 已安装 [SwiftlyS2](https://github.com/swiftly-solution/swiftlys2) 框架的 CS2 专用服务器
- .NET 10.0 运行时（SwiftlyS2 已内置）
- Git 子模块支持（`vendor/s2sdk`）

## 安装

```powershell
# 1. 克隆含子模块
git clone --recursive <仓库地址>
cd CS2ServerGUI_Plugin

# 2. 构建原生伴生 DLL
build_native.bat

# 3. 构建并发布插件
dotnet publish -c Release

# 4. 部署到服务器
#    将 build/publish/CS2ServerGUI/ 复制到:
#    <CS2 根目录>/game/csgo/addons/swiftlys2/plugins/CS2ServerGUI/
```

## 配置

编辑插件目录下的 `config.jsonc`：

```jsonc
{
  "Port": 27777,
  "BindAddress": "localhost",
  "Token": "",
  "WelcomeSeen": false
}
```

## 使用方法

1. 启动已加载 SwiftlyS2 的 CS2 服务器
2. 浏览器打开 `http://localhost:27777`
3. 使用 **Tools** 菜单切换各面板
4. 使用 **Actions** 菜单解锁命令/ConVar

### 控制台命令

| 命令 | 说明 |
|---|---|
| `cs2gui_reload` | 重新加载配置文件 |
| `cs2gui_clear_events` | 清空事件日志缓冲区 |

## 架构

```
CS2 服务器进程
┌────────────────────────────────────────────┐
│  SwiftlyS2 (.NET 宿主)                     │
│  ┌────────────────────────────────────────┐│
│  │  CS2ServerGUI 插件 (C#)                ││
│  │  ┌──────────────────────────────────┐  ││
│  │  │  TcpListener HTTP (:27777)       │  ││
│  │  │  ├─ REST API (/api/*)            │  ││
│  │  │  └─ WebSocket (/ws/events)       │  ││
│  │  ├──────────────────────────────────┤  ││
│  │  │  NativeCore (P/Invoke)           │  ││
│  │  │  ├─ 网络钩子 (vtable)            │  ││
│  │  │  ├─ ConVar 枚举 (ICvar)          │  ││
│  │  │  └─ 字符串表枚举                 │  ││
│  │  ├──────────────────────────────────┤  ││
│  │  │  服务层 (ISwiftlyCore API)       │  ││
│  │  └──────────────────────────────────┘  ││
│  ├────────────────────────────────────────┤│
│  │  CS2ServerGUICore.dll (C++ 原生)       ││
│  │  ├─ CServerSideClient vtable 钩子      ││
│  │  ├─ ICvar 遍历 + 解锁                  ││
│  │  ├─ StringTable 遍历                   ││
│  │  └─ clc_Move protobuf 解析             ││
│  │  SDK: vendor/s2sdk (git 子模块)        ││
│  └────────────────────────────────────────┘│
│  SwiftlyS2 C++ 原生层                       │
└────────────────────────────────────────────┘
```

## 项目结构

```
CS2ServerGUI/
├── CS2ServerGUI.csproj
├── build_native.bat             # 原生 DLL 构建脚本
├── src/
│   ├── Plugin.cs
│   ├── Models/Models.cs
│   ├── Services/
│   │   ├── EntityBrowserService.cs
│   │   ├── PlayerService.cs
│   │   ├── StringTableViewerService.cs
│   │   ├── ConVarDumperService.cs
│   │   ├── NetMessageLoggerService.cs
│   │   ├── NativeCore.cs        # P/Invoke 封装
│   │   └── UnlockService.cs
│   └── Web/
│       └── WebServerService.cs
├── native/                      # C++ 伴生 DLL
│   ├── xmake.lua
│   └── src/core.cpp
├── vendor/
│   └── s2sdk/                   # git 子模块 (swiftly-solution/s2sdk)
├── wwwroot/
│   ├── index.html
│   ├── css/dark.css
│   └── js/app.js
└── resources/templates/
    └── config.jsonc
```

## 浏览器支持

零外部运行时依赖。HTTP 服务器完全基于 .NET 内置的 `TcpListener` + `System.Net.WebSockets`。前端采用纯 HTML/CSS/JS 实现，无框架依赖。

## 当前已知差异

- UI 形态从游戏内 Dear ImGui 改为浏览器 Web UI，这是架构级差异，不再提供原版 `gui` 命令弹窗体验。
- 实体浏览器当前基于 SwiftlyS2 反射属性，而不是原版 `CSchemaSystem` 原始字段遍历；覆盖率已很高，但并不等同于原版的底层 schema walker。

## 致谢

本项目是原版 **[CS2ServerGUI](https://github.com/Source2ZE/CS2ServerGUI)** 的 SwiftlyS2 C# 移植版。原版由 [Source2ZE](https://github.com/Source2ZE) 开发，是基于 Metamod:Source 的 C++ 插件，开创了 Counter-Strike 2 的 ImGui 调试工具集。

## 许可证

GPL-3.0-or-later — 详见 [LICENSE](LICENSE)
