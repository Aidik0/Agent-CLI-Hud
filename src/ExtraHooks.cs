using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentCliHud;

/// <summary>Installs and removes real-time hooks/observers/plugins for Kimi, Copilot, Pi, and Oh My Pi.</summary>
public static class ExtraHooks
{
    static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    static string ResolveHomeDir(string envVar, params string[] fallbackParts)
    {
        var v = Environment.GetEnvironmentVariable(envVar);
        if (!string.IsNullOrWhiteSpace(v))
        {
            v = v.Trim();
            if (v == "~") return Home;
            if (v.StartsWith("~/") || v.StartsWith("~\\")) return Path.Combine(Home, v[2..]);
            return v;
        }
        return Path.Combine(new[] { Home }.Concat(fallbackParts).ToArray());
    }

    public static void EnsureInstalled(string exe, string stateDir)
    {
        InstallAntigravity(exe);
        InstallGrok(exe);
        InstallKimi(exe);
        InstallCopilot(exe);
        InstallPiObserver(ResolveHomeDir("PI_CODING_AGENT_DIR", ".pi", "agent"), "pi", "agent_settled", stateDir);
        InstallPiObserver(Path.Combine(Home, ".omp", "agent"), "omp", "agent_end", stateDir);
    }

    public static void Uninstall()
    {
        UninstallAntigravity();
        UninstallGrok();
        UninstallKimi();
        UninstallCopilot();
        UninstallPiObserver(ResolveHomeDir("PI_CODING_AGENT_DIR", ".pi", "agent"));
        UninstallPiObserver(Path.Combine(Home, ".omp", "agent"));
    }

    // ---- Antigravity (~/.gemini/config/hooks.json) ----
    const string AgyBundle = "agent-cli-hud";

