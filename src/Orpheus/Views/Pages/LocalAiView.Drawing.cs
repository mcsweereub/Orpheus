using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Threading;
using Orpheus.Helpers;
using Orpheus.LocalAi;

namespace Orpheus.Views.Pages;

/// <summary>Drawing the conversation, and the sample one the capture tool shows.</summary>
public sealed partial class LocalAiView
{
    // ---------- drawing the conversation ----------

    void Render()
    {
        _sessions.SetCurrent(SessionKey);
        ShowRefs();
        _doc.Blocks.Clear();
        _liveSection = null;
        if (_chat.Messages.Count == 0)
        {
            var hello = new Paragraph { Margin = new Thickness(0, 40, 0, 6), FontSize = 17, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center };
            hello.Inlines.Add(new Run(Ollama.RemotePc is { } pc ? $"Chat with the models on {pc}" : "Chat with the models on this PC"));
            var sub = new Paragraph { TextAlignment = TextAlignment.Center, FontSize = 13 };
            sub.SetResourceReference(TextElement.ForegroundProperty, "SubTextBrush");
            sub.Inlines.Add(new Run((Ollama.RemotePc is { } other ? $"What you write goes to {other} over Tailscale, and nowhere else." : "Nothing you write leaves this laptop.") + " Efficient models are quicker and more accurate; uncensored ones answer more but are less reliable. Small models are good at drafting, summarising and sorting, and weak at facts."));
            _doc.Blocks.Add(hello);
            _doc.Blocks.Add(sub);
            return;
        }
        foreach (var m in _chat.Messages)
        {
            var s = new Section { Margin = new Thickness(0, 0, 0, 22) };
            FillMessage(s, m, live: m == _live);
            if (m == _live) _liveSection = s;
            _doc.Blocks.Add(s);
        }
    }

    static Paragraph LabelParagraph(string text, string brush)
    {
        var p = new Paragraph { FontSize = 11.5, Margin = new Thickness(0, 0, 0, 6) };
        var r = new Run(Ui.Track(text.ToUpperInvariant()));
        r.SetResourceReference(TextElement.ForegroundProperty, brush);
        p.Inlines.Add(r);
        return p;
    }

    void FillMessage(Section s, ChatMessage m, bool live)
    {
        if (m.Role == "user")
        {
            s.Blocks.Add(LabelParagraph("You", "FaintBrush"));
            var p = new Paragraph { Margin = new Thickness(0) };
            var lines = m.Content.Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                if (i > 0) p.Inlines.Add(new LineBreak());
                p.Inlines.Add(new Run(lines[i]));
            }
            p.SetResourceReference(TextElement.ForegroundProperty, "Text2Brush");
            s.Blocks.Add(p);
            return;
        }

        bool unc = LocalModels.IsUncensored(m.Model);
        var label = LabelParagraph(m.Model.Length > 0 ? m.Model : "Model", "FaintBrush");
        if (unc)
        {
            var tag = new Run("   " + Ui.Track("ABLITERATED"));
            tag.SetResourceReference(TextElement.ForegroundProperty, "WarningBrush");
            label.Inlines.Add(tag);
        }
        s.Blocks.Add(label);

        if (m.Thinking.Trim().Length > 0)
        {
            var think = new Section { BorderThickness = new Thickness(2, 0, 0, 0), Padding = new Thickness(12, 0, 0, 0), Margin = new Thickness(0, 0, 0, 10), FontSize = 12.5 };
            think.SetResourceReference(Block.BorderBrushProperty, "LineBrush");
            think.SetResourceReference(TextElement.ForegroundProperty, "SubTextBrush");
            var tp = new Paragraph(new Italic(new Run(m.Content.Length == 0 && live ? "Thinking…" : "Thought first:"))) { Margin = new Thickness(0, 0, 0, 4) };
            think.Blocks.Add(tp);
            think.Blocks.Add(new Paragraph(new Run(m.Thinking.Trim())) { Margin = new Thickness(0) });
            s.Blocks.Add(think);
        }

        if (m.Content.Length > 0) s.Blocks.AddRange(Markdown.ToBlocks(m.Content).ToList());
        else if (live && m.Thinking.Length == 0)
        {
            var wait = new Paragraph(new Run(_loaded.Any(l => l.Name == m.Model) ? "Writing…" : "Loading the model, then writing…"));
            wait.SetResourceReference(TextElement.ForegroundProperty, "SubTextBrush");
            s.Blocks.Add(wait);
        }

