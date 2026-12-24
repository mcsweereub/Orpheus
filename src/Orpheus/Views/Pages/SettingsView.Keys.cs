using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Orpheus.Helpers;
using Orpheus.Modules;
using Orpheus.Services;

namespace Orpheus.Views.Pages;

// Settings → Keys and subscriptions: the accounts you're signed in to, and each module's keys. A key's value is never shown:
// it's typed here, saved in the module's own .env file, and after that only "Saved" or "Not set" comes back.
public partial class SettingsView
{
    StackPanel _accountList = null!, _keyList = null!;
    bool _checkingAccounts;

    void BuildKeys()
    {
        var accounts = AddCard(KeysPanel, "Accounts");
        ((FrameworkElement)KeysPanel.Children[0]).Margin = new Thickness(0, 0, 0, 12);
        _accountList = new StackPanel();
        accounts.Children.Add(_accountList);
        var again = new Button { Content = "Check again", HorizontalAlignment = HorizontalAlignment.Left };
        again.Click += (_, _) => RefreshAccounts();
        accounts.Children.Add(again);
        _keyList = new StackPanel();
        KeysPanel.Children.Add(_keyList);
    }

    void RefreshKeys()
    {
        RefreshAccounts();
        RefreshKeyList();
    }

    async void RefreshAccounts()
    {
        if (_checkingAccounts) return;
        _checkingAccounts = true;
        if (_accountList.Children.Count == 0) _accountList.Children.Add(ItemRow(null, "Checking…", ""));
        try { ShowAccounts(await Accounts.Check()); }
        finally { _checkingAccounts = false; }
    }

    internal void ShowAccounts(IEnumerable<Account> accounts)
    {
        _accountList.Children.Clear();
        foreach (var a in accounts)
        {
            var use = a.Id switch
            {
                "claude" => "Used by the Claude page, Night Shift and your modules.",
                "github" => "Used for updates and pull requests.",
                _ => "Joins your PCs and phones privately.",
            };
            var state = !a.Installed ? "Not installed" : a.SignedIn switch { true => a.Plan switch { "" => "Signed in", "Turned off" => "Signed in, but turned off", var p => p + " plan" }, false => "Signed out", null => "Couldn't check just now" };
            var dot = a.SignedIn == true && a.Plan != "Turned off" ? "SuccessBrush" : a.Installed && a.SignedIn == false ? "WarningBrush" : "OffBrush";
            var buttons = new List<UIElement>();
            if (a is { Installed: true, SignedIn: false }) buttons.Add(SmallButton("Sign in…", () => Tell("Couldn't open the sign-in", Accounts.SignIn(a.Id)), "Opens in its own window"));
            else if (!a.Installed) buttons.Add(SmallButton("Set up…", () => ShowSection("Setup")));
            else if (a is { Id: "claude", SignedIn: true }) buttons.Add(SmallButton("Manage plan", () => OpenLink("https://claude.ai/settings/billing"), "Opens claude.ai in your browser"));
            _accountList.Children.Add(ItemRow(dot, a.Name, string.Join(" · ", new[] { state, a.Who }.Where(x => x.Length > 0)) + "\n" + use, [.. buttons]));
        }
    }

    void RefreshKeyList()
    {
        _keyList.Children.Clear();
        var groups = ModuleKeys.Groups();
        if (groups.Count == 0)
        {
            var none = AddCard(_keyList, "Module keys");
            none.Children.Add(Hint("None of your modules here need a key."));
            return;
        }
        foreach (var g in groups)
        {
            var card = AddCard(_keyList, g.Project);
            if (!g.EnvIgnored)
            {
                var warn = Hint("⚠ Git isn't told to leave this project's .env file out, so a key saved here could be uploaded with its code. Add .env to its .gitignore first.");
                warn.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");
                warn.Margin = new Thickness(0, 0, 0, 16);
                card.Children.Add(warn);
            }
            foreach (var k in g.Keys)
            {
                var about = (k.IsSet ? "Saved" : k.Info.Optional ? "Not set (optional)" : "Not set") + " · " + k.Info.About;
                var buttons = new List<UIElement>();
                if (!k.IsSet && k.Info.GetUrl.Length > 0) buttons.Add(SmallButton("Get one", () => OpenLink(k.Info.GetUrl), k.Info.GetUrl));
                if (k.IsSet) buttons.Add(SmallButton("Remove", () => RemoveKey(g, k.Info)));
                var add = SmallButton(k.IsSet ? "Replace…" : "Add…", () => EnterKey(g, k));
                add.IsEnabled = g.EnvIgnored;
                buttons.Add(add);
                foreach (var b in buttons.OfType<Button>()) System.Windows.Automation.AutomationProperties.SetName(b, $"{b.Content} {k.Info.Label}");
                card.Children.Add(ItemRow(k.IsSet ? "SuccessBrush" : k.Info.Optional ? "OffBrush" : "WarningBrush", k.Info.Label, about, [.. buttons]));
            }
            var where = Hint($"Kept only on this PC, in {System.IO.Path.Combine(g.Folder, ".env")}. Never shown again, uploaded or shared by Link.");
            card.Children.Add(where);
        }
    }

    void EnterKey(KeyGroup g, KeyState k)
    {
        // Hidden as it's typed, and taken out of the box as soon as it's saved.
        var box = new PasswordBox { Margin = new Thickness(0, 14, 0, 0) };
        box.Loaded += (_, _) => box.Focus();
        bool saved = HubDialog.Form(Window.GetWindow(this), $"{k.Info.Label} key", $"Paste it here. It's saved in {g.Project}'s own .env file on this PC.", box, "Save", () =>
        {
            var value = box.Password.Trim();
            return value.Length == 0 ? "Paste the key first." : ModuleKeys.Set(g.Folder, k.Info.Name, value);
        });
        box.Clear();
        if (saved) KeysChanged(g);
    }

    void RemoveKey(KeyGroup g, KeyInfo k)
    {
        if (!HubDialog.Confirm(Window.GetWindow(this), $"Remove the {k.Label} key?", $"{g.Project} stops using it. To use it again you'll need to paste it in once more.", "Remove")) return;
        if (ModuleKeys.Remove(g.Folder, k.Name) is { } problem) Tell("Couldn't remove the key", problem);
        else KeysChanged(g);
    }

    /// <summary>Modules read their keys as they start, so a running one is offered a restart.</summary>
    async void KeysChanged(KeyGroup g)
    {
        RefreshKeyList();
        if (ModuleManager.Find(g.ModuleId) is not { State: ModuleState.Running } host) return;
        if (!HubDialog.Confirm(Window.GetWindow(this), $"Restart {g.Project}?", "It reads its keys as it starts, so the change takes effect after a restart. Anything it's in the middle of stops.", "Restart")) return;
        host.Stop("Restarted to use the new key.");
        await ModuleManager.StartAsync(host, Window.GetWindow(this));
    }

    static void OpenLink(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }
}