    static void InstallAntigravity(string exe)
    {
        try
        {
            var geminiDir = ResolveHomeDir("GEMINI_CLI_HOME", ".gemini");
            var cfgDir = Path.Combine(geminiDir, "config");
            if (!Directory.Exists(cfgDir) && !Directory.Exists(Path.Combine(geminiDir, "antigravity-cli"))) return;
            Directory.CreateDirectory(cfgDir);
            var path = Path.Combine(cfgDir, "hooks.json");
            JsonNode root = File.Exists(path) ? JsonNode.Parse(TrackedDetector.ReadTextShared(path)) : new JsonObject();
            if (root is not JsonObject obj) obj = new JsonObject();

            JsonObject Cmd(string state) => new() { ["type"] = "command", ["command"] = $"\"{exe}\" --hook antigravity {state}", ["timeout"] = 5 };
            JsonArray Matched(string state) => new(new JsonObject { ["matcher"] = "*", ["hooks"] = new JsonArray(Cmd(state)) });
            var bundle = new JsonObject
            {
                ["PreInvocation"] = new JsonArray(Cmd("working")),
                ["PostInvocation"] = new JsonArray(Cmd("working")),
                ["Stop"] = new JsonArray(Cmd("stop")),
                ["PreToolUse"] = Matched("pretool"),
                ["PostToolUse"] = Matched("working")
            };
            var nextJson = bundle.ToJsonString();
            if (obj[AgyBundle]?.ToJsonString() == nextJson) return;
            obj[AgyBundle] = bundle;
            BackupOnce(path);
            AtomicWrite(path, obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    static void UninstallAntigravity()
    {
        try
        {
            var path = Path.Combine(ResolveHomeDir("GEMINI_CLI_HOME", ".gemini"), "config", "hooks.json");
            if (!File.Exists(path)) return;
            if (JsonNode.Parse(TrackedDetector.ReadTextShared(path)) is not JsonObject obj || !obj.ContainsKey(AgyBundle)) return;
            obj.Remove(AgyBundle);
            AtomicWrite(path, obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    // ---- Grok (~/.grok/hooks/agent-cli-hud.json) ----
    static void InstallGrok(string exe)
    {
        try
        {
            var dir = ResolveHomeDir("GROK_HOME", ".grok");
            if (!Directory.Exists(dir)) return;
            var hooksDir = Path.Combine(dir, "hooks");
            Directory.CreateDirectory(hooksDir);
            var path = Path.Combine(hooksDir, "agent-cli-hud.json");
            JsonArray Entry(string state) => new(new JsonObject
            {
                ["hooks"] = new JsonArray(new JsonObject { ["type"] = "command", ["command"] = $"\"{exe}\" --hook grok {state}", ["timeout"] = 5 })
            });
            var obj = new JsonObject
            {
                ["hooks"] = new JsonObject
                {
                    ["UserPromptSubmit"] = Entry("working"),
                    ["Stop"] = Entry("free"),
                    ["StopFailure"] = Entry("error"),
                    ["Notification"] = Entry("waiting"),
                    ["PermissionDenied"] = Entry("waiting")
                }
            };
            var json = obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            if (File.Exists(path) && TrackedDetector.ReadTextShared(path) == json) return;
            AtomicWrite(path, json);
        }
        catch { }
    }

    static void UninstallGrok()
    {
        try
        {
            var path = Path.Combine(ResolveHomeDir("GROK_HOME", ".grok"), "hooks", "agent-cli-hud.json");
            if (File.Exists(path)) File.Delete(path);
        }
        catch { }
    }

    // ---- Kimi Code (~/.kimi-code/config.toml) ----
    const string KimiStart = "# >>> agent-cli-hud-kimi-hooks";
    const string KimiEnd = "# <<< agent-cli-hud-kimi-hooks";

    static void InstallKimi(string exe)
    {
        try
        {
            var dir = ResolveHomeDir("KIMI_CODE_HOME", ".kimi-code");
            if (!Directory.Exists(dir)) return;
            var cfg = Path.Combine(dir, "config.toml");
            var text = File.Exists(cfg) ? TrackedDetector.ReadTextShared(cfg) : "";
            var block = $"{KimiStart}\n" +
                        $"[[hooks]]\nevent = \"UserPromptSubmit\"\ncommand = '\"{exe}\" --hook kimi working'\ntimeout = 5\n\n" +
                        $"[[hooks]]\nevent = \"PreToolUse\"\ncommand = '\"{exe}\" --hook kimi working'\ntimeout = 5\n\n" +
                        $"[[hooks]]\nevent = \"Notification\"\ncommand = '\"{exe}\" --hook kimi waiting'\ntimeout = 5\n\n" +
                        $"[[hooks]]\nevent = \"PermissionRequest\"\ncommand = '\"{exe}\" --hook kimi waiting'\ntimeout = 5\n\n" +
                        $"[[hooks]]\nevent = \"Stop\"\ncommand = '\"{exe}\" --hook kimi free'\ntimeout = 5\n\n" +
                        $"[[hooks]]\nevent = \"StopFailure\"\ncommand = '\"{exe}\" --hook kimi error'\ntimeout = 5\n\n" +
                        $"[[hooks]]\nevent = \"Interrupt\"\ncommand = '\"{exe}\" --hook kimi free'\ntimeout = 5\n" +
                        $"{KimiEnd}\n";
            var updated = ReplaceMarkedBlock(text, KimiStart, KimiEnd, block);
            if (updated == text) return;
            BackupOnce(cfg);
            AtomicWrite(cfg, updated);
        }
        catch { }
    }

    static void UninstallKimi()
    {
        try
        {
            var cfg = Path.Combine(ResolveHomeDir("KIMI_CODE_HOME", ".kimi-code"), "config.toml");
            if (!File.Exists(cfg)) return;
            var text = TrackedDetector.ReadTextShared(cfg);
            var updated = ReplaceMarkedBlock(text, KimiStart, KimiEnd, "");
            if (updated != text) AtomicWrite(cfg, updated);
        }
        catch { }
    }

    // ---- GitHub Copilot (~/.copilot/hooks/agent-cli-hud.json) ----
    static void InstallCopilot(string exe)
    {
        try
        {
            var dir = ResolveHomeDir("COPILOT_HOME", ".copilot");
            if (!Directory.Exists(dir)) return;
            var hooksDir = Path.Combine(dir, "hooks");
            Directory.CreateDirectory(hooksDir);
            var path = Path.Combine(hooksDir, "agent-cli-hud.json");
            var obj = new JsonObject
            {
                ["version"] = 1,
                ["hooks"] = new JsonObject
                {
                    ["userPromptSubmitted"] = new JsonArray(new JsonObject { ["type"] = "command", ["bash"] = $"\"{exe}\" --hook copilot working", ["timeoutSec"] = 5 }),
                    ["agentStop"] = new JsonArray(new JsonObject { ["type"] = "command", ["bash"] = $"\"{exe}\" --hook copilot free", ["timeoutSec"] = 5 }),
                    ["permissionRequest"] = new JsonArray(new JsonObject { ["type"] = "command", ["bash"] = $"\"{exe}\" --hook copilot waiting", ["timeoutSec"] = 5 }),
                    ["errorOccurred"] = new JsonArray(new JsonObject { ["type"] = "command", ["bash"] = $"\"{exe}\" --hook copilot error", ["timeoutSec"] = 5 })
                }
            };
            var json = obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            if (File.Exists(path) && TrackedDetector.ReadTextShared(path) == json) return;
            AtomicWrite(path, json);
        }
        catch { }
    }

    static void UninstallCopilot()
    {
        try
        {
            var path = Path.Combine(ResolveHomeDir("COPILOT_HOME", ".copilot"), "hooks", "agent-cli-hud.json");
            if (File.Exists(path)) File.Delete(path);
        }
        catch { }
    }

    // ---- Pi & Oh My Pi (extensions/agent-cli-hud.ts) ----
    static void InstallPiObserver(string agentDir, string source, string endEvent, string stateDir)
    {
        try
        {
            if (!Directory.Exists(agentDir)) return;
            var extDir = Path.Combine(agentDir, "extensions");
            Directory.CreateDirectory(extDir);
            var path = Path.Combine(extDir, "agent-cli-hud.ts");
            var escapedDir = stateDir.Replace("\\", "\\\\").Replace("\"", "\\\"");
            var script = $@"// Agent-CLI-Hud {source} session observer
import {{ mkdirSync, writeFileSync, renameSync, rmSync }} from ""node:fs"";
import {{ join }} from ""node:path"";

const STATE_DIR = ""{escapedDir}"";
const SOURCE = ""{source}"";
const ENDS = ""{endEvent}"";

export default function (pi: any) {{
  let lastStopReason: string | undefined;
  let lastState = """";
  let turnInFlight = false;

  function writeState(ctx: any, state: string) {{
    try {{
      if (ctx?.agentKind === ""sub"") return;
      const sid = ctx?.sessionManager?.getSessionId?.();
      if (!sid) return;
      const safe = String(sid).replace(/[^A-Za-z0-9_.-]/g, ""_"");
      const file = join(STATE_DIR, `${{SOURCE}}-${{safe}}.json`);
      if (state === ""ended"") {{
        rmSync(file, {{ force: true }});
        return;
      }}
      mkdirSync(STATE_DIR, {{ recursive: true }});
      const tmp = `${{file}}.${{process.pid}}.tmp`;
      const payload = JSON.stringify({{ agent: SOURCE, session_id: sid, pid: process.pid, state, ts: Date.now() }});
      writeFileSync(tmp, payload);
      renameSync(tmp, file);
      lastState = state;
    }} catch {{}}
  }}

  const WAITING_TOOLS = new Set([""ask"", ""ask_user"", ""ask_question"", ""question"", ""request_user_input"", ""confirm""]);
  pi.on(""session_start"", (_e: any, ctx: any) => writeState(ctx, ""free""));
  pi.on(""agent_start"", (_e: any, ctx: any) => {{ turnInFlight = true; lastStopReason = undefined; writeState(ctx, ""working""); }});
  pi.on(""tool_execution_start"", (e: any, ctx: any) => {{
    turnInFlight = true;
    const tn = String(e?.toolName ?? e?.tool ?? """").toLowerCase();
    if (WAITING_TOOLS.has(tn)) writeState(ctx, ""waiting"");
    else if (lastState !== ""working"") writeState(ctx, ""working"");
  }});
  pi.on(""tool_execution_end"", (_e: any, ctx: any) => {{
    if (lastState === ""waiting"") writeState(ctx, ""working"");
  }});
  pi.on(""message_end"", (e: any, _ctx: any) => {{
    if (e?.message?.role === ""assistant"") lastStopReason = e.message.stopReason;
  }});
  pi.on(""agent_end"", (e: any, ctx: any) => {{
    if (!e?.willContinue) {{
      turnInFlight = false;
      if (ENDS === ""agent_end"")
        writeState(ctx, lastStopReason === ""error"" || lastStopReason === ""aborted"" ? ""error"" : ""free"");
    }}
  }});
  pi.on(""agent_settled"", (_e: any, ctx: any) => {{
    turnInFlight = false;
    writeState(ctx, lastStopReason === ""error"" || lastStopReason === ""aborted"" ? ""error"" : ""free"");
  }});
  if (SOURCE === ""pi"") {{
    pi.on(""ui_prompt_start"", (_e: any, ctx: any) => {{ if (turnInFlight) writeState(ctx, ""waiting""); }});
    pi.on(""ui_prompt_end"", (_e: any, ctx: any) => {{ if (turnInFlight) writeState(ctx, ""working""); }});
  }}
  if (SOURCE === ""omp"") {{
    pi.on(""tool_approval_requested"", (_e: any, ctx: any) => writeState(ctx, ""waiting""));
    pi.on(""tool_approval_resolved"", (_e: any, ctx: any) => writeState(ctx, ""working""));
    pi.on(""plan_review_requested"", (_e: any, ctx: any) => writeState(ctx, ""waiting""));
    pi.on(""plan_review_resolved"", (_e: any, ctx: any) => writeState(ctx, ""working""));
  }}
  pi.on(""session_shutdown"", (_e: any, ctx: any) => {{ turnInFlight = false; writeState(ctx, ""ended""); }});
}}
";
            if (File.Exists(path) && TrackedDetector.ReadTextShared(path) == script) return;
            AtomicWrite(path, script);
        }
        catch { }
    }

    static void UninstallPiObserver(string agentDir)
    {
        try
        {
            var path = Path.Combine(agentDir, "extensions", "agent-cli-hud.ts");
            if (File.Exists(path)) File.Delete(path);
        }
        catch { }
    }

    static string ReplaceMarkedBlock(string text, string start, string end, string newBlock)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var sb = new StringBuilder();
        bool inside = false;
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (!inside && line.TrimEnd() == start) { inside = true; continue; }
            if (inside && line.TrimEnd() == end) { inside = false; continue; }
            if (!inside)
            {
                if (i == lines.Length - 1 && line.Length == 0) continue;
                sb.Append(line).Append('\n');
            }
        }
        if (!string.IsNullOrEmpty(newBlock))
        {
            if (sb.Length > 0 && sb[^1] != '\n') sb.Append('\n');
            sb.Append(newBlock);
        }
        return sb.ToString();
    }

    static void BackupOnce(string path)
    {
        if (!File.Exists(path)) return;
        var bak = path + ".agent-cli-hud.bak";
        if (!File.Exists(bak)) File.Copy(path, bak);
    }

    static void AtomicWrite(string path, string content)
    {
        var tmp = path + ".agent-cli-hud.tmp";
        File.WriteAllText(tmp, content, new UTF8Encoding(false));
        File.Move(tmp, path, true);
    }
}
