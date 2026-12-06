using System.Drawing.Text;

namespace AgentCliHud;

public sealed class SettingsForm : Form
{
    sealed class PreviewPanel : Panel { public PreviewPanel() { DoubleBuffered = true; ResizeRedraw = true; } }

    readonly TrayApp _app;
    Config _c;
    readonly Renderer _r = new();
    readonly Model _demo = new();
    readonly PreviewPanel _preview = new() { Height = 64, Dock = DockStyle.Top };
    readonly System.Windows.Forms.Timer _animTimer = new() { Interval = 33 };
    readonly DateTime _t0 = DateTime.UtcNow;
    bool _dirty = true;
    static string L(string zh, string en) => Loc.Lang == "zh" ? zh : en;

    static readonly (string id, string label, AgentState st)[] PreviewAgents =
    {
        ("claude", "Claude", AgentState.Working),
        ("codex", "Codex", AgentState.Free),
        ("antigravity", "Antigravity", AgentState.Waiting),
        ("grok", "Grok", AgentState.Error),
        ("kimi", "Kimi", AgentState.Working),
        ("pi", "Pi", AgentState.Free),
        ("omp", "OMP", AgentState.Waiting),
        ("copilot", "Copilot", AgentState.Working),
    };

    public SettingsForm(TrayApp app)
    {
        _app = app; _c = app.CurrentConfig();
        Loc.Lang = _c.Lang;
        Text = L("Agent-CLI-Hud 设置", "Agent-CLI-Hud Settings");
        Font = new Font("Microsoft YaHei UI", 9f);
        StartPosition = FormStartPosition.CenterScreen; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false;
        ClientSize = new Size(880, 660);
        _demo.SetIp(new IpInfo { Ok = true, CountryCode = "US", Ip = "207.151.82.66", City = "Los Angles" });
        RebuildPreviewSessions();

        _preview.Paint += PreviewPaint;
        var pvBar = BuildPreviewToolbar();

        var tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.TabPages.Add(BuildGeneral()); tabs.TabPages.Add(BuildLayout()); tabs.TabPages.Add(BuildFonts()); tabs.TabPages.Add(BuildSounds());

        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 44, Padding = new Padding(8) };
        var apply = new Button { Text = L("应用", "Apply"), Width = 90 }; apply.Click += (_, _) => { _app.ApplyConfig(_c); _dirty = true; _preview.Invalidate(); };
        var ok = new Button { Text = L("确定", "OK"), Width = 90 }; ok.Click += (_, _) => { _app.ApplyConfig(_c); Close(); };
        var cancel = new Button { Text = L("取消", "Cancel"), Width = 90 }; cancel.Click += (_, _) => Close();
        bottom.Controls.AddRange(new Control[] { cancel, ok, apply });

