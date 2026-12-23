using System.Text.Json;
using Orpheus.Models;
using Orpheus.Services;
using Orpheus.Voice;

namespace Orpheus.Views.Pages;

// Voice training: the page shows a line, you read it, and what dictation wrote is compared with it. The page only shows and
// asks; the lines, the comparing and what's kept are here.
public sealed partial class DashView
{
    sealed class Training
    {
        public required List<VoiceTraining.Line> Lines;
        public readonly Dictionary<int, string> Heard = new();
        public int At;
        public bool Reading = true, Checking;
        public string Note = "";
        public List<VoiceFix> Found = [];
        public VoiceScore? Score;
    }

    Training? _train;
    bool _openTraining;

    /// <summary>Opens the training window on the dashboard (from Settings).</summary>
    public void OpenTraining()
    {
        if (_ready) Post(new { t = "trainopen", words = VoiceTraining.Words() }); else _openTraining = true;
    }

    async Task TrainMessage(JsonElement m)
    {
        switch (S(m, "op"))
        {
            case "open": OpenTraining(); break;
            case "start" when VoiceEngine.Included && VoiceModels.Ready("hear"):
                VoiceTraining.SetWords(S(m, "words", 3000));
                _train = new Training { Lines = VoiceTraining.Lines() };
                ReadLine();
                _micAllowed = true;
                Post(new { t = "listening" });
                VoiceEngine.Warm("hear");
                break;
            case "again" when _train is { Reading: true }: _train.Heard.Remove(_train.At); _train.Note = ""; ReadLine(); break;
            case "back" when _train is { Reading: true, At: > 0 }: _train.At--; _train.Heard.Remove(_train.At); _train.Note = ""; ReadLine(); break;
            case "skip" when _train is { Reading: true }: Next(); break;
            case "next" when _train is { Reading: true }: await LineRead(asked: true); break;
            case "finish" when _train is { Reading: true }: EndTraining(); break;
            case "save" when _train is { Reading: false } t:
                var use = S(m, "use", 200).Split(',');
                for (int i = 0; i < t.Found.Count; i++) t.Found[i].Use = i < use.Length && use[i] is VoiceTraining.Always or VoiceTraining.Fits ? use[i] : VoiceTraining.Never;
                VoiceTraining.Keep(t.Found, t.Score);
                _train = null;
                PostLocal("voice");
                break;
            case "drop": StopListening(); _train = null; break;
        }
    }

    void StopListening()
    {
        _micAllowed = false;
        _dictation?.Drop();
        _dictation = null;
        Post(new { t = "trainmic" }); // let go of the microphone
    }

    /// <summary>Listens for the line that's showing. What's heard is kept as dictation wrote it, without your fixes.</summary>
    void ReadLine()
    {
        if (_train is not { } t) return;
        _dictation?.Drop();
        Dictation? mine = null;
        int want = t.Lines[t.At].Text.Split(' ').Length;
        mine = new Dictation(pcm => VoiceEngine.Hear(pcm), (text, quiet, done) => Dispatcher.BeginInvoke(() =>
        {
            if (_dictation != mine || done) return;
            Post(new { t = "trainheard", text, error = mine!.Error });
            int said = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
            // A pause for breath isn't the end of the line; a longer one is.
            if (said > 0 && quiet > (said >= want * 0.8 ? 1.1 : 3)) _ = LineRead();
        }), mend: false);
        _dictation = mine;
        PostTraining();
    }

    async Task LineRead(bool asked = false)
    {
        if (_train is not { Checking: false, Reading: true } t || _dictation is not { } d) return;
        t.Checking = true;
        _dictation = null;
        await d.Finish();
        t.Checking = false;
        if (_train != t || !t.Reading || _dictation != null) return; // stopped, or started again meanwhile
        var line = t.Lines[t.At];
        if (d.Error != null) { t.Note = d.Error; ReadLine(); return; }
        if (!VoiceTraining.Sounds(d.Text, line))
        {
            t.Note = d.Text.Length == 0 ? "I didn't hear anything. Try that one again." : $"I heard “{d.Text}”, which is too far off to learn from. Try it once more, or skip it.";
            ReadLine();
            return;
        }
        t.Heard[t.At] = d.Text;
        Next();
    }

    void Next()
    {
        if (_train is not { } t) return;
        t.Note = "";
        if (++t.At < t.Lines.Count) ReadLine(); else EndTraining();
    }

    /// <summary>Works out what was learnt from the lines read so far. Nothing is kept until you say so.</summary>
    void EndTraining()
    {
        if (_train is not { Reading: true } t) return;
        t.Reading = false;
        StopListening();
        var read = t.Heard.OrderBy(h => h.Key).Select(h => (t.Lines[h.Key], h.Value)).ToList();
        if (read.Count > 0)
        {
            t.Score = new VoiceScore { At = DateTime.Now, Lines = read.Count, Heard = VoiceTraining.Score(read, false), Mended = VoiceTraining.Score(read, true) };
            t.Found = VoiceTraining.Learn(read).Where(f => !Voice.Fixes.Any(x => x.Heard == f.Heard && x.Write == f.Write)).ToList();
        }
        PostTraining();
    }

    void PostTraining()
    {
        if (_train is not { } t) return;
        Post(t.Reading
            ? new { t = "train", at = t.At, of = t.Lines.Count, line = t.Lines[t.At].Text, note = t.Note }
            : (object)new { t = "train", done = true, lines = t.Heard.Count, heard = t.Score?.Heard ?? 0, mended = t.Score?.Mended ?? 0, had = Voice.Fixes.Count(f => f.Use == VoiceTraining.Always), found = t.Found.Select(f => new { f.Heard, f.Write, f.Use }) });
    }
}
