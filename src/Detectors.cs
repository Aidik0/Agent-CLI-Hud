using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AgentCliHud;

public static class Detectors
{
    public static IEnumerable<IDetector> CreateAll()
    {
        yield return new ClaudeDetector();
        yield return new CodexDetector();
        yield return new AntigravityDetector();
        yield return new GrokDetector();
        yield return new KimiDetector();
        yield return new PiFamilyDetector("pi", "PI_CODING_AGENT_DIR", ".pi", "agent");
        yield return new PiFamilyDetector("omp", "", ".omp", "agent");
        yield return new CopilotDetector();
    }
}

/// <summary>Shared helpers + abnormal-exit tracking (vanished while working/waiting => red for 60s).</summary>
public abstract class TrackedDetector : IDetector
{
    readonly object _l = new();
    Dictionary<string, Session> _prev = new();
    readonly Dictionary<string, Session> _ghosts = new();
    protected abstract List<Session> Scan();

    public void Poll(List<Session> into)
    {
        lock (_l)
        {
            var live = Scan();
            var ids = live.ToDictionary(s => s.Agent + ":" + s.Id, s => s, StringComparer.Ordinal);
            var now = DateTime.UtcNow;
            foreach (var (k, p) in _prev)
                if (!ids.ContainsKey(k) && (p.State == AgentState.Working || p.State == AgentState.Waiting) && !_ghosts.ContainsKey(k))
                    _ghosts[k] = new Session { Agent = p.Agent, Id = p.Id, Pid = p.Pid, State = AgentState.Error, ExpireAt = now.AddSeconds(60) };
            foreach (var k in _ghosts.Keys.ToList())
                if (ids.ContainsKey(k) || _ghosts[k].ExpireAt < now) _ghosts.Remove(k);
            _prev = ids;
            into.AddRange(live);
            into.AddRange(_ghosts.Values);
        }
    }

    protected static bool Alive(int pid, params string[] names) => Alive(pid, (DateTime?)null, names);

    protected static bool Alive(int pid, DateTime? expectedStartUtc, params string[] names)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            if (p.HasExited) return false;
            if (names.Length > 0 && !names.Any(n => p.ProcessName.StartsWith(n, StringComparison.OrdinalIgnoreCase))) return false;
            if (expectedStartUtc.HasValue && Math.Abs((p.StartTime.ToUniversalTime() - expectedStartUtc.Value).TotalSeconds) > 5) return false;
            return true;
        }
        catch { return false; }
    }

    /// <summary>Lines at the end of a file (last bytes), tolerant of concurrent writers.</summary>
    protected static List<string> TailLines(string path, int bytes = 131072)
    {
        var res = new List<string>();
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long start = Math.Max(0, fs.Length - bytes);
            fs.Seek(start, SeekOrigin.Begin);
            var buf = new byte[fs.Length - start];
            int n = 0; while (n < buf.Length) { int r = fs.Read(buf, n, buf.Length - n); if (r <= 0) break; n += r; }
            var text = Encoding.UTF8.GetString(buf, 0, n);
            var lines = text.Split('\n');
            for (int i = (start > 0 ? 1 : 0); i < lines.Length; i++) { var s = lines[i].Trim(); if (s.Length > 0) res.Add(s); }
        }
        catch { }
        return res;
    }

    protected static JsonNode Parse(string line) { try { return JsonNode.Parse(line); } catch { return null; } }
    protected static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static string ReadTextShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(fs, Encoding.UTF8);
        return sr.ReadToEnd();
    }

    readonly Dictionary<string, (long len, DateTime mtime, AgentState st)> _fileCache = new();

    protected AgentState CachedFileState(string path, Func<FileInfo, AgentState> compute, Func<FileInfo, AgentState, bool> stale = null)
    {
        var fi = new FileInfo(path);
        if (!fi.Exists) return AgentState.Free;
        if (_fileCache.TryGetValue(path, out var c) && c.len == fi.Length && c.mtime == fi.LastWriteTimeUtc && (stale == null || !stale(fi, c.st)))
            return c.st;
        var st = compute(fi);
        _fileCache[path] = (fi.Length, fi.LastWriteTimeUtc, st);
        return st;
    }

    protected static bool ReadHookState(string agent, string sid, out AgentState st, out DateTime ts)
    {
        st = AgentState.Free; ts = DateTime.MinValue;
        var p = Path.Combine(Config.Dir, "state", $"{agent}-{sid}.json");
        if (!File.Exists(p)) return false;
        try
        {
            var h = JsonNode.Parse(ReadTextShared(p));
            var s = (string)h["state"];
            ts = DateTimeOffset.FromUnixTimeMilliseconds((long)h["ts"]).UtcDateTime;
            st = s switch { "working" => AgentState.Working, "waiting" => AgentState.Waiting, "error" => AgentState.Error, _ => AgentState.Free };
            return true;
        }
        catch { return false; }
    }
}

