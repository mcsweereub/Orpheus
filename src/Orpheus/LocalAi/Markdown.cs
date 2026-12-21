using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using Orpheus.Services;

namespace Orpheus.LocalAi;

/// <summary>
/// Turns the Markdown models write into WPF document blocks: headings, paragraphs, bullet and numbered lists,
/// quotes, code blocks, rules, and inline bold, italic, code and links. Tables are shown as fixed-width text.
/// Text is only ever placed in Runs, never parsed as XAML, so a reply can't add controls or run anything.
/// Links open in the browser (http and https only).
/// </summary>
public static partial class Markdown
{
    [GeneratedRegex(@"^(\s*)([-*+]|\d{1,3}[.)])\s+(.*)$")]
    private static partial Regex ListRx();
    [GeneratedRegex(@"^(#{1,6})\s+(.*?)\s*#*\s*$")]
    private static partial Regex HeadingRx();
    [GeneratedRegex(@"^\s{0,3}([-*_])(\s*\1){2,}\s*$")]
    private static partial Regex RuleRx();

    public static IEnumerable<Block> ToBlocks(string markdown)
    {
        var lines = (markdown ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        return Parse(lines, 0, lines.Length);
    }

    static List<Block> Parse(string[] lines, int from, int to)
    {
        var blocks = new List<Block>();
        int i = from;
        while (i < to)
        {
            var line = lines[i];
            var t = line.Trim();
            if (t.Length == 0) { i++; continue; }

            // Fenced code
            if (t.StartsWith("```") || t.StartsWith("~~~"))
            {
                var fence = t[..3];
                var code = new StringBuilder();
                i++;
                while (i < to && !lines[i].Trim().StartsWith(fence)) code.Append(lines[i++]).Append('\n');
                i++; // closing fence (or the end while it's still streaming)
                blocks.Add(CodeBlock(code.ToString().TrimEnd('\n')));
                continue;
            }

            if (HeadingRx().Match(t) is { Success: true } h)
            {
                int level = h.Groups[1].Length;
                var p = new Paragraph { FontWeight = FontWeights.SemiBold, FontSize = level switch { 1 => 20, 2 => 17.5, 3 => 15.5, _ => 14 }, Margin = new Thickness(0, 14, 0, 6) };
                AddInlines(p.Inlines, h.Groups[2].Value);
                blocks.Add(p);
                i++;
                continue;
            }

            if (RuleRx().IsMatch(line))
            {
                var p = new Paragraph { Margin = new Thickness(0, 8, 0, 12), BorderThickness = new Thickness(0, 0, 0, 1), FontSize = 2 };
                p.SetResourceReference(Block.BorderBrushProperty, "LineBrush");
                blocks.Add(p);
                i++;
                continue;
            }

            if (t.StartsWith('>'))
            {
                var inner = new List<string>();
                while (i < to && lines[i].TrimStart().StartsWith('>')) inner.Add(lines[i++].TrimStart()[1..].TrimStart());
                var quote = new Section { BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(12, 0, 0, 0), Margin = new Thickness(0, 4, 0, 10) };
                quote.SetResourceReference(Block.BorderBrushProperty, "LineStrongBrush");
                quote.SetResourceReference(TextElement.ForegroundProperty, "Text2Brush");
                quote.Blocks.AddRange(Parse(inner.ToArray(), 0, inner.Count));
                blocks.Add(quote);
                continue;
            }

            if (t.StartsWith('|'))
            {
                var table = new StringBuilder();
                while (i < to && lines[i].Trim().StartsWith('|')) table.Append(lines[i++].Trim()).Append('\n');
                blocks.Add(CodeBlock(table.ToString().TrimEnd('\n')));
                continue;
            }

            if (ListRx().Match(line) is { Success: true } first)
            {
                blocks.Add(ParseList(lines, ref i, to, first.Groups[1].Value.Length));
                continue;
            }

            // Paragraph: lines until a blank line or another kind of block. Single line breaks are kept,
            // because models usually mean them.
            var para = new Paragraph { Margin = new Thickness(0, 0, 0, 10) };
            bool firstLine = true;
            while (i < to)
            {
                var l = lines[i];
                var lt = l.Trim();
                if (lt.Length == 0 || lt.StartsWith("```") || lt.StartsWith("~~~") || HeadingRx().IsMatch(lt) || lt.StartsWith('>')
                    || lt.StartsWith('|') || (!firstLine && ListRx().IsMatch(l)) || RuleRx().IsMatch(l)) break;
                if (!firstLine) para.Inlines.Add(new LineBreak());
                AddInlines(para.Inlines, lt);
                firstLine = false;
                i++;
            }
            blocks.Add(para);
        }
        return blocks;
    }

    static List ParseList(string[] lines, ref int i, int to, int indent)
    {
        var m0 = ListRx().Match(lines[i]);
        bool ordered = char.IsDigit(m0.Groups[2].Value[0]);
        var list = new List { MarkerStyle = ordered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc, Margin = new Thickness(0, 0, 0, 10), Padding = new Thickness(22, 0, 0, 0) };
        if (ordered && int.TryParse(m0.Groups[2].Value.TrimEnd('.', ')'), out var start) && start > 1) list.StartIndex = start;
        while (i < to)
        {
            var m = ListRx().Match(lines[i]);
            if (!m.Success || m.Groups[1].Length < indent) break;
            if (m.Groups[1].Length > indent && list.ListItems.LastListItem is { } parent)
            {
                parent.Blocks.Add(ParseList(lines, ref i, to, m.Groups[1].Length));
                continue;
            }
            var p = new Paragraph { Margin = new Thickness(0, 0, 0, 3) };
            var itemText = m.Groups[3].Value;
            // Task lists: "- [ ] todo" and "- [x] done".
            if (itemText.Length >= 3 && itemText[0] == '[' && itemText[2] == ']' && itemText[1] is ' ' or 'x' or 'X')
            {
                p.Inlines.Add(new Run(itemText[1] == ' ' ? "\u2610  " : "\u2611  "));
                itemText = itemText[3..].TrimStart();
            }
            AddInlines(p.Inlines, itemText);
            i++;
            // Continuation lines (indented, not a new item) belong to this item.
            while (i < to && lines[i].Trim().Length > 0 && !ListRx().IsMatch(lines[i]) && lines[i].StartsWith("  "))
            {
                p.Inlines.Add(new LineBreak());
                AddInlines(p.Inlines, lines[i++].Trim());
            }
            list.ListItems.Add(new ListItem(p));
            // A blank line between items keeps the list going.
            if (i + 1 < to && lines[i].Trim().Length == 0 && ListRx().Match(lines[i + 1]) is { Success: true } next && next.Groups[1].Length >= indent) i++;
        }
        return list;
    }

    static Block CodeBlock(string code)
    {
        var p = new Paragraph(new Run(code)) { Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 2, 0, 12), FontSize = 12.5 };
        p.SetResourceReference(TextElement.FontFamilyProperty, "MonoFont");
        p.SetResourceReference(TextElement.BackgroundProperty, "SurfaceAltBrush");
        return p;
    }

