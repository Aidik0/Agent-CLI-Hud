using System.Drawing.Drawing2D;
using System.Reflection;

namespace AgentCliHud;

/// <summary>Lays out and draws the HUD content (shared by the taskbar window and the settings preview).</summary>
public sealed class Renderer : IDisposable
{
    sealed class Item
    {
        public string Kind;            // text | agent | state
        public RectangleF R;
        public string Text; public Color Color; public int FontSize;
        public Bitmap Icon; public AgentState State;
    }

    readonly Dictionary<string, Bitmap> _icons = new();
    readonly Dictionary<string, Font> _fonts = new();
    readonly Dictionary<string, Bitmap> _scaled = new();
    List<Item> _items = new();
    Bitmap _static;
    Config _cfg;
    public int Width { get; private set; } = 1;
    public int Height { get; private set; } = 1;
    public bool Animated { get; private set; }
    public bool HasWorking { get; private set; }

    public Renderer()
    {
        var asm = Assembly.GetExecutingAssembly();
        foreach (var n in asm.GetManifestResourceNames())
        {
            if (!n.EndsWith(".png")) continue;
            var key = n[..^4].Split('.').Last();
            using var s = asm.GetManifestResourceStream(n);
            _icons[key] = new Bitmap(s);
        }
        // user override: %APPDATA%\Agent-CLI-Hud\icons\<agent>.png
        try
        {
            foreach (var k in _icons.Keys.ToList())
            {
                var p = Path.Combine(Config.Dir, "icons", k + ".png");
                if (File.Exists(p)) { using var fs = File.OpenRead(p); _icons[k] = new Bitmap(fs); }
            }
        }
        catch { }
    }

    static string AgentIconKey(string agent) => agent == "codex" ? "chatgpt" : agent;

    Font GetFont(string family, int px, bool bold)
    {
        var key = family + "|" + px + "|" + bold;
        if (_fonts.TryGetValue(key, out var f)) return f;
        var style = bold ? FontStyle.Bold : FontStyle.Regular;
        try { f = new Font(family, px, style, GraphicsUnit.Pixel); }
        catch { f = new Font("Segoe UI", px, style, GraphicsUnit.Pixel); }
        return _fonts[key] = f;
    }

    static bool IsCjk(char c) => c >= 0x2E80;

    IEnumerable<(string s, Font f)> Runs(string text, int px)
    {
        var p = GetFont(_cfg.FontPrimary, px, _cfg.FontBold); var fb = GetFont(_cfg.FontFallback, px, _cfg.FontBold);
        var sb = new System.Text.StringBuilder(); bool? cur = null;
        foreach (var ch in text)
        {
            bool cj = IsCjk(ch);
            if (cur != null && cj != cur) { yield return (sb.ToString(), cur.Value ? fb : p); sb.Clear(); }
            cur = cj; sb.Append(ch);
        }
        if (sb.Length > 0) yield return (sb.ToString(), cur.Value ? fb : p);
    }

    static readonly StringFormat Fmt = new(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap };

    float MeasureText(Graphics g, string text, int px)
    {
        float w = 0; foreach (var (s, f) in Runs(text, px)) w += g.MeasureString(s, f, 10000, Fmt).Width; return w;
    }

    static Color Hex(string s, Color def)
    {
        try { return ColorTranslator.FromHtml(s); } catch { return def; }
    }

