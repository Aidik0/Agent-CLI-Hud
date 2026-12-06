using System.Diagnostics;
using System.Text.Json.Nodes;

namespace AgentCliHud;

/// <summary>Additional agent detectors: Grok, Kimi Code, Pi, Oh My Pi, GitHub Copilot.</summary>
public abstract class ExtraDetectorBase : TrackedDetector
{
    protected static string ResolveHomeDir(string envVar, params string[] fallbackParts)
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

    protected static bool AnyProcess(params string[] names)
    {
        foreach (var n in names)
        {
            try { if (Process.GetProcessesByName(n).Length > 0) return true; } catch { }
        }
        return false;
    }

    protected static IEnumerable<FileInfo> RecentFiles(string root, string pattern, double maxAgeSeconds, int maxFiles = 12)
    {
        if (!Directory.Exists(root)) return Array.Empty<FileInfo>();
        var cutoff = DateTime.UtcNow.AddSeconds(-maxAgeSeconds);
        try
        {
            return new DirectoryInfo(root)
                .EnumerateFiles(pattern, SearchOption.AllDirectories)
                .Where(f => f.LastWriteTimeUtc >= cutoff)
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Take(maxFiles)
                .ToList();
        }
        catch { return Array.Empty<FileInfo>(); }
    }

    /// <summary>Collects live sessions pushed to %APPDATA%\Agent-CLI-Hud\state\&lt;agent&gt;-*.json (with optional PID check).</summary>
    protected List<Session> ScanStateFiles(string agent, double maxAgeWithoutPidSeconds = 180)
    {
        var res = new List<Session>();
        var dir = Path.Combine(Config.Dir, "state");
        if (!Directory.Exists(dir)) return res;
        var now = DateTime.UtcNow;
        foreach (var f in Directory.EnumerateFiles(dir, $"{agent}-*.json"))
        {
            try
            {
                var j = JsonNode.Parse(ReadTextShared(f));
                if (j == null) continue;
                var sid = (string)j["session_id"];
                if (string.IsNullOrEmpty(sid))
                {
                    var fn = Path.GetFileNameWithoutExtension(f);
                    sid = fn.Length > agent.Length + 1 ? fn[(agent.Length + 1)..] : fn;
                }
                int pid = (int?)j["pid"] ?? 0;
                long tsMs = (long?)j["ts"] ?? 0;
                var ts = tsMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(tsMs).UtcDateTime : File.GetLastWriteTimeUtc(f);
                var s = ((string)j["state"] ?? "").ToLowerInvariant();
                if (s == "ended") continue;
                if (pid > 0)
                {
                    if (!Alive(pid)) { try { File.Delete(f); } catch { } continue; }
                }
                else if ((now - ts).TotalSeconds > maxAgeWithoutPidSeconds)
                {
                    continue;
                }
                var st = s switch
                {
                    "working" => AgentState.Working,
                    "waiting" => AgentState.Waiting,
                    "error" => AgentState.Error,
                    _ => AgentState.Free
                };
                res.Add(new Session { Agent = agent, Id = sid, Pid = pid, State = st, Since = ts });
            }
            catch { }
        }
        return res;
    }
}