    /// <summary>Inline Markdown: **bold**, *italic*, _italic_, `code`, [text](url) and bare https:// links.</summary>
    public static void AddInlines(InlineCollection into, string text)
    {
        int i = 0;
        var plain = new StringBuilder();
        void FlushPlain() { if (plain.Length > 0) { into.Add(new Run(plain.ToString())); plain.Clear(); } }

        while (i < text.Length)
        {
            char c = text[i];
            if (c == '\\' && i + 1 < text.Length && "\\`*_[]()#+-.!|".Contains(text[i + 1])) { plain.Append(text[i + 1]); i += 2; continue; }
            if (c == '`' && text.IndexOf('`', i + 1) is var endCode and > 0)
            {
                FlushPlain();
                var run = new Run(text[(i + 1)..endCode]) { FontSize = 12.5 };
                run.SetResourceReference(TextElement.FontFamilyProperty, "MonoFont");
                run.SetResourceReference(TextElement.BackgroundProperty, "SurfaceAltBrush");
                into.Add(run);
                i = endCode + 1;
                continue;
            }
            if ((c == '*' || c == '_') && i + 1 < text.Length && text[i + 1] == c && text.IndexOf(new string(c, 2), i + 2, StringComparison.Ordinal) is var endBold and > 0)
            {
                FlushPlain();
                var bold = new Bold();
                AddInlines(bold.Inlines, text[(i + 2)..endBold]);
                into.Add(bold);
                i = endBold + 2;
                continue;
            }
            if ((c == '*' || (c == '_' && (i == 0 || !char.IsLetterOrDigit(text[i - 1])))) && i + 1 < text.Length && !char.IsWhiteSpace(text[i + 1])
                && FindClose(text, c, i + 1) is var endIt and > 0)
            {
                FlushPlain();
                var it = new Italic();
                AddInlines(it.Inlines, text[(i + 1)..endIt]);
                into.Add(it);
                i = endIt + 1;
                continue;
            }
            if (c == '[' && text.IndexOf("](", i, StringComparison.Ordinal) is var mid and > 0 && text.IndexOf(')', mid) is var endLink and > 0
                && !text[(i + 1)..mid].Contains(']'))
            {
                FlushPlain();
                into.Add(Link(text[(i + 1)..mid], text[(mid + 2)..endLink].Trim()));
                i = endLink + 1;
                continue;
            }
            if ((c == 'h') && (text.AsSpan(i).StartsWith("https://") || text.AsSpan(i).StartsWith("http://")) && (i == 0 || !char.IsLetterOrDigit(text[i - 1])))
            {
                int end = i;
                while (end < text.Length && !char.IsWhiteSpace(text[end]) && text[end] is not ('<' or '>' or '"' or ')')) end++;
                var url = text[i..end].TrimEnd('.', ',', ';', ':', '!', '?');
                FlushPlain();
                into.Add(Link(url, url));
                i += url.Length;
                continue;
            }
            plain.Append(c);
            i++;
        }
        FlushPlain();
    }

    static int FindClose(string text, char c, int from)
    {
        for (int j = from; j < text.Length; j++)
        {
            if (text[j] != c) continue;
            if (j + 1 < text.Length && text[j + 1] == c) { j++; continue; } // part of a bold marker
            if (char.IsWhiteSpace(text[j - 1])) continue;
            if (c == '_' && j + 1 < text.Length && char.IsLetterOrDigit(text[j + 1])) continue; // snake_case
            return j;
        }
        return -1;
    }

    static Inline Link(string label, string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) return new Run(label);
        var link = new Hyperlink(new Run(label)) { NavigateUri = u, ToolTip = u.AbsoluteUri, Cursor = System.Windows.Input.Cursors.Hand };
        link.SetResourceReference(TextElement.ForegroundProperty, "AccentBrush");
        link.RequestNavigate += (_, e) => { Launcher.OpenWebPage(e.Uri.AbsoluteUri); e.Handled = true; };
        // A read-only document doesn't follow links by itself.
        link.Click += (_, _) => Launcher.OpenWebPage(u.AbsoluteUri);
        return link;
    }

    /// <summary>Plain text without Markdown markers, for titles and previews.</summary>
    public static string Plain(string markdown) =>
        Regex.Replace(markdown ?? "", @"[*_`#>]+", "").Trim();
}
