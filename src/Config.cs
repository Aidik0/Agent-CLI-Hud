using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgentCliHud;

public enum AgentState { Free, Working, Waiting, Error }

public sealed class Element
{
    public int Size { get; set; }   // px (font px for text, box px for icons)
    public int Gap { get; set; }    // px of space after the element
    public Element() { }
    public Element(int s, int g) { Size = s; Gap = g; }
}

public sealed class Config
{
    public string Language { get; set; } = "auto";           // auto | zh | en
    public int RefreshSeconds { get; set; } = 30;
    public int ScalePercent { get; set; } = 130;             // 50..300%
    public bool ShowTime { get; set; } = true;
    public bool ShowIp { get; set; } = true;
    public bool ShowCity { get; set; } = true;
    public int TimeOffsetHours { get; set; } = 0;            // -24..24
    public string FontPrimary { get; set; } = "Segoe UI Variable";
    public string FontFallback { get; set; } = "Microsoft YaHei UI";
    public bool FontBold { get; set; } = false;
    public bool TextOutline { get; set; } = true;
    public bool AutoStart { get; set; } = false;
    public bool Hidden { get; set; } = false;                // remembered show/hide
    public int OffsetX { get; set; } = 8;                    // px offset, primary
    public int OffsetXSecondary { get; set; } = 8;           // px offset, secondary
    public string Position { get; set; } = "left";           // left | center | tray_left
    public Element Time { get; set; } = new(16, 14);
    public Element Ip { get; set; } = new(13, 8);
    public Element City { get; set; } = new(13, 18);
    public Element AgentIcon { get; set; } = new(20, 6);
    public Element StateIcon { get; set; } = new(20, 14);
    public int EntryGap { get; set; } = 6;                   // extra gap between agent entries
    public Dictionary<string, string> CountryColors { get; set; } = new() { ["US"] = "#3B82F6", ["CN"] = "#EF4444" };
    public string DefaultColor { get; set; } = "#FFFFFF";
    public string PreviewBgColor { get; set; } = "";         // "" = checkerboard, or #RRGGBB
    public List<string> PreviewHiddenAgents { get; set; } = new();
    public bool SoundMuted { get; set; } = false;
    public string SoundDone { get; set; } = "";              // "" = default embedded notification_done.mp3
    public string SoundStop { get; set; } = "";              // "" = default embedded notification_stop.mp3
    public string SoundError { get; set; } = "";             // "" = default embedded notification_error.mp3

    // ---- persistence ----
    [JsonIgnore] public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Agent-CLI-Hud");
    [JsonIgnore] public static string FilePath => Path.Combine(Dir, "config.json");
    static readonly JsonSerializerOptions Opt = new() { WriteIndented = true };

    public static Config Load()
    {
        try { if (File.Exists(FilePath)) return Normalize(JsonSerializer.Deserialize<Config>(File.ReadAllText(FilePath)) ?? new Config()); } catch { }
        return new Config();
    }
    public void Save()
    {
        try { Directory.CreateDirectory(Dir); var tmp = FilePath + ".tmp"; File.WriteAllText(tmp, JsonSerializer.Serialize(this, Opt)); File.Move(tmp, FilePath, true); } catch { }
    }
    public Config Clone() => JsonSerializer.Deserialize<Config>(JsonSerializer.Serialize(this));
    static Config Normalize(Config c)
    {
        c.RefreshSeconds = Math.Clamp(c.RefreshSeconds, 2, 3600);
        c.ScalePercent = Math.Clamp(c.ScalePercent, 50, 300);
        c.TimeOffsetHours = Math.Clamp(c.TimeOffsetHours, -24, 24);
        if (c.Position is not ("left" or "center" or "tray_left")) c.Position = "left";
        c.PreviewHiddenAgents ??= new();
        c.SoundDone ??= "";
        c.SoundStop ??= "";
        c.SoundError ??= "";
        return c;
    }
    public string Lang => Language == "auto" ? (System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh" ? "zh" : "en") : Language;
}

public sealed class Session
{
    public string Agent;      // claude | codex | antigravity
    public string Id;
    public int Pid;
    public AgentState State;
    public DateTime Since = DateTime.UtcNow;
    public DateTime? ExpireAt;   // for lingering error entries
}

public sealed class IpInfo
{
    public string CountryCode = "", Ip = "", City = "";
    public bool Ok;
}

/// <summary>Thread-safe shared model: sessions + ip info.</summary>
public sealed class Model
{
    readonly object _l = new();
    List<Session> _sessions = new();
    IpInfo _ip = new();
    public int Version;   // bumped on change

    public void SetSessions(List<Session> s) { lock (_l) { _sessions = s; Version++; } }
    public List<Session> Sessions() { lock (_l) return _sessions.Select(x => x).ToList(); }
    public void SetIp(IpInfo i) { lock (_l) { _ip = i; Version++; } }
    public IpInfo Ip() { lock (_l) return _ip; }
}

public static class Loc
{
    static readonly Dictionary<string, (string zh, string en)> T = new()
    {
        ["show"] = ("显示", "Show"), ["hide"] = ("隐藏", "Hide"),
        ["refresh"] = ("更新状态", "Update status"), ["settings"] = ("设置", "Settings"), ["exit"] = ("退出", "Exit"),
    };
    public static string Lang = "zh";
    public static string Get(string k) => T.TryGetValue(k, out var v) ? (Lang == "zh" ? v.zh : v.en) : k;
}
