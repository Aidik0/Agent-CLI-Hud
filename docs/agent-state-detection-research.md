# AI Agent CLI 状态检测调研与对照分析报告

> 调研日期：2026-12-06  
> 调研范围：Claude Code、Codex CLI、Antigravity CLI (`agy`)、Kimi Code、Grok CLI、Pi (`pi-coding-agent`)、Oh My Pi (`omp`)、GitHub Copilot CLI  
> 对照项目：`AgentHudProject/agent-hud-open`（`github.com/jazzenchen/agent-hud-open`） vs `Agent-CLI-Hud`（`src/`）

---

## 1. 各 Agent CLI 状态事件与日志机制

### 1.1 Claude Code (`2.1.332`)
- **工作状态 (Working)**
  - Hooks (`~/.claude/settings.json`)：`UserPromptSubmit`、`PreToolUse`、`PostToolUse`、`SubagentStart`/`SubagentStop`。
  - 会话注册表 (`~/.claude/sessions/<pid>.json`)：`status: "busy"`，`procStart`、`pid`、`sessionId`。
  - 日志 (`~/.claude/projects/<slug>/<sessionId>.jsonl`)：`type: "api-request"`、`type: "assistant"` (`stop_reason: "tool_use"`)。
- **等待状态 (Waiting：权限审批 / 选项选择 / Elicitation)**
  - Hooks：`PermissionRequest`（同步弹窗前）、`Elicitation` / `ElicitationResult`（MCP 表单交互）、`Notification`（`notification_type`: `"permission_prompt"` / `"elicitation_dialog"`）。
  - 会话注册表：`status: "waiting"` 或 `waitingFor` 非空。
  - 日志：最后一条 `assistant` 含 `tool_use`（如 `AskUserQuestion`），且尚未出现匹配的 `user` `tool_result`。
  - **注意陷阱**：`Notification(idle_prompt)` 是回合结束后 ~60s 的闲置提示，**不是**等待用户批准/选择。
- **报错状态 (Error：网络 / 额度 / API 错误)**
  - Hook：`StopFailure`（`error`: `rate_limit`、`billing_error`、`server_error`、`authentication_failed` 等）。
  - 日志：`isApiErrorMessage: true`、`apiError: "connection_failed"`、`error: "server_error"`、`streamCutCause: "stale_connection"`。
- **已知盲区**：`--bare` 启动模式跳过 `settings.json` Hooks；其他工具（如 TRAE/Devin）可能导入并触发 `~/.claude/settings.json` 中的 Hook。

### 1.2 Codex CLI (`0.174.0`)
- **工作状态 (Working)**
  - Hooks (`~/.codex/hooks.json`)：`UserPromptSubmit`、`PreToolUse`、`PostToolUse`。
  - Rollout 日志 (`~/.codex/sessions/YYYY/MM/DD/rollout-*.jsonl`)：`event_msg` (`task_started` / `turn_started`)。
  - SQLite (`~/.codex/thread_history_1.sqlite`)：`thread_turns.status = 'inProgress'`。
- **等待状态 (Waiting)**
  - Hook：`PermissionRequest`。
  - Rollout 日志：`event_msg` (`exec_approval_request`、`apply_patch_approval_request`、`request_user_input`)；或 `response_item` 中未闭环的 `function_call(request_user_input)`。
  - App-Server 协议：`ThreadStatus.activeFlags` (`waitingOnApproval` / `waitingOnUserInput`)。
- **报错状态 (Error)**
  - **无 `StopFailure` Hook**。
  - Rollout 日志：`event_msg` (`error`、`stream_error`、`turn_aborted`)。
  - SQLite (`thread_history_1.sqlite`)：`thread_turns.status = 'failed'`，含 `error_json`（`CodexErrorInfo`: `rateLimitExceeded`、`usageLimitExceeded`、`httpConnectionFailed`、`serverOverloaded` 等）。
- **已知盲区**：`0.174.0` 尚无 `Notification` / `AskUserQuestion` / `StopFailure` Hook；`Interrupt` Hook 超时仅 1–3s；非托管 Hook 受 `/hooks` 信任限制。

