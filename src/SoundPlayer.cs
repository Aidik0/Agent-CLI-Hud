using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.InteropServices;

namespace AgentCliHud;

/// <summary>Extracts default embedded MP3s to %APPDATA%\Agent-CLI-Hud\sounds and plays notification audio via Media Foundation (mfplay.dll).</summary>
public static class SoundPlayer
{
    public const string DefaultDoneFile = "notification_done.mp3";
    public const string DefaultStopFile = "notification_stop.mp3";
    public const string DefaultErrorFile = "notification_error.mp3";

    [DllImport("mfplay.dll", CharSet = CharSet.Unicode)]
    static extern int MFPCreateMediaPlayer(
        string pwszURL,
        [MarshalAs(UnmanagedType.Bool)] bool fStartPlayback,
        uint creationOptions,
        IntPtr pCallback,
        IntPtr hWnd,
        out IntPtr ppMediaPlayer);

    static readonly string SoundsDir = Path.Combine(Config.Dir, "sounds");
    static readonly BlockingCollection<string> Queue = new();
    static int _initialized;

    static SoundPlayer()
    {
        var t = new Thread(PlayLoop) { IsBackground = true, Name = "SoundPlayer" };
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
        Queue.Add(path);
    }

    static void PlayLoop()
    {
        IntPtr activePlayer = IntPtr.Zero;
        foreach (var path in Queue.GetConsumingEnumerable())
        {
            try
            {
                if (activePlayer != IntPtr.Zero)
                {
                    Marshal.Release(activePlayer);
                    activePlayer = IntPtr.Zero;
                }
                if (MFPCreateMediaPlayer(path, true, 0, IntPtr.Zero, IntPtr.Zero, out var nextPlayer) == 0)
                    activePlayer = nextPlayer;
            }
            catch { }
        }
        if (activePlayer != IntPtr.Zero) Marshal.Release(activePlayer);
    }
}
