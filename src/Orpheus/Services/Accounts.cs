using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Orpheus.Claude;
using Orpheus.Link;

namespace Orpheus.Services;

/// <summary>A sign-in Orpheus relies on. <paramref name="SignedIn"/> is null when it couldn't be checked.</summary>
public record Account(string Id, string Name, bool Installed, bool? SignedIn, string Plan, string Who);

/// <summary>Whether you're signed in to Claude, GitHub and Tailscale, asked of each one's own program.</summary>
public static class Accounts
{
    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    public static async Task<List<Account>> Check() => [.. await Task.WhenAll(Claude(), GitHub(), Tail())];

    /// <summary>GitHub's command line, gh.exe. Also used for pull requests.</summary>
    internal static string? GhExe()
    {
        if (Cli.Find("gh.exe") is { } onPath) return onPath;
        var p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "GitHub CLI", "gh.exe");
        return File.Exists(p) ? p : null;
    }

    static Task<Account> Claude() => Task.Run(async () =>
    {
        if (ClaudeCode.FindExe() is not { } exe) return new Account("claude", "Claude", false, null, "", "");
        var r = await Cli.Run(exe, ["auth", "status"], Timeout, ClaudeCode.CleanEnvironment());
        return ReadClaude(r?.Out);
    });

    /// <summary>What `claude auth status` prints.</summary>
    internal static Account ReadClaude(string? json)
    {
        var unknown = new Account("claude", "Claude", true, null, "", "");
        try
        {
            using var doc = JsonDocument.Parse(json ?? "");
            var root = doc.RootElement;
            string Text(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
            if (!root.TryGetProperty("loggedIn", out var on) || on.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return unknown;
            var plan = Text("subscriptionType");
            if (plan.Length > 0) plan = char.ToUpperInvariant(plan[0]) + plan[1..];
            return unknown with { SignedIn = on.GetBoolean(), Plan = plan, Who = Text("email") };
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return unknown; }
    }

    static Task<Account> GitHub() => Task.Run(async () =>
    {
        var account = new Account("github", "GitHub", false, null, "", "");
        if (GhExe() is not { } exe) return account;
        var r = await Cli.Run(exe, ["api", "user", "--jq", ".login"], Timeout,
            new Dictionary<string, string?> { ["GH_PROMPT_DISABLED"] = "1", ["GH_NO_UPDATE_NOTIFIER"] = "1" });
        account = account with { Installed = true };
        if (r is { Code: 0 } && r.Out.Trim() is { Length: > 0 } login) return account with { SignedIn = true, Who = login };
        // Exit code 4 is gh's "sign in first"; 401 is a sign-in GitHub no longer accepts. Anything else (offline, say) is unknown.
        return r != null && (r.Code == 4 || r.Err.Contains("HTTP 401")) ? account with { SignedIn = false } : account;
    });

    static Task<Account> Tail() => Task.Run(async () =>
    {
        var account = new Account("tailscale", "Tailscale", Tailscale.Installed, null, "", "");
        if (!account.Installed) return account;
        using var doc = await Tailscale.Status(Timeout);
        return doc == null ? account : ReadTailscale(doc.RootElement);
    });

    internal static Account ReadTailscale(JsonElement root)
    {
        var account = new Account("tailscale", "Tailscale", true, null, "", "");
        var state = root.TryGetProperty("BackendState", out var s) ? s.GetString() : null;
        if (state is "NeedsLogin" or "NeedsMachineAuth" or "NoState") return account with { SignedIn = false };
        if (state is not ("Running" or "Stopped" or "Starting")) return account;
        var who = "";
        if (root.TryGetProperty("Self", out var self) && self.TryGetProperty("UserID", out var id) &&
            root.TryGetProperty("User", out var users) && users.ValueKind == JsonValueKind.Object &&
            users.TryGetProperty(id.ToString(), out var user) && user.TryGetProperty("LoginName", out var login))
            who = login.GetString() ?? "";
        return account with { SignedIn = true, Plan = state == "Stopped" ? "Turned off" : "", Who = who };
    }

    /// <summary>Opens the sign-in for one account in its own window. Returns why not, or null.</summary>
    public static string? SignIn(string id)
    {
        switch (id)
        {
            case "claude":
                if (ClaudeCode.FindExe() is not { } claude) return "Claude Code isn't installed.";
                // The same clean slate as the chat, so it signs in to your own account.
                var clear = string.Concat(ClaudeCode.CleanEnvironment().Keys
                    .Where(k => k.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')).Select(k => $"$env:{k}=$null; "));
                return Cli.OpenWindow("-NoExit", "-Command", $"{clear}& {Cli.Quote(claude)} auth login");
            case "github":
                if (GhExe() is not { } gh) return "The GitHub CLI isn't installed.";
                return Cli.OpenWindow("-NoExit", "-Command", $"& {Cli.Quote(gh)} auth login --web");
            case "tailscale":
                var app = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tailscale", "tailscale-ipn.exe");
                if (!File.Exists(app)) return "Tailscale isn't installed.";
                try { using var p = Process.Start(new ProcessStartInfo(app) { UseShellExecute = true }); return null; }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    return "Couldn't open Tailscale: " + ex.Message;
                }
            default:
                return "Orpheus doesn't know that account.";
        }
    }
}
