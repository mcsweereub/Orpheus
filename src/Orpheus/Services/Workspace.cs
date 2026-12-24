using System.IO;

namespace Orpheus.Services;

/// <summary>Where Orpheus's own source is on this PC, for the setup and update tools.</summary>
public static class Workspace
{
    static readonly Lazy<string?> Found = new(Find);

    /// <summary>Orpheus's source folder, or null on a PC that only has the program.</summary>
    public static string? Source => Found.Value;

    static string? Find()
    {
        var exeDir = Path.GetDirectoryName(Environment.ProcessPath);
        if (string.IsNullOrEmpty(exeDir) || PathSafety.IsRemote(exeDir)) return null;
        static bool HasList(string dir) => File.Exists(Path.Combine(dir, "setup", "workspace.json"));
        // A build run from inside the source (bin\Debug\...); a worktree has a .git file instead of a folder.
        for (var d = new DirectoryInfo(exeDir); d != null; d = d.Parent)
        {
            var git = Path.Combine(d.FullName, ".git");
            if (HasList(d.FullName) && (Directory.Exists(git) || File.Exists(git))) return d.FullName;
        }
        // The installed copy: C:\Code\Orpheus.exe beside C:\Code\Orpheus.
        var beside = Path.Combine(exeDir, "Orpheus");
        return HasList(beside) ? beside : null;
    }
}
