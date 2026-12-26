using System.Windows;
using System.Windows.Controls;
using Orpheus.Helpers;
using Orpheus.Services;
using Orpheus.Services.Notes;

namespace Orpheus.Views.Pages;

/// <summary>The Notes page: Obsidian if it's installed and chosen, otherwise Orpheus's own editor. Both edit the same files.</summary>
public sealed class NotesPage : UserControl
{
    readonly DockPanel _body = new();
    readonly DockPanel _bar = new() { Margin = new Thickness(16, 4, 16, 4) };
    NotesView? _own;
    ObsidianView? _obsidian;

    public NotesPage()
    {
        DockPanel.SetDock(_bar, Dock.Top);
        _body.Children.Add(_bar);
        Content = _body;
    }

    static bool UseObsidian => ConfigService.Current.Notes is { Obsidian: true, ObsidianPage: true } && ObsidianApp.Exe != null;

    public void Activate()
    {
        Show();
        if (UseObsidian) _obsidian!.Activate(); else _own!.Activate();
    }

    public void OpenNote(string path)
    {
        Show();
        if (UseObsidian) _obsidian!.OpenNote(path); else _own!.OpenNote(path);
    }

    public void Leave() => _obsidian?.Leave(closing: true);

    void Show()
    {
        UIElement page;
        if (UseObsidian)
        {
            try { NotesStore.Start(); } catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { }
            if (_obsidian == null) { _obsidian = new ObsidianView(); _obsidian.DockedChanged += Bar; }
            page = _obsidian;
        }
        else page = _own ??= new NotesView();
        if (!_body.Children.Contains(page))
        {
            if (_body.Children.Count > 1) _body.Children.RemoveAt(1); // it hides or lets go of Obsidian as it leaves the page
            _body.Children.Add(page);
        }
        Bar();
    }

    void Bar()
    {
        _bar.Children.Clear();
        _bar.Visibility = ObsidianApp.Exe == null ? Visibility.Collapsed : Visibility.Visible;
        void Add(string label, string tip, Action act)
        {
            var b = new Button { Content = label, ToolTip = tip, Margin = new Thickness(0, 0, 8, 0) }.Styled("GhostButton");
            b.Click += (_, _) => act();
            DockPanel.SetDock(b, Dock.Left);
            _bar.Children.Add(b);
        }
        if (UseObsidian)
        {
            if (_obsidian is { IsDocked: true }) Add("Pop out", "Let Obsidian be its own window until you open Notes again", () => _obsidian!.PopOut());
            Add("Use Orpheus's editor", "The same notes in Orpheus's own editor", () => Choose(false));
        }
        else Add("Use Obsidian here", "The same notes in Obsidian, inside this page", () => Choose(true));
        _bar.Children.Add(new Border()); // takes the rest of the row
    }

    void Choose(bool obsidian)
    {
        if (!obsidian) _obsidian?.Leave(closing: false);
        ConfigService.Current.Notes.ObsidianPage = obsidian;
        if (obsidian) NotesVault.UseNotesFolder(); else ConfigService.Save();
        Activate();
    }
}
