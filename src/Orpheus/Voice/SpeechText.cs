using System.Text.RegularExpressions;

namespace Orpheus.Voice;

/// <summary>Small fixes between written and spoken words, both ways.</summary>
public static partial class SpeechText
{
    [GeneratedRegex(@"£\s?(\d[\d,]*)\.(\d\d)\b")] private static partial Regex PoundsPence();
    [GeneratedRegex(@"\b(\d{1,2})p\b")] private static partial Regex Pence();
    [GeneratedRegex(@"```.*?(```|$)", RegexOptions.Singleline)] private static partial Regex CodeBlock();
    [GeneratedRegex(@"\[([^\]]+)\]\([^)]+\)")] private static partial Regex Link();
    [GeneratedRegex(@"https?://(?:www\.)?([^\s/]+)\S*")] private static partial Regex Url();
    [GeneratedRegex(@"^\s*(?:#{1,6}|[-*•]|>)\s+", RegexOptions.Multiline)] private static partial Regex LineMark();
    [GeneratedRegex(@"[*_`|]+")] private static partial Regex Marks();

    /// <summary>Text as it should be read out: no Markdown, code or web addresses, and money the way it's said.</summary>
    public static string ForSpeaking(string text)
    {
        var s = CodeBlock().Replace(text, " ");
        s = Link().Replace(s, "$1");
        s = Url().Replace(s, "$1");
        s = LineMark().Replace(s, "");
        s = PoundsPence().Replace(s, m => m.Groups[2].Value == "00" ? $"{m.Groups[1].Value} pounds" : $"{m.Groups[1].Value} pounds {m.Groups[2].Value.TrimStart('0')}");
        s = Pence().Replace(s, "$1 pence");
        s = Marks().Replace(s, "").Replace("°C", " degrees").Replace("°", " degrees").Replace("&", " and ").Replace("→", " to ");
        return string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    static readonly (Regex Find, string Write)[] Heard =
    [
        (new(@"(?<=[A-Za-z])(?=[£$€]\d)"), " "),
        (new(@"\bdot[ -]?net\b|(?<![\w.])\. ?net\b", RegexOptions.IgnoreCase), ".NET"),
        (new(@"\bprogram(?:me)?[,.]? ?(?:dot )?c\.? ?s\b", RegexOptions.IgnoreCase), "Program.cs"),
        (new(@"\bc[ -]sharp\b", RegexOptions.IgnoreCase), "C#"),
        (new(@"\bnight shift\b", RegexOptions.IgnoreCase), "Night Shift"),
        (new(@"\borpheus\b", RegexOptions.IgnoreCase), "Orpheus"),
    ];

    /// <summary>What the dictation model writes, tidied: a few names it can't know.</summary>
    public static string FromDictation(string text)
    {
        foreach (var (find, write) in Heard) text = find.Replace(text, write);
        return text.Trim();
    }
}
