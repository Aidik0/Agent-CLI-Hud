using System.Drawing.Drawing2D;
using Microsoft.Win32;

namespace AgentCliHud;

public interface IDetector { void Poll(List<Session> into); }

public sealed class TrayApp : ApplicationContext
{
    readonly Config _cfg;
    readonly Model _model = new();
    readonly List<IDetector> _detectors = new();
    readonly NotifyIcon _tray = new();
    readonly ToolStripMenuItem _miToggle = new(), _miRefresh = new(), _miSettings = new(), _miExit = new();
    readonly Dictionary<IntPtr, (HudWindow w, Renderer r, int ver, int minute, int h, int maxW, int cfgRev)> _huds = new();
    readonly System.Windows.Forms.Timer _frame = new(), _scan = new(), _poll = new(), _statPoll = new();
    readonly System.Threading.Timer _debounce;        // thread-pool debounce for watcher events (no UI-thread dependency)
    readonly List<FileSystemWatcher> _watchers = new();
    readonly DateTime _t0 = DateTime.UtcNow;
    readonly bool _demo;
    readonly Dictionary<string, AgentState> _lastStates = new(StringComparer.Ordinal);
    readonly Dictionary<string, System.Threading.Timer> _pendingDone = new(StringComparer.Ordinal);
    IntPtr _iconHandle;
    int _cfgRev; int _busy; volatile bool _disposed; SettingsForm _settings;

    public TrayApp(bool demo)
    {
        _demo = demo;
        _cfg = Config.Load();
        SoundPlayer.EnsureDefaultsExtracted();
        _debounce = new System.Threading.Timer(_ => { _ = LiveDetect(); }, null, Timeout.Infinite, Timeout.Infinite);
        Loc.Lang = _cfg.Lang;
        if (demo) _detectors.Add(new DemoDetector()); else { _detectors.AddRange(Detectors.CreateAll()); Task.Run(AgentHooks.EnsureInstalled); }

        _miToggle.Click += (_, _) => ToggleHidden();
        _miRefresh.Click += async (_, _) => await RefreshAll();
        _miSettings.Click += (_, _) => ShowSettings();
        _miExit.Click += (_, _) => { _tray.Visible = false; ExitThread(); };
        var menu = new ContextMenuStrip();
        menu.Items.AddRange(new ToolStripItem[] { _miToggle, _miRefresh, _miSettings, new ToolStripSeparator(), _miExit });
        menu.Opening += (_, _) => ApplyMenuText();
        _tray.ContextMenuStrip = menu;
        _tray.Icon = MakeIcon(out _iconHandle);
        _tray.Text = "Agent-CLI-Hud";
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ToggleHidden(); };
        _tray.Visible = true;
        ApplyMenuText();