        if (live) return;
        var meta = new Paragraph { FontSize = 12, Margin = new Thickness(0, 2, 0, 0) };
        meta.SetResourceReference(TextElement.FontFamilyProperty, "MonoFont");
        meta.SetResourceReference(TextElement.ForegroundProperty, "FaintBrush");
        var bits = new List<string>();
        if (m.TokensPerSecond > 0) bits.Add($"{m.TokensPerSecond:0.0} tokens/s");
        if (m.Tokens > 0) bits.Add($"{m.Tokens} tokens");
        if (m.Seconds > 0) bits.Add($"{m.Seconds:0.#} s");
        if (bits.Count > 0) meta.Inlines.Add(new Run(string.Join("  ·  ", bits)));
        if (m.Note.Length > 0)
        {
            if (bits.Count > 0) meta.Inlines.Add(new Run("  ·  "));
            var note = new Run(m.Note);
            note.SetResourceReference(TextElement.ForegroundProperty, m.Note.StartsWith("Error") ? "DangerBrush" : "WarningBrush");
            meta.Inlines.Add(note);
        }
        if (meta.Inlines.Count > 0) s.Blocks.Add(meta);
    }

    /// <summary>Keeps lines a readable length on wide windows by padding the page.</summary>
    void FitPage()
    {
        double side = Math.Max(28, (_viewer.ActualWidth - 860) / 2);
        _doc.PagePadding = new Thickness(side, 20, side, 24);
    }

    ScrollViewer? Scroller => _viewer.Template?.FindName("PART_ContentHost", _viewer) as ScrollViewer;

    bool IsAtEnd() => Scroller is not { } sv || sv.VerticalOffset >= sv.ScrollableHeight - 40;

    void ScrollToEnd(bool force)
    {
        if (!force && !IsAtEnd()) return;
        Dispatcher.BeginInvoke(() => Scroller?.ScrollToEnd(), DispatcherPriority.Background);
    }

    // ---------- capture tool ----------

    /// <summary>Capture tool: made-up models and a sample chat, so the page can be checked without Ollama.</summary>
    internal void ShowSample(bool uncensored)
    {
        _sample = true;
        _started = true;
        _poll.Stop();
        _models = new()
        {
            new("gemma4:26b", 17_000_000_000, "gemma4", "25.8B", "Q4_K_M"),
            new("gemma4:e4b", 9_600_000_000, "gemma4", "8.0B", "Q4_K_M"),
            new("huihui_ai/qwen3.5-abliterated:9b", 6_600_000_000, "qwen35", "9.7B", "Q4_K_M"),
            new("qwen3.5:4b", 3_400_000_000, "qwen35", "4.7B", "Q4_K_M"),
        };
        _version = "0.13.4";
        _ollamaError = null;
        _model = uncensored ? "huihui_ai/qwen3.5-abliterated:9b" : "qwen3.5:4b";
        _loaded = new() { new(_model, _models.First(m => m.Name == _model).Size, DateTime.Now.AddMinutes(5)) };
        _chat = new Conversation
        {
            Messages =
            {
                new() { Role = "user", Content = "What are three cheap ways to cut my energy bill this winter?\nKeep it short." },
                new()
                {
                    Role = "assistant", Model = "qwen3.5:4b", TokensPerSecond = 18.4, Tokens = 162, Seconds = 9.8,
                    Content = "## Three cheap wins\n\n1. **Draught-proof** doors and windows: brush strips cost a few pounds.\n2. Turn the **flow temperature** on a combi boiler down to about 55 °C.\n" +
                              "3. Use thermal curtains and close them at dusk.\n\nA quick check of your usage:\n\n```\nkWh this month: 412\nlast month:     455\n```\n\nSee *ofgem.gov.uk* or https://www.gov.uk/improve-energy-efficiency for grants.",
                },
                new() { Role = "user", Content = "Turn that into a checklist I can tick off." },
                new()
                {
                    Role = "assistant", Model = _model, TokensPerSecond = uncensored ? 7.1 : 19.0, Tokens = 74, Seconds = 6.2,
                    Content = "- [ ] Fit brush strips to the front door\n- [ ] Set boiler flow to 55 °C\n- [ ] Hang thermal curtains in the living room\n\n> Tip: do the boiler first; it takes two minutes.",
                    Note = uncensored ? "" : "Stopped.",
                },
            },
        };
        HideOverlay();
        BuildActions();
        UpdateModelUi();
        _status.Text = "Ollama 0.13.4 · in memory: " + _model + " · 9.1 GB free";
        Render();
    }

    /// <summary>Capture tool: the model menu's rows laid out in a panel (a real menu is a popup the capture can't see).</summary>
    internal FrameworkElement ModelMenuPreview()
    {
        var panel = new StackPanel { Margin = new Thickness(12) };
        foreach (var unc in new[] { false, true })
        {
            var head = Ui.Label(unc ? "Uncensored (abliterated)" : "Efficient");
            head.Margin = new Thickness(0, unc ? 12 : 0, 0, 6);
            panel.Children.Add(head);
            foreach (var m in _models.Where(m => LocalModels.IsUncensored(m.Name) == unc))
            {
                var item = ModelItem(m, 10_000_000_000);
                var header = (FrameworkElement)item.Header;
                item.Header = null;
                header.Margin = new Thickness(0, 0, 0, 10);
                panel.Children.Add(header);
            }
        }
        return panel;
    }
}
