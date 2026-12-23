using System.Text.RegularExpressions;
using Orpheus.Models;
using Orpheus.Services;

namespace Orpheus.Voice;

/// <summary>
/// Learns how dictation mishears you. You read known lines aloud; what it wrote is lined up with what the line says, and each
/// difference becomes a fix ("fin again" → "Finigan"). The speech model itself isn't changed. Only words are kept, never sound.
/// UI thread only.
/// </summary>
public static class VoiceTraining
{
    public const string Always = "always", Fits = "fits", Never = "never";
    const int MaxFixes = 200, MaxWords = 60, WordsEachTime = 12;

    static VoiceSettings Voice => ConfigService.Current.Voice;

    // ------------------------------------------------------------ what to read

    /// <summary>Everyday lines, a set each time. No numbers, hyphens or words spelt differently in America: those aren't mishearings.</summary>
    static readonly string[][] Everyday =
    [
        [
            "Remind me to ring the dentist before lunch on Thursday.",
            "I left the red pen on the bench next to the kettle.",
            "The weather looks better this weekend, so let's head to the beach.",
            "Can you check whether the bus is running late this evening?",
            "Add bread, eggs, butter and a bag of spinach to the shopping list.",
            "She said the chair by the back door is really comfortable.",
            "Turn the bedroom lights down and set them to a warm white.",
            "We had fish and chips in the car because it was pouring with rain.",
        ],
        [
            "What have I got on tomorrow, and is there anything urgent?",
            "I need to send the letter today, then book a table for dinner.",
            "The air was so clear we could see right across the water to the bridge.",
            "Make a note that the spare keys are with the family upstairs.",
            "It took ages to fix the tap, but the leak has finally stopped.",
            "Let me know when the parcel gets here and where they leave it.",
            "My brother is bringing his dog, a tent and far too many snacks.",
            "How much did I spend on food last month compared with this one?",
        ],
        [
            "Start a new list called things to pack for the trip.",
            "The meeting went well, but we still need a decision by Friday.",
            "Put the rent, the power bill and the gym in the same budget.",
            "I heard a pair of birds singing in the tree near the shed.",
            "Is it worth taking a jacket, or will it stay dry all afternoon?",
            "The test failed again, so I went back and checked every step.",
            "Ask whether they can deliver the desk early next week instead.",
            "He bent down, picked up the bill and paid it without a word.",
        ],
        [
            "Read me the headlines, then tell me what the markets are doing.",
            "I'd rather walk home along the river than sit on a full train.",
            "Write down the idea about sharing photos before I forget it.",
            "The kitchen smells of ginger, garlic and slightly burnt toast.",
            "Cancel the reminder for tonight and move it to Sunday morning.",
            "There is a small dent in the left side of the fridge door.",
            "They were really pleased with the final version of the report.",
            "Which of these flights is cheaper if we leave a day earlier?",
        ],
    ];

    static readonly string[] Pairs =
    [
        "Open {0} and then show me what changed in {1}.",
        "Is {0} still running, or did {1} stop it?",
        "Make a note about {0} and another one about {1}.",
        "I was talking about {0} yesterday, and {1} came up as well.",
        "Remind me to look at {0} after I finish with {1}.",
        "Does {0} have anything new, and what about {1}?",
        "The part I like most is {0}, followed by {1}.",
        "Tell me about {0} first and leave {1} until later.",
    ];
    static readonly string[] Singles = ["Show me what's new in {0} today.", "I'd like to ask you a question about {0}."];

    public sealed record Line(string Text, IReadOnlyList<string> Names);

    /// <summary>The lines for the next session: a set of everyday ones, then your own words, a different dozen each time if there are many.</summary>
    public static List<Line> Lines()
    {
        int turn = Voice.Trained.Count;
        var lines = Everyday[turn % Everyday.Length].Select(t => new Line(t, [])).ToList();
        var words = Words();
        int from = words.Count > WordsEachTime ? turn * WordsEachTime % words.Count : 0;
        words = words.Skip(from).Concat(words.Take(from)).Take(WordsEachTime).ToList();
        // A few words are read twice, in different company: twice misheard the same way is a habit, not a slip.
        if (words.Count is > 1 and <= WordsEachTime / 2) words = [.. words, .. words.Skip(1), words[0]];
        for (int i = 0; i < words.Count; i += 2)
        {
            bool two = i + 1 < words.Count;
            var form = two ? Pairs[(i / 2 + turn * 3) % Pairs.Length] : Singles[turn % Singles.Length];
            lines.Add(new Line(two ? string.Format(form, words[i], words[i + 1]) : string.Format(form, words[i]), two ? [words[i], words[i + 1]] : [words[i]]));
        }
        return lines;
    }

