using System.IO;
using System.Net.Http;
using System.Text.Json;
using Orpheus.Claude;
using Orpheus.Models;
using Orpheus.Services;
using Orpheus.Voice;

namespace Orpheus.Views.Pages;

// Talking to the Swarm and having it answer. The page has the microphone and the speakers (so it can move with the sound and
// cancel its own echo); the models and Claude run from here.
public sealed partial class DashView
{
    readonly QuickAsk _ask = new();
    readonly HashSet<string> _failed = new();
    Dictation? _dictation;
    CancellationTokenSource? _download;
    string? _downloading, _voiceError;
    double _progress;
    bool _micAllowed;
    DateTime _askedAt;
    string SessionKey => _ask.Session is { } s ? Orpheus.Sessions.SessionIndex.ClaudeKey(s) : "";

    static VoiceSettings Voice => ConfigService.Current.Voice;

    /// <summary>What the page needs to know about the voice: what's ready, and your choices.</summary>
    object VoiceState() => new
    {
        included = VoiceEngine.Included,
        say = VoiceEngine.Included && VoiceModels.Ready("say"), hear = VoiceEngine.Included && VoiceModels.Ready("hear"),
        sayMb = VoiceModels.DownloadMb("say"), hearMb = VoiceModels.DownloadMb("hear"),
        downloading = _downloading, progress = Math.Round(_progress, 3), error = _voiceError,
        voice = VoiceModels.Chosen.Name, voices = VoiceModels.Voices.Select(v => new { v.Name, v.About }),
        fixes = Voice.Fixes.Count, speed = Voice.Speed, autoSend = Voice.AutoSend, here = Voice.AnswerHere, speak = Voice.SpeakAnswers,
    };

    /// <summary>Handles a voice message. False if it isn't one.</summary>
    async Task<bool> VoiceMessage(JsonElement m)
    {
        switch (S(m, "t"))
        {
            case "listen": Listen(); return true;
            case "train": await TrainMessage(m); return true;
            case "mic":
#if DEBUG
                if (TestSound) return true;
#endif
                try { if (S(m, "pcm", 400_000) is { Length: > 0 } pcm) _dictation?.Add(Convert.FromBase64String(pcm)); }
                catch (FormatException) { }
                return true;
            case "miccut": _dictation?.Restart(); return true; // you edited the words: carry on after them
            case "micend":
                _micAllowed = false;
                if (_train is { Reading: true }) { EndTraining(); return true; } // you went elsewhere: show what it has so far
                var d = _dictation;
                _dictation = null;
                if (d != null) { if (S(m, "how") == "drop") d.Drop(); else await d.Finish(); }
                return true;
            case "say":
                var say = S(m, "text", 2000);
                int id = m.TryGetProperty("n", out var nv) && nv.TryGetInt32(out var n) ? n : 0;
                await EnsureVoiceFile();
                VoiceEngine.Say(say, c => Dispatcher.BeginInvoke(() => Post(new { t = "pcm", n = id, rate = c.Rate, pcm = c.Pcm, done = c.Done, error = c.Error })));
                return true;
            case "hush": VoiceEngine.Hush(); return true;
            case "warm": if (VoiceEngine.Included && VoiceModels.Ready("say")) VoiceEngine.Warm("say"); return true;
            case "voice": await SetVoice(S(m, "key"), S(m, "value")); return true;
            case "download": await Download(S(m, "what")); return true;
            case "nodownload": _download?.Cancel(); return true;
            case "ask":
                var text = S(m, "text", 4000).Trim();
                if (text.Length == 0) return true;
                if (!Voice.AnswerHere) { Main?.AskClaude(text); return true; }
                await Ask(text, S(m, "context", 1500), m.TryGetProperty("spoken", out var sv) && sv.ValueKind == JsonValueKind.True);
                return true;
            case "askstop": _ask.Stop(); return true;
            case "askforget": _ask.Forget(); _askedAt = default; return true;
            case "askopen":
                _ask.Stop();
                // Claude Code picks up the same conversation there, with its usual permission questions.
                if (_ask.Session is { } s) Main?.OpenSession(Orpheus.Sessions.SessionIndex.ClaudeKey(s));
                else Main?.AskClaude(S(m, "text", 4000).Trim());
                return true;
        }
        return false;
    }