### 1.3 Antigravity CLI (`agy`)
- **工作状态 (Working)**
  - 锁文件：`~/.gemini/antigravity-cli/presence/<id>.lock`（活跃进程持有 OS 强制文件锁 `LockFileEx`；退出后文件仍残留但锁释放）。
  - SQLite：`conversation_summaries.db` (`CASCADE_RUN_STATUS_RUNNING`, `not_fully_idle = 1`)。
  - 日志 (`~/.gemini/antigravity-cli/brain/<id>/.system_generated/logs/transcript.jsonl`)：`USER_INPUT`、`PLANNER_RESPONSE`、`GENERIC` (`status: "RUNNING" | "DONE"`)。
  - Hooks (`~/.gemini/config/hooks.json`)：`SessionStart`、`PreInvocation`、`PreToolUse`、`PostToolUse`、`PostInvocation`、`Stop`（仅 `command` 类型）。
- **等待状态 (Waiting)**
  - **无 `Notification` / `PermissionRequest` Hook，DB 与日志中也无显式 `WAITING` 状态**。
  - 在 `transcript.jsonl` 中表现为最后一条是 `PLANNER_RESPONSE(status: "DONE")` 且 `tool_calls` 含 `ask_question`（或待审批工具），且后续 `GENERIC` 工具结果尚未写入。
- **报错状态 (Error)**
  - 日志：`type: "ERROR_MESSAGE"`（含 `error` 字符串）或 `status: "ERROR"`。
  - `Stop` Hook：`terminationReason: "ERROR"` / `"MAX_TOKEN_BUDGET_EXCEEDED"`。

### 1.4 Kimi Code (`kimi` / `kimi-code`)
- **工作状态 (Working)**：Hooks (`UserPromptSubmit` / `PreToolUse` / `PostToolUse`)；`wire.jsonl` (`TurnBegin`、`StepBegin`、`ToolCall`、`turn.prompt`)；`locks/sessions/*.lock`。
- **等待状态 (Waiting)**：Hooks (`PermissionRequest`、`Notification`)；`wire.jsonl` (`ApprovalRequest` / `QuestionRequest` / `interaction.request` 直到 `ApprovalResponse` / `interaction.resolved`)。
- **报错状态 (Error)**：`wire.jsonl` 中的 `StepInterrupted`、`StepRetry`（含 429 `rate_limit_reached_error`）、`turn.ended` 含 `error`。
- **已知盲区**：部分版本 429 退避重试在 TUI 表现为假死转圈；异常中断时可能省略 `TurnEnd`。

### 1.5 Grok CLI (`grok` / Grok Build)
- **工作状态 (Working)**：Hooks (`UserPromptSubmit` / `PreToolUse` / `PostToolUse`)；`updates.jsonl` (`_x.ai/session/update`: `tool_call`、`user_message_chunk`)。
- **等待状态 (Waiting)**：Hooks (`Notification`、`PreToolUse`、`PermissionDenied`)。
- **报错状态 (Error)**：Hooks (`StopFailure`、`PostToolUseFailure`)；`updates.jsonl` `turn_completed.stop_reason`。
- **已知盲区**：项目级 `.grok/hooks/*.json` 受 `/hooks-trust` 限制，应写入全局 `~/.grok/hooks/`。

### 1.6 Pi (`@earendil-works/pi-coding-agent`) & Oh My Pi (`omp`)
- **Pi**：
  - Working：`pi.on` (`agent_start`、`turn_start`、`tool_execution_start`、`agent_settled`)；JSONL `stopReason: "toolUse"`。
  - Waiting：`ui_prompt_start` / `ui_prompt_end` (`kind`: `select`/`confirm`/`input`)；OSC 7501 (`ProgramStatus`)。**JSONL 不记录 `ui_prompt_*` 与 `auto_retry_*`**，且 `ui_prompt_start` 在闲置弹窗（如 `/model`）时也会触发，需按 turn-in-flight 过滤。
  - Error：`stopReason: "error" | "aborted"`、`auto_retry_start` / `auto_retry_end`。
- **Oh My Pi (`omp`)**：
  - Working：`agent_start`、`tool_execution_start`、`agent_end` (`willContinue`)。
  - Waiting：`tool_approval_requested` / `resolved`、`plan_review_requested` / `resolved`、`ask` 工具。
  - Error：`stopReason: "error"` + `errorMessage`。
  - **已知盲区**：必须过滤 `ctx.agentKind === "sub"` 的子代理事件。