// =================== Claude Code ===================
public sealed class ClaudeDetector : TrackedDetector
{
    static string Dir => Path.Combine(Home, ".claude");

    protected override List<Session> Scan()
    {
        var res = new List<Session>();
        var sdir = Path.Combine(Dir, "sessions");
        if (!Directory.Exists(sdir)) return res;
        foreach (var f in Directory.EnumerateFiles(sdir, "*.json"))
        {
            if (!int.TryParse(Path.GetFileNameWithoutExtension(f), out int pid)) continue;
            JsonNode j; try { j = JsonNode.Parse(ReadTextShared(f)); } catch { continue; }
            if (j == null) continue;
            if (!Alive(pid, ParseProcStart(j["procStart"]), "claude", "node", "bun")) continue;
            string sid = (string)j["sessionId"] ?? pid.ToString();
            string cwd = (string)j["cwd"] ?? "";
            string status = (string)j["status"] ?? "busy";
            string waitingFor = (string)j["waitingFor"];
            var st = status == "idle" ? AgentState.Free : (status == "waiting" ? AgentState.Waiting : AgentState.Working);
            if (!string.IsNullOrEmpty(waitingFor)) st = AgentState.Waiting;

            var tp = Transcript(sid, cwd);
            DateTime tMtime = tp != null && File.Exists(tp) ? File.GetLastWriteTimeUtc(tp) : DateTime.MinValue;

            // hook-written state (real-time push), valid unless transcript moved on
            bool hasHook = ReadHookState("claude", sid, out var hst, out var hts) && tMtime <= hts.AddSeconds(2);
            if (hasHook) st = hst;
            if (tp != null)
            {
                var tst = TranscriptState(tp);
                if (tst == AgentState.Error && st != AgentState.Error) st = AgentState.Error;
                else if (tst == AgentState.Waiting && st == AgentState.Working) st = AgentState.Waiting;
            }
            res.Add(new Session { Agent = "claude", Id = sid, Pid = pid, State = st });
        }
        return res;
    }

    static string Transcript(string sid, string cwd)
    {
        var projects = Path.Combine(Dir, "projects");
        if (!Directory.Exists(projects)) return null;
        var slug = Regex.Replace(cwd ?? "", "[^A-Za-z0-9]", "-");
        var p = Path.Combine(projects, slug, sid + ".jsonl");
        if (File.Exists(p)) return p;
        foreach (var d in Directory.EnumerateDirectories(projects)) { p = Path.Combine(d, sid + ".jsonl"); if (File.Exists(p)) return p; }
        return null;
    }

    static DateTime? ParseProcStart(JsonNode node)
    {
        try
        {
            if (node is not JsonValue v) return null;
            if (v.TryGetValue<long>(out var ms)) return DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime;
            if (v.TryGetValue<double>(out var d)) return DateTimeOffset.FromUnixTimeMilliseconds((long)d).UtcDateTime;
            if (v.TryGetValue<string>(out var s))
            {
                if (long.TryParse(s, out var ms2)) return DateTimeOffset.FromUnixTimeMilliseconds(ms2).UtcDateTime;
                if (DateTimeOffset.TryParse(s, out var dto)) return dto.UtcDateTime;
            }
        }
        catch { }
        return null;
    }

