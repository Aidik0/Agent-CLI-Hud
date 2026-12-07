# Agent-CLI-Hud

**Status:** Active (Windows .NET 8 WinForms + Win32 LayeredWindow)  
**Output:** `dist/Agent-CLI-Hud.exe`（单文件自包含资源打包）

## 核心功能模块
- **透明任务栏悬浮条** (`HudWindow.cs`, `Native.cs`, `Renderer.cs`)：无焦点、点击穿透，支持多屏、DPI 缩放与 4 种状态动效。
- **实时状态检测** (`Detectors.cs`, `ExtraDetectors.cs`, `ExtraHooks.cs`)：覆盖 Claude、Codex、Antigravity、Grok、Kimi、Pi、OMP、Copilot 共 8 个 CLI。
- **声音通知** (`SoundPlayer.cs`, `sounds/*.mp3`)：
  - `sounds/` 下 3 个默认 `.mp3` 作为 `EmbeddedResource` 打包进 exe，运行时自动释放到 `%APPDATA%\Agent-CLI-Hud\sounds\`。
  - 使用 `mfplay.dll` (`MFPCreateMediaPlayer`) 在专用 STA 线程播放；**不能用 WinMM `mciSendString`**（在本机对 MP3 返回错误 `277`）。
  - 仅在已追踪会话发生状态转换时触发（`Working→Free` 经 1.5s 静默防抖后播 `done`，`→Waiting` 立即播 `stop`，`→Error` 立即播 `error`），首次发现会话静默。
  - 设置窗口「声音通知」页支持自定义路径、**▶ 播放** 试听、恢复默认与一键静音（静音开关仅放设置窗口，不放托盘菜单）。

## 编译与发布注意事项
- 在受限沙箱中 `dotnet build` / `dotnet publish` 需加 `--no-restore`（避免读取 `%APPDATA%\NuGet\NuGet.Config` 权限受阻）。
- 发布 `dist/Agent-CLI-Hud.exe` 前必须先结束正在运行的 `Agent-CLI-Hud` 进程（否则文件被锁定）。
- 发布后可用 `.\dist\Agent-CLI-Hud.exe --selftest ".orch/dist-test"` 做离屏自检。