### 1.7 GitHub Copilot CLI (`copilot`)
- **工作状态 (Working)**：Hooks (`userPromptSubmitted` / `preToolUse` / `postToolUse` / `agentStop`)；`events.jsonl` (`user.message` / `assistant.turn_start` / `session.idle`)。
- **等待状态 (Waiting)**：`permissionRequest` Hook、`ask_user` 工具。
- **报错状态 (Error)**：`errorOccurred` Hook（含 `errorContext` / `recoverable`）；`events.jsonl` 中的 `session.error`。
- **已知盲区**：`permissionRequest` 在规则自动放行前触发；崩溃时 `events.jsonl` 不会补写 `session.idle`。

---

## 2. 实时准确获取方案：三层信号融合

1. **第一层（毫秒级推送）**：Lifecycle Hooks + 扩展观察器，原子写 `.tmp` -> 覆盖 `%APPDATA%\Agent-CLI-Hud\state\<agent>-<sid>.json`。
2. **第二层（日志补盲）**：`FileSystemWatcher`（100ms 防抖）+ 3–5 秒轻量 `stat-only` (`(len, mtime)`) 兜底轮询，捕获 Hook 未覆盖的日志事件（如 Claude `AskUserQuestion`、Antigravity `ask_question` / `ERROR_MESSAGE`、Copilot `session.error`、Kimi `StepInterrupted`）。
3. **第三层（进程与锁校验）**：PID 存活 + `procStart` 防复用校验 + 非阻塞文件锁探测，进程退出即结算挂起状态。

---

## 3. 对照 `AgentHudProject/agent-hud-open` 的核心差异与改进计划

| 对比维度 | `agent-hud-open` | `Agent-CLI-Hud` 现状 | 本次改进计划 |
| :--- | :--- | :--- | :--- |
| **Claude 等待/Hook** | 支持 `AskUserQuestion` JSONL 识别、`Elicitation` Hook、`procStart` 防 PID 复用、过滤导入 Hook | 仅靠 `Notification` Hook 与 `sessions/<pid>.json` | 1. 增加 `Elicitation`/`ElicitationResult` Hook<br>2. 在 `ClaudeDetector` 增加 `AskUserQuestion` 未闭环检测<br>3. 增加 `procStart` 防 PID 复用与导入 Hook 过滤 |
| **Codex 等待/错误** | 识别 `request_user_input`、`turn_aborted` (`interrupted` vs `failed`) | 仅检查 `event_msg` | 在 `CodexDetector` 区分 `turn_aborted` (`reason == "interrupted"` → `Free`，否则 `Error`)，并检测未闭环 `function_call(request_user_input)` |
| **Kimi / Grok / Copilot** | 覆盖 Kimi `StepInterrupted`、Copilot `errorOccurred` / `session.error` | Kimi 缺 `Notification`/`PermissionRequest` Hook；Copilot 缺 `errorOccurred` Hook 与 `session.error` 解析；Grok `cancelled` 误判或无 Hook | 1. `ExtraHooks` 补充 Kimi `Notification`/`PermissionRequest`、Copilot `errorOccurred`、Grok 全局 Hooks<br>2. `ExtraDetectors` 补充 Kimi `StepInterrupted`/`StepRetry`、Copilot `session.error`、Grok `cancelled` 处理 |
| **Pi / Oh My Pi** | 监听 `ui_prompt_start`/`end`、`tool_approval_requested`、`plan_review_requested` 并过滤 `agentKind === "sub"` | 仅监听 `tool_execution_start` 工具名 | 在 `ExtraHooks.InstallPiObserver` 中增加 `ui_prompt_start`/`end`（受 turn-in-flight 门控）、`tool_approval_requested`/`resolved`、`plan_review_requested`/`resolved` 与 `agentKind === "sub"` 过滤 |
| **轮询兜底** | `FileSystemWatcher` + 3s stat-only `look()` | `FileSystemWatcher` + 30s 全量 `_poll`（导致 Antigravity 10s 超时转 `Free` 最多延迟 30s） | 在 `TrayApp` 增加 3s 轻量 `LiveDetect` 兜底定时器（基于 `CachedFileState` stat-only 缓存，无变化不读盘） |
