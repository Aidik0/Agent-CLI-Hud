# Agent-CLI-Hud

Windows 透明任务栏悬浮状态栏组件（.NET 8 WinForms + Win32 LayeredWindow），用于实时监控 Claude Code、Codex CLI、Antigravity CLI、Grok、Kimi、Pi、OMP、Copilot 会话状态，以及本地时间与出口 IP/城市信息。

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
├── Agent-CLI-Hud.csproj # net8.0-windows WinForms，嵌入 Assets/*.png 与 ../sounds/*.mp3，PE 图标为 Assets/app.ico
├── Program.cs         # 单实例互斥锁、--hook / --demo / --selftest 入口
├── Native.cs          # Win32 P/Invoke 与 LayeredSurface (UpdateLayeredWindow)
├── HudWindow.cs       # 无焦点、点击穿透、置底于任务栏下方的透明窗口（支持多屏与 DPI 缩放）
├── Renderer.cs        # 文字排版、中英字体回退、4 种状态动效绘制
├── Detectors.cs       # Claude / Codex / Antigravity 检测（含日志变化缓存）、--hook 原生处理与 60s 异常退出红灯
├── ExtraDetectors.cs  # Grok / Kimi / Pi / OMP / Copilot 检测
├── ExtraHooks.cs      # Grok / Kimi / Pi / OMP / Copilot 实时 Hook 与观察器插件安装
├── SoundPlayer.cs     # Media Foundation (mfplay.dll) 音频播放与内置默认 MP3 释放
├── IpService.cs       # 复用 HttpClient 请求 ip-api.com 获取 countryCode/query/city
├── TrayApp.cs         # 系统托盘菜单、FileSystemWatcher + 3s stat 兜底、15/30fps 分层帧率与开机自启
├── Config.cs          # 配置模型与持久化（%APPDATA%\Agent-CLI-Hud\config.json）与多语言文案
├── SettingsForm.cs    # 设置窗口（含声音通知与一键静音）与静态预览条
├── SelfTest.cs        # 离屏自检输出
└── Assets/            # 嵌入资源 PNG 与 app.ico
sounds/                # 默认通知音频（notification_done.mp3, notification_stop.mp3, notification_error.mp3）
icons/                 # 源 SVG 图标（app.svg, claude.svg, chatgpt.svg, antigravity.svg）
docs/                  # 调研与对照分析文档（agent-state-detection-research.md）
dist/Agent-CLI-Hud.exe # 单文件发布产物
```

## Gotchas & Non-Obvious Patterns

- **图标更新流程**：`icons/*.svg` 不会在编译时自动转换。修改 SVG 后需先用 Edge headless 光栅化为 `src/Assets/*.png`（托盘与 PE 图标还需生成 `src/Assets/app.ico`），再执行 `dotnet publish` 重新打包。
- **发布文件锁定**：`dist/Agent-CLI-Hud.exe` 运行时会被系统锁定，发布前必须先关闭正在运行的 `Agent-CLI-Hud` 进程。
- **事件驱动 + 兜底刷新机制**：
  - `TrayApp` 通过 `FileSystemWatcher`（100ms 防抖）实时监听 `state/*.json` 及各 CLI 会话/日志目录（Claude/Antigravity/Grok/Kimi/Pi/OMP/Copilot），并辅以 3s 轻量 `stat-only` `_statPoll` 兜底。
  - `TrackedDetector.CachedFileState` 按文件路径缓存 `(Length, LastWriteTimeUtc)`，未变化的 transcript/rollout 日志跳过磁盘读取与 JSON 解析；Claude 识别 `sessions/<pid>.json` `status == "waiting"` 及未闭环 `AskUserQuestion`，Antigravity 对未闭环 `tool_calls`（如 `run_command`/`edit_file`/`ask_question`）在静默 4s 后识别为 `Waiting`。
  - 每 `RefreshSeconds`（默认 30s）执行一次全量刷新，重新获取 IP 并校验进程存活与未触发 hook 的错误日志。
- **Agent Hooks 自动合并**：`AgentHooks.EnsureInstalled()` 首次启动时会自动备份并合并 `Agent-CLI-Hud.exe --hook <agent> <state>` 到 `~/.claude/settings.json` 与 `~/.codex/hooks.json`，并由 `ExtraHooks` 安装 Antigravity (`~/.gemini/config/hooks.json` 独立 `"agent-cli-hud"` 分组) / Grok / Kimi / Pi / OMP / Copilot 监听，可在设置窗口一键移除。
- **运行时配置与资源覆盖**：用户配置保存在 `%APPDATA%\Agent-CLI-Hud\config.json`；默认通知音频释放在 `%APPDATA%\Agent-CLI-Hud\sounds\`；Agent 图标支持在 `%APPDATA%\Agent-CLI-Hud\icons\<agent>.png` 放置同名 PNG 覆盖内置资源。
- **沙箱编译**：受限沙箱下 `dotnet build` / `dotnet publish` 需加 `--no-restore`。

## Memory Hot Cache

| Term / Project | Meaning |
|----------------|---------|
| **done / stop / error** | 声音映射：`Working→Free` (1.5s 防抖) / `→Waiting` / `→Error`（首次发现静默） |
| **MFP** | `mfplay.dll` (`MFPCreateMediaPlayer`)，替代报错 277 的 WinMM MCI |
| **agy / omp** | Antigravity CLI / Oh My Pi |
| **agent-hud-open** | `AgentHudProject/agent-hud-open`，状态检测对照参考仓 |

- **Preferences**：一键静音开关仅放在设置窗口（不放托盘右键菜单）；音频设置页提供自定义路径、`▶ 播放` 试听与恢复默认。
- → Full glossary & deep context: `memory/glossary.md`, `memory/projects/agent-cli-hud.md`, `memory/context/agent-detection.md`
