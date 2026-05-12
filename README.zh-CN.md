# CS2ServerGUI_SW2 — SwiftlyS2 纯 C# 插件

CS2 服务器调试与开发 GUI 工具，从原版 [Metamod:Source C++ 插件](https://github.com/Source2ZE/CS2ServerGUI) 迁移为 **SwiftlyS2 纯 C# 插件**。

> **SW2** = **S**wiftly **S**2。本项目已移除原 C++ 伴生 DLL，全部功能通过 SwiftlyS2 框架 API 和上游合入的 raw net message hook 实现。

![截图](https://raw.githubusercontent.com/nicedayzhu/CS2ServerGUI_SW2/master/web_img.png)

## 功能

| 面板 | 说明 |
|---|---|
| **事件日志** | 实时捕获**全部**网络消息（入站+出站）— protobuf DebugString 可读内容、搜索过滤、暂停、环形缓冲（5000 条） |
| **实体浏览器** | 浏览所有游戏实体 — Schema 属性查看（精确偏移量、`[net]` 网络标记、嵌套钻取） |
| **玩家列表** | 查看已连接玩家 — 槽位、UserID、名称、SteamID64、连接状态 |
| **字符串表查看器** | 浏览网络字符串表及其内容 |
| **导出器** | 导出实体类 / ConVar / Command 为 JSON 或 Markdown |
| **操作** | 解锁全部命令/ConVar — 移除 `FCVAR_HIDDEN \| FCVAR_DEVELOPMENTONLY \| FCVAR_DEFENSIVE` |

## 架构

无 C++ 伴生 DLL — 全部功能通过 SwiftlyS2 API 和上游合入的 raw net message hook 实现。

```
CS2 服务器进程
┌────────────────────────────────────────┐
│  SwiftlyS2 (.NET 宿主)                 │
│  ┌────────────────────────────────────┐ │
│  │  CS2ServerGUI_SW2 插件 (C#)        │ │
│  │  ┌──────────────────────────────┐  │ │
│  │  │  TcpListener HTTP (:27777)   │  │ │
│  │  │  ├─ REST API (/api/*)        │  │ │
│  │  │  └─ WebSocket (/ws/events)   │  │ │
│  │  ├──────────────────────────────┤  │ │
│  │  │  服务层 (ISwiftlyCore API)   │  │ │
│  │  │  ├─ Raw 网络钩子            │  │ │
│  │  │  ├─ 实体/玩家查询           │  │ │
│  │  │  ├─ ConVar/Command 枚举     │  │ │
│  │  │  └─ 字符串表查看器          │  │ │
│  │  └──────────────────────────────┘  │ │
│  └────────────────────────────────────┘ │
│  SwiftlyS2 C++ 原生层                   │
└────────────────────────────────────────┘
```

## 项目结构

```
CS2ServerGUI_SW2/
├── CS2ServerGUI.csproj
├── build_and_deploy.bat
├── src/
│   ├── Plugin.cs                     # 入口，raw net hooks，游戏事件
│   ├── Models/Models.cs              # 数据模型
│   ├── Services/
│   │   ├── EntityBrowserService.cs   # Schema 字段遍历
│   │   ├── PlayerService.cs          # 玩家查询
│   │   ├── StringTableViewerService.cs
│   │   ├── ConVarDumperService.cs    # ConVar/Command 枚举
│   │   ├── NetMessageLoggerService.cs # 环形缓冲事件日志
│   │   └── UnlockService.cs          # 解锁功能
│   └── Web/
│       └── WebServerService.cs       # 内置 HTTP + WebSocket 服务
├── wwwroot/
│   ├── index.html
│   ├── css/dark.css
│   └── js/app.js
└── resources/templates/
    └── config.jsonc
```

## 环境要求

- 已安装 [SwiftlyS2](https://github.com/swiftly-solution/swiftlys2) 框架的 CS2 专用服务器
- .NET 10.0 SDK（仅源码构建时需要）

## 快速开始

```powershell
# 编辑 build_and_deploy.bat 中的 CS2_SERVER_PATH，然后：
.\build_and_deploy.bat
```

或手动：

```powershell
dotnet publish CS2ServerGUI.csproj -c Release
# 将 build/publish/CS2ServerGUI/ 复制到：
#   <cs2>/game/csgo/addons/swiftlys2/plugins/CS2ServerGUI/
```

## 使用方法

1. 启动已加载 SwiftlyS2 的 CS2 服务器
2. 浏览器打开 `http://localhost:27777`
3. 如配置了 Token，加 `?token=你的密码`
4. 使用 **Tools** 菜单切换各面板
5. 使用 **Actions** 菜单解锁命令/ConVar

### 控制台命令

| 命令 | 说明 |
|---|---|
| `cs2gui_reload` | 重新加载配置文件 |
| `cs2gui_clear_events` | 清空事件日志缓冲区 |
| `cs2gui_open` | 显示 Web UI 地址 |

### 配置

首次运行自动从模板复制 `config.jsonc` 到插件目录：

```jsonc
{
  "Port": 27777,
  "BindAddress": "localhost",
  "Token": "",
  "WelcomeSeen": false
}
```

| 字段 | 说明 |
|---|---|
| `Port` | Web 服务端口 |
| `BindAddress` | `localhost` 仅本机，`0.0.0.0` 允许局域网访问 |
| `Token` | 访问密码，空字符串则不校验 |

## 浏览器支持

零外部运行时依赖。HTTP 服务器基于 .NET 内置 `TcpListener` + `System.Net.WebSockets`。前端纯 HTML/CSS/JS，无框架依赖。

## 与原版的差异

| | 原版 CS2ServerGUI | CS2ServerGUI_SW2 |
|---|---|---|
| **语言** | C++20 | C# (.NET 10) |
| **加载器** | Metamod:Source (`ISmmPlugin`) | SwiftlyS2 (`BasePlugin`) |
| **GUI** | Dear ImGui + DirectX 9 (Win32) | HTTP + Web 浏览器 |
| **网络钩子** | SourceHook vtable 修补 | SwiftlyS2 raw net message hook（上游 PR） |
| **构建** | xmake | 仅 `dotnet build` |
| **部署** | `csgo/addons/metamod/` | `csgo/addons/swiftlys2/plugins/CS2ServerGUI/` |
| **平台** | 仅 Windows | SwiftlyS2 支持的任意平台 |

## 致谢

- **[Poggu / Source2ZE](https://github.com/Source2ZE)** — 原版 CS2ServerGUI 作者。
  本项目的 `FilterMessage` / `SendNetMessage` vtable hook 架构和基于 `bf_read` 的 `CCLCMsg_Move` 解析（`ReadPBFromBuffer`）均直接受原版启发。
- **[SwiftlyS2](https://github.com/swiftly-solution/swiftlys2)** — 本项目的运行框架。

## 许可证

GPL-3.0-or-later — 详见 [LICENSE](LICENSE)
