using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Orpheus.Services.Notes;

/// <summary>The Obsidian program on this PC: where it is, which vaults it knows, and starting it. Its settings are only read.</summary>
public static class ObsidianApp
{
    /// <summary>Test copies use their own Obsidian profile, never the real one.</summary>
    static string? Profile =>
#if DEBUG
        Environment.GetEnvironmentVariable("ORPHEUS_OBSIDIAN_PROFILE") is { Length: > 0 } p ? p : null;
#else
        null;
#endif

    /// <summary>Obsidian.exe, or null if it isn't installed.</summary>
    public static string? Exe
    {
        get
        {
            try
            {
                using var key = Registry.ClassesRoot.OpenSubKey(@"obsidian\shell\open\command");
                if (key?.GetValue(null) is string command && Regex.Match(command, "^\"([^\"]+)\"") is { Success: true } m && File.Exists(m.Groups[1].Value)) return m.Groups[1].Value;
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
            var usual = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Obsidian", "Obsidian.exe");
            return File.Exists(usual) ? usual : null;
        }
    }

    /// <summary>Obsidian's own id for this folder, or null if it isn't one of its vaults yet ("Open folder as vault" wasn't done).</summary>
    public static string? VaultId(string folder)
    {
        var file = Path.Combine(Profile ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "obsidian"), "obsidian.json");
        try
        {
            if (!File.Exists(file)) return null;
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var doc = JsonDocument.Parse(stream);
            if (!doc.RootElement.TryGetProperty("vaults", out var vaults) || vaults.ValueKind != JsonValueKind.Object) return null;
            return vaults.EnumerateObject().Where(v => v.Value.ValueKind == JsonValueKind.Object && v.Value.TryGetProperty("path", out var p) && p.GetString() is { Length: > 0 } path && Same(path, folder)).Select(v => v.Name).FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { return null; }
    }

    static bool Same(string a, string b) => string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    /// <summary>A vault's main window title: "Kyoto trip - Notes - Obsidian 1.15.1".</summary>
    public static bool IsVaultWindow(string title, string folder) =>
        Regex.IsMatch(title, $@"(^| - ){Regex.Escape(Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)))} - Obsidian( v?[\d.]+)?$", RegexOptions.IgnoreCase);

    /// <summary>Starts Obsidian, or passes the link to the one that's running. Returns what went wrong, or null.</summary>
    public static string? Run(string link)
    {
        if (Exe is not { } exe) return "Obsidian isn't installed on this PC. Get it from obsidian.md.";
        try
        {
            var start = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! };
            if (Profile is { } p) start.ArgumentList.Add("--user-data-dir=" + p);
            start.ArgumentList.Add(link);
            Process.Start(start)?.Dispose();
            return null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { return "Couldn't open Obsidian: " + ex.Message; }
    }

    public const string ChooseVault = "obsidian://choose-vault";
}