    AgentState TranscriptState(string path) =>
        CachedFileState(path, fi =>
        {
            var lines = TailLines(fi.FullName, 65536);
            for (int i = lines.Count - 1; i >= 0; i--)
            {
                var j = Parse(lines[i]); if (j == null) continue;
                var type = (string)j["type"];
                if (type != "assistant" && type != "user") continue;
                if (type == "assistant")
                {
                    if ((bool?)j["isApiErrorMessage"] == true) return AgentState.Error;
                    var msg = j["message"];
                    if ((string)(msg?["stop_reason"] ?? j["stop_reason"]) == "tool_use" && msg?["content"] is JsonArray content)
                        foreach (var b in content)
                            if (b is JsonObject obj && (string)obj["type"] == "tool_use" && (string)obj["name"] == "AskUserQuestion")
                                return AgentState.Waiting;
                }
                return AgentState.Free;
            }
            return AgentState.Free;
        });
}

public static class AgentHooks
{
    const string HookFlag = "--hook";
    static readonly string[] WaitingTypes = { "permission_prompt", "worker_permission_prompt", "agent_needs_input", "elicitation_dialog" };
    static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>Invoked by CLI hooks: Agent-CLI-Hud.exe --hook &lt;agent&gt; &lt;state&gt; (reads stdin JSON).</summary>
    public static void RunHook(string agent, string state)
    {
        try
        {
            var input = Console.In.ReadToEnd();
            if (string.IsNullOrWhiteSpace(input)) return;
            var h = JsonNode.Parse(input);
            var origState = state;
            var sid = (string)h?["session_id"] ?? (string)h?["sessionId"]
                ?? (string)h?["conversation_id"] ?? (string)h?["conversationId"] ?? (string)h?["cascade_id"];
            if (string.IsNullOrEmpty(sid)) return;
            if (agent == "claude")
            {
                if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TRAE_PROJECT_DIR"))
                    || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DEVIN_PROJECT_DIR")))
                    return;
                var tp = (string)h?["transcript_path"];
                if (!string.IsNullOrEmpty(tp) && !tp.Contains(".claude", StringComparison.OrdinalIgnoreCase))
                    return;
            }
            var safeSid = Regex.Replace(sid, "[^A-Za-z0-9_.-]", "_");
            var dir = Path.Combine(Config.Dir, "state");
            var f = Path.Combine(dir, $"{agent}-{safeSid}.json");
            if (state == "ended")
            {
                if (File.Exists(f)) File.Delete(f);
                return;
            }
            if (agent == "claude" && state == "waiting" && (string)h["hook_event_name"] != "Elicitation")
            {
                var nt = (string)h["notification_type"] ?? "";
                if (!WaitingTypes.Contains(nt)) return;
            }
            if (agent == "antigravity")
            {
                if (state == "pretool")
                {
                    var tn = ((string)h?["tool_name"] ?? (string)h?["toolName"] ?? "").ToLowerInvariant();
                    state = tn is "ask_permission" or "ask_question" ? "waiting" : "working";
                }
                else if (state == "stop")
                {
                    var tr = ((string)h?["terminationReason"] ?? "").ToLowerInvariant();
                    if (tr == "error") state = "error";
                    else if ((bool?)h?["fullyIdle"] == false) state = "working";
                    else state = "free";
                }
            }
            if (agent == "copilot")
            {
                if (state == "free" && (string)h?["stopReason"] == "error")
                    state = "error";
                else if (state == "waiting" && h?["notification_type"] == null && h?["notificationType"] == null)
                {
                    var tn = ((string)h?["tool_name"] ?? (string)h?["toolName"] ?? "").ToLowerInvariant();
                    if (tn != "ask_user") state = "working";
                }
            }
            Directory.CreateDirectory(dir);
            var obj = new JsonObject
            {
                ["agent"] = agent,
                ["session_id"] = sid,
                ["cwd"] = (string)h["cwd"] ?? "",
                ["state"] = state,
                ["ts"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            };
            var tmp = $"{f}.{Environment.ProcessId}.tmp";
            File.WriteAllText(tmp, obj.ToJsonString());
            File.Move(tmp, f, true);
            if (agent == "antigravity")
            {
                if (origState == "stop") Console.WriteLine("{\"decision\":\"\"}");
                else if (origState != "pretool") Console.WriteLine("{}");
            }
        }
        catch { }
    }

    static (string path, string agent, (string evt, string state, bool matcher)[] map)[] Targets() => new[]
    {
        (Path.Combine(Home, ".claude", "settings.json"), "claude", new[] {
            ("SessionStart", "free", false), ("UserPromptSubmit", "working", false), ("PreToolUse", "working", true),
            ("Notification", "waiting", false), ("Elicitation", "waiting", false), ("ElicitationResult", "working", false),
            ("Stop", "free", false), ("StopFailure", "error", false), ("SessionEnd", "ended", false)
        }),
        (Path.Combine(Home, ".codex", "hooks.json"), "codex", new[] {
            ("SessionStart", "free", false), ("UserPromptSubmit", "working", false), ("PreToolUse", "working", true),
            ("PermissionRequest", "waiting", true), ("Stop", "free", false), ("Interrupt", "free", false), ("SessionEnd", "ended", false)
        })
    };

    /// <summary>Merge real-time --hook commands into Claude settings.json &amp; Codex hooks.json (backup first).</summary>
    public static void EnsureInstalled()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;
            var stateDir = Path.Combine(Config.Dir, "state");
            Directory.CreateDirectory(stateDir);
            foreach (var (path, agent, map) in Targets())
                if (Directory.Exists(Path.GetDirectoryName(path))) Merge(path, exe, agent, map);
            ExtraHooks.EnsureInstalled(exe, stateDir);
        }
        catch { }
    }

    /// <summary>Remove Agent-CLI-Hud hook entries from Claude settings.json &amp; Codex hooks.json.</summary>
    public static void Uninstall()
    {
        try
        {
            foreach (var (path, _, _) in Targets())
            {
                if (!File.Exists(path)) continue;
                var root = JsonNode.Parse(TrackedDetector.ReadTextShared(path));
                if (root?["hooks"] is not JsonObject hooks) continue;
                bool changed = false;
                foreach (var kv in hooks)
                {
                    if (kv.Value is not JsonArray arr) continue;
                    for (int i = arr.Count - 1; i >= 0; i--)
                        if (IsOurs(arr[i])) { arr.RemoveAt(i); changed = true; }
                }
                if (!changed) continue;
                var tmp = path + ".agent-cli-hud.tmp";
                File.WriteAllText(tmp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                File.Move(tmp, path, true);
            }
            ExtraHooks.Uninstall();
        }
        catch { }
    }

    static bool IsOurs(JsonNode item)
    {
        var s = item?.ToJsonString() ?? "";
        return s.Contains("Agent-CLI-Hud") || s.Contains("write-state.ps1") || s.Contains("push-state.ps1");
    }

    static void Merge(string path, string exe, string agent, (string evt, string state, bool matcher)[] map)
    {
        JsonNode root = File.Exists(path) ? JsonNode.Parse(TrackedDetector.ReadTextShared(path)) : new JsonObject();
        root ??= new JsonObject();
        var hooks = root["hooks"] as JsonObject ?? new JsonObject(); root["hooks"] = hooks;
        bool changed = false;
        foreach (var (evt, state, matcher) in map)
        {
            var arr = hooks[evt] as JsonArray ?? new JsonArray(); hooks[evt] = arr;
            var cmd = $"\"{exe}\" {HookFlag} {agent} {state}";
            bool already = false;
            for (int i = arr.Count - 1; i >= 0; i--)
            {
                var raw = arr[i]?.ToJsonString() ?? "";
                if (raw.Contains("write-state.ps1") || raw.Contains("push-state.ps1")) { arr.RemoveAt(i); changed = true; continue; }
                if (raw.Contains(HookFlag) && raw.Contains($" {agent} {state}"))
                {
                    if (arr[i]?["hooks"]?[0]?["command"]?.GetValue<string>() == cmd) already = true;
                    else { arr.RemoveAt(i); changed = true; }
                }
            }
            if (already) continue;
            var entry = new JsonObject();
            if (matcher) entry["matcher"] = "*";
            entry["hooks"] = new JsonArray(new JsonObject { ["type"] = "command", ["command"] = cmd, ["timeout"] = 5 });
            arr.Add(entry);
            changed = true;
        }
        if (!changed) return;
        if (File.Exists(path)) { var bak = path + ".agent-cli-hud.bak"; if (!File.Exists(bak)) File.Copy(path, bak); }
        var tmp = path + ".agent-cli-hud.tmp";
        File.WriteAllText(tmp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, path, true);
    }
}

