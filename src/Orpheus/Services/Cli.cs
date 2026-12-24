using System.Diagnostics;
using System.IO;
using System.Text;

namespace Orpheus.Services;

/// <summary>
/// Runs other programs for the Settings pages: quietly, to read what they say, or in their own window for
/// you to use. Values go as their own arguments (ArgumentList), never through a shell's command line.
/// </summary>
internal static class Cli
{
    internal sealed record Result(int Code, string Out, string Err);

    /// <summary>Runs a program and captures what it prints. Null if it couldn't start or didn't answer in time (it is then stopped).</summary>
    public static Task<Result?> Run(string exe, IEnumerable<string> args, TimeSpan timeout,
        IReadOnlyDictionary<string, string?>? env = null) => Task.Run(async () =>
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        foreach (var (k, v) in env ?? new Dictionary<string, string?>())
        {
            if (v == null) psi.Environment.Remove(k);
            else psi.Environment[k] = v;
        }
        try
        {
            using var p = Process.Start(psi)!;
            p.StandardInput.Close(); // nothing can be typed, so a question ends the program instead of waiting
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(timeout);
            try
            {
                await p.WaitForExitAsync(cts.Token);
                // Something it started can hold the output open after it has gone, so this waits no longer either.
                await Task.WhenAll(outTask, errTask).WaitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                try { p.Kill(true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                return null;
            }
            return new Result(p.ExitCode, await outTask, await errTask);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return (Result?)null;
        }
    });

    /// <summary>The folders in one or more PATH lists, in order, without repeats or network folders.</summary>
    internal static List<string> Folders(params string?[] paths) =>
        paths.SelectMany(p => (p ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            .Select(d => Environment.ExpandEnvironmentVariables(d.Trim().Trim('"')))
            .Where(d => Path.IsPathFullyQualified(d) && !PathSafety.IsRemote(d)) // never relative to wherever Orpheus happens to be
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// Where programs are looked for: this process's PATH, the PATH saved for the machine and for you (a program
    /// installed since Orpheus started is only there), and the folders setup.ps1 adds.
    /// </summary>
    public static List<string> SearchFolders()
    {
        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Folders(
            Environment.GetEnvironmentVariable("PATH"),
            Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.Machine),
            Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User),
            Path.Combine(user, ".local", "bin"), Path.Combine(user, ".cargo", "bin"),
            Path.Combine(local, "Microsoft", "WinGet", "Links"), Path.Combine(local, "Programs", "Ollama"));
    }

    public static string? Find(string command, IEnumerable<string>? folders = null)
    {
        if (string.IsNullOrWhiteSpace(command) || command.IndexOfAny(['\\', '/', ':', '*', '?']) >= 0) return null;
        string[] names = Path.HasExtension(command) ? [command] : [command + ".exe", command + ".cmd", command + ".bat"];
        foreach (var dir in folders ?? SearchFolders())
            foreach (var name in names)
            {
                try
                {
                    var p = Path.Combine(dir, name);
                    if (File.Exists(p)) return p;
                }
                catch (ArgumentException) { } // a PATH entry that isn't a path
            }
        return null;
    }

    /// <summary>Text as PowerShell reads it literally. It treats curly single quotes as quotes too.</summary>
    internal static string Quote(string s)
    {
        var b = new StringBuilder("'");
        foreach (var c in s)
        {
            b.Append(c);
            if (c is '\'' or '\u2018' or '\u2019' or '\u201A' or '\u201B') b.Append(c);
        }
        return b.Append('\'').ToString();
    }

    /// <summary>
    /// Starts PowerShell in a window of its own that stays open, so you can see and answer what it asks.
    /// It isn't tied to Orpheus, so it carries on if Orpheus closes. Returns why not, or null.
    /// </summary>
    public static string? OpenWindow(params string[] args)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            UseShellExecute = true, // always a new window, even if Orpheus was started from a terminal
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        try { using var p = Process.Start(psi); return null; }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return "Couldn't open a PowerShell window: " + ex.Message;
        }
    }
}
