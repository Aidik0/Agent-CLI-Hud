using System.Runtime.InteropServices;
using System.Text;

namespace AgentCliHud;

internal static class Native
{
    public const int GWL_EXSTYLE = -20;
    public const int WS_EX_TOPMOST = 0x8, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80,
        WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x08000000;
    public const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;
    public const int ULW_ALPHA = 2;

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; public int Width => Right - Left; public int Height => Bottom - Top; }
    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X, Y; public POINT(int x, int y) { X = x; Y = y; } }
    [StructLayout(LayoutKind.Sequential)]
    public struct SIZE { public int cx, cy; public SIZE(int x, int y) { cx = x; cy = y; } }
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight; public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    public delegate bool EnumWindowsProc(IntPtr h, IntPtr l);

    [DllImport("user32.dll")] public static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
    [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] public static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("shell32.dll")] public static extern int SHQueryUserNotificationState(out int state);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr hIcon);

    public const uint GW_HWNDPREV = 3;

    public static string ClassOf(IntPtr h) { var sb = new StringBuilder(64); GetClassName(h, sb, 64); return sb.ToString(); }

    /// <summary>All taskbars (primary + secondary monitors).</summary>
    public static List<IntPtr> FindTaskbars()
    {
        var list = new List<IntPtr>();
        var p = FindWindow("Shell_TrayWnd", null);
        if (p != IntPtr.Zero) list.Add(p);
        IntPtr s = IntPtr.Zero;
        while ((s = FindWindowEx(IntPtr.Zero, s, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero) list.Add(s);
        return list;
    }

    /// <summary>Left edge of the tray (notification) area of a taskbar; falls back to right edge minus fallback.</summary>
    public static int TrayLeft(IntPtr taskbar, RECT bar)
    {
        var n = FindWindowEx(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
        if (n != IntPtr.Zero && GetWindowRect(n, out var r) && r.Width > 20 && r.Left > bar.Left && r.Left < bar.Right) return r.Left;
        return bar.Right - 300;
    }

    public static bool FullscreenBusy()
    {
        try { if (SHQueryUserNotificationState(out var st) == 0) return st == 2 || st == 3 || st == 4; } catch { }
        return false;
    }
}

/// <summary>32-bit premultiplied DIB + Graphics for UpdateLayeredWindow.</summary>
internal sealed class LayeredSurface : IDisposable
{
    public int W, H;
    IntPtr dc, dib, old;
    public Bitmap Bmp;
    public Graphics G;

    public LayeredSurface(int w, int h)
    {
        W = Math.Max(1, w); H = Math.Max(1, h);
        var scr = Native.GetDC(IntPtr.Zero);
        dc = Native.CreateCompatibleDC(scr);
        Native.ReleaseDC(IntPtr.Zero, scr);
        var bi = new Native.BITMAPINFOHEADER { biSize = 40, biWidth = W, biHeight = -H, biPlanes = 1, biBitCount = 32 };
        dib = Native.CreateDIBSection(dc, ref bi, 0, out var bits, IntPtr.Zero, 0);
        old = Native.SelectObject(dc, dib);
        Bmp = new Bitmap(W, H, W * 4, System.Drawing.Imaging.PixelFormat.Format32bppPArgb, bits);
        G = Graphics.FromImage(Bmp);
        G.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        G.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        G.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
    }

    public void Present(IntPtr hwnd, int x, int y)
    {
        var dst = new Native.POINT(x, y); var src = new Native.POINT(0, 0); var sz = new Native.SIZE(W, H);
        var bf = new Native.BLENDFUNCTION { BlendOp = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
        Native.UpdateLayeredWindow(hwnd, IntPtr.Zero, ref dst, ref sz, dc, ref src, 0, ref bf, Native.ULW_ALPHA);
    }

    public void Dispose()
    {
        G?.Dispose(); Bmp?.Dispose();
        if (dc != IntPtr.Zero) { Native.SelectObject(dc, old); Native.DeleteObject(dib); Native.DeleteDC(dc); dc = IntPtr.Zero; }
    }
}