    void Listen()
    {
        _dictation?.Drop();
        _micAllowed = true;
        Dictation? mine = null;
        mine = new Dictation(pcm => VoiceEngine.Hear(pcm), (text, quiet, done) => Dispatcher.BeginInvoke(() =>
        {
            if (done || _dictation == mine) Post(new { t = "heard", text, quiet, done, error = mine!.Error });
        }));
        _dictation = mine;
        Post(new { t = "listening" });
        VoiceEngine.Warm("hear"); // about a second, while you start talking
        if (Voice is { AnswerHere: true, SpeakAnswers: true } && VoiceModels.Ready("say")) VoiceEngine.Warm("say");
    }

    async Task Ask(string text, string context, bool spoken)
    {
        _askedAt = DateTime.Now;
        PostLocal("changes");
        var error = await _ask.Ask(text, context, spoken ? VoiceTraining.Hint(text) : "", answer => Post(new { t = "answer", text = answer }));
        Post(new { t = "answer", done = true, error });
    }

    async Task SetVoice(string key, string value)
    {
        switch (key)
        {
            case "voice" when VoiceModels.Voices.Any(v => v.Name == value): Voice.Voice = value; _voiceError = null; break;
            case "speed" when double.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var s): Voice.Speed = Math.Clamp(s, 0.8, 1.4); break;
            case "autoSend": Voice.AutoSend = value == "1"; break;
            case "here": Voice.AnswerHere = value == "1"; break;
            case "speak": Voice.SpeakAnswers = value == "1"; break;
            default: return;
        }
        ConfigService.SaveSoon();
        if (key == "voice" && VoiceModels.Ready("say")) await EnsureVoiceFile();
        PostLocal("voice");
        if (key is "voice" or "speed") Post(new { t = "sample" }); // let you hear it
    }

    /// <summary>A newly chosen voice is a quarter of a megabyte, fetched when it's first used. If it can't be, the last one that's here is.</summary>
    async Task EnsureVoiceFile()
    {
        var v = VoiceModels.Chosen;
        if (File.Exists(VoiceModels.VoiceFile(v)) || !_failed.Add(v.Name)) return;
        try { await VoiceModels.Download("say", _ => { }, CancellationToken.None); _failed.Remove(v.Name); }
        catch (Exception ex) when (DownloadFailed(ex))
        {
            _voiceError = $"Couldn't download {v.Name}'s voice. {Why(ex)}";
            if (VoiceModels.Voices.FirstOrDefault(x => File.Exists(VoiceModels.VoiceFile(x))) is { } have) Voice.Voice = have.Name;
            _failed.Remove(v.Name);
            PostLocal("voice");
        }
    }

    static bool DownloadFailed(Exception ex) => ex is HttpRequestException or IOException or OperationCanceledException or UnauthorizedAccessException;
    static string Why(Exception ex) => ex switch
    {
        HttpRequestException or OperationCanceledException => "Check your connection and try again.",
        InvalidDataException => ex.Message,
        _ => "It couldn't be saved: " + ex.Message,
    };

    async Task Download(string what)
    {
        if (_downloading != null || what is not ("say" or "hear") || !VoiceEngine.Included) return;
        _downloading = what;
        _voiceError = null;
        _progress = 0;
        _download = new CancellationTokenSource();
        PostLocal("voice");
        var last = DateTime.MinValue;
        try
        {
            await VoiceModels.Download(what, p =>
            {
                if (DateTime.Now - last < TimeSpan.FromMilliseconds(300)) return;
                last = DateTime.Now;
                Dispatcher.BeginInvoke(() => { _progress = p; PostLocal("voice"); });
            }, _download.Token);
        }
        catch (Exception ex) when (DownloadFailed(ex)) { if (_download?.IsCancellationRequested == false) _voiceError = "The download stopped. " + Why(ex); }
        finally { _downloading = null; _download?.Dispose(); _download = null; }
        VoiceEngine.Prepare();
        PostLocal("voice");
    }

    /// <summary>The page is hidden or closing: let go of the microphone and stop talking.</summary>
    void Quieten()
    {
        EndTraining();
        _micAllowed = false;
        _dictation?.Drop();
        _dictation = null;
        VoiceEngine.Hush();
    }
}
