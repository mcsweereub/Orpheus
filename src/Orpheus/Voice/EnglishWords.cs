using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Orpheus.Voice;

/// <summary>Whether something is an ordinary word, from the spelling dictionary built into Windows. UI thread only.</summary>
public static class EnglishWords
{
    static readonly HashSet<string> Common = new((
        "a about after again ago air all also always am an and another any anything are around as ask at away back bad be because been before being best better big bit book both but buy by " +
        "call came can can't car check come could cover day did didn't different do does doesn't doing done don't door down each early else end even ever every everything far few find first fix for found friend from full " +
        "get give go goes going gone good got great had half hand hard has have he head hear heard help her here him his home house how i i'd i'll i'm i've if in into is isn't it it's its job just keep kind knew know " +
        "last late later least leave left less let let's life like line list little live long look lot made make man many may maybe me mean might mind more morning most move much must my name near need never new next night no not nothing now " +
        "of off old on once one only open or other our out over own part pay people place play please put quite ran read real really right room run said same saw say see seen send set she should show side since sit small so some something soon start still stop such sure " +
        "take talk tell than thank that that's the their them then there these they thing things think this those though thought three through time to today together told tomorrow tonight too took top try turn two under until up us use used " +
        "very wait walk want was watch way we week well went were what what's when where which while white who why will with without won't word work world would write year yes yet you you're your").Split(' '));

    /// <summary>Said in almost any conversation.</summary>
    public static bool IsCommon(string word) => Common.Contains(word.ToLowerInvariant());

    static ISpellChecker? _checker;
    static bool _looked;

    /// <summary>In the dictionary. If Windows has no English one, everything counts as a word, which is the careful answer.</summary>
    public static bool Has(string word)
    {
        if (word.Length == 0 || IsCommon(word)) return true;
        if (!_looked)
        {
            _looked = true;
            try
            {
                var f = (ISpellCheckerFactory)new SpellCheckerFactory();
                foreach (var lang in new[] { "en-GB", "en-US" })
                    if (_checker == null && f.IsSupported(lang) != 0) _checker = f.CreateSpellChecker(lang);
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException) { }
        }
        if (_checker == null) return true;
        var low = word.ToLowerInvariant();
        // Names are only words with their capital, and many PCs have just the American dictionary.
        return Known(low) || Known(char.ToUpperInvariant(low[0]) + low[1..]) || (American(low) is var us && us != low && Known(us));
    }

    static bool Known(string word)
    {
        try { return _checker!.Check(word).Next(out _) != 0; }
        catch (COMException) { return true; }
    }

    static string American(string w)
    {
        w = Regex.Replace(w, "(?<=[a-z]{2})our", "or");
        w = Regex.Replace(w, "([iy])s(e|ed|es|er|ers|ing|ation)$", "$1z$2");
        w = Regex.Replace(w, "(?<=[a-z]{2}[bt])re(s?)$", "er$1");
        return Regex.Replace(w, "ll(ed|ing|er|ers)$", "l$1");
    }

    [ComImport, Guid("7AB36653-1796-484B-BDFA-E74F1DB7C1DC")] class SpellCheckerFactory;

    [ComImport, Guid("8E018A9D-2415-4677-BF08-794EA61F94BB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISpellCheckerFactory
    {
        [return: MarshalAs(UnmanagedType.IUnknown)] object SupportedLanguages();
        int IsSupported([MarshalAs(UnmanagedType.LPWStr)] string language);
        ISpellChecker CreateSpellChecker([MarshalAs(UnmanagedType.LPWStr)] string language);
    }

    [ComImport, Guid("B6FD0B71-E2BC-4653-8D05-F197E412770B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISpellChecker
    {
        [return: MarshalAs(UnmanagedType.LPWStr)] string LanguageTag();
        IEnumSpellingError Check([MarshalAs(UnmanagedType.LPWStr)] string text);
    }

    [ComImport, Guid("803E3BD4-2828-4410-8290-418D1D73C762"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IEnumSpellingError
    {
        [PreserveSig] int Next([MarshalAs(UnmanagedType.IUnknown)] out object? error); // 0 = here's one, 1 = none left
    }
}