    /// <summary>Rebuild layout. maxWidth limits total width (overflow collapses to +N).</summary>
    public void Layout(Config cfg, Model m, DateTime now, int height, int maxWidth, bool outline = true, float scale = 1f)
    {
        _cfg = cfg; Height = Math.Max(1, height);
        _items = new List<Item>(); Animated = false; HasWorking = false;
        int S(int v) => Math.Max(1, (int)Math.Round(v * scale));
        using var mb = new Bitmap(1, 1); using var g = Graphics.FromImage(mb);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
        float x = S(4);

        void AddText(string t, Color c, Element e)
        {
            int sz = S(e.Size), gp = S(e.Gap);
            float w = MeasureText(g, t, sz);
            _items.Add(new Item { Kind = "text", Text = t, Color = c, FontSize = sz, R = new RectangleF(x, 0, w, Height) });
            x += w + gp;
        }

        if (cfg.ShowTime) AddText(now.AddHours(cfg.TimeOffsetHours).ToString("HH:mm"), Color.White, cfg.Time);
        var ip = m.Ip();
        bool have = ip.Ip.Length > 0;
        var ipColor = have ? (cfg.CountryColors.TryGetValue(ip.CountryCode ?? "", out var hx) ? Hex(hx, Color.White) : Hex(cfg.DefaultColor, Color.White)) : Color.FromArgb(156, 163, 175);
        if (cfg.ShowIp) AddText(have ? ip.Ip : "--", ipColor, cfg.Ip);
        if (cfg.ShowCity) AddText(have && ip.City.Length > 0 ? ip.City : "--", ipColor, cfg.City);

        var ss = m.Sessions();
        int agSz = S(cfg.AgentIcon.Size), agGp = S(cfg.AgentIcon.Gap), stSz = S(cfg.StateIcon.Size), stGp = S(cfg.StateIcon.Gap), entGp = S(cfg.EntryGap);
        float entryW = agSz + agGp + stSz + stGp + entGp;
        int shown = 0;
        foreach (var s in ss)
        {
            bool last = shown == ss.Count - 1;
            if (x + entryW > maxWidth && !last || x + entryW > maxWidth + entryW)
            {
                int rest = ss.Count - shown;
                AddText("+" + rest, Color.White, cfg.City);
                break;
            }
            _icons.TryGetValue(AgentIconKey(s.Agent), out var ic);
            float ay = (Height - agSz) / 2f, sy = (Height - stSz) / 2f;
            _items.Add(new Item { Kind = "agent", Icon = ic, R = new RectangleF(x, ay, agSz, agSz) });
            x += agSz + agGp;
            _items.Add(new Item { Kind = "state", State = s.State, R = new RectangleF(x, sy, stSz, stSz) });
            x += stSz + stGp + entGp;
            Animated = true;
            if (s.State == AgentState.Working) HasWorking = true;
            shown++;
        }
        Width = Math.Max(1, (int)Math.Ceiling(x));
        _scaled.Clear();
        BuildStatic(outline && cfg.TextOutline);
    }

