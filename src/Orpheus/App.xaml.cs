using System.IO;
using System.Security.Principal;
using System.Windows;
using Orpheus.Helpers;
using Orpheus.Services;

namespace Orpheus;

public partial class App : Application
{
    // Session-local and tied to the user's SID, so other users and sessions can't squat on or
    // signal our instance (an unprefixed name could collide with another account's Orpheus).
    static readonly string UserTag = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
    static readonly string MutexName = $@"Local\Orpheus.SingleInstance.{UserTag}";
    static readonly string ShowEventName = $@"Local\Orpheus.ShowWindow.{UserTag}";

    Mutex? _mutex;
    EventWaitHandle? _showEvent;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        SmoothScroll.Register();
        var args = e.Args;
        string? captureDir = null;

        // Started by Claude Code as its "orpheus" MCP server: relay stdin/stdout to the running Orpheus.
        if (args.Contains("--mcp-bridge"))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            int code = await Claude.McpBridge.RunAsync(args.SkipWhile(a => a != "--session").Skip(1).FirstOrDefault(), args.Contains("--quick"));
            Shutdown(code);
            return;
        }

#if DEBUG
        // Developer checks; compiled out of the installed (Release) build.
        // None of them asks GitHub anything: they use made-up pull requests.
        Services.PullRequests.TestOff = args.Any(a => a is "--notestest" or "--selftest" or "--capture" or "--linktest" or "--moduletest" or "--hubkit");
        if (args.Contains("--selftest"))
        {
            Diagnostics.DevTools.SelfTest(ArgAfter(args, "--selftest") ?? Path.GetTempPath());
            Shutdown();
            return;
        }
        if (args.Contains("--notestest"))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Services.ConfigService.Load();
            bool ok = await Diagnostics.NotesTest.RunAsync(ArgAfter(args, "--notestest") ?? Path.Combine(Path.GetTempPath(), "orpheus-notestest"));
            Shutdown(ok ? 0 : 1);
            return;
        }
        if (args.Contains("--linktest"))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            bool ok = await Diagnostics.LinkTest.RunAsync(ArgAfter(args, "--linktest") ?? Path.Combine(Path.GetTempPath(), "orpheus-linktest"));
            Shutdown(ok ? 0 : 1);
            return;
        }
        if (args.Contains("--moduletest"))
        {
            int i = Array.IndexOf(args, "--moduletest");
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            await Diagnostics.DevTools.ModuleTestAsync(args[i + 1], args[i + 2]);
            Shutdown();
            return;
        }
        if (args.Contains("--hubkit"))
        {
            int i = Array.IndexOf(args, "--hubkit");
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            bool ok = await Diagnostics.HubKitCheck.RunAsync(args[i + 1], args[i + 2]);
            Shutdown(ok ? 0 : 1);
            return;
        }
        captureDir = ArgAfter(args, "--capture");
#endif

        if (captureDir == null && !EnsureSingleInstance())
        {
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, ex) =>
        {
            LogError(ex.Exception);
            HubDialog.Alert(null, "Something went wrong", ex.Exception.Message);
            ex.Handled = true;
        };

        ConfigService.Load();
        ThemeService.Apply(ConfigService.Current.Theme);
        // Signing out or shutting down can end the process without a normal close: save first,
        // including any edit still waiting in the save-soon timer (notes, converter amount).
        SessionEnding += (_, _) =>
        {
            if (MainWindow is MainWindow main) main.SessionIsEnding = true;
            if (ConfigService.IsLoaded) ConfigService.Save();
        };
        if (captureDir == null) Claude.HubMcpServer.Start();
        if (captureDir != null) LocalAi.Ollama.Offline = Link.LinkService.Offline = true; // captures use sample data, never the real models or the network
        else if (ConfigService.Current.LocalAi.StartOllama) _ = Task.Run(LocalAi.Ollama.EnsureRunning);

        var window = new MainWindow();
        MainWindow = window;
        if (args.Contains("--minimized")) window.WindowState = WindowState.Minimized;
        window.Show();

#if DEBUG
        if (captureDir != null) Diagnostics.DevTools.Capture(window, captureDir);
#endif
    }

    /// <summary>Only one Orpheus runs; launching it again brings the existing window forward.</summary>
    bool EnsureSingleInstance()
    {
        _mutex = new Mutex(true, MutexName, out bool created);
        if (!created)
        {
            try { EventWaitHandle.OpenExisting(ShowEventName).Set(); } catch { }
            return false;
        }

        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        var listener = new Thread(() =>
        {
            while (_showEvent.WaitOne())
            {
                try { Dispatcher.Invoke(() => (MainWindow as MainWindow)?.Summon()); }
                catch { return; }
            }
        }) { IsBackground = true };
        listener.Start();
        return true;
    }

    static string? ArgAfter(string[] args, string flag)
    {
        int i = Array.IndexOf(args, flag);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    static void LogError(Exception ex)
    {
        try
        {
            Directory.CreateDirectory(ConfigService.DataDir);
            var log = Path.Combine(ConfigService.DataDir, "error.log");
            // Keep the log bounded so a crash loop can't fill the disk.
            if (File.Exists(log) && new FileInfo(log).Length > 1024 * 1024) File.Move(log, log + ".old", true);
            File.AppendAllText(log, $"[{DateTime.Now:u}] {ex}\n\n");
        }
        catch { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (ConfigService.IsLoaded) ConfigService.Save();
        base.OnExit(e);
    }
}
