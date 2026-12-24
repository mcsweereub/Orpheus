#if DEBUG
using System.IO;
using Orpheus.Models;
using Orpheus.Services;
using Orpheus.Voice;

namespace Orpheus.Diagnostics;

/// <summary>ORPHEUS_TEST_DASH=train: the learning rules on made-up mishearings, then two whole sessions read by the built-in voice.</summary>
static class TrainTest
{
    internal static async Task<byte[]> Speak(string text)
    {
        var pcm = new List<byte>();
        int rate = 0;
        var said = new TaskCompletionSource<string?>();
        VoiceEngine.Say(text, c => { if (c.Pcm != null) { rate = c.Rate; pcm.AddRange(Convert.FromBase64String(c.Pcm)); } if (c.Done) said.TrySetResult(c.Error); });
        if (await said.Task.WaitAsync(TimeSpan.FromSeconds(30)) is { } e) throw new IOException(e);
        var b = pcm.ToArray();
        var o = new byte[(int)(b.Length / 2 * 16000L / rate) * 2];
        for (int i = 0; i < o.Length / 2; i++) BitConverter.TryWriteBytes(o.AsSpan(i * 2), BitConverter.ToInt16(b, (int)Math.Min(b.Length / 2 - 1, i * (long)rate / 16000) * 2));
        return o;
    }