// =================== Codex ===================
public sealed class CodexDetector : TrackedDetector
{
    protected override List<Session> Scan()
    {
        var res = new List<Session>();
        int n; try { n = Process.GetProcessesByName("codex").Length; } catch { n = 0; }
        if (n == 0) return res;
        var root = Path.Combine(Home, ".codex", "sessions");
        if (!Directory.Exists(root)) return res;
        var files = new List<FileInfo>();
        var today = DateTime.Now.Date;
        for (int d = 0; d < 5; d++)
        {
            var day = today.AddDays(-d);
            var dir = Path.Combine(root, day.ToString("yyyy"), day.ToString("MM"), day.ToString("dd"));
            if (Directory.Exists(dir)) files.AddRange(new DirectoryInfo(dir).GetFiles("rollout-*.jsonl"));
        }
        foreach (var fi in files.OrderByDescending(f => f.LastWriteTimeUtc).Take(n))
        {
            var name = Path.GetFileNameWithoutExtension(fi.Name);
            var id = name.Length > 36 ? name[^36..] : name;
            var st = StateOf(fi);
            if (ReadHookState("codex", id, out var hst, out var hts) && fi.LastWriteTimeUtc <= hts.AddSeconds(2))
                st = hst;
            res.Add(new Session { Agent = "codex", Id = id, State = st });
        }
        return res;
    }

