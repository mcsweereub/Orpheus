using System.Buffers.Binary;
using System.IO;

namespace Orpheus.Voice;

/// <summary>
/// One spell of dictation. Sound comes in as you speak; the phrase you're saying is transcribed again and again so words show
/// live, then kept at the first pause. Sound is only ever held in memory, and is gone once its phrase is written.
/// Used from the UI thread. Your voice fixes are made as it goes, unless <paramref name="mend"/> is off (training needs to see the mistakes).
/// </summary>
public sealed class Dictation(Func<byte[], Task<string>> hear, Action<string, double, bool> onText, bool mend = true)
{
    const int Rate = 16000 * 2;              // bytes a second
    const double Pause = 0.7, Longest = 25;  // seconds: a gap that ends a phrase, and the most kept in one

    readonly MemoryStream _phrase = new();
    string _kept = "", _live = "";
    double _floor = 0.004, _quiet, _spoke, _sinceLook;
    bool _busy, _ended;

    /// <summary>Everything heard so far (reported with how long it's been quiet, and whether it's finished).</summary>
    public string Text => (_kept + " " + _live).Trim();

    /// <summary>What stopped it hearing you, if anything did.</summary>
    public string? Error { get; private set; }

    static double Loudness(ReadOnlySpan<byte> pcm)
    {
        double sum = 0;
        int n = pcm.Length / 2;
        for (int i = 0; i < n; i++) { double v = BinaryPrimitives.ReadInt16LittleEndian(pcm[(i * 2)..]) / 32768.0; sum += v * v; }
        return n == 0 ? 0 : Math.Sqrt(sum / n);
    }

    public void Add(byte[] pcm)
    {
        if (_ended || pcm.Length < 2) return;
        double secs = pcm.Length / (double)Rate, loud = Loudness(pcm);
        bool speech = loud > Math.Max(0.006, _floor * 3);
        // The room's own noise: falls to a quieter level at once, and creeps up slowly.
        _floor = loud < _floor ? loud * 0.5 + _floor * 0.5 : Math.Min(0.03, _floor + (loud - _floor) * (speech ? 0.002 : 0.05));
        if (speech) { _spoke += secs; _quiet = 0; } else _quiet += secs;
        _sinceLook += secs;
        _phrase.Write(pcm);
        if (_spoke == 0)
        {
            // Nothing said yet in this phrase: keep only the last third of a second, so its first sound isn't clipped.
            int keep = Rate / 3 & ~1;
            if (_phrase.Length > keep) { var tail = _phrase.ToArray()[^keep..]; _phrase.SetLength(0); _phrase.Write(tail); }
            onText(Text, _quiet, false);
            return;
        }
        if (_busy) return;
        bool ends = _quiet >= Pause || _phrase.Length > Longest * Rate;
        if (ends || _sinceLook >= 0.5) _ = Look(ends);
        else onText(Text, _quiet, false);
    }

    async Task Look(bool ends)
    {
        _busy = true;
        _sinceLook = 0;
        var pcm = _phrase.ToArray();
        // A click or a cough isn't a phrase.
        bool real = _spoke >= 0.15;
        if (ends) { _phrase.SetLength(0); _spoke = 0; }
        int turn = _turn;
        try
        {
            var text = real ? SpeechText.FromDictation(await hear(pcm)) : "";
            if (mend) text = VoiceTraining.Mend(text);
            if (turn != _turn) return; // you edited the words meanwhile
            if (ends) { _kept = (_kept + " " + text).Trim(); _live = ""; } else _live = text;
        }
        catch (IOException ex) { Error = ex.Message; }
        finally { _busy = false; }
        onText(Text, _quiet, false);
    }

    int _turn;

    /// <summary>The words so far were edited by hand: start again after them.</summary>
    public void Restart() { _turn++; _kept = _live = ""; _phrase.SetLength(0); _spoke = 0; _sinceLook = 0; }

    /// <summary>Stop listening and write what's left.</summary>
    public async Task Finish()
    {
        if (_ended) return;
        _ended = true;
        while (_busy) await Task.Delay(20);
        if (_spoke > 0) await Look(true);
        onText(Text, _quiet, true);
    }

    /// <summary>Stop listening and forget it.</summary>
    public void Drop() { _ended = true; Restart(); }
}