    /// <summary>Names and words you use. Until you've edited them: your modules and projects whose names aren't ordinary words.</summary>
    public static List<string> Words() => Voice.Words ?? Clean(ConfigService.Current.Modules.Select(m => m.Name)
        .Concat(Sessions.WorkProjects.All.Select(p => p.Name)).Append(ConfigService.Current.DisplayName)
        .Where(n => Tokens(n).Any(t => !EnglishWords.Has(t))));

    public static void SetWords(string text) { Voice.Words = Clean(text.Split([',', ';', '\n', '\r'])); ConfigService.SaveSoon(); }

    static List<string> Clean(IEnumerable<string> words) => words
        .Select(w => string.Join(' ', new string(w.Where(c => !char.IsControl(c) && c is not ('{' or '}' or '"' or '<' or '>')).ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries)))
        .Where(w => w.Length is > 1 and <= 40 && w.Any(char.IsLetter) && Tokens(w).Count <= 4).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxWords).ToList();

    // ------------------------------------------------------------ lining up

    static readonly string[] Numbers = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve"];
    static readonly char[] Edges = [',', '.', '!', '?', ';', ':', '"', '“', '”', '‘', '’', '\'', '(', ')', '…', '-'];

    static List<string> Tokens(string text) => text.Replace('’', '\'').Split([' ', '\n', '\t', '-', '–', '—'], StringSplitOptions.RemoveEmptyEntries).Select(t => t.Trim(Edges)).Where(t => t.Length > 0).ToList();
    static string Plain(string token) => int.TryParse(token, out int n) && n is >= 0 and <= 12 ? Numbers[n] : token.ToLowerInvariant();

    static double Alike(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0) return 0;
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (int i = 1; i <= a.Length; i++)
        {
            int corner = row[0];
            row[0] = i;
            for (int j = 1; j <= b.Length; j++) (corner, row[j]) = (row[j], Math.Min(Math.Min(row[j], row[j - 1]) + 1, corner + (a[i - 1] == b[j - 1] ? 0 : 1)));
        }
        return 1 - row[b.Length] / (double)Math.Max(a.Length, b.Length);
    }

    /// <summary>One step of the line-up: a heard word and a word of the line, or -1 where one side has nothing.</summary>
    readonly record struct Step(int Heard, int Real, bool Same);

    static List<Step> LineUp(List<string> heard, List<string> real)
    {
        int n = heard.Count, m = real.Count;
        var cost = new double[n + 1, m + 1];
        double Swap(int i, int j) => Plain(heard[i]) == Plain(real[j]) ? 0 : 0.5 + 1.2 * (1 - Alike(Plain(heard[i]), Plain(real[j])));
        for (int i = 0; i <= n; i++)
            for (int j = 0; j <= m; j++)
                cost[i, j] = i == 0 ? j : j == 0 ? i : Math.Min(Math.Min(cost[i - 1, j], cost[i, j - 1]) + 1, cost[i - 1, j - 1] + Swap(i - 1, j - 1));
        var steps = new List<Step>();
        for (int i = n, j = m; i > 0 || j > 0;)
        {
            if (i > 0 && j > 0 && Math.Abs(cost[i, j] - cost[i - 1, j - 1] - Swap(i - 1, j - 1)) < 1e-9) { i--; j--; steps.Add(new(i, j, Swap(i, j) == 0)); }
            else if (i > 0 && Math.Abs(cost[i, j] - cost[i - 1, j] - 1) < 1e-9) steps.Add(new(--i, -1, false));
            else steps.Add(new(-1, --j, false));
        }
        steps.Reverse();
        return steps;
    }

    static int Wrong(string heard, string line) => LineUp(Tokens(heard), Tokens(line)).Count(s => !s.Same);

    /// <summary>Whether this could be someone reading the line: judged on its ordinary words, since the names may come out as anything.</summary>
    public static bool Sounds(string heard, Line line)
    {
        var real = Tokens(line.Text);
        var names = NameSpans(real, line.Names).SelectMany(s => Enumerable.Range(s.From, s.Count)).ToHashSet();
        int right = LineUp(Tokens(heard), real).Count(s => s.Same && !names.Contains(s.Real));
        return right >= 0.6 * (real.Count - names.Count);
    }

    static List<(int From, int Count, string Name)> NameSpans(List<string> real, IReadOnlyList<string> names)
    {
        var spans = new List<(int, int, string)>();
        foreach (var name in names)
        {
            var parts = Tokens(name);
            for (int i = 0; i + parts.Count <= real.Count; i++)
                if (parts.Select((p, k) => p == real[i + k]).All(x => x)) spans.Add((i, parts.Count, name));
        }
        return spans;
    }

    // ------------------------------------------------------------ learning

    /// <summary>What a session's lines teach. <paramref name="read"/>: each line and what dictation wrote for it, before any of your fixes.</summary>
    public static List<VoiceFix> Learn(IReadOnlyList<(Line Line, string Heard)> read)
    {
        var found = new List<(string Heard, string Write, bool Name)>();
        foreach (var (line, text) in read)
        {
            var heard = Tokens(text);
            var real = Tokens(line.Text);
            var steps = LineUp(heard, real);
            var used = new HashSet<int>();
            foreach (var (from, count, name) in NameSpans(real, line.Names))
            {
                int a = steps.FindIndex(s => s.Real == from), b = steps.FindIndex(s => s.Real == from + count - 1);
                string Said(int x, int y) => string.Join(' ', steps.Skip(x).Take(y - x + 1).Where(s => s.Heard >= 0).Select(s => heard[s.Heard]));
                double Near(int x, int y) => Alike(Said(x, y).Replace(" ", "").ToLowerInvariant(), name.Replace(" ", "").ToLowerInvariant());
                // Words left over on either side belong to the name if they make it more like it: "fin" + "again".
                while (a > 0 && steps[a - 1] is { Real: -1 } && Near(a - 1, b) > Near(a, b)) a--;
                while (b < steps.Count - 1 && steps[b + 1] is { Real: -1 } && Near(a, b + 1) > Near(a, b)) b++;
                for (int i = a; i <= b; i++) used.Add(i);
                found.Add((Said(a, b), name, true));
            }
            for (int i = 0; i < steps.Count; i++)
            {
                if (used.Contains(i) || steps[i].Same) continue;
                int end = i;
                while (end + 1 < steps.Count && !steps[end + 1].Same && !used.Contains(end + 1)) end++;
                var run = steps.GetRange(i, end - i + 1);
                i = end;
                var h = run.Where(s => s.Heard >= 0).Select(s => heard[s.Heard]).ToList();
                var r = run.Where(s => s.Real >= 0).Select(s => real[s.Real]).ToList();
                if (h.Count == 0 || r.Count == 0) continue; // a word missed or added says nothing about sounds
                var pairs = h.Count == r.Count ? h.Zip(r).ToList() : [(string.Join(' ', h), string.Join(' ', r))];
                // Nothing alike is more likely a word misread than one misheard.
                foreach (var (x, y) in pairs) if (Alike(Plain(x), Plain(y)) >= 0.4) found.Add((x, y, false));
            }
        }

        var fixes = new List<VoiceFix>();
        foreach (var g in found.Where(f => f.Heard.Length > 0).GroupBy(f => f.Heard.ToLowerInvariant()))
        {
            var best = g.GroupBy(f => f.Write).OrderByDescending(x => x.Count()).First();
            var words = Tokens(g.Key);
            if (words.Count is 0 or > 5) continue;
            bool real = words.All(EnglishWords.Has), name = best.First().Name;
            if (g.Any(f => f.Heard == f.Write) || (g.Key == best.Key.ToLowerInvariant() && real)) continue; // heard right, or only a capital apart from an ordinary word
            // A phrase of ordinary words is safe to swap for a name if it isn't everyday speech ("fin again", but not "to you").
            bool safe = !real || (name && words.Count > 1 && !words.All(EnglishWords.IsCommon));
            var fix = new VoiceFix { Heard = g.Key, Write = best.Key, Use = safe && g.Select(f => f.Write).Distinct().Count() == 1 ? Always : Fits };
            if (fix.Use == Always && !Helps(fix, read)) fix.Use = Fits;
            fixes.Add(fix);
        }
        return fixes.OrderBy(f => f.Use == Always ? 0 : 1).Take(40).ToList();
    }

    /// <summary>A fix has to put something right in what you just read, and nothing wrong.</summary>
    static bool Helps(VoiceFix fix, IReadOnlyList<(Line Line, string Heard)> read)
    {
        var only = Finder([fix]);
        bool better = false;
        foreach (var (line, heard) in read)
        {
            var now = Apply(heard, only);
            if (now == heard) continue;
            int before = Wrong(heard, line.Text), after = Wrong(now, line.Text);
            if (after > before) return false;
            better = true;
        }
        return better;
    }

    /// <summary>How much of the lines came out right, 0 to 1, with or without the fixes you had already.</summary>
    public static double Score(IReadOnlyList<(Line Line, string Heard)> read, bool mended)
    {
        int words = read.Sum(r => Tokens(r.Line.Text).Count);
        return words == 0 ? 0 : Math.Max(0, 1 - read.Sum(r => Wrong(mended ? Mend(r.Heard) : r.Heard, r.Line.Text)) / (double)words);
    }

    /// <summary>Keeps the fixes you agreed to; a new one replaces an old one for the same words.</summary>
    public static void Keep(IEnumerable<VoiceFix> fixes, VoiceScore? score)
    {
        foreach (var f in fixes)
        {
            Voice.Fixes.RemoveAll(x => x.Heard == f.Heard);
            if (f.Use is Always or Fits) Voice.Fixes.Add(f);
        }
        if (Voice.Fixes.Count > MaxFixes) Voice.Fixes.RemoveRange(0, Voice.Fixes.Count - MaxFixes);
        if (score != null) { Voice.Trained.Add(score); if (Voice.Trained.Count > 100) Voice.Trained.RemoveAt(0); }
        Changed();
    }

    /// <summary>The fixes were edited: use them from the next phrase.</summary>
    public static void Changed() { _mine = null; ConfigService.SaveSoon(); }

    // ------------------------------------------------------------ using it

    sealed record Finding(Regex? Find, Dictionary<string, string> Write);
    static Finding? _mine;
    static List<VoiceFix>? _of;

    static readonly Regex Gap = new(@"[\s,.\-–—]+");

    static Finding Finder(IEnumerable<VoiceFix> fixes)
    {
        var write = new Dictionary<string, string>();
        foreach (var f in fixes) if (f.Heard.Length > 0) write[f.Heard.ToLowerInvariant()] = f.Write;
        if (write.Count == 0) return new(null, write);
        // All in one pass, longest first, so one fix never feeds another.
        var any = write.Keys.OrderByDescending(k => k.Length).Select(k => string.Join(@"[\s,.\-–—]+", k.Split(' ').Select(Regex.Escape)));
        return new(new Regex($@"(?<![\w'’])(?:{string.Join('|', any)})(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), write);
    }

    static string Apply(string text, Finding f) => f.Find?.Replace(text, m =>
    {
        if (!f.Write.TryGetValue(Gap.Replace(m.Value.ToLowerInvariant(), " "), out var w)) return m.Value;
        bool starts = m.Index == 0 || text[..m.Index].TrimEnd() is { Length: > 0 } before && before[^1] is '.' or '!' or '?';
        return starts && char.IsUpper(m.Value[0]) && char.IsLower(w[0]) && w == w.ToLowerInvariant() ? char.ToUpperInvariant(w[0]) + w[1..] : w;
    }) ?? text;

    /// <summary>Dictated words with your "always" fixes made.</summary>
    public static string Mend(string text)
    {
        if (_mine == null || !ReferenceEquals(_of, Voice.Fixes)) { _of = Voice.Fixes; _mine = Finder(Voice.Fixes.Where(f => f.Use == Always)); }
        return Apply(text, _mine);
    }

    /// <summary>For Claude: the "when it fits" fixes whose words are in this question, for it to judge from the rest of the sentence.</summary>
    public static string Hint(string question)
    {
        var maybe = Voice.Fixes.Where(f => f.Use == Fits && Finder([f]).Find!.IsMatch(question)).Take(12).Select(f => $"'{f.Heard}' may be '{f.Write}'").ToList();
        return maybe.Count == 0 ? "" : " Dictation is known to mishear this user. In this question, only where the sentence makes more sense that way: " + string.Join("; ", maybe) + ".";
    }
}