    public static async Task Run(MainWindow w, Views.Pages.DashView v, string dir)
    {
        var log = new List<string>();
        void Check(bool ok, string what) => log.Add($"{(ok ? "pass" : "FAIL")}  {what}");
        var voice = ConfigService.Current.Voice;
        try
        {
            // ---- the rules
            Check(new[] { "harbour", "organised", "centre", "travelled", "London", "quinn" }.All(EnglishWords.Has) && !EnglishWords.Has("finnigon"), "Windows' dictionary answers");
            static (VoiceTraining.Line, string) R(string line, string heard, params string[] names) => (new(line, names), heard);
            string Show(List<VoiceFix> f) => string.Join(" | ", f.Select(x => $"{x.Heard}>{x.Write}:{x.Use}"));
            string L(params (VoiceTraining.Line, string)[] r) => Show(VoiceTraining.Learn(r));
            void Is(string got, string want, string what) => Check(got == want, $"{what}: {got}{(got == want ? "" : "   wanted " + want)}");
            Is(L(R("Open Finigan and then show me what changed in Covr.", "Open fin again and then show me what changed in cover.", "Finigan", "Covr")), "fin again>Finigan:always | cover>Covr:fits", "a split name is fixed, an ordinary word is left to Claude");
            Is(L(R("Is Tuya still running?", "Is to you still running?", "Tuya")), "to you>Tuya:fits", "everyday speech is never always swapped");
            Is(L(R("I left the red pen on the bench.", "I left the red pin on the binch.")), "binch>bench:always | pin>pen:fits", "vowels: nonsense fixed, a real word only when it fits");
            Is(L(R("Open Quizzler now.", "Open quizzler now.", "Quizzler")), "quizzler>Quizzler:always", "a name's capital");
            Is(L(R("Open Finigan now.", "Open Finigan, now!", "Finigan")), "", "heard right teaches nothing");
            Is(L(R("Take six eggs home.", "Take 6 eggs home.")), "", "a digit isn't a mistake");
            Is(L(R("She said the chair is comfortable.", "She said the elephant is comfortable.")), "", "a misread word isn't learnt");
            Is(L(R("Ask about Night Owl today.", "Ask about nigh towel today.", "Night Owl")), "nigh towel>Night Owl:always", "a two-word name");
            Is(L(R("Open Covr now.", "Open kovar now.", "Covr"), R("Open Kova now.", "Open kovar now.", "Kova")), "kovar>Covr:fits", "one sound for two names isn't always swapped");
            Check(!VoiceTraining.Sounds("What time is the football on", new("Remind me to ring the dentist before lunch.", [])) && VoiceTraining.Sounds("Remind me to ring the dentist before launch", new("Remind me to ring the dentist before lunch.", [])), "something else said isn't taken for the line");
            VoiceTraining.Keep([new() { Heard = "fin again", Write = "Finigan" }, new() { Heard = "binch", Write = "bench" }, new() { Heard = "cover", Write = "Covr", Use = "fits" }], null);
            Is(VoiceTraining.Mend("Fin again's page. Binch it, fin, again! A finch, coffin again, cover."), "Finigan's page. Bench it, Finigan! A finch, coffin again, cover.", "fixes are made on whole words only");
            Check(VoiceTraining.Hint("open cover please").Contains("'cover' may be 'Covr'") && VoiceTraining.Hint("discover it") == "", "Claude is told only when the word is there");
            voice.Fixes.Clear();
            VoiceTraining.Changed();

            // ---- two sessions in the page
            VoiceTraining.SetWords("Finigan, Quizzler, Covr, Tuya");
            await v.TestScript("window.__errs=[];addEventListener('error',e=>__errs.push(e.message));addEventListener('unhandledrejection',e=>__errs.push(''+e.reason))");
            v.TestSound = true;
            for (int round = 1; round <= 2; round++)
            {
                w.Navigate("Settings");
                await Task.Delay(700);
                w.TrainVoice();
                await Task.Delay(1200);
                Check(await v.TestScript("!!document.querySelector('dialog.tra[open]')&&$('trwords').value") == "\"Finigan, Quizzler, Covr, Tuya\"", $"session {round}: Settings opens it, with your words");
                if (round == 1) await v.TestPicture(Path.Combine(dir, "Train-start.png"));
                await v.TestClick("[data-tr=start]");
                await Task.Delay(1500);
                var lines = VoiceTraining.Lines();
                Check(await v.TestScript("mic.on&&!!mic.stream") == "true", $"the microphone is on, {lines.Count} lines");
                for (int i = 0; i < lines.Count; i++)
                {
                    if (await v.TestScript("$('trl').textContent") != System.Text.Json.JsonSerializer.Serialize(lines[i].Text, new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })) { Check(false, $"line {i + 1} showing: " + await v.TestScript("$('trl')?.textContent+' / '+$('trw')?.textContent")); break; }
                    var sound = await Speak(lines[i].Text);
                    if (i == 1 && round == 1)
                    {
                        // Something else first: it should ask again, not learn from it.
                        foreach (var p in (await Speak("What time does the football start tonight")).Chunk(3200).Concat(Enumerable.Repeat(new byte[3200], 34))) { v.TestHear(p); await Task.Delay(40); }
                        await Task.Delay(1500);
                        Check(await v.TestScript("$('trw').textContent.includes('too far off')") == "true", "the wrong words: " + await v.TestScript("$('trw').textContent"));
                        await v.TestPicture(Path.Combine(dir, "Train-line.png"));
                    }
                    foreach (var p in sound.Chunk(3200)) { v.TestHear(p); await Task.Delay(12); }
                    // Quiet until it moves on.
                    for (int q = 0; q < 120 && await v.TestScript($"!$('trl')||$('trn').textContent.startsWith('Line {i + 2} ')") != "true"; q++) { v.TestHear(new byte[3200]); await Task.Delay(40); }
                }
                await Task.Delay(500);
                Check(await v.TestScript("!!tr.res&&!mic.on&&!mic.stream") == "true", "results, and the microphone is off: " + await v.TestScript("tr.d.querySelector('.trr')?.innerText+' '+tr.res?.found.map(f=>f.heard+'>'+f.write+':'+f.use).join(' | ')"));
                await v.TestPicture(Path.Combine(dir, $"Train-done{round}.png"));
                int before = voice.Fixes.Count;
                await v.TestClick("[data-tr=save]");
                await Task.Delay(500);
                var s = voice.Trained.LastOrDefault();
                Check(voice.Trained.Count == round && s != null, $"saved: heard {s?.Heard:P1}, with fixes {s?.Mended:P1}, {before} then {voice.Fixes.Count} fixes");
                if (round == 2) Check(s!.Mended >= s.Heard, "what the first session learnt didn't make new lines worse");
            }

            // ---- stopping part way
            w.TrainVoice();
            await Task.Delay(800);
            await v.TestClick("[data-tr=start]");
            await Task.Delay(1200);
            w.Navigate("Settings:Voice");
            await Task.Delay(900);
            Check(await v.TestScript("!mic.on&&!mic.stream&&!!tr.res") == "true", "leaving the page turns the microphone off");
            foreach (var p in DevTools.FindAll<System.Windows.Controls.StackPanel>(w).Where(p => p.Name == "VoicePanel")) p.BringIntoView();
            await Task.Delay(500);
            DevTools.Render(w, Path.Combine(dir, "Train-settings.png"));
            w.Navigate("Dashboard");
            await Task.Delay(500);
            await v.TestScript("tr.d.close()");
            await Task.Delay(300);
            Check(voice.Trained.Count == 2, "closing without saving keeps nothing");
            log.Add("page errors: " + await v.TestScript("__errs.join(' | ')"));
        }
        catch (Exception ex) { log.Add("FAILED: " + ex); }
        finally { File.WriteAllLines(Path.Combine(dir, "train.txt"), log); }
    }
}
#endif
