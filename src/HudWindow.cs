namespace AgentCliHud;

/// <summary>Click-through, per-pixel-alpha window pinned just under one taskbar.</summary>
public sealed class HudWindow : Form
{
    readonly IntPtr _taskbar; readonly bool _primary;
    LayeredSurface _surf;
    int _x, _y, _lastX, _lastW, _lastH;
    Native.RECT _bar; int _trayLeft, _off; string _pos = "left";
    public bool Visible2 { get; private set; }

    public HudWindow(IntPtr taskbar, bool primary)
    {
        _taskbar = taskbar; _primary = primary;
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
        Size = new Size(1, 1); Location = new Point(-10000, -10000);
    }

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOPMOST;
            cp.Style &= ~0x00C00000; // no caption
            return cp;
        }
    }

    public bool TaskbarAlive => Native.IsWindowVisible(_taskbar);
    public float DpiScale { get { uint d = Native.GetDpiForWindow(_taskbar); return d >= 96 ? d / 96f : 1f; } }

    /// <summary>Compute geometry from the taskbar. Returns false if the bar is hidden (auto-hide).</summary>
    public bool Geometry(Config cfg, out int h, out int maxW)
    {
        h = 40; maxW = 400;
        if (!Native.GetWindowRect(_taskbar, out var bar)) return false;
        bool horizontal = bar.Width > bar.Height;
        if (!horizontal) return false;                 // vertical taskbars not supported
        h = bar.Height; if (h < 12) return false;      // auto-hidden bar collapses to a sliver
        int trayLeft = Native.TrayLeft(_taskbar, bar);
        int off = _primary ? cfg.OffsetX : cfg.OffsetXSecondary;
        _bar = bar; _trayLeft = trayLeft; _off = off; _pos = cfg.Position ?? "left";
        _y = bar.Top;
        _x = bar.Left + off;
        maxW = _pos switch
        {
            "center" => Math.Max(100, trayLeft - bar.Left - 16),
            "tray_left" => Math.Max(100, trayLeft - bar.Left - off - 8),
            _ => Math.Max(100, trayLeft - _x - 8),
        };
        return true;
    }

    public void Draw(Renderer r, double t)
    {
        int w = r.Width, h = r.Height;
        _x = _pos switch
        {
            "center" => Math.Clamp(_bar.Left + (_bar.Width - w) / 2, _bar.Left + 4, Math.Max(_bar.Left + 4, _trayLeft - w - 4)),
            "tray_left" => Math.Max(_bar.Left + 4, _trayLeft - w - _off),
            _ => _bar.Left + _off,
        };
        if (_surf == null || _surf.W != w || _surf.H != h) { _surf?.Dispose(); _surf = new LayeredSurface(w, h); }
        r.Frame(_surf.G, t);
        if (!IsHandleCreated) { var _ = Handle; }
        _surf.Present(Handle, _x, _y);
        // keep directly beneath the taskbar in the topmost band
        var above = Native.GetWindow(Handle, Native.GW_HWNDPREV);
        if (above != _taskbar || !Visible2 || _lastW != w || _lastH != h || _lastX != _x)
        {
            Native.SetWindowPos(Handle, _taskbar, _x, _y, w, h, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
            Visible2 = true; _lastX = _x; _lastW = w; _lastH = h;
            _surf.Present(Handle, _x, _y);
        }
    }

    public void HideHud()
    {
        if (!Visible2) return;
        Native.SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0080 | Native.SWP_NOSIZE | Native.SWP_NOMOVE | Native.SWP_NOACTIVATE); // SWP_HIDEWINDOW
        Visible2 = false;
    }

    protected override void Dispose(bool d) { if (d) _surf?.Dispose(); base.Dispose(d); }
}
