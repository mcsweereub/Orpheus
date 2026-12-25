using System.IO;
using System.Windows;
using System.Windows.Controls;
using Orpheus.Helpers;
using Orpheus.Models;
using Orpheus.Services;

namespace Orpheus.Views.Pages;

/// <summary>The row of saved prompts and actions.</summary>
public sealed partial class ClaudeView
{
    readonly WrapPanel _actions = new();

    static readonly List<SavedPrompt> StarterPrompts = new()
    {
        new() { Name = "Summarise my spending this month", Module = "finigan",
                Text = "Using Finigan through the orpheus tools, summarise my spending this month by category and point out anything unusual." },
        new() { Name = "What habits did I miss?", Module = "momentum",
                Text = "Using Momentum through the orpheus tools, which of my habits did I miss or fall behind on this week? Keep it short and encouraging." },
        new() { Name = "What can you do in Orpheus?",
                Text = "What can you do in Orpheus? List the modules and apps you can reach and give me a few ideas." },
    };

    static List<SavedPrompt> Prompts => ConfigService.Current.Claude.SavedPrompts ??= StarterPrompts.Select(p => new SavedPrompt { Name = p.Name, Text = p.Text, Module = p.Module }).ToList();

    void BuildActions()
    {
        _actions.Children.Clear();
        _actions.Children.Add(ActionChip("", "Import a bank statement to Finigan", ImportStatement));
        if (Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "skills", "momentum")))
            _actions.Children.Add(ActionChip("", "Log habits by voice", () => StartDictation("Habit update: ")));
        foreach (var p in Prompts.ToList())
        {
            var prompt = p;
            var chip = ActionChip("", p.Name, () => SendSaved(prompt));
            chip.ToolTip = (p.Module.Length > 0 ? $"Works on {ModuleName(p.Module)}. " : "") + "Right-click to edit, move or delete.\n\n" + p.Text;
            var menu = new ContextMenu();
            menu.Items.Add(Ui.Item("Edit…", () => EditPrompt(prompt)));
            menu.Items.Add(Ui.Item("Move left", () => MovePrompt(prompt, -1)));
            menu.Items.Add(Ui.Item("Move right", () => MovePrompt(prompt, +1)));
            menu.Items.Add(Ui.Item("Delete", () => { Prompts.Remove(prompt); ConfigService.Save(); BuildActions(); }));
            chip.ContextMenu = menu;
            _actions.Children.Add(chip);
        }
        var add = ActionChip("", "Save a prompt", () => EditPrompt(null));
        add.ToolTip = "Make a one-click button for something you ask often";
        _actions.Children.Add(add);
    }

    void MovePrompt(SavedPrompt p, int by)
    {
        var list = Prompts;
        int i = list.IndexOf(p), j = i + by;
        if (i < 0 || j < 0 || j >= list.Count) return;
        (list[i], list[j]) = (list[j], list[i]);
        ConfigService.Save();
        BuildActions();
    }

    async void SendSaved(SavedPrompt p)
    {
        string? module = p.Module.Length > 0 && ConfigService.Current.Modules.Any(m => m.Id == p.Module) ? p.Module : null;
        if (module != _workingOn)
        {
            SetWorkingOn(module);
            // Let the /model switch finish before the prompt is typed.
            if (_session != null) await Task.Delay(700);
        }
        Send(p.Text);
    }

    void EditPrompt(SavedPrompt? existing)
    {
        var name = new TextBox { Text = existing?.Name ?? "", Tag = "Button label, e.g. Weekly spending check", Margin = new Thickness(0, 6, 0, 0) };
        var text = new TextBox
        {
            Text = existing?.Text ?? _input.Text.Trim(), Tag = "What to ask Claude", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            MinHeight = 90, MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 6, 0, 0),
        };
        var module = new Controls.ChoiceButton { Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch };
        var choices = ConfigService.Current.Modules.Select(m => (Label: m.Name, Value: m.Id)).Prepend((Label: "All of Orpheus", Value: "")).ToList();
        var current = existing?.Module ?? _workingOn ?? "";
        module.SetOptions(choices, choices.Any(c => c.Value == current) ? current : ""); // a module since removed means all of Orpheus

        var form = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        form.Children.Add(Ui.Text("Name", 12.5, "SubTextBrush"));
        form.Children.Add(name);
        form.Children.Add(new TextBlock { Height = 10 });
        form.Children.Add(Ui.Text("Prompt", 12.5, "SubTextBrush"));
        form.Children.Add(text);
        form.Children.Add(new TextBlock { Height = 10 });
        form.Children.Add(Ui.Text("Working on (the chat switches to this module's model)", 12.5, "SubTextBrush"));
        form.Children.Add(module);

        if (!HubDialog.Form(Window.GetWindow(this), existing == null ? "Save a prompt" : "Edit prompt", "", form, "Save",
                () => name.Text.Trim().Length > 0 && text.Text.Trim().Length > 0 ? null : "Give it a name and a prompt."))
            return;
        var p = existing ?? new SavedPrompt();
        p.Name = name.Text.Trim();
        p.Text = text.Text.Trim();
        p.Module = module.Value;
        if (existing == null) Prompts.Add(p);
        ConfigService.Save();
        BuildActions();
    }

#if DEBUG
    /// <summary>For --capture: opens the "Save a prompt" dialog.</summary>
    internal void TestEditPrompt() => EditPrompt(null);
#endif

    static Button ActionChip(string glyph, string text, Action onClick)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var g = Ui.Glyph(glyph, 12.5, "AccentBrush");
        g.Margin = new Thickness(0, 0, 8, 0);
        g.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(g);
        row.Children.Add(Ui.Text(text, 12.5));
        var b = new Button { Content = row, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(12, 6, 12, 6) };
        b.Styled("GhostButton");
        b.Click += (_, _) => onClick();
        return b;
    }
}