// =================== Grok CLI ===================
public sealed class GrokDetector : ExtraDetectorBase
{
    protected override List<Session> Scan()
    {
        var res = new List<Session>();
        var baseDir = ResolveHomeDir("GROK_HOME", ".grok");
        bool procAlive = AnyProcess("grok");
        double maxAge = procAlive ? 3600 : 180;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var sub in new[] { "sessions", "logs" })
        {
            foreach (var fi in RecentFiles(Path.Combine(baseDir, sub), "updates.jsonl", maxAge, 8))
            {
                var (sid, st) = ParseUpdates(fi);
                if (string.IsNullOrEmpty(sid) || !seen.Add(sid)) continue;
                if (!procAlive && st == AgentState.Free && (DateTime.UtcNow - fi.LastWriteTimeUtc).TotalSeconds > 120) continue;
                res.Add(new Session { Agent = "grok", Id = sid, State = st });
            }
        }
        return res;
    }

    readonly Dictionary<string, (long len, DateTime mtime, string sid, AgentState st)> _cache = new();

    (string sid, AgentState st) ParseUpdates(FileInfo fi)
    {
        string fallbackSid = fi.Directory?.Name ?? fi.Name;
        if (!fi.Exists) return (fallbackSid, AgentState.Free);
        if (_cache.TryGetValue(fi.FullName, out var c) && c.len == fi.Length && c.mtime == fi.LastWriteTimeUtc
            && !(c.st == AgentState.Working && (DateTime.UtcNow - fi.LastWriteTimeUtc).TotalSeconds > 120))
            return (c.sid, c.st);
        string sid = fallbackSid;
        var st = AgentState.Free;
        var lines = TailLines(fi.FullName, 65536);
        for (int i = lines.Count - 1; i >= 0; i--)
        {
            var j = Parse(lines[i]); if (j == null) continue;
            var m = (string)j["method"];
            if (m != "session/update" && m != "_x.ai/session/update") continue;
            var p = j["params"];
            var id = (string)p?["sessionId"];
            if (!string.IsNullOrEmpty(id)) sid = id;
            var kind = (string)p?["update"]?["sessionUpdate"];
            if (kind == "turn_completed")
            {
                var sr = (string)p?["update"]?["stop_reason"];
                st = sr == "error" ? AgentState.Error : AgentState.Free;
                break;
            }
            if (kind != null && (kind.Contains("permission", StringComparison.OrdinalIgnoreCase)
                || kind.Contains("approval", StringComparison.OrdinalIgnoreCase)
                || kind.Contains("ask_user", StringComparison.OrdinalIgnoreCase)
                || kind.Contains("elicitation", StringComparison.OrdinalIgnoreCase)))
            {
                st = AgentState.Waiting;
                break;
            }
            if (kind == "user_message_chunk") { st = AgentState.Working; break; }
        }
        _cache[fi.FullName] = (fi.Length, fi.LastWriteTimeUtc, sid, st);
        return (sid, st);
    }
}

