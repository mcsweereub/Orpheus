using System.IO;

namespace Orpheus.Services;

/// <summary>Where Orpheus's own source is on this PC, if it's here.</summary>
public static class Workspace
{
    static readonly Lazy<string?> Found = new(Find);

    public static string? Source => Found.Value;

    static string? Find()
    {
        if (Path.GetDirectoryName(Environment.ProcessPath) is not { } exe || PathSafety.IsRemote(exe)) return null;
        // Built from source, the exe is somewhere inside it; installed, the source is the folder beside it.
        for (var d = new DirectoryInfo(exe); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "setup", "workspace.json")) && Path.Exists(Path.Combine(d.FullName, ".git"))) return d.FullName;
        var beside = Path.Combine(exe, "Orpheus");
        return Directory.Exists(beside) ? beside : null;
    }
}
