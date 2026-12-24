using System.IO;
using System.Windows;
using System.Windows.Controls;
using Orpheus.Helpers;
using Orpheus.Services;

namespace Orpheus.Views.Pages;

// Settings → Setup and updates: new versions of Orpheus, its projects and the programs they use, and how to set up another PC.
// Checking changes nothing. Updating and installing happen in a window of their own.
public partial class SettingsView
{
    TextBlock _checkedAt = null!;
    Button _checkNow = null!, _updateAll = null!;
    StackPanel _projectList = null!, _toolList = null!;
    CheckBox _dailyCheck = null!;
    bool _checkingUpdates;

    /// <summary>Run on a new PC: fetches the setup script and its list of projects, then asks which you want.</summary>
    const string NewPcCommand = "$d = Join-Path $env:TEMP 'orpheus-setup'; New-Item -ItemType Directory -Force $d | Out-Null; 'setup.ps1','workspace.json' | ForEach-Object { Invoke-WebRequest \"https://raw.githubusercontent.com/mcsweereub/Orpheus/main/setup/$_\" -OutFile (Join-Path $d $_) }; powershell -ExecutionPolicy Bypass -File (Join-Path $d 'setup.ps1')";

    void BuildSetup()
    {
        var versions = AddCard(SetupPanel, "Versions");
        _checkedAt = Hint("");
        _checkedAt.Margin = new Thickness(0, 0, 0, 16);
        versions.Children.Add(_checkedAt);
        _projectList = new StackPanel();
        versions.Children.Add(_projectList);
        var row = new WrapPanel();
        _updateAll = new Button { Content = "Update everything…", Margin = new Thickness(0, 0, 8, 8) }.Styled("AccentButton");
        _updateAll.Click += (_, _) => UpdateEverything();
        _checkNow = new Button { Content = "Check now", Margin = new Thickness(0, 0, 8, 8) };
        _checkNow.Click += (_, _) => CheckNow();
        var add = new Button { Content = "Add more projects…", Margin = new Thickness(0, 0, 8, 8), ToolTip = "Opens the setup window, where you choose which to install" };
        add.Click += (_, _) => Tell("Couldn't open setup", Updates.InstallProjects());
        row.Children.Add(_updateAll);
        row.Children.Add(_checkNow);
        row.Children.Add(add);
        versions.Children.Add(row);
        _dailyCheck = new CheckBox { Content = "Look for new versions once a day (nothing is installed)" };
        _dailyCheck.Click += (_, _) => { ConfigService.Current.CheckForUpdates = _dailyCheck.IsChecked == true; ConfigService.Save(); MainWindow.Current?.ShowUpdates(ConfigService.Current.CheckForUpdates ? Updates.Count : 0); };
        versions.Children.Add(_dailyCheck);

        _toolList = AddCard(SetupPanel, "Programs they use");

        var other = AddCard(SetupPanel, "Set up another PC");
        var how = Hint("Open PowerShell on the other PC and run this. It asks which projects you want, then downloads and installs them.");
        how.Margin = new Thickness(0, 0, 0, 12);
        other.Children.Add(how);
        var command = new TextBox { Text = NewPcCommand, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        command.SetResourceReference(FontFamilyProperty, "MonoFont");
        System.Windows.Automation.AutomationProperties.SetName(command, "Command for the other PC");
        other.Children.Add(command);
        var copy = new Button { Content = "Copy", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 20) };
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(command.Text); copy.Content = "Copied"; }
            catch (System.Runtime.InteropServices.COMException) { copy.Content = "The clipboard is busy. Try again"; }
        };
        other.Children.Add(copy);
        other.Children.Add(ItemRow(null, "Settings and layouts", "Save them here and restore them there.", SmallButton("Data and backups", () => ShowSection("Data"))));
        other.Children.Add(ItemRow(null, "Module data", "Pair the two PCs, and each module opens with its latest data on either.", SmallButton("Orpheus Link", () => ShowSection("Link"))));
        other.Children.Add(ItemRow(null, "Keys and sign-ins", "These never leave this PC. Add them again on the other one.", SmallButton("Keys", () => ShowSection("Keys"))));

        Updates.Changed += () => Dispatcher.BeginInvoke(() => { if (IsVisible && _section == "Setup") ShowVersions(); });
    }

    void RefreshSetup()
    {
        _dailyCheck.IsChecked = ConfigService.Current.CheckForUpdates;
        ShowVersions();
    }

    internal void ShowVersions()
    {
        var s = Updates.Last;
        bool source = Workspace.Source != null;
        _updateAll.IsEnabled = _checkNow.IsEnabled = source && !_checkingUpdates;
        int n = Updates.Count;
        _checkedAt.Text = !source ? "Orpheus's source folder isn't on this PC, so it can't look for new versions."
            : _checkingUpdates ? "Checking…"
            : s == null ? "Not checked yet."
            : $"{(n == 0 ? "Everything is up to date" : n == 1 ? "1 new version" : $"{n} new versions")} · checked {Ago(s.CheckedAt)}";

        _projectList.Children.Clear();
        // What needs doing first; the ones that aren't here last.
        foreach (var p in (s?.Projects ?? []).OrderBy(p => p.Status switch { ProjectStatus.NewVersion => 0, ProjectStatus.Unknown => 1, ProjectStatus.UpToDate => 2, _ => 3 }))
        {
            var (dot, word) = p.Status switch
            {
                ProjectStatus.NewVersion => ("AccentBrush", "New version"),
                ProjectStatus.UpToDate => ("SuccessBrush", "Up to date"),
                ProjectStatus.NotInstalled => ("OffBrush", "Not installed"),
                _ => ("OffBrush", "Couldn't check"),
            };
            _projectList.Children.Add(ItemRow(dot, p.Name, string.Join(" · ", new[] { word, p.Detail, p.About }.Where(x => x.Length > 0))));
        }

        _toolList.Children.Clear();
        if (s == null || s.Tools.Count == 0) _toolList.Children.Add(Hint("Check now to see what's installed."));
        else foreach (var t in s.Tools.OrderBy(t => t.NewVersion != null ? 0 : !t.Installed && t.Required ? 1 : t.Installed ? 2 : 3))
        {
            var word = t.NewVersion != null ? "Version " + t.NewVersion + " is out" : t.Installed ? "Installed" : t.Required ? "Missing" : "Not installed (optional)";
            var dot = t.NewVersion != null ? "AccentBrush" : t.Installed ? "SuccessBrush" : t.Required ? "WarningBrush" : "OffBrush";
            var buttons = t.WingetId.Length > 0 && (t.NewVersion != null || !t.Installed)
                ? new UIElement[] { SmallButton(t.Installed ? "Update…" : "Install…", () => Tell("Couldn't start it", Updates.InstallTool(t.WingetId)), "Opens in its own window") } : [];
            _toolList.Children.Add(ItemRow(dot, t.Name, string.Join(" · ", new[] { word, t.About }.Where(x => x.Length > 0)), buttons));
        }
    }

    async void CheckNow()
    {
        if (_checkingUpdates) return;
        _checkingUpdates = true;
        ShowVersions();
        try { await Updates.Check(tools: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException) { Tell("Couldn't check", ex.Message); }
        finally { _checkingUpdates = false; ShowVersions(); }
    }

    void UpdateEverything()
    {
        if (Workspace.Source is not { } source || Path.GetDirectoryName(source) is not { } root) return;
        if (HubDialog.Confirm(Window.GetWindow(this), "Update everything?",
            "This gets the newest version of Orpheus and every project on this PC, in a window of its own. Orpheus closes while it's replaced, then opens again, so finish anything your modules are doing first. A project whose own changes would be overwritten is left as it is, and listed at the end.", "Update"))
            Tell("Couldn't start the update", Updates.RunUpdate(root));
    }
}
