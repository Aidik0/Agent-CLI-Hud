using System.Text;

namespace AgentCliHud;

/// <summary>Offscreen verification: renders HUD frames to PNG and dumps taskbar geometry.</summary>
public static class SelfTest
{
    public static void Run(string outDir)
    {
        Directory.CreateDirectory(outDir);
        var sb = new StringBuilder();
        foreach (var tb in Native.FindTaskbars())
        {
            Native.GetWindowRect(tb, out var r);
            var n = Native.FindWindowEx(tb, IntPtr.Zero, "TrayNotifyWnd", null);
            Native.RECT nr = default; if (n != IntPtr.Zero) Native.GetWindowRect(n, out nr);
            sb.AppendLine($"{Native.ClassOf(tb)} bar=({r.Left},{r.Top},{r.Right},{r.Bottom}) visible={Native.IsWindowVisible(tb)} notify=({nr.Left},{nr.Top},{nr.Right},{nr.Bottom}) trayLeft={Native.TrayLeft(tb, r)}");
        }
        File.WriteAllText(Path.Combine(outDir, "geometry.txt"), sb.ToString());
        var det = new StringBuilder();
        foreach (var dd in Detectors.CreateAll())
        {
            var ll = new List<Session>();
            try { dd.Poll(ll); } catch (Exception ex) { det.AppendLine(dd.GetType().Name + " EX " + ex.Message); }
            foreach (var s in ll) det.AppendLine($"{s.Agent} {s.Id} pid={s.Pid} {s.State}");
        }
        File.WriteAllText(Path.Combine(outDir, "detect.txt"), det.ToString());

        var cfg = new Config();
        var model = new Model();
        model.SetIp(new IpInfo { Ok = true, CountryCode = "US", Ip = "207.151.82.66", City = "Los Angles" });
        var d = new DemoDetector(); var l = new List<Session>(); d.Poll(l); model.SetSessions(l);
        using var rd = new Renderer();
        rd.Layout(cfg, model, DateTime.Now, 48, 1200);
        int i = 0;
        foreach (var t in new[] { 0.0, 0.3, 0.6, 1.0 })
        {
            using var surf = new LayeredSurface(rd.Width, rd.Height);
            rd.Frame(surf.G, t);
            using var canvas = new Bitmap(rd.Width, rd.Height);
            using (var g = Graphics.FromImage(canvas))
            {
                using var br = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, 0, rd.Width, rd.Height), Color.FromArgb(60, 90, 140), Color.FromArgb(200, 110, 80), 0f);
                g.FillRectangle(br, 0, 0, rd.Width, rd.Height);
                g.DrawImage(surf.Bmp, 0, 0);
            }
            canvas.Save(Path.Combine(outDir, $"frame{i++}.png"));
        }

        // Verify all new agent icons render cleanly
        model.SetSessions(new List<Session>
        {
            new() { Agent = "grok", Id = "e1", State = AgentState.Working },
            new() { Agent = "kimi", Id = "e2", State = AgentState.Free },
            new() { Agent = "pi", Id = "e3", State = AgentState.Waiting },
            new() { Agent = "omp", Id = "e4", State = AgentState.Working },
            new() { Agent = "copilot", Id = "e5", State = AgentState.Free },
        });
        rd.Layout(cfg, model, DateTime.Now, 48, 1200);
        using (var surf = new LayeredSurface(rd.Width, rd.Height))
        {
            rd.Frame(surf.G, 0.25);
            surf.Bmp.Save(Path.Combine(outDir, "frame_extra.png"));
        }
    }
}
