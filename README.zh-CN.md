# CS2ServerGUI — SwiftlyS2 C# 插件

CS2 服务器调试与开发 GUI 工具，从原版 [Metamod:Source C++ 插件](https://github.com/Source2ZE/CS2ServerGUI) 迁移为 **SwiftlyS2 C# 插件**。

## 功能

| 面板 | 说明 |
|---|---|
| **实体浏览器** | 浏览所有游戏实体，通过 .NET 反射实时查看属性 |
| **玩家列表** | 查看所有已连接玩家 — 槽位、UserID、名称、SteamID64、连接状态 |
| **字符串表** | 查看网络字符串表及其内容 |
| **导出器** | 导出实体类 / ConVar / Command 为 JSON 或 Markdown |
| **事件日志** | 实时网络消息监视，WebSocket 推送（环形缓冲，最多 5000 条） |
| **操作** | 解锁命令和 ConVar 上的 `FCVAR_HIDDEN` / `FCVAR_DEVELOPMENT_ONLY` 标志 |

## 环境要求

- 已安装 [SwiftlyS2](https://github.com/swiftly-solution/swiftlys2) 框架的 CS2 专用服务器
- .NET 10.0 运行时（SwiftlyS2 已内置）

## 安装

```powershell
# 1. 构建插件
cd CS2ServerGUI_Plugin
dotnet publish -c Release

# 2. 复制到 SwiftlyS2 插件目录
#    <CS2 根目录>/game/csgo/addons/swiftlys2/plugins/CS2ServerGUI/
```

### 手动构建

```powershell
git clone <仓库地址>
cd CS2ServerGUI_Plugin
dotnet restore
dotnet build -c Release
dotnet publish -c Release
```

## 配置

编辑插件目录下的 `config.jsonc`：

```jsonc
{
  "Port": 27777,              // HTTP 服务器端口
  "BindAddress": "localhost",  // 设为 "0.0.0.0" 可远程访问
  "Token": "",                // 可选认证令牌（暂未强制）
  "WelcomeSeen": false        // 首次访问后自动设为 true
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

## 项目结构

```
CS2ServerGUI/
├── CS2ServerGUI.csproj
├── src/
│   ├── Plugin.cs              # 主插件 (BasePlugin)
│   ├── Models/Models.cs       # 数据传输对象
│   ├── Services/              # 业务逻辑
│   │   ├── EntityBrowserService.cs
│   │   ├── PlayerService.cs
│   │   ├── StringTableViewerService.cs
│   │   ├── ConVarDumperService.cs
│   │   ├── NetMessageLoggerService.cs
│   │   └── UnlockService.cs
│   └── Web/
│       └── WebServerService.cs  # 零依赖 HTTP + WebSocket (TcpListener)
├── wwwroot/                   # 前端 (HTML/CSS/JS)
│   ├── index.html
│   ├── css/dark.css
│   └── js/app.js
└── resources/templates/
    └── config.jsonc
```

## 架构

```
CS2 服务器进程
┌─────────────────────────────────────────┐
│  SwiftlyS2 (.NET 宿主)                  │
│  ┌─────────────────────────────────────┐│
│  │  CS2ServerGUI 插件 (C#)             ││
│  │  ┌───────────────────────────────┐  ││
│  │  │  TcpListener HTTP (:27777)     │  ││
│  │  │  ├─ REST API (/api/*)           │  ││
│  │  │  └─ WebSocket (/ws/events)      │  ││
│  │  ├───────────────────────────────┤  ││
│  │  │  服务层 (ISwiftlyCore API)    │  ││
│  │  └───────────────────────────────┘  ││
│  └─────────────────────────────────────┘│
│  SwiftlyS2 C++ 原生层                    │
│  (引擎钩子、内存操作、网络消息)           │
└─────────────────────────────────────────┘
```

## 浏览器支持

零外部运行时依赖。HTTP 服务器完全基于 .NET 内置的 `TcpListener` + `System.Net.WebSockets` 构建。

## 致谢

本项目是原版 **[CS2ServerGUI](https://github.com/Source2ZE/CS2ServerGUI)** 的 SwiftlyS2 C# 移植版。原版由 [Source2ZE](https://github.com/Source2ZE) 开发，是基于 Metamod:Source 的 C++ 插件，开创了 Counter-Strike 2 的 ImGui 调试工具集。

## 许可证

GPL-3.0-or-later — 详见 [LICENSE](LICENSE)
