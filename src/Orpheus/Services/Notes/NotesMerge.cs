using System.Text.RegularExpressions;

namespace Orpheus.Services.Notes;

/// <summary>
/// The built-in editor rewrites a whole note in its own Markdown style, even the parts you didn't touch. This carries
/// only the lines you changed over to the file's own text, so everything else stays exactly as it was written.
/// </summary>
public static partial class NotesMerge
{
    const long MostCells = 16_000_000;

    /// <param name="original">The body in the file.</param>
    /// <param name="loaded">The editor's version of it before you typed.</param>
    /// <param name="edited">The editor's version now.</param>
    public static string Apply(string original, string loaded, string edited)
    {
        string[] file = Lines(original), was = Lines(loaded), now = Lines(edited);
        var inFile = Match(was, file);
        var inNow = Match(was, now);
        var result = new List<string>();
        int w = 0, f = 0, n = 0;
        // Lines the editor left alone, found in both, pin the three versions together; settle each stretch between them.
        for (int i = 0; i <= was.Length; i++)
        {
            bool end = i == was.Length;
            if (!end && (inFile[i] < 0 || inNow[i] < 0)) continue;
            int fTo = end ? file.Length : inFile[i], nTo = end ? now.Length : inNow[i];
            bool untouched = was.AsSpan(w, i - w).SequenceEqual(now.AsSpan(n, nTo - n));
            if (untouched) result.AddRange(file[f..fTo]);
            else
            {
                // The editor squeezes runs of blank lines: keep the extra ones at either end of what changed.
                int Blanks(IEnumerable<string> lines) => lines.TakeWhile(l => l.Trim().Length == 0).Count();
                int above = Math.Max(0, Blanks(file[f..fTo]) - Blanks(was[w..i]));
                int below = Math.Max(0, Blanks(file[f..fTo].Reverse()) - Blanks(was[w..i].Reverse()));
                result.AddRange(Enumerable.Repeat("", above));
                // If the editor's version accounts for every line it loaded here, any other line in the file is one it
                // doesn't show: keep those.
                var shown = inFile[w..i];
                if (shown.All(x => x >= 0))
                    result.AddRange(Enumerable.Range(f, fTo - f).Where(x => !shown.Contains(x) && file[x].Trim().Length > 0).Select(x => file[x]));
                result.AddRange(now[n..nTo].Select(Unescape));
                if (i > w || nTo > n) result.AddRange(Enumerable.Repeat("", below));
            }
            if (end) break;
            result.Add(was[i] == now[nTo] ? file[fTo] : Unescape(now[nTo]));
            w = i + 1; f = fTo + 1; n = nTo + 1;
        }
        return string.Join('\n', result);
    }

    static string[] Lines(string text) => text.Replace("\r\n", "\n").Trim('\n').Split('\n');

    /// <summary>The editor writes "[[" as "\[\[", which would break a link or callout you type.</summary>
    static string Unescape(string line) => CalloutRegex().Replace(line.Replace("\\[\\[", "[["), "$1[!");

    /// <summary>The same line, ignoring how the editor styles bullets, escapes and trailing spaces.</summary>
    static string Plain(string line) => BulletRegex().Replace(line.Replace("\\", "").TrimEnd(), "$1- ");

    /// <summary>For each line of a, the index of its partner in b (longest common run of lines), or -1.</summary>
    static int[] Match(string[] a, string[] b)
    {
        var x = a.Select(Plain).ToArray();
        var y = b.Select(Plain).ToArray();
        var partner = Enumerable.Repeat(-1, a.Length).ToArray();
        int head = 0, tail = 0;
        while (head < x.Length && head < y.Length && x[head] == y[head]) { partner[head] = head; head++; }
        while (tail < x.Length - head && tail < y.Length - head && x[^(tail + 1)] == y[^(tail + 1)]) { partner[x.Length - 1 - tail] = y.Length - 1 - tail; tail++; }
        int rows = x.Length - head - tail, cols = y.Length - head - tail;
        // A huge rewrite of a huge note: the whole middle counts as changed.
        if (rows == 0 || cols == 0 || (long)rows * cols > MostCells) return partner;
        var length = new int[rows + 1, cols + 1];
        for (int i = rows - 1; i >= 0; i--)
            for (int j = cols - 1; j >= 0; j--)
                length[i, j] = x[head + i] == y[head + j] ? length[i + 1, j + 1] + 1 : Math.Max(length[i + 1, j], length[i, j + 1]);
        for (int i = 0, j = 0; i < rows && j < cols;)
        {
            if (x[head + i] == y[head + j]) { partner[head + i] = head + j; i++; j++; }
            else if (length[i + 1, j] >= length[i, j + 1]) i++;
            else j++;
        }
        return partner;
    }

    [GeneratedRegex(@"^(\s*(?:>\s*)+)\\\[!")] private static partial Regex CalloutRegex();
    [GeneratedRegex(@"^(\s*)[*+-]\s+")] private static partial Regex BulletRegex();
}