// =================== Kimi Code ===================
public sealed class KimiDetector : ExtraDetectorBase
{
    protected override List<Session> Scan()
    {
        var res = new List<Session>();
        var byId = new Dictionary<string, Session>(StringComparer.Ordinal);
        var kimiHome = ResolveHomeDir("KIMI_CODE_HOME", ".kimi-code");

        // 1) Active session locks (~/.kimi-code/locks/sessions/session_*.lock)
        var lockPids = new Dictionary<string, int>(StringComparer.Ordinal);
        var locksDir = Path.Combine(kimiHome, "locks", "sessions");
        if (Directory.Exists(locksDir))
        {
            foreach (var lf in Directory.EnumerateFiles(locksDir, "*.lock"))
            {
                try
                {
                    var j = JsonNode.Parse(ReadTextShared(lf));
                    int pid = (int?)j?["pid"] ?? 0;
                    var sid = Path.GetFileNameWithoutExtension(lf);
                    if (pid > 0 && Alive(pid))
                    {
                        lockPids[sid] = pid;
                        byId[sid] = new Session { Agent = "kimi", Id = sid, Pid = pid, State = AgentState.Working };
                    }
                }
                catch { }
            }
        }

        // 2) Recent wire.jsonl transcripts (prefer wire.jsonl, newest first per session)
        bool procAlive = AnyProcess("kimi");
        var logSeen = new HashSet<string>(StringComparer.Ordinal);
        var logFiles = new[] { Path.Combine(kimiHome, "sessions"), Path.Combine(Home, ".kimi", "sessions") }
            .SelectMany(root => RecentFiles(root, "*.jsonl", procAlive ? 3600 : 180, 10))
            .OrderByDescending(f => f.Name.Equals("wire.jsonl", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(f => f.LastWriteTimeUtc);
        foreach (var fi in logFiles)
        {
            var sid = ExtractSessionId(fi);
            if (!logSeen.Add(sid)) continue;
            var st = ParseKimiJsonl(fi);
            lockPids.TryGetValue(sid, out int pid);
            if (pid == 0 && !procAlive && st == AgentState.Free && (DateTime.UtcNow - fi.LastWriteTimeUtc).TotalSeconds > 120) continue;
            byId[sid] = new Session { Agent = "kimi", Id = sid, Pid = pid, State = st };
        }

        // 3) Real-time hook overrides (UserPromptSubmit / Stop)
        foreach (var hs in ScanStateFiles("kimi", 300))
        {
            var sid = hs.Id.EndsWith(":main", StringComparison.Ordinal) ? hs.Id[..^5] : hs.Id;
            if (byId.TryGetValue(sid, out var cur))
            {
                if (hs.Since >= cur.Since.AddSeconds(-2)) cur.State = hs.State;
            }
            else if (procAlive || lockPids.ContainsKey(sid) || (DateTime.UtcNow - hs.Since).TotalSeconds <= 180)
            {
                hs.Id = sid;
                byId[sid] = hs;
            }
        }

        res.AddRange(byId.Values);
        return res;
    }

    static string ExtractSessionId(FileInfo fi)
    {
        var dir = fi.Directory;
        if (dir?.Parent?.Name == "agents") dir = dir.Parent.Parent;
        return dir?.Name ?? Path.GetFileNameWithoutExtension(fi.Name);
    }

    AgentState ParseKimiJsonl(FileInfo fi) =>
        CachedFileState(fi.FullName, f =>
        {
            var lines = TailLines(f.FullName, 65536);
            for (int i = lines.Count - 1; i >= 0; i--)
            {
                var j = Parse(lines[i]); if (j == null) continue;
                var kind = (string)j["type"];
                if (kind == "interaction.request") return AgentState.Waiting;
                if (kind == "interaction.resolved") return AgentState.Working;
                if (kind == "turn.ended") return j["error"] != null ? AgentState.Error : AgentState.Free;
                if (kind == "turn.prompt") return AgentState.Working;
                if (kind is "step.retry" or "StepRetry") return AgentState.Working;
                if (kind is "step.interrupted" or "StepInterrupted")
                    return IsCancelledReason(j) ? AgentState.Free : AgentState.Error;
                if (kind == "context.append_loop_event")
                {
                    var ev = j["event"];
                    var et = (string)ev?["type"];
                    if (et is "step.begin" or "step.retry" or "StepRetry") return AgentState.Working;
                    if (et is "step.interrupted" or "StepInterrupted")
                        return IsCancelledReason(ev) ? AgentState.Free : AgentState.Error;
                }
            }
            return AgentState.Free;
        }, (f, s) => s == AgentState.Working && (DateTime.UtcNow - f.LastWriteTimeUtc).TotalSeconds > 120);

    static bool IsCancelledReason(JsonNode node) =>
        ((string)(node?["reason"] ?? node?["payload"]?["reason"]) ?? "").ToLowerInvariant() is "cancelled" or "canceled";
}

// =================== Pi & Oh My Pi ===================
public sealed class PiFamilyDetector : ExtraDetectorBase
{
    readonly string _agent;
    readonly string _envVar;
    readonly string[] _fallbackDir;

    public PiFamilyDetector(string agent, string envVar, params string[] fallbackDir)
    {
        _agent = agent;
        _envVar = envVar;
        _fallbackDir = fallbackDir;
    }

    protected override List<Session> Scan()
    {
        var byId = new Dictionary<string, Session>(StringComparer.Ordinal);
        // 1) Observer extension state files (real-time push with exact PID)
        foreach (var s in ScanStateFiles(_agent, 180))
            byId[s.Id] = s;

        // 2) Fallback: recent session JSONL files
        var baseDir = string.IsNullOrEmpty(_envVar)
            ? Path.Combine(new[] { Home }.Concat(_fallbackDir).ToArray())
            : ResolveHomeDir(_envVar, _fallbackDir);
        foreach (var fi in RecentFiles(Path.Combine(baseDir, "sessions"), "*.jsonl", 120, 8))
        {
            if (fi.FullName.Contains(".omp-gc-compress-", StringComparison.OrdinalIgnoreCase)) continue;
            var sid = Path.GetFileNameWithoutExtension(fi.Name);
            if (byId.Values.Any(x => sid.Contains(x.Id, StringComparison.Ordinal) || x.Id.Contains(sid, StringComparison.Ordinal))) continue;
            var st = ParsePiJsonl(fi);
            byId[sid] = new Session { Agent = _agent, Id = sid, State = st };
        }
        return byId.Values.ToList();
    }

    AgentState ParsePiJsonl(FileInfo fi) =>
        CachedFileState(fi.FullName, f =>
        {
            var lines = TailLines(f.FullName, 65536);
            for (int i = lines.Count - 1; i >= 0; i--)
            {
                var j = Parse(lines[i]); if (j == null) continue;
                if ((string)j["type"] != "message") continue;
                var msg = j["message"];
                var role = (string)msg?["role"];
                if (role == "user") return AgentState.Working;
                if (role == "assistant")
                {
                    var sr = (string)msg?["stopReason"];
                    if (sr == "error" || sr == "aborted") return AgentState.Error;
                    if (sr == "toolUse")
                    {
                        if (msg?["content"] is JsonArray blocks)
                            foreach (var b in blocks)
                                if (b is JsonObject obj && (string)obj["type"] == "toolCall" && ((string)obj["name"] ?? "").ToLowerInvariant() is "ask" or "ask_user" or "ask_question" or "question" or "request_user_input" or "confirm")
                                    return AgentState.Waiting;
                        return AgentState.Working;
                    }
                    return AgentState.Free;
                }
            }
            return AgentState.Free;
        }, (f, s) => s == AgentState.Working && (DateTime.UtcNow - f.LastWriteTimeUtc).TotalSeconds > 120);
}

// =================== GitHub Copilot CLI ===================
public sealed class CopilotDetector : ExtraDetectorBase
{
    protected override List<Session> Scan()
    {
        var byId = new Dictionary<string, Session>(StringComparer.Ordinal);
        var copHome = ResolveHomeDir("COPILOT_HOME", ".copilot");
        bool procAlive = AnyProcess("copilot");
        double maxAge = procAlive ? 3600 : 180;

        foreach (var fi in RecentFiles(Path.Combine(copHome, "session-state"), "events.jsonl", maxAge, 10))
        {
            var sid = fi.Directory?.Name ?? fi.Name;
            var (st, ended) = ParseEvents(fi);
            if (ended) continue;
            if (!procAlive && st == AgentState.Free && (DateTime.UtcNow - fi.LastWriteTimeUtc).TotalSeconds > 120) continue;
            byId[sid] = new Session { Agent = "copilot", Id = sid, State = st };
        }

        foreach (var hs in ScanStateFiles("copilot", 300))
        {
            if (byId.TryGetValue(hs.Id, out var cur))
            {
                if (hs.Since >= cur.Since.AddSeconds(-2)) cur.State = hs.State;
            }
            else if (procAlive || (DateTime.UtcNow - hs.Since).TotalSeconds <= 180)
            {
                byId[hs.Id] = hs;
            }
        }
        return byId.Values.ToList();
    }

    readonly Dictionary<string, (long len, DateTime mtime, AgentState st, bool ended)> _cache = new();

    (AgentState st, bool ended) ParseEvents(FileInfo fi)
    {
        if (!fi.Exists) return (AgentState.Free, false);
        if (_cache.TryGetValue(fi.FullName, out var c) && c.len == fi.Length && c.mtime == fi.LastWriteTimeUtc
            && !(c.st == AgentState.Working && (DateTime.UtcNow - fi.LastWriteTimeUtc).TotalSeconds > 120))
            return (c.st, c.ended);
        AgentState st = AgentState.Free;
        bool ended = false;
        var lines = TailLines(fi.FullName, 65536);
        for (int i = lines.Count - 1; i >= 0; i--)
        {
            var j = Parse(lines[i]); if (j == null) continue;
            var kind = (string)j["type"];
            if (kind == "session.shutdown") { ended = true; st = AgentState.Free; break; }
            if (kind == "session.error") { st = AgentState.Error; break; }
            if (kind == "abort") { st = AgentState.Free; break; }
            if (kind == "hook.start" && (string)j["data"]?["hookType"] == "agentStop")
            {
                var sr = (string)j["data"]?["input"]?["stopReason"];
                st = sr == "error" ? AgentState.Error : AgentState.Free;
                break;
            }
            if (kind is "permission.requested" or "elicitation.requested" || (kind == "hook.start" && (string)j["data"]?["hookType"] == "permissionRequest"))
            {
                st = AgentState.Waiting;
                break;
            }
            if (kind == "user.message" || kind == "assistant.turn_start") { st = AgentState.Working; break; }
        }
        _cache[fi.FullName] = (fi.Length, fi.LastWriteTimeUtc, st, ended);
        return (st, ended);
    }
}