        Controls.Add(tabs); Controls.Add(bottom); Controls.Add(pvBar); Controls.Add(_preview);
        _animTimer.Tick += (_, _) => _preview.Invalidate();
        _animTimer.Start();
        FormClosed += (_, _) => { _animTimer.Stop(); _animTimer.Dispose(); _r.Dispose(); };
    }

    void RebuildPreviewSessions()
    {
        var list = new List<Session>();
        int idx = 1;
        foreach (var (id, _, st) in PreviewAgents)
        {
            if (!_c.PreviewHiddenAgents.Contains(id))
                list.Add(new Session { Agent = id, Id = (idx++).ToString(), State = st });
        }
        _demo.SetSessions(list);
        _dirty = true;
        _preview.Invalidate();
    }

    Control BuildPreviewToolbar()
    {
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(8, 4, 8, 4) };
        var swatch = new Panel { Width = 18, Height = 18, BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(2, 5, 4, 3) };
        void SyncSwatch()
        {
            if (!string.IsNullOrEmpty(_c.PreviewBgColor))
            {
                try { swatch.BackColor = ColorTranslator.FromHtml(_c.PreviewBgColor); return; } catch { }
            }
            swatch.BackColor = Color.FromArgb(70, 70, 80);
        }
        SyncSwatch();

        var btnColor = new Button { Text = L("背景色(选色板)", "Bg Color..."), AutoSize = true, Margin = new Padding(0, 2, 4, 2) };
        btnColor.Click += (_, _) =>
        {
            using var cd = new ColorDialog { FullOpen = true, AnyColor = true, Color = swatch.BackColor };
            if (cd.ShowDialog(this) == DialogResult.OK)
            {
                _c.PreviewBgColor = ColorTranslator.ToHtml(cd.Color);
                _app.SavePreviewPrefs(_c.PreviewBgColor, _c.PreviewHiddenAgents);
                SyncSwatch();
                _preview.Invalidate();
            }
        };
        var btnChecker = new Button { Text = L("透明棋盘格", "Checkerboard"), AutoSize = true, Margin = new Padding(0, 2, 12, 2) };
        btnChecker.Click += (_, _) => { _c.PreviewBgColor = ""; _app.SavePreviewPrefs(_c.PreviewBgColor, _c.PreviewHiddenAgents); SyncSwatch(); _preview.Invalidate(); };

        bar.Controls.Add(new Label { Text = L("预览背景:", "Preview bg:"), AutoSize = true, Margin = new Padding(0, 7, 2, 3) });
        bar.Controls.Add(swatch);
        bar.Controls.Add(btnColor);
        bar.Controls.Add(btnChecker);
        bar.Controls.Add(new Label { Text = L("显示图标:", "Icons:"), AutoSize = true, Margin = new Padding(4, 7, 4, 3) });

        foreach (var (id, label, _) in PreviewAgents)
        {
            var agentId = id;
            var chk = new CheckBox { Text = label, Checked = !_c.PreviewHiddenAgents.Contains(agentId), AutoSize = true, Margin = new Padding(2, 5, 6, 2) };
            chk.CheckedChanged += (_, _) =>
            {
                if (chk.Checked) _c.PreviewHiddenAgents.RemoveAll(x => x == agentId);
                else if (!_c.PreviewHiddenAgents.Contains(agentId)) _c.PreviewHiddenAgents.Add(agentId);
                _app.SavePreviewPrefs(_c.PreviewBgColor, _c.PreviewHiddenAgents);
                RebuildPreviewSessions();
            };
            bar.Controls.Add(chk);
        }
        return bar;
    }

    void Changed() { }

    void PreviewPaint(object s, PaintEventArgs e)
    {
        var g = e.Graphics; var rc = _preview.ClientRectangle;
        bool customBg = false;
        if (!string.IsNullOrEmpty(_c.PreviewBgColor))
        {
            try
            {
                using var bg = new SolidBrush(ColorTranslator.FromHtml(_c.PreviewBgColor));
                g.FillRectangle(bg, rc);
                customBg = true;
            }
            catch { }
        }
        if (!customBg)
        {
            using var a = new SolidBrush(Color.FromArgb(70, 70, 80));
            using var b = new SolidBrush(Color.FromArgb(95, 95, 105));
            for (int y = 0; y < rc.Height; y += 8) for (int x = 0; x < rc.Width; x += 8) g.FillRectangle(((x + y) / 8) % 2 == 0 ? a : b, x, y, 8, 8);
        }
        int h = rc.Height - 8;
        if (_dirty) { _r.Layout(_c, _demo, DateTime.Now, h, rc.Width - 20, true, (DeviceDpi >= 96 ? DeviceDpi / 96f : 1f) * (_c.ScalePercent / 100f)); _dirty = false; }
        using var surf = new LayeredSurface(_r.Width, _r.Height);
        _r.Frame(surf.G, (DateTime.UtcNow - _t0).TotalSeconds);
        g.DrawImageUnscaled(surf.Bmp, 10, 4);
    }

    // ---- UI helpers ----
    static TabPage Page(string t) => new(t) { AutoScroll = true, Padding = new Padding(12) };
    static TableLayoutPanel Table(int cols = 2)
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = cols };
        for (int i = 0; i < cols; i++) t.ColumnStyles.Add(new ColumnStyle(i == 0 ? SizeType.AutoSize : SizeType.Percent, 100));
        return t;
    }
    static Label Lbl(string s) => new() { Text = s, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 12, 3) };

    NumericUpDown Num(int min, int max, int val, Action<int> set)
    {
        var n = new NumericUpDown { Minimum = min, Maximum = max, Value = Math.Clamp(val, min, max), Width = 70 };
        n.ValueChanged += (_, _) => { set((int)n.Value); Changed(); };
        return n;
    }

    CheckBox Chk(string text, bool v, Action<bool> set)
    {
        var c = new CheckBox { Text = text, Checked = v, AutoSize = true, Margin = new Padding(3, 6, 3, 3) };
        c.CheckedChanged += (_, _) => { set(c.Checked); Changed(); }; return c;
    }

    TabPage BuildGeneral()
    {
        var p = Page(L("常规", "General")); var t = Table();
        void Row(string label, Control c) { t.Controls.Add(Lbl(label)); t.Controls.Add(c); }
        Row(L("更新频率(秒)", "Update interval (s)"), Num(2, 3600, _c.RefreshSeconds, v => _c.RefreshSeconds = v));
        Row(L("显示比例(%)", "Display scale (%)"), Num(50, 300, _c.ScalePercent, v => _c.ScalePercent = v));
        t.Controls.Add(new Label()); t.Controls.Add(Chk(L("显示时间", "Show time"), _c.ShowTime, v => _c.ShowTime = v));
        t.Controls.Add(new Label()); t.Controls.Add(Chk(L("显示IP", "Show IP"), _c.ShowIp, v => _c.ShowIp = v));
        t.Controls.Add(new Label()); t.Controls.Add(Chk(L("显示城市", "Show city"), _c.ShowCity, v => _c.ShowCity = v));

        // time offset stepper with +/- buttons, range -24..24
        var minus = new Button { Text = "−", Width = 32 }; var plus = new Button { Text = "+", Width = 32 };
        var val = new Label { AutoSize = false, Width = 50, TextAlign = ContentAlignment.MiddleCenter, Height = 24 };
        void Upd() { val.Text = (_c.TimeOffsetHours > 0 ? "+" : "") + _c.TimeOffsetHours; minus.Enabled = _c.TimeOffsetHours > -24; plus.Enabled = _c.TimeOffsetHours < 24; Changed(); }
        minus.Click += (_, _) => { _c.TimeOffsetHours = Math.Max(-24, _c.TimeOffsetHours - 1); Upd(); };
        plus.Click += (_, _) => { _c.TimeOffsetHours = Math.Min(24, _c.TimeOffsetHours + 1); Upd(); };
        var fp = new FlowLayoutPanel { AutoSize = true };
        fp.Controls.AddRange(new Control[] { minus, val, plus, new Label { Text = L("小时 (按24小时循环)", "hours (wraps at 24h)"), AutoSize = true, Margin = new Padding(8, 8, 0, 0) } });
        Upd(); Row(L("时间偏移", "Time offset"), fp);

        var pos = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 160 };
        pos.Items.AddRange(new object[] { L("任务栏最左", "Taskbar left"), L("任务栏居中", "Taskbar center"), L("状态栏左边", "Left of status bar") });
        pos.SelectedIndex = _c.Position == "center" ? 1 : _c.Position == "tray_left" ? 2 : 0;
        pos.SelectedIndexChanged += (_, _) => _c.Position = pos.SelectedIndex == 1 ? "center" : pos.SelectedIndex == 2 ? "tray_left" : "left";
        Row(L("显示位置", "Position"), pos);

        Row(L("主屏水平偏移(px)", "Primary offset X (px)"), Num(0, 2000, _c.OffsetX, v => _c.OffsetX = v));
        Row(L("副屏水平偏移(px)", "Secondary offset X (px)"), Num(0, 2000, _c.OffsetXSecondary, v => _c.OffsetXSecondary = v));

        var lang = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
        lang.Items.AddRange(new object[] { L("跟随系统", "Follow system"), "中文", "English" });
        lang.SelectedIndex = _c.Language == "zh" ? 1 : _c.Language == "en" ? 2 : 0;
        lang.SelectedIndexChanged += (_, _) => _c.Language = lang.SelectedIndex == 1 ? "zh" : lang.SelectedIndex == 2 ? "en" : "auto";
        Row(L("语言 (点确定后生效)", "Language (applies on OK)"), lang);
        t.Controls.Add(new Label()); t.Controls.Add(Chk(L("开机自启", "Start with Windows"), _c.AutoStart, v => _c.AutoStart = v));
        var hookPanel = new FlowLayoutPanel { AutoSize = true };
        var btnReinstall = new Button { Text = L("安装/修复 CLI Hooks", "Install/Repair CLI Hooks"), AutoSize = true };
        btnReinstall.Click += (_, _) => { AgentHooks.EnsureInstalled(); MessageBox.Show(L("已写入 Claude / Codex Hooks（原配置已备份为 .agent-cli-hud.bak）", "Installed Claude / Codex hooks (originals backed up to .agent-cli-hud.bak)."), "Agent-CLI-Hud"); };
        var btnRemove = new Button { Text = L("移除 CLI Hooks", "Remove CLI Hooks"), AutoSize = true };
        btnRemove.Click += (_, _) => { AgentHooks.Uninstall(); MessageBox.Show(L("已从 Claude / Codex 配置中移除 Agent-CLI-Hud Hooks", "Removed Agent-CLI-Hud hooks from Claude / Codex configs."), "Agent-CLI-Hud"); };
        hookPanel.Controls.AddRange(new Control[] { btnReinstall, btnRemove });
        Row("CLI Hooks", hookPanel);
        p.Controls.Add(t); return p;
    }

    TabPage BuildLayout()
    {
        var p = Page(L("布局 (px)", "Layout (px)")); var t = Table(3);
        t.Controls.Add(new Label()); t.Controls.Add(Lbl(L("大小", "Size"))); t.Controls.Add(Lbl(L("后间距", "Gap after")));
        void Row(string name, Element e)
        {
            t.Controls.Add(Lbl(name));
            t.Controls.Add(Num(6, 80, e.Size, v => e.Size = v));
            t.Controls.Add(Num(0, 200, e.Gap, v => e.Gap = v));
        }
        Row(L("时间", "Time"), _c.Time); Row("IP", _c.Ip); Row(L("城市", "City"), _c.City);
        Row(L("AI 图标", "AI icon"), _c.AgentIcon); Row(L("状态图标", "State icon"), _c.StateIcon);
        t.Controls.Add(Lbl(L("AI 条目间距", "Entry spacing"))); t.Controls.Add(new Label()); t.Controls.Add(Num(0, 200, _c.EntryGap, v => _c.EntryGap = v));
        p.Controls.Add(t); return p;
    }

    TabPage BuildFonts()
    {
        var p = Page(L("字体与颜色", "Fonts & colors")); var t = Table();
        var fams = new InstalledFontCollection().Families.Select(f => f.Name).OrderBy(x => x).ToArray();
        Control FontBox(string cur, Action<string> set)
        {
            var box = new Panel { Width = 300, Height = 108, Margin = new Padding(3, 4, 3, 6) };
            var tb = new TextBox { Dock = DockStyle.Top, Text = cur };
            var lb = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
            bool sync = false;
            void Fill(string q)
            {
                lb.BeginUpdate(); lb.Items.Clear();
                foreach (var f in fams)
                    if (string.IsNullOrEmpty(q) || f.Contains(q, StringComparison.OrdinalIgnoreCase)) lb.Items.Add(f);
                lb.EndUpdate();
            }
            Fill("");
            lb.SelectedItem = fams.FirstOrDefault(f => f.Equals(cur, StringComparison.OrdinalIgnoreCase));
            tb.TextChanged += (_, _) =>
            {
                if (sync) return;
                var q = tb.Text.Trim();
                Fill(q);
                var exact = fams.FirstOrDefault(f => f.Equals(q, StringComparison.OrdinalIgnoreCase));
                if (exact != null) set(exact);
            };
            lb.SelectedIndexChanged += (_, _) =>
            {
                if (lb.SelectedItem is not string s) return;
                sync = true; tb.Text = s; tb.SelectionStart = s.Length; sync = false;
                set(s);
            };
            box.Controls.Add(lb); box.Controls.Add(tb);
            return box;
        }
        t.Controls.Add(Lbl(L("主字体", "Primary font"))); t.Controls.Add(FontBox(_c.FontPrimary, v => _c.FontPrimary = v));
        t.Controls.Add(Lbl(L("备用中文字体", "Fallback (CJK) font"))); t.Controls.Add(FontBox(_c.FontFallback, v => _c.FontFallback = v));
        t.Controls.Add(new Label()); t.Controls.Add(Chk(L("字体加粗", "Bold font"), _c.FontBold, v => _c.FontBold = v));
        t.Controls.Add(new Label()); t.Controls.Add(Chk(L("文字描边/阴影", "Text outline/shadow"), _c.TextOutline, v => _c.TextOutline = v));
        TextBox Hex(string label, string cur, Action<string> set)
        {
            t.Controls.Add(Lbl(label)); var b = new TextBox { Text = cur, Width = 100 };
            b.TextChanged += (_, _) => { set(b.Text); Changed(); }; t.Controls.Add(b); return b;
        }
        Hex(L("其他国家颜色", "Other countries"), _c.DefaultColor, v => _c.DefaultColor = v);
        Hex("US", _c.CountryColors.GetValueOrDefault("US", "#3B82F6"), v => _c.CountryColors["US"] = v);
        Hex("CN", _c.CountryColors.GetValueOrDefault("CN", "#EF4444"), v => _c.CountryColors["CN"] = v);
        p.Controls.Add(t); return p;
    }

    TabPage BuildSounds()
    {
        SoundPlayer.EnsureDefaultsExtracted();
        var p = Page(L("声音通知", "Sounds")); var t = Table();
        t.Controls.Add(new Label());
        t.Controls.Add(Chk(L("一键静音（不播放任何通知音频）", "Mute all notification sounds"), _c.SoundMuted, v => _c.SoundMuted = v));

        void SoundRow(string label, string defFile, Func<string> get, Action<string> set)
        {
            var fp = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 2, 0, 2) };
            var tb = new TextBox
            {
                Width = 340,
                Text = get(),
                PlaceholderText = L("默认: ", "Default: ") + defFile,
                Margin = new Padding(3, 4, 6, 3)
            };
            tb.TextChanged += (_, _) => set(tb.Text.Trim());

            var btnBrowse = new Button { Text = L("浏览...", "Browse..."), AutoSize = true };
            btnBrowse.Click += (_, _) =>
            {
                using var dlg = new OpenFileDialog
                {
                    Filter = L("音频文件 (*.mp3;*.wav;*.wma)|*.mp3;*.wav;*.wma|所有文件 (*.*)|*.*", "Audio files (*.mp3;*.wav;*.wma)|*.mp3;*.wav;*.wma|All files (*.*)|*.*"),
                    CheckFileExists = true
                };
                var cur = SoundPlayer.ResolvePath(tb.Text, defFile);
                if (File.Exists(cur))
                {
                    dlg.InitialDirectory = Path.GetDirectoryName(cur);
                    dlg.FileName = Path.GetFileName(cur);
                }
                if (dlg.ShowDialog(this) == DialogResult.OK) tb.Text = dlg.FileName;
            };

            var btnTest = new Button { Text = L("▶ 播放", "▶ Play"), AutoSize = true };
            btnTest.Click += (_, _) => SoundPlayer.PlayFile(SoundPlayer.ResolvePath(tb.Text, defFile));

            var btnReset = new Button { Text = L("恢复默认", "Reset"), AutoSize = true };
            btnReset.Click += (_, _) => tb.Text = "";

            fp.Controls.AddRange(new Control[] { tb, btnBrowse, btnTest, btnReset });
            t.Controls.Add(Lbl(label));
            t.Controls.Add(fp);
        }

        SoundRow(L("完成 (Working → Free)", "Done (Working → Free)"), SoundPlayer.DefaultDoneFile, () => _c.SoundDone, v => _c.SoundDone = v);
        SoundRow(L("等待 (→ Waiting)", "Stop (→ Waiting)"), SoundPlayer.DefaultStopFile, () => _c.SoundStop, v => _c.SoundStop = v);
        SoundRow(L("异常 (→ Error)", "Error (→ Error)"), SoundPlayer.DefaultErrorFile, () => _c.SoundError, v => _c.SoundError = v);

        t.Controls.Add(new Label());
        t.Controls.Add(new Label
        {
            Text = L("提示：Agent CLI 刚启动时不会播放音频；仅在已有会话发生状态切换时触发。留空表示使用内置默认音频。", "Note: No audio plays when an Agent CLI first starts; only state transitions on tracked sessions trigger sounds. Leave blank for default."),
            AutoSize = true,
            MaximumSize = new Size(560, 0),
            ForeColor = Color.DimGray,
            Margin = new Padding(3, 10, 3, 3)
        });
        p.Controls.Add(t);
        return p;
    }
}
