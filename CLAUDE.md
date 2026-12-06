# Agent-CLI-Hud

Windows 透明任务栏悬浮状态栏组件（.NET 8 WinForms + Win32 LayeredWindow），用于实时监控 Claude Code、Codex CLI、Antigravity CLI 会话状态，以及本地时间与出口 IP/城市信息。

## Commands

| Command | Description |
|---------|-------------|
| `.\build.ps1` | 重新光栅化 SVG 图标并发布单文件 `dist/Agent-CLI-Hud.exe` |
| `.\build.ps1 -SkipIcons` | 跳过 SVG 渲染，快速编译并发布 `dist/Agent-CLI-Hud.exe` |
| `dotnet build "src/Agent-CLI-Hud.csproj" -c Release -v q --nologo` | Release 编译检查 |
| `Stop-Process -Name Agent-CLI-Hud -Force -ErrorAction SilentlyContinue; dotnet publish "src/Agent-CLI-Hud.csproj" -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o "dist" -v q --nologo` | 停止运行中实例并发布单文件 `dist/Agent-CLI-Hud.exe` |
| `.\dist\Agent-CLI-Hud.exe --demo` | 演示模式（展示 4 种状态动效） |
| `.\dist\Agent-CLI-Hud.exe --selftest ".orch/dist-test"` | 离屏自检（输出检测结果与渲染帧 PNG） |

## Architecture

```text
src/
├── Agent-CLI-Hud.csproj # net8.0-windows WinForms，嵌入 Assets/*.png，PE 图标为 Assets/app.ico
├── Program.cs         # 单实例互斥锁、--hook / --demo / --selftest 入口
├── Native.cs          # Win32 P/Invoke 与 LayeredSurface (UpdateLayeredWindow)
├── HudWindow.cs       # 无焦点、点击穿透、置底于任务栏下方的透明窗口（支持多屏与 DPI 缩放）
├── Renderer.cs        # 文字排版、中英字体回退、4 种状态动效绘制
├── Detectors.cs       # Claude / Codex / Antigravity 检测（含日志变化缓存）、--hook 原生处理与 60s 异常退出红灯
├── IpService.cs       # 复用 HttpClient 请求 ip-api.com 获取 countryCode/query/city
├── TrayApp.cs         # 系统托盘菜单、FileSystemWatcher 实时监听、15/30fps 分层帧率与开机自启
├── Config.cs          # 配置模型与持久化（%APPDATA%\Agent-CLI-Hud\config.json）与多语言文案
├── SettingsForm.cs    # 设置窗口与静态预览条（Apply 后刷新预览）
├── SelfTest.cs        # 离屏自检输出
└── Assets/            # 嵌入资源 PNG 与 app.ico
icons/                 # 源 SVG 图标（app.svg, claude.svg, chatgpt.svg, antigravity.svg）
dist/Agent-CLI-Hud.exe # 单文件发布产物
```

## Gotchas & Non-Obvious Patterns

- **图标更新流程**：`icons/*.svg` 不会在编译时自动转换。修改 SVG 后需先用 Edge headless 光栅化为 `src/Assets/*.png`（托盘与 PE 图标还需生成 `src/Assets/app.ico`），再执行 `dotnet publish` 重新打包。
- **发布文件锁定**：`dist/Agent-CLI-Hud.exe` 运行时会被系统锁定，发布前必须先关闭正在运行的 `Agent-CLI-Hud` 进程。
- **事件驱动 + 兜底刷新机制**：
  - `TrayApp` 通过 `FileSystemWatcher`（100ms 防抖）实时监听 `%APPDATA%\Agent-CLI-Hud\state\*.json`、`~/.claude/sessions/*.json`、`~/.gemini/antigravity-cli/presence/*.lock` 与 `brain/**/transcript.jsonl`，状态变化时立即更新显示。
  - `TrackedDetector.CachedFileState` 按文件路径缓存 `(Length, LastWriteTimeUtc)`，未变化的 transcript/rollout 日志跳过磁盘读取与 JSON 解析；Claude 同时识别 `sessions/<pid>.json` 的 `status == "waiting"`。
  - 每 `RefreshSeconds`（默认 30s）执行一次全量刷新，重新获取 IP 并校验进程存活与未触发 hook 的错误日志。
- **Agent Hooks 自动合并**：`AgentHooks.EnsureInstalled()` 首次启动时会自动备份并合并 `Agent-CLI-Hud.exe --hook <agent> <state>` 到 `~/.claude/settings.json` 与 `~/.codex/hooks.json`（不依赖外部 `.ps1` 脚本），可在设置窗口一键移除。
- **运行时配置与图标覆盖**：用户配置保存在 `%APPDATA%\Agent-CLI-Hud\config.json`；Agent 图标支持在 `%APPDATA%\Agent-CLI-Hud\icons\<agent>.png` 放置同名 PNG 覆盖内置资源。