    AgentState StateOf(FileInfo fi) =>
        CachedFileState(fi.FullName, f =>
        {
            var lines = TailLines(f.FullName, 65536);
            var closedCalls = new HashSet<string>(StringComparer.Ordinal);
            bool sawAnyCallOutput = false;
            for (int i = lines.Count - 1; i >= 0; i--)
            {
                var j = Parse(lines[i]); if (j == null) continue;
                var recType = (string)j["type"];
                if (recType == "response_item")
                {
                    var p = j["payload"];
                    var pt = ((string)p?["type"] ?? "").ToLowerInvariant();
                    if (pt == "function_call_output")
                    {
                        sawAnyCallOutput = true;
                        var cid = (string)p?["call_id"];
                        if (!string.IsNullOrEmpty(cid)) closedCalls.Add(cid);
                        continue;
                    }
                    if (pt == "function_call" && (string)p?["name"] == "request_user_input")
                    {
                        var cid = (string)p?["call_id"];
                        bool isClosed = !string.IsNullOrEmpty(cid) ? closedCalls.Contains(cid) : sawAnyCallOutput;
                        if (!isClosed) return AgentState.Waiting;
                    }
                    continue;
                }
                if (recType != "event_msg") continue;
                var t = ((string)j["payload"]?["type"] ?? "").ToLowerInvariant();
                if (t == "task_complete" || t == "turn_complete") return AgentState.Free;
                if (t == "turn_aborted")
                {
                    var reason = ((string)j["payload"]?["reason"] ?? "").ToLowerInvariant();
                    return reason == "interrupted" ? AgentState.Free : AgentState.Error;
                }
                if (t == "task_started" || t == "turn_started") return AgentState.Working;
                if (t == "error" || t == "turn_failed") return AgentState.Error;
                if (t.Contains("approval_request") || t.Contains("request_user_input") || t.Contains("elicitation_request")) return AgentState.Waiting;
                if (t == "stream_error") return (DateTime.UtcNow - f.LastWriteTimeUtc).TotalSeconds > 60 ? AgentState.Error : AgentState.Working;
            }
            return AgentState.Free;
        }, (f, st) => st == AgentState.Working && (DateTime.UtcNow - f.LastWriteTimeUtc).TotalSeconds > 60);
}

