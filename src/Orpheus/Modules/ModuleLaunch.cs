using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Orpheus.Interop;

namespace Orpheus.Modules;

/// <summary>
/// Works out how to start a module's backend without a helper in between. "uv run X" and "dotnet run" both check
/// the project is up to date, start the real program and then stay open for as long as it runs. Orpheus does that
/// check itself, and only calls uv or dotnet when the project's files have changed since the last time.
/// Anything it doesn't recognise is started exactly as the manifest says.
/// </summary>
public static partial class ModuleLaunch
{
    /// <summary>A program and its arguments. Venv: the Python environment it belongs to, if any.</summary>
    public sealed record Plan(string Program, IReadOnlyList<string> Args, string? Venv = null);

    sealed record Built(string Fingerprint, string Program);

    static readonly TimeSpan PrepareLimit = TimeSpan.FromMinutes(10);

    [GeneratedRegex("^[A-Za-z0-9_][A-Za-z0-9_.-]{0,63}$")] private static partial Regex ScriptName();
    [GeneratedRegex("""\bpath\s*=\s*"([^"\r\n]+)" """, RegexOptions.IgnorePatternWhitespace)] private static partial Regex PathSource();

    /// <summary>The direct way to start this module, preparing it first if its files changed; null to use the manifest's command.</summary>
    /// <param name="helper">The full path of uv or dotnet, from the manifest's command.</param>
    /// <param name="preparing">Told what's happening when there's something to wait for.</param>
    public static async Task<Plan?> FindAsync(ModuleManifest m, string helper, Action<string> preparing, Action<string> log, CancellationToken ct)
    {
        try
        {
            return m.Kind switch
            {
                "python-uv" => await Python(m, helper, preparing, log, ct),
                "dotnet" => await DotNet(m, helper, preparing, log, ct),
                _ => null,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException)
        {
            log($"Can't start it directly ({ex.Message.Split('\n')[0]}), so using its own command.");
            return null;
        }
    }

    // ---------- Python ----------

    static async Task<Plan?> Python(ModuleManifest m, string uv, Action<string> preparing, Action<string> log, CancellationToken ct)
    {
        if (m.Command.Count < 3 || m.Command[1] != "run" || !ScriptName().IsMatch(m.Command[2])) return null;
        var venv = Path.Combine(m.ProjectFolder, ".venv");
        var program = Path.Combine(venv, "Scripts", m.Command[2] + ".exe");
        var stamp = Path.Combine(venv, "orpheus-ready.txt");
        if (PythonFingerprint(m.ProjectFolder) is not { } now) return null;
        if (!File.Exists(program) || !File.Exists(stamp) || await File.ReadAllTextAsync(stamp, ct) != now)
        {
            preparing("Getting its Python packages ready…");
            // --inexact is what "uv run" does too: packages someone added by hand are left alone.
            if (await Run(uv, ["sync", "--inexact"], m.ProjectFolder, log, ct) != 0 || !File.Exists(program)) return null;
            await File.WriteAllTextAsync(stamp, PythonFingerprint(m.ProjectFolder), ct); // again: uv may have updated its lock file
        }
        return new Plan(program, m.Command.Skip(3).ToList(), venv);
    }

    /// <summary>Changes when the project's packages might: its own project files, and those of projects it uses from a folder.</summary>
    static string? PythonFingerprint(string folder)
    {
        var project = Path.Combine(folder, "pyproject.toml");
        if (!File.Exists(project)) return null;
        var text = File.ReadAllText(project);
        var files = new List<string> { project, Path.Combine(folder, "uv.lock"), Path.Combine(folder, ".python-version") };
        files.AddRange(PathSource().Matches(text).Select(p => Path.GetFullPath(Path.Combine(folder, p.Groups[1].Value, "pyproject.toml"))));
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var f in files.Where(File.Exists))
        {
            hash.AppendData(Encoding.UTF8.GetBytes(f + "\n"));
            hash.AppendData(File.ReadAllBytes(f));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    // ---------- .NET ----------

    static async Task<Plan?> DotNet(ModuleManifest m, string dotnet, Action<string> preparing, Action<string> log, CancellationToken ct)
    {
        // Only the plain form: dotnet run --project <folder> -c <configuration> -- <arguments>
        int split = m.Command.ToList().IndexOf("--");
        if (m.Command.Count < 2 || m.Command[1] != "run" || split < 0) return null;
        string? project = null, configuration = "Debug";
        for (int i = 2; i < split; i += 2)
        {
            if (i + 1 >= split) return null;
            if (m.Command[i] == "--project") project = m.Command[i + 1];
            else if (m.Command[i] is "-c" or "--configuration") configuration = m.Command[i + 1];
            else return null;
        }
        if (project == null) return null;
        var root = m.ModuleFolder.TrimEnd('\\') + "\\";
        var folder = Path.GetFullPath(Path.Combine(m.ProjectFolder, project));
        if (!(folder + "\\").StartsWith(root, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(folder)) return null;
        if (File.Exists(Path.Combine(folder, "Properties", "launchSettings.json"))) return null; // "dotnet run" applies these

        var stamp = Path.Combine(folder, "obj", "orpheus-ready.json");
        var now = configuration + ":" + await Task.Run(() => SourceFingerprint(m.ModuleFolder), ct);
        var built = File.Exists(stamp) ? JsonSerializer.Deserialize<Built>(await File.ReadAllTextAsync(stamp, ct)) : null;
        if (built?.Fingerprint != now || !File.Exists(built.Program))
        {
            preparing("It has changed, so building it first…");
            string answer = "";
            if (await Run(dotnet, ["build", folder, "-c", configuration, "--nologo", "-t:Build", "-getProperty:RunCommand"], m.ProjectFolder,
                    line => { log(line); if (line.Trim().EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) answer = line.Trim(); }, ct) != 0) return null;
            if (!File.Exists(answer)) return null;
            built = new Built(now, answer);
            await File.WriteAllTextAsync(stamp, JsonSerializer.Serialize(built), ct);
        }
        // The program must be the module's own, as for a path in a manifest.
        return Path.GetFullPath(built.Program).StartsWith(root, StringComparison.OrdinalIgnoreCase)
            ? new Plan(built.Program, m.Command.Skip(split + 1).ToList())
            : null;
    }

    static readonly HashSet<string> NotSource = new(StringComparer.OrdinalIgnoreCase) { "bin", "obj", ".git", ".vs", "node_modules", "TestResults" };

    /// <summary>Changes when any source file is added, removed or saved. Looks at names, sizes and times, not contents.</summary>
    static string SourceFingerprint(string folder)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var folders = new Stack<DirectoryInfo>([new DirectoryInfo(folder)]);
        while (folders.TryPop(out var d))
        {
            foreach (var f in d.EnumerateFiles().OrderBy(f => f.Name, StringComparer.Ordinal))
                hash.AppendData(Encoding.UTF8.GetBytes($"{f.FullName}|{f.Length}|{f.LastWriteTimeUtc.Ticks}\n"));
            foreach (var s in d.EnumerateDirectories().OrderBy(s => s.Name, StringComparer.Ordinal))
                if (!NotSource.Contains(s.Name) && !s.Attributes.HasFlag(FileAttributes.ReparsePoint)) folders.Push(s);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    // ---------- running uv or dotnet ----------

    static async Task<int> Run(string program, string[] args, string folder, Action<string> log, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(program)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = folder,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        // Or a build server started here would stay open and hold the output open with it.
        psi.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        psi.Environment["UseSharedCompilation"] = "false";
        log($"Preparing: {Path.GetFileName(program)} {string.Join(' ', args)}");
        using var p = new Process { StartInfo = psi };
        p.OutputDataReceived += (_, e) => { if (e.Data != null) log(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) log(e.Data); };
        await Task.Run(() => { p.Start(); JobObject.Add(p); }, ct);
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(PrepareLimit);
        try { await p.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch { }
            ct.ThrowIfCancellationRequested();
            throw new TimeoutException($"preparing it took more than {PrepareLimit.TotalMinutes:0} minutes");
        }
        log($"Prepared (exit code {p.ExitCode}).");
        return p.ExitCode;
    }
}
