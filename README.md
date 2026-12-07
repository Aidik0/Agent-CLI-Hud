![PreviewDemo](docs/PreviewDemo.webp)

# Agent-CLI-Hud

## 项目介绍（除这部分其他都是AI产出的，确定不看吗^\_^）

- **人们常常一边用Coding Agent CLI，一边做技术调研或其他coding以外的工作，导致Agent长期搁置未被答复，而浪费缓存命中时效，长期任务被中断而不知，需要分精力注意力频繁回头查看Agent工作状态**
- **如果做一个状态监控悬浮组件，这样又会影响视觉美观，像是安卓手机的悬浮挂件一样，很不雅**
- **很多在A\\非支持地区使用的用户，为了使用A\\的产品，更改时区，导致查看时间需要人脑换算，使用代理IP，导致担忧代理失效或流量直连**
- **为解决这一系列场景难题，Agent-CLI-Hud给出了新的解决方案——Windows系统任务栏显示以上关心的信息。不占用显示屏幕任何有用有价值的空间，旨在利用屏幕唯一未被开发的显示空间**——将轻量级透明悬浮状态栏嵌入系统任务栏下方，实时显示 **Claude Code**、**Codex CLI**、**Antigravity CLI**、**Grok CLI**、**Kimi Code**、**Pi**、**Oh My Pi**、**GitHub Copilot CLI** 的工作状态，以及系统时间加减x小时后的肉身地区时间（洛杉矶时间+16h=北京时间），出口 IP / 城市信息（如果代理失效或直连将显示为红色字体），每隔x秒刷新所有信息,。

---

## 项目依赖

在直接运行发行版 `Agent-CLI-Hud.exe` 前，请确保系统已安装以下依赖：

