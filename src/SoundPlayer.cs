using System.Reflection;

namespace AgentCliHud;

/// <summary>Extracts default embedded MP3s to %APPDATA%\Agent-CLI-Hud\sounds and plays notification audio via WMPlayer.OCX on an STA message-loop thread.</summary>
public static class SoundPlayer
{
    public const string DefaultDoneFile = "notification_done.mp3";
    public const string DefaultStopFile = "notification_stop.mp3";
    public const string DefaultErrorFile = "notification_error.mp3";

    static readonly string SoundsDir = Path.Combine(Config.Dir, "sounds");
    static readonly ManualResetEventSlim Ready = new(false);
    static Control _host;
    static object _wmp;
    static Type _wmpType;
    static int _initialized;

    static SoundPlayer()
    {
        var t = new Thread(StaLoop) { IsBackground = true, Name = "SoundPlayer" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    public static void EnsureDefaultsExtracted()
    {
        if (Interlocked.Exchange(ref _initialized, 1) != 0) return;
        try
        {
            Directory.CreateDirectory(SoundsDir);
            var asm = Assembly.GetExecutingAssembly();
            foreach (var fileName in new[] { DefaultDoneFile, DefaultStopFile, DefaultErrorFile })
            {
                var dest = Path.Combine(SoundsDir, fileName);
                if (File.Exists(dest)) continue;
                var res = asm.GetManifestResourceNames()
                    .FirstOrDefault(n => n.EndsWith("." + fileName, StringComparison.OrdinalIgnoreCase));
                if (res == null) continue;
                using var s = asm.GetManifestResourceStream(res);
                if (s == null) continue;
                using var fs = File.Create(dest);
                s.CopyTo(fs);
            }
        }
        catch { }
    }

    public static string DefaultPath(string fileName) => Path.Combine(SoundsDir, fileName);

    public static string ResolvePath(string customPath, string defaultFileName)
        => string.IsNullOrWhiteSpace(customPath) ? DefaultPath(defaultFileName) : customPath.Trim();

    public static void PlayForTransition(Config cfg, AgentState prev, AgentState next)
    {
        if (cfg.SoundMuted || prev == next) return;
        string path = null;
        if (prev == AgentState.Working && next == AgentState.Free)
            path = ResolvePath(cfg.SoundDone, DefaultDoneFile);
        else if (next == AgentState.Waiting)
            path = ResolvePath(cfg.SoundStop, DefaultStopFile);
        else if (next == AgentState.Error)
            path = ResolvePath(cfg.SoundError, DefaultErrorFile);

        if (!string.IsNullOrEmpty(path)) PlayFile(path);
    }

    public static void PlayFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        EnsureDefaultsExtracted();
        if (!File.Exists(path)) return;
        Ready.Wait(1000);
        var host = _host;
        if (host == null || host.IsDisposed) return;
        try { host.BeginInvoke(() => PlayOnSta(path)); } catch { }
    }

    static void StaLoop()
    {
        try
        {
            _host = new Control();
            _ = _host.Handle;
            _wmpType = Type.GetTypeFromProgID("WMPlayer.OCX");
            if (_wmpType != null)
            {
                _wmp = Activator.CreateInstance(_wmpType);
                var settings = _wmpType.InvokeMember("settings", BindingFlags.GetProperty, null, _wmp, null);
                settings?.GetType().InvokeMember("volume", BindingFlags.SetProperty, null, settings, new object[] { 100 });
            }
        }
        catch { }
        finally { Ready.Set(); }
        Application.Run();
    }

    static void PlayOnSta(string path)
    {
        try
        {
            if (_wmp == null || _wmpType == null) return;
            var controls = _wmpType.InvokeMember("controls", BindingFlags.GetProperty, null, _wmp, null);
            controls?.GetType().InvokeMember("stop", BindingFlags.InvokeMethod, null, controls, null);
            _wmpType.InvokeMember("URL", BindingFlags.SetProperty, null, _wmp, new object[] { path });
            controls?.GetType().InvokeMember("play", BindingFlags.InvokeMethod, null, controls, null);
        }
        catch { }
    }
}
