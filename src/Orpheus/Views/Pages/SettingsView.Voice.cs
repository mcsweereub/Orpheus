using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Orpheus.Helpers;
using Orpheus.Models;
using Orpheus.Services;
using Orpheus.Voice;

namespace Orpheus.Views.Pages;

/// <summary>Settings, Voice training: start a session, see how the last ones went, and change what was learnt.</summary>
public partial class SettingsView
{
    static VoiceSettings VoiceOf => ConfigService.Current.Voice;

    void ShowVoice()
    {
        VoicePanel.Children.Clear();
        TextBlock Small(string text)
        {
            var t = Ui.Text(text, 12, "SubTextBrush");
            t.TextWrapping = TextWrapping.Wrap;
            t.Margin = new Thickness(0, 0, 0, 14);
            VoicePanel.Children.Add(t);
            return t;
        }
        Small("Read a few lines aloud and Orpheus learns which words it mishears from you, then fixes them as you dictate to the Swarm. The sound stays on this PC and is never saved; only the words are. " +
              "The microphone buttons on the Claude and Local AI pages use Windows voice typing, which this doesn't change.");
        if (!VoiceEngine.Included) { Small("This copy of Orpheus was built without its own dictation, so there's nothing to train."); return; }

        var start = new Button { Content = "Start a training session", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 14) };
        start.Styled("AccentButton");
        start.Click += (_, _) => (Window.GetWindow(this) as MainWindow)?.TrainVoice();
        VoicePanel.Children.Add(start);

        if (VoiceOf.Trained.Count > 0)
            Small("Words heard right: " + string.Join(", then ", VoiceOf.Trained.TakeLast(5).Select(s => $"{Math.Max(s.Heard, s.Mended):P0} on {s.At:d MMM}")) + ". The lines change each time, so expect it to move about a little.");

        if (VoiceOf.Fixes.Count == 0) return;
        var head = Ui.Text("What it has learnt", 14, "TextBrush", FontWeights.SemiBold);
        head.Margin = new Thickness(0, 0, 0, 8);
        VoicePanel.Children.Add(head);
        foreach (var fix in VoiceOf.Fixes.OrderBy(f => f.Write, StringComparer.CurrentCultureIgnoreCase).ToList())
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var remove = Ui.IconButton("\uE74D", $"Forget “{fix.Heard}”", () =>
            {
                VoiceOf.Fixes.Remove(fix);
                VoiceTraining.Changed();
                ShowVoice();
                (VoicePanel.Children.OfType<Button>().FirstOrDefault())?.Focus();
            });
            AutomationProperties.SetName(remove, $"Forget {fix.Heard} becomes {fix.Write}");
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            var use = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 4, 0) };
            foreach (var (key, label, tip) in new[] { (VoiceTraining.Always, "Always", "Fixed as you dictate."), (VoiceTraining.Fits, "When it fits", "Left as heard; Claude is told what you may have said.") })
            {
                var rb = new RadioButton { Content = label, GroupName = "Fix" + fix.Heard, IsChecked = fix.Use == key, ToolTip = tip, Margin = new Thickness(0, 0, 6, 0) };
                AutomationProperties.SetName(rb, $"{fix.Heard} becomes {fix.Write}: {label}");
                rb.Styled("ChipButton");
                rb.Click += (_, _) => { fix.Use = key; VoiceTraining.Changed(); };
                use.Children.Add(rb);
            }
            DockPanel.SetDock(use, Dock.Right);
            row.Children.Add(use);
            var words = Ui.Text($"{fix.Heard}  →  {fix.Write}", 14, "TextBrush");
            words.VerticalAlignment = VerticalAlignment.Center;
            words.TextTrimming = TextTrimming.CharacterEllipsis;
            row.Children.Add(words);
            VoicePanel.Children.Add(row);
        }
    }
}
