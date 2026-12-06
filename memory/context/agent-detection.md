# Agent 状态检测上下文

> 完整调研数据见 `docs/agent-state-detection-research.md`。

## 三层实时融合机制
1. **第一层（毫秒级推送）**：Hooks / 扩展观察器原子写入 `%APPDATA%\Agent-CLI-Hud\state\<agent>-<sid>.json`。
2. **第二层（事件流补盲 + 3s 兜底）**：`FileSystemWatcher`（100ms 防抖）+ `TrayApp._statPoll`（3 秒 `stat-only` 轻量检查 `(Length, LastWriteTimeUtc)`）。
3. **第三层（进程与锁校验）**：PID 存活 + `procStart` 防 PID 复用 + 非阻塞文件锁探测。

## 各 CLI 关键坑点速记
- **Claude Code**：`Notification(idle_prompt)` 是闲置提示不能算 `Waiting`；需补 `Elicitation`/`ElicitationResult` 与 JSONL 未闭环 `AskUserQuestion`；需过滤 TRAE/Devin 导入触发的 Hook；用 `procStart` 防 PID 复用。
- **Codex CLI**：`0.174.0` 无 `StopFailure` / `Notification` Hook；需通过 `rollout-*.jsonl` 识别 `turn_aborted`（`interrupted` 为 `Free`，其他为 `Error`）并按 `call_id` 匹配未闭环 `request_user_input`。
- **Antigravity (`agy`)**：`presence/*.lock` 进程退出后会残留，必须用 OS 文件锁探测；无 `Notification` Hook，Waiting 靠未闭环 `PLANNER_RESPONSE.tool_calls`（`ask_question` 等）推断，`CANCELED` 视为 `Free`。
- **Kimi Code**：优先读 `wire.jsonl`（避免被同目录其他 `.jsonl` 覆盖）；识别 `StepInterrupted` 与 `StepRetry`。
- **Grok CLI**：`turn_completed` 需区分 `cancelled` (`Free`) 与 `error` (`Error`)；全局 Hooks 装入 `~/.grok/hooks/agent-cli-hud.json`。
- **Pi / OMP**：JSONL 不记录 `ui_prompt_*`；Pi 扩展需按 `turnInFlight` 门控 `ui_prompt_start`/`end`；OMP 需监听 `tool_approval_*`/`plan_review_*` 并过滤 `ctx.agentKind === "sub"`。
- **Copilot CLI**：补充 `errorOccurred` Hook 与 `events.jsonl` 的 `session.error`，注意缓存命中时保留 `ended` 状态。
