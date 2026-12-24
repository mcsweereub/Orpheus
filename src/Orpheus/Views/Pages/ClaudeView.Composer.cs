using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Orpheus.Helpers;
using Orpheus.Services;

namespace Orpheus.Views.Pages;

/// <summary>The message box and its attachments.</summary>
public sealed partial class ClaudeView
{
    // ---------- composer ----------

    void InputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            e.Handled = true;
            SendComposer();
        }
        else if (e.Key == Key.Escape && _session != null)
        {
            e.Handled = true;
            _session.Write("\x1b");
        }
    }

    void SendComposer()
    {
        var text = _input.Text.Trim();
        if (_files.Count > 0)
        {
            var list = string.Join("\n", _files.Select(f => "- " + f));
            text = (text.Length > 0 ? text + "\n\n" : "Have a look at these files:\n\n") + "Attached files:\n" + list;
        }
        if (text.Length == 0) return;
        if (Send(text))
        {
            _input.Clear();
            _files.Clear();
            RefreshAttachments();
        }
    }

    /// <summary>
    /// A question from the dashboard: sent if Claude is already running, otherwise left in the message box while it starts
    /// (Claude Code may open with a question of its own, and yours mustn't be typed into that).
    /// </summary>
    public void Ask(string text)
    {
        if (_session != null && _pageReady && Send(text)) return;
        _input.Text = _input.Text.Trim().Length == 0 ? text : _input.Text.TrimEnd() + "\n" + text;
        _input.CaretIndex = _input.Text.Length;
    }

    /// <summary>Types a message into Claude Code as one bracketed paste, then presses Enter.</summary>
    bool Send(string text)
    {
        if (_session == null)
        {
            // Start Claude Code but keep the message: it may open with a question (trust, sign-in)
            // that the message mustn't be typed into. Send it again once the prompt is showing.
            if (_pageReady)
            {
                Post(new { t = "clear" });
                StartSession(ConfigService.Current.Claude.ContinueLast);
            }
            return false;
        }
        Type(text);
        return true;
    }

    void Type(string text)
    {
        if (_session is not { } s) return;
        var clean = text.Replace("\r\n", "\n").Replace("\x1b", "");
        s.Write("\x1b[200~" + clean + "\x1b[201~");
        // Enter separately, a beat later, so it isn't swallowed as part of the paste.
        _ = Task.Delay(60).ContinueWith(_ => s.Write("\r"));
    }

    void PickFiles()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Attach files for Claude", Multiselect = true };
        if (dlg.ShowDialog(Window.GetWindow(this)) == true) AddFiles(dlg.FileNames);
    }

    void AddFiles(IEnumerable<string> paths)
    {
        foreach (var p in paths)
            if ((File.Exists(p) || Directory.Exists(p)) && !PathSafety.IsRemote(p) && !_files.Contains(p, StringComparer.OrdinalIgnoreCase))
                _files.Add(Path.GetFullPath(p));
        RefreshAttachments();
        _input.Focus();
    }

    void RefreshAttachments()
    {
        _attachments.Children.Clear();
        foreach (var f in _files.ToList())
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var g = Ui.Glyph("\uE8A5", 12, "SubTextBrush");
            g.VerticalAlignment = VerticalAlignment.Center;
            g.Margin = new Thickness(0, 0, 6, 0);
            row.Children.Add(g);
            var name = Ui.Text(Path.GetFileName(f), 12.5);
            name.MaxWidth = 260;
            name.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(name);
            var x = new Button { Content = Ui.Glyph("\uE711", 9, "SubTextBrush"), ToolTip = "Remove", Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(4) };
            x.Styled("IconButton");
            x.Click += (_, _) => { _files.Remove(f); RefreshAttachments(); };
            row.Children.Add(x);
            var chip = new Border { Child = row, Padding = new Thickness(10, 3, 4, 3), Margin = new Thickness(0, 0, 6, 4), ToolTip = f };
            chip.SetResourceReference(Border.BackgroundProperty, "SurfaceAltBrush");
            chip.SetResourceReference(Border.CornerRadiusProperty, "RadiusSmall");
            _attachments.Children.Add(chip);
        }
        _attachments.Visibility = _files.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void ImportStatement()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose bank statements to import into Finigan",
            Filter = "Bank statements (*.csv;*.ofx;*.qfx;*.pdf;*.xlsx)|*.csv;*.ofx;*.qfx;*.pdf;*.xlsx|All files|*.*",
            Multiselect = true,
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        AddFiles(dlg.FileNames);
        var finigan = ConfigService.Current.Modules.Any(m => m.Id.Contains("finigan", StringComparison.OrdinalIgnoreCase) || m.Name.Contains("Finigan", StringComparison.OrdinalIgnoreCase));
        _input.Text = finigan
            ? "Import these bank statements into Finigan. Use module_info first to learn its import API, then show me the import preview (account, date range, number of transactions, anything that looks off) and wait for my OK before importing."
            : "Import these bank statements into Finigan. It isn't added to Orpheus yet: find its project folder (I think it's under C:\\Code\\PersonalApps\\Finigan) and use add_module so I can approve it, then use its import API. Show me the preview and wait for my OK before importing.";
        _input.CaretIndex = _input.Text.Length;
        _input.Focus();
    }
}