// =================== Antigravity (agy) ===================
public sealed class AntigravityDetector : TrackedDetector
{
    static string Base => Path.Combine(Home, ".gemini", "antigravity-cli");

    protected override List<Session> Scan()
    {
        var res = new List<Session>();
        var pres = Path.Combine(Base, "presence");
        if (!Directory.Exists(pres)) return res;
        foreach (var lk in Directory.EnumerateFiles(pres, "*.lock"))
        {
            if (!IsHeld(lk)) continue;     // a running agy holds its presence lock open
            var id = Path.GetFileNameWithoutExtension(lk);
            var st = StateOf(id);
            var tp = Path.Combine(Base, "brain", id, ".system_generated", "logs", "transcript.jsonl");
            var tMtime = File.Exists(tp) ? File.GetLastWriteTimeUtc(tp) : DateTime.MinValue;
            if (ReadHookState("antigravity", id, out var hst, out var hts) && tMtime <= hts.AddSeconds(2))
                st = hst;
            res.Add(new Session { Agent = "antigravity", Id = id, State = st });
        }
        return res;
    }

    static bool IsHeld(string path)
    {
        try { using var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); return false; }
        catch (IOException) { return true; }
        catch { return false; }
    }

    AgentState StateOf(string id)
    {
        var tp = Path.Combine(Base, "brain", id, ".system_generated", "logs", "transcript.jsonl");
        return CachedFileState(tp, fi =>
        {
            double age = (DateTime.UtcNow - fi.LastWriteTimeUtc).TotalSeconds;
            var lines = TailLines(fi.FullName, 65536);
            int completedTools = 0;
            for (int i = lines.Count - 1; i >= 0; i--)
            {
                var j = Parse(lines[i]); if (j == null) continue;
                var status = ((string)j["status"] ?? "").ToUpperInvariant();
                var type = ((string)j["type"] ?? "").ToUpperInvariant();
                if (completedTools == 0)
                {
                    if (status is "CANCELED" or "CANCELLED") return AgentState.Free;
                    if (status.Contains("ERROR") || status.Contains("FAIL") || type.Contains("ERROR")) return AgentState.Error;
                    if (status.Contains("WAIT") || status.Contains("PENDING") || status.Contains("APPROVAL")) return AgentState.Waiting;
                    if (status.Contains("RUN") || status.Contains("PROGRESS")) return AgentState.Working;
                }
                if (type is "GENERIC" or "TOOL_RESPONSE") { completedTools++; continue; }
                if (type == "USER_INPUT") return age < 120 ? AgentState.Working : AgentState.Free;
                if (type == "PLANNER_RESPONSE")
                {
                    if (j["tool_calls"] is JsonArray tc && tc.Count > completedTools)
                    {
                        bool hasPromptTool = false, hasConfirmTool = false;
                        foreach (var call in tc)
                        {
                            if (call is not JsonObject obj) continue;
                            var tn = ((string)obj["name"] ?? "").ToLowerInvariant();
                            if (tn is "ask_question" or "request_user_input" or "ask_user") hasPromptTool = true;
                            else if (tn is "run_command" or "send_command_input" or "edit_file" or "write_file" or "replace_file_content" or "multi_replace_file_content" or "write_to_file") hasConfirmTool = true;
                        }
                        if (hasPromptTool) return AgentState.Waiting;
                        if (hasConfirmTool && age >= 4) return AgentState.Waiting;
                        return age < 120 ? AgentState.Working : AgentState.Free;
                    }
                    return completedTools == 0 ? AgentState.Free : (age < 10 ? AgentState.Working : AgentState.Free);
                }
                return age < 10 ? AgentState.Working : AgentState.Free;
            }
            return AgentState.Free;
        }, (fi, st) => st == AgentState.Working && (DateTime.UtcNow - fi.LastWriteTimeUtc).TotalSeconds >= 4);
    }
}
