# Glossary

`Agent-CLI-Hud` 项目内部术语、缩写、状态定义与 CLI 代号速查。

## 状态与声音映射
| 术语 | 含义 | 触发 / 声音通知 |
|------|------|----------------|
| **Free** | 空闲状态 | `Working → Free` 播放 `notification_done.mp3`（首次发现会话静默） |
| **Working** | 工作中（推理 / 工具调用中） | 不播放音频；由 `UserPromptSubmit` / `PreToolUse` / 日志活跃驱动 |
| **Waiting** | 等待用户批准权限或选择选项 | 非 `Waiting → Waiting` 播放 `notification_stop.mp3` |
| **Error** | 网络 / 额度 / API 报错或异常退出 | 非 `Error → Error` 播放 `notification_error.mp3` |
| **Ghost Error** | `Working`/`Waiting` 会话进程意外消失 | `TrackedDetector` 生成 60s 红色 `Error` 残留条目 |

## CLI 代号与目录
| 代号 | 全称 | 数据目录 / 关键标识 |
|------|------|---------------------|
| **claude** | Claude Code | `~/.claude/sessions/<pid>.json`, `~/.claude/projects/**/*.jsonl` |
| **codex** | OpenAI Codex CLI | `~/.codex/sessions/YYYY/MM/DD/rollout-*.jsonl`, `thread_history_1.sqlite` |
| **agy** | Antigravity CLI | `~/.gemini/antigravity-cli/presence/*.lock`, `brain/**/transcript.jsonl` |
| **grok** | Grok CLI (Grok Build) | `~/.grok/sessions/*/*/updates.jsonl`, `~/.grok/hooks/*.json` |
| **kimi** | Kimi Code CLI | `~/.kimi-code/sessions/**/wire.jsonl`, `locks/sessions/*.lock` |
| **pi** | Pi (`@earendil-works/pi-coding-agent`) | `~/.pi/agent/sessions/**/*.jsonl`, `extensions/agent-cli-hud.ts` |
| **omp** | Oh My Pi | `~/.omp/agent/sessions/**/*.jsonl`, `extensions/agent-cli-hud.ts` |
| **copilot** | GitHub Copilot CLI | `~/.copilot/session-state/*/events.jsonl`, `hooks/agent-cli-hud.json` |

## 技术缩写
| 缩写 | 含义 | 说明 |
|------|------|------|
| **HUD** | Head-Up Display | 任务栏透明悬浮状态栏 (`HudWindow`) |
| **MFP** | Media Foundation Play (`mfplay.dll`) | `MFPCreateMediaPlayer`，替代在本机返回错误 277 的 WinMM MCI |
| **agent-hud-open** | 参考开源项目 | 克隆在 `AgentHudProject/agent-hud-open`，用于对照状态检测方案 |