1. **Windows 10 / Windows 11 (x64)**
2. [**.NET 8 Desktop Runtime (x64)**](https://dotnet.microsoft.com/download/dotnet/8.0)（必需）
   - 发行版采用依赖框架的单文件打包（约 427 KB），未安装 .NET 8 桌面运行时将无法启动。
3. **透明任务栏工具**（必需）
   - 本程序窗口置底于系统任务栏下方；若任务栏不透明，HUD 内容会被完全遮挡。推荐在 Microsoft Store 免费安装 [**TranslucentTB**](https://apps.microsoft.com/detail/9pf4kz2vn4w9?launch=true&mode=full&hl=en-US&gl=US&ocid=bingwebsearch)（或使用 ExplorerPatcher 等开启任务栏全透明）。

---

## 快速开始

### 使用发行版（推荐）

1. 确认已安装上述 **项目依赖**（.NET 8 Desktop Runtime + TranslucentTB 等透明任务栏）。
2. 从 Releases 下载 `Agent-CLI-Hud.exe`，建议放入固定文件夹（例如 `D:\Tools\Agent-CLI-Hud\`），避免放在临时目录后移动导致 Hook 路径失效。
3. 双击运行 `Agent-CLI-Hud.exe`（若弹出 Windows SmartScreen 提示，点击 **更多信息 → 仍要运行**）。
4. 程序不会占用任务栏标签，可在系统托盘（右下角隐藏图标）右键点击 **Agent-CLI-Hud** 图标：
   - 打开 **设置** 调整任务栏显示位置（任务栏最左 / 任务栏居中 / 状态栏左边）、字体、尺寸与实时预览。
   - 左键点击托盘图标可快速显示/隐藏 HUD。

---

## 功能特性

- **零屏幕空间占用**：点击穿透、置底于透明任务栏下方，不遮挡任何工作窗口，支持多显示器、全屏自动隐藏与资源管理器重启恢复。
- **实时状态推送 + 轻量兜底**：通过内置 `--hook` / 扩展观察器、`FileSystemWatcher` 毫秒级响应状态变化，配合 3 秒轻量文件属性（`mtime/length`）轮询与 PID 启动时间校验，实时捕获 8 大 Agent CLI 的工作、等待批准/选择与异常报错状态，并按自定义间隔（默认 30 秒）全量刷新 IP 与进程存活状态。
- **状态声音提示**：
  - 仅在已追踪会话发生状态转换时播报通知音频（`Working → Free` 经 1.5 秒防抖确认后播放完成提示、`→ Waiting` 立即播放等待提示、`→ Error` 立即播放异常提示）；HUD 刚启动或 Agent CLI 刚启动时保持静默，不播放音频。
  - 默认内置 `notification_done.mp3`、`notification_stop.mp3`、`notification_error.mp3`（首次运行自动释放到 `%APPDATA%\Agent-CLI-Hud\sounds\`），通过 Windows Media Foundation 原生播放。
  - 支持在**设置 → 声音通知**中分别自定义 3 种状态的音频文件（`.mp3` / `.wav` / `.wma`）、点击 **▶ 播放** 试听、恢复默认或开启**一键静音**。
- **四种状态动效**：
  - `Free`：绿色光晕扩散圆形
  - `Working`：8 点彩虹顺时针慢转 + 呼吸脉动
  - `Waiting`：橙色圆角正方形缓慢旋转
  - `Error`：红色呼吸发光圆形（进程异常退出时保留 60 秒）
- **IP 与城市显示**：请求 `ip-api.com` 获取 `countryCode`、`query`、`city`，按国家代码着色（默认 US 蓝 / CN 红 / 其他白）。
- **托盘与可视化设置**：支持显示位置切换（任务栏最左 / 居中 / 状态栏左边）、主/备用字体任意子串检索、字体加粗、描边、各元素 px 尺寸/间距、`-24~+24` 小时偏移、DPI 与百分比缩放、中/英文切换、开机自启，以及带调色板和 Agent 显隐开关的实时预览区。

---

## Build from Source / 从源码编译

```powershell
# 1. 可选：当你修改了 icons/*.svg 后，先运行构建脚本同步 PNG/ICO 并打包
.\build.ps1

# 仅修改 C# 代码时可跳过图标渲染快速打包
.\build.ps1 -SkipIcons

# 2. 直接运行
.\dist\Agent-CLI-Hud.exe

```

---

## CLI Hooks Notice / 关于 CLI Hooks

首次运行（非 `--demo` 模式）时，Agent-CLI-Hud 会自动为本机已安装的 CLI 写入实时状态 Hook 或观察器插件（修改现有配置前会在同目录生成 `.agent-cli-hud.bak` 备份）：

- **Claude Code**：`~/.claude/settings.json`（含 `Elicitation` / `PermissionRequest` / `Notification` / `StopFailure` 等）
- **Codex CLI**：`~/.codex/hooks.json`
- **Antigravity CLI**：`~/.gemini/config/hooks.json`（以独立 `"agent-cli-hud"` 分组写入 `PreInvocation` / `PostInvocation` / `PreToolUse` / `PostToolUse` / `Stop`，不覆盖原有配置）
- **Grok CLI**：`~/.grok/hooks/agent-cli-hud.json`
- **Kimi Code**：`~/.kimi-code/config.toml`
- **GitHub Copilot CLI**：`~/.copilot/hooks/agent-cli-hud.json`
- **Pi / Oh My Pi**：`~/.pi/agent/extensions/agent-cli-hud.ts`、`~/.omp/agent/extensions/agent-cli-hud.ts`

所有 Hook 回调均通过 `Agent-CLI-Hud.exe --hook <agent> <state>` 原生执行，不依赖外部 PowerShell 脚本。如需移除，可在**设置 → 常规 → CLI Hooks** 中点击 **移除 CLI Hooks** 一键清理。

---

## Custom Icons, Sounds & Config / 自定义图标、音频与配置

- 配置文件路径：`%APPDATA%\Agent-CLI-Hud\config.json`
- 运行时状态目录：`%APPDATA%\Agent-CLI-Hud\state\`
- 默认通知音频目录：`%APPDATA%\Agent-CLI-Hud\sounds\`（首次启动自动释放 `notification_done.mp3`、`notification_stop.mp3`、`notification_error.mp3`，也可在设置中指向任意音频路径）
- 如需覆盖内置 Agent 图标，可将 128×128 PNG 放入 `%APPDATA%\Agent-CLI-Hud\icons\`（`claude.png`、`chatgpt.png`、`antigravity.png` 等）。

## License

[MIT](LICENSE)