using System.Runtime.InteropServices;

namespace AgentCliHud;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length >= 3 && args[0] == "--hook") { AgentHooks.RunHook(args[1], args[2]); return; }
        if (args.Length >= 2 && args[0] == "--selftest") { SelfTest.Run(args[1]); return; }
        using var mutex = new Mutex(true, @"Local\Agent-CLI-Hud.SingleInstance", out bool first);
        if (!first) return;
        ApplicationConfiguration.Initialize();
        bool demo = args.Contains("--demo");
        Application.Run(new TrayApp(demo));
    }
}