    void BuildStatic(bool outline)
    {
        _static?.Dispose();
        _static = new Bitmap(Width, Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(_static);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        using var shadow = new SolidBrush(Color.FromArgb(150, 0, 0, 0));
        foreach (var it in _items)
        {
            if (it.Kind == "text")
            {
                float tx = it.R.X;
                foreach (var (s, f) in Runs(it.Text, it.FontSize))
                {
                    float w = g.MeasureString(s, f, 10000, Fmt).Width;
                    float ty = (Height - f.GetHeight(g)) / 2f;
                    if (outline)
                        foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1), (1, 1) })
                            g.DrawString(s, f, shadow, tx + dx, ty + dy, Fmt);
                    using var b = new SolidBrush(it.Color);
                    g.DrawString(s, f, b, tx, ty, Fmt);
                    tx += w;
                }
            }
            else if (it.Kind == "agent" && it.Icon != null)
            {
                g.DrawImage(it.Icon, new RectangleF(it.R.X, it.R.Y, it.R.Width, it.R.Height));
            }
        }
    }

    /// <summary>Draw one frame (static layer + animated state icons).</summary>
    public void Frame(Graphics g, double t)
    {
        g.Clear(Color.Transparent);
        if (_static != null) g.DrawImageUnscaled(_static, 0, 0);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        foreach (var it in _items)
            if (it.Kind == "state")
                DrawState(g, it.State, it.R.X + it.R.Width / 2, it.R.Y + it.R.Height / 2, it.R.Width, t);
    }

    // ---------------- animations ----------------
    static void Glow(Graphics g, float cx, float cy, float r, Color c, float alpha)
    {
        using var p = new GraphicsPath(); p.AddEllipse(cx - r, cy - r, 2 * r, 2 * r);
        using var pg = new PathGradientBrush(p) { CenterColor = Color.FromArgb((int)(255 * Math.Clamp(alpha, 0, 1)), c), SurroundColors = new[] { Color.FromArgb(0, c) } };
        g.FillPath(pg, p);
    }

    static Color Hsl(double h, double s, double l)
    {
        double c = (1 - Math.Abs(2 * l - 1)) * s, hp = h / 60, x = c * (1 - Math.Abs(hp % 2 - 1)), m = l - c / 2;
        double r, gg, b;
        if (hp < 1) { r = c; gg = x; b = 0; } else if (hp < 2) { r = x; gg = c; b = 0; } else if (hp < 3) { r = 0; gg = c; b = x; }
        else if (hp < 4) { r = 0; gg = x; b = c; } else if (hp < 5) { r = x; gg = 0; b = c; } else { r = c; gg = 0; b = x; }
        return Color.FromArgb((int)((r + m) * 255), (int)((gg + m) * 255), (int)((b + m) * 255));
    }

    static void Disc(Graphics g, float cx, float cy, float r, Color c, float a)
    {
        using var b = new SolidBrush(Color.FromArgb((int)(255 * Math.Clamp(a, 0, 1)), c));
        g.FillEllipse(b, cx - r, cy - r, 2 * r, 2 * r);
    }

    static readonly Color Green = Color.FromArgb(0x2E, 0xCC, 0x71), Red = Color.FromArgb(0xFF, 0x3B, 0x30), Orange = Color.FromArgb(0xFF, 0x95, 0x00);

    public static void DrawState(Graphics g, AgentState st, float cx, float cy, float s, double t)
    {
        float f = s / 24f;
        switch (st)
        {
            case AgentState.Free: // glow circle + expanding halo
            {
                float core = 6 * f;
                double p = (t % 2.0) / 2.0; float e = (float)(1 - (1 - p) * (1 - p));
                Disc(g, cx, cy, core * (0.6f + 1.4f * e), Green, (float)(0.7 * (1 - p)));
                Glow(g, cx, cy, core * 2.2f, Green, 0.55f);
                Disc(g, cx, cy, core, Green, 1f);
                break;
            }
            case AgentState.Error: // breathing glow circle (fast)
            {
                float core = 6 * f; float u = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * t / 1.1));
                Glow(g, cx, cy, core * 2.4f, Red, 0.35f + 0.5f * u);
                Disc(g, cx, cy, core, Red, 0.6f + 0.4f * u);
                break;
            }
            case AgentState.Waiting: // rounded square rotating about its own centre
            {
                float side = 12 * f, rad = 3.5f * f;
                Glow(g, cx, cy, side * 1.1f, Orange, 0.45f);
                var st0 = g.Save();
                g.TranslateTransform(cx, cy); g.RotateTransform((float)(360.0 * ((t % 6.0) / 6.0)));
                using var path = RoundRect(-side / 2, -side / 2, side, side, rad);
                using var br = new SolidBrush(Orange);
                g.FillPath(br, path);
                g.Restore(st0);
                break;
            }
            default: // Working: 8 rainbow dots, clockwise slow rotation (4s/rev) + pulsing
            {
                int n = 8; float r = 9.5f * f;
                double rot = 2 * Math.PI * ((t % 4.0) / 4.0);
                for (int i = 0; i < n; i++)
                {
                    double a = i * 2 * Math.PI / n + rot;
                    double p = ((t + (1 - i / (double)n) * 1.2) % 1.2) / 1.2;
                    float u = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * p));
                    Disc(g, cx + (float)Math.Cos(a) * r, cy + (float)Math.Sin(a) * r, 2 * f * (0.6f + 0.75f * u), Hsl(i * 360.0 / n, 0.92, 0.62), 0.25f + 0.75f * u);
                }
                break;
            }
        }
    }

    static GraphicsPath RoundRect(float x, float y, float w, float h, float r)
    {
        var p = new GraphicsPath(); float d = r * 2;
        p.AddArc(x, y, d, d, 180, 90); p.AddArc(x + w - d, y, d, d, 270, 90);
        p.AddArc(x + w - d, y + h - d, d, d, 0, 90); p.AddArc(x, y + h - d, d, d, 90, 90); p.CloseFigure();
        return p;
    }

    public void Dispose()
    {
        _static?.Dispose();
        foreach (var f in _fonts.Values) f.Dispose();
        foreach (var b in _icons.Values) b.Dispose();
    }
}