        _frame.Interval = 33; _frame.Tick += (_, _) => Tick(); _frame.Start();
        _scan.Interval = 2000; _scan.Tick += (_, _) => ScanTaskbars(); _scan.Start();
        _poll.Interval = _cfg.RefreshSeconds * 1000; _poll.Tick += async (_, _) => await RefreshAll(); _poll.Start();
        if (!demo)
        {
            StartWatchers();
            _statPoll.Interval = 3000;
            _statPoll.Tick += (_, _) => _ = LiveDetect();
            _statPoll.Start();
        }
        ScanTaskbars();
        _ = RefreshAll();
        SystemEvents.DisplaySettingsChanged += (_, _) => ScanTaskbars();
    }

    // ---- state refresh: detectors + IP, all re-fetched together ----
    async Task RefreshAll()
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return;
        var ipTask = IpService.FetchAsync();
        try
        {
            var list = await Task.Run(() => { var l = new List<Session>(); foreach (var d in _detectors) { try { d.Poll(l); } catch { } } return l; });
            UpdateSessions(list);
        }
        finally { Interlocked.Exchange(ref _busy, 0); }
        var ip = await ipTask;
        if (ip.Ok) _model.SetIp(ip);   // keep last good value on failure
    }

    void StartWatchers()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var stateDir = Path.Combine(Config.Dir, "state");
        Directory.CreateDirectory(stateDir);
        Watch(stateDir, "*.json");
        Watch(Path.Combine(home, ".claude", "sessions"), "*.json");
        Watch(Path.Combine(home, ".gemini", "antigravity-cli", "presence"), "*.lock");
        Watch(Path.Combine(home, ".gemini", "antigravity-cli", "brain"), "transcript.jsonl", true);
        Watch(Path.Combine(home, ".grok", "sessions"), "updates.jsonl", true);
        Watch(Path.Combine(home, ".grok", "logs"), "updates.jsonl", true);
        Watch(Path.Combine(home, ".kimi-code", "locks", "sessions"), "*.lock");
        Watch(Path.Combine(home, ".kimi-code", "sessions"), "*.jsonl", true);
        Watch(Path.Combine(home, ".kimi", "sessions"), "*.jsonl", true);
        Watch(Path.Combine(home, ".pi", "agent", "sessions"), "*.jsonl", true);
        Watch(Path.Combine(home, ".omp", "agent", "sessions"), "*.jsonl", true);
        Watch(Path.Combine(home, ".copilot", "session-state"), "events.jsonl", true);
    }

    void Watch(string dir, string filter, bool subdirs = false)
    {
        try
        {
            if (!Directory.Exists(dir)) return;
            var w = new FileSystemWatcher(dir, filter) { IncludeSubdirectories = subdirs, NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.CreationTime };
            void OnEvt(object s, FileSystemEventArgs e)
            {
                if (_disposed) return;
                try { _debounce.Change(100, Timeout.Infinite); } catch (ObjectDisposedException) { }
            }
            w.Changed += OnEvt; w.Created += OnEvt; w.Deleted += OnEvt; w.Renamed += (s, e) => OnEvt(s, e);
            w.EnableRaisingEvents = true;
            _watchers.Add(w);
        }
        catch { }
    }

    // lightweight local-only refresh (files/processes) triggered by FileSystemWatcher events
    async Task LiveDetect()
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return;
        try { UpdateSessions(await Task.Run(CollectSessions)); }
        finally { Interlocked.Exchange(ref _busy, 0); }
    }
    List<Session> CollectSessions() { var l = new List<Session>(); foreach (var d in _detectors) { try { d.Poll(l); } catch { } } return l; }

    void UpdateSessions(List<Session> list)
    {
        lock (_lastStates)
        {
            var next = new Dictionary<string, AgentState>(StringComparer.Ordinal);
            foreach (var s in list)
            {
                var key = s.Agent + ":" + s.Id;
                next[key] = s.State;
                if (s.State != AgentState.Free && _pendingDone.Remove(key, out var oldT))
                    oldT.Dispose();
                if (!_demo && _lastStates.TryGetValue(key, out var prev) && prev != s.State)
                {
                    if (prev == AgentState.Working && s.State == AgentState.Free)
                    {
                        if (_pendingDone.Remove(key, out var prevT)) prevT.Dispose();
                        _pendingDone[key] = new System.Threading.Timer(_ =>
                        {
                            bool play = false;
                            lock (_lastStates)
                            {
                                if (_pendingDone.Remove(key, out var self)) self.Dispose();
                                if (!_disposed && _lastStates.TryGetValue(key, out var cur) && cur == AgentState.Free)
                                    play = true;
                            }
                            if (play) SoundPlayer.PlayForTransition(_cfg, AgentState.Working, AgentState.Free);
                        }, null, 1500, Timeout.Infinite);
                    }
                    else if (s.State != AgentState.Free)
                    {
                        SoundPlayer.PlayForTransition(_cfg, prev, s.State);
                    }
                }
            }
            foreach (var k in _pendingDone.Keys.ToList())
                if (!next.ContainsKey(k) && _pendingDone.Remove(k, out var t)) t.Dispose();
            _lastStates.Clear();
            foreach (var kv in next) _lastStates[kv.Key] = kv.Value;
        }
        _model.SetSessions(list);
    }

    void ToggleHidden()
    {
        _cfg.Hidden = !_cfg.Hidden; _cfg.Save();
        foreach (var h in _huds.Values) { h.w.HideHud(); }
        ApplyMenuText();
        Tick();
    }

    void ApplyMenuText()
    {
        _miToggle.Text = Loc.Get(_cfg.Hidden ? "show" : "hide");
        _miRefresh.Text = Loc.Get("refresh"); _miSettings.Text = Loc.Get("settings"); _miExit.Text = Loc.Get("exit");
    }

    public void ApplyConfig(Config c)
    {
        var cc = c.Clone();
        foreach (var p in typeof(Config).GetProperties().Where(p => p.CanWrite && p.Name != nameof(Config.Hidden))) p.SetValue(_cfg, p.GetValue(cc));
        _cfg.Save(); Loc.Lang = _cfg.Lang; _cfgRev++;
        _poll.Interval = _cfg.RefreshSeconds * 1000;
        AutoStart.Set(_cfg.AutoStart);
        ApplyMenuText();
    }
    public Config CurrentConfig() => _cfg.Clone();
    public void SavePreviewPrefs(string bgColor, List<string> hiddenAgents)
    {
        _cfg.PreviewBgColor = bgColor ?? "";
        _cfg.PreviewHiddenAgents = new List<string>(hiddenAgents ?? new());
        _cfg.Save();
    }
    public Model SharedModel => _model;

    void ShowSettings()
    {
        if (_settings == null || _settings.IsDisposed) _settings = new SettingsForm(this);
        _settings.Show(); _settings.Activate();
    }

    void ScanTaskbars()
    {
        var found = Native.FindTaskbars();
        foreach (var k in _huds.Keys.ToList())
            if (!found.Contains(k)) { _huds[k].w.Close(); _huds[k].r.Dispose(); _huds.Remove(k); }
        for (int i = 0; i < found.Count; i++)
            if (!_huds.ContainsKey(found[i]))
            {
                var w = new HudWindow(found[i], i == 0); w.Show();
                _huds[found[i]] = (w, new Renderer(), -1, -1, 0, 0, -1);
            }
    }

    void Tick()
    {
        double t = (DateTime.UtcNow - _t0).TotalSeconds;
        bool anim = false, working = false;
        bool busyFs = Native.FullscreenBusy();
        var now = DateTime.Now;
        foreach (var k in _huds.Keys.ToList())
        {
            var (w, r, ver, minute, h0, mw0, rev) = _huds[k];
            if (_cfg.Hidden || busyFs || !w.Geometry(_cfg, out int h, out int maxW)) { w.HideHud(); continue; }
            if (ver != _model.Version || minute != now.Minute || h != h0 || maxW != mw0 || rev != _cfgRev)
            {
                r.Layout(_cfg, _model, now, h, maxW, true, w.DpiScale * (_cfg.ScalePercent / 100f));
                _huds[k] = (w, r, _model.Version, now.Minute, h, maxW, _cfgRev);
            }
            w.Draw(r, t);
            anim |= r.Animated;
            working |= r.HasWorking;
        }
        _frame.Interval = !anim ? 500 : (working ? 33 : 66);
    }

    static Icon MakeIcon(out IntPtr handle)
    {
        try
        {
            var asm = System.Reflection.Assembly.GetExecutingAssembly();
            var res = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith(".app.png", StringComparison.OrdinalIgnoreCase));
            if (res != null)
            {
                using var s = asm.GetManifestResourceStream(res);
                using var src = new Bitmap(s);
                using var bmp32 = new Bitmap(32, 32);
                using (var g = Graphics.FromImage(bmp32))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(src, 0, 0, 32, 32);
                }
                handle = bmp32.GetHicon();
                return Icon.FromHandle(handle);
            }
        }
        catch { }
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var b = new SolidBrush(Color.FromArgb(0x2E, 0xCC, 0x71));
            g.FillEllipse(b, 6, 6, 20, 20);
            using var w = new Pen(Color.White, 2); g.DrawEllipse(w, 6, 6, 20, 20);
        }
        handle = bmp.GetHicon();
        return Icon.FromHandle(handle);
    }

    protected override void Dispose(bool d)
    {
        if (d)
        {
            _disposed = true;
            lock (_lastStates) { foreach (var t in _pendingDone.Values) t.Dispose(); _pendingDone.Clear(); }
            foreach (var w in _watchers) w.Dispose();
            _debounce.Dispose();
            _frame.Dispose();
            _scan.Dispose();
            _poll.Dispose();
            _statPoll.Dispose();
            _tray.Dispose();
            if (_iconHandle != IntPtr.Zero) { Native.DestroyIcon(_iconHandle); _iconHandle = IntPtr.Zero; }
            foreach (var h in _huds.Values) { h.w.Dispose(); h.r.Dispose(); }
        }
        base.Dispose(d);
    }
}

public static class AutoStart
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public static void Set(bool on)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(Key, true);
            if (on) k.SetValue("Agent-CLI-Hud", "\"" + Environment.ProcessPath + "\""); else k.DeleteValue("Agent-CLI-Hud", false);
        }
        catch { }
    }
}

public sealed class DemoDetector : IDetector
{
    public void Poll(List<Session> into)
    {
        into.Add(new Session { Agent = "claude", Id = "d1", State = AgentState.Working });
        into.Add(new Session { Agent = "codex", Id = "d2", State = AgentState.Free });
        into.Add(new Session { Agent = "antigravity", Id = "d3", State = AgentState.Waiting });
        into.Add(new Session { Agent = "claude", Id = "d4", State = AgentState.Error });
    }
}
