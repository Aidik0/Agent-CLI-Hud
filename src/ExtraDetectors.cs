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

    (string sid, AgentState st) ParseUpdates(FileInfo fi)
    {
        string sid = fi.Directory?.Name ?? fi.Name;
        var st = CachedFileState(fi.FullName, f =>
        {
            var lines = TailLines(f.FullName, 65536);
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
                    return sr == "error" ? AgentState.Error : AgentState.Free;
                }
                if (kind == "user_message_chunk") return AgentState.Working;
            }
            return AgentState.Free;
        }, (f, s) => s == AgentState.Working && (DateTime.UtcNow - f.LastWriteTimeUtc).TotalSeconds > 120);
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

        // 2) Recent wire.jsonl transcripts
        bool procAlive = AnyProcess("kimi");
        foreach (var root in new[] { Path.Combine(kimiHome, "sessions"), Path.Combine(Home, ".kimi", "sessions") })
        {
            foreach (var fi in RecentFiles(root, "*.jsonl", procAlive ? 3600 : 180, 10))
            {
                var sid = ExtractSessionId(fi);
                var st = ParseKimiJsonl(fi);
                lockPids.TryGetValue(sid, out int pid);
                if (pid == 0 && !procAlive && st == AgentState.Free && (DateTime.UtcNow - fi.LastWriteTimeUtc).TotalSeconds > 120) continue;
                byId[sid] = new Session { Agent = "kimi", Id = sid, Pid = pid, State = st };
            }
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
                if (kind == "context.append_loop_event")
                {
                    var et = (string)j["event"]?["type"];
                    if (et == "step.begin") return AgentState.Working;
                }
            }
            return AgentState.Free;
        }, (f, s) => s == AgentState.Working && (DateTime.UtcNow - f.LastWriteTimeUtc).TotalSeconds > 120);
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
                    if (sr == "toolUse") return AgentState.Working;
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

    (AgentState st, bool ended) ParseEvents(FileInfo fi)
    {
        bool ended = false;
        var st = CachedFileState(fi.FullName, f =>
        {
            var lines = TailLines(f.FullName, 65536);
            for (int i = lines.Count - 1; i >= 0; i--)
            {
                var j = Parse(lines[i]); if (j == null) continue;
                var kind = (string)j["type"];
                if (kind == "session.shutdown") { ended = true; return AgentState.Free; }
                if (kind == "abort") return AgentState.Free;
                if (kind == "hook.start" && (string)j["data"]?["hookType"] == "agentStop")
                {
                    var sr = (string)j["data"]?["input"]?["stopReason"];
                    return sr == "error" ? AgentState.Error : AgentState.Free;
                }
                if (kind == "user.message" || kind == "assistant.turn_start") return AgentState.Working;
            }
            return AgentState.Free;
        }, (f, s) => s == AgentState.Working && (DateTime.UtcNow - f.LastWriteTimeUtc).TotalSeconds > 120);
        return (st, ended);
    }
}
