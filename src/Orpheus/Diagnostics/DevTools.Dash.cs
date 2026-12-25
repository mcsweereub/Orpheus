#if DEBUG
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using Orpheus.Models;
using Orpheus.Services;

namespace Orpheus.Diagnostics;

/// <summary>Checks of the dashboard, its widgets, looks and voice.</summary>
public static partial class DevTools
{
    /// <summary>
    /// The Local AI page: as it is with Ollama out of reach (capture never contacts it), then with sample models
    /// and a sample chat at the normal and the short window size, with an uncensored model active, the model
    /// menu's rows, and its Settings section. Night Shift is pretended to be installed (never run) so its buttons show.
    /// </summary>
    /// <summary>ORPHEUS_TEST_DASH=1: clicks through the Dashboard and Today in the real window and checks what was saved.</summary>
    static async Task DashTest(MainWindow w, string dir, bool looks)
    {
        var log = new List<string>();
        void Check(bool ok, string what) => log.Add($"{(ok ? "pass" : "FAIL")}  {what}");
        try
        {
            w.Navigate("Dashboard");
            await Task.Delay(9000);
            var v = FindAll<Views.Pages.DashView>(w).First();
            var set = ConfigService.Current.Dash;
            Check(v.TestReady, "the page loaded and said hello");
            await v.TestScript("window.__errs=[];addEventListener('error',e=>__errs.push(e.message));{const c=console.error;console.error=(...a)=>{__errs.push(a.join(' '));c(...a)}};draw()");
            log.Add("panels: " + await v.TestScript("[...document.querySelectorAll('#dashboard .card')].filter(c=>!c.hidden).map(c=>c.dataset.id+(c.querySelector('[data-c] svg')?'*':'')).join(' ')") + "  (* has a graph)");
            log.Add("fonts: " + await v.TestScript("[...document.fonts].filter(f=>f.status==='loaded').map(f=>f.family+' '+f.weight).join(', ')"));
            if (looks) { await LooksTest(w, dir, v, log, Check); return; }
            CaptureScreen(w, Path.Combine(dir, "Dashboard.png"));

            const string click = "((q,t)=>{const b=[...document.querySelectorAll(q)].find(b=>!t||b.textContent.trim()===t);b&&b.click();return !!b})";
            Check(await v.TestScript(click + "('.w-market button','1Y')") == "true" || await v.TestScript(click + "('.card button','1Y')") == "true", "found a period button");
            await Task.Delay(2500);
            Check(DashPanels.MarketPeriod("market") == "1Y" || DashPanels.FxPeriod("fx") == "1Y", "the period picked is saved");
            await v.TestScript("$('newtodo').value='Test <b>item</b>';$('newtodo').dispatchEvent(new KeyboardEvent('keydown',{key:'Enter',bubbles:true}))");
            await Task.Delay(700);
            Check((await v.TestScript("document.querySelector('.w-todo').textContent")).Contains("Test"), "a to-do can be added");
            Check(await v.TestScript("document.querySelectorAll('.w-todo .td b').length") == "0", "to-do text is not treated as HTML");
            await v.TestScript("document.querySelector('.w-todo .td input').click()");
            await Task.Delay(700);
            Check(await v.TestScript("document.querySelector('.w-todo .td input').checked") == "true", "a to-do can be ticked");
            // Several Claude accounts: each one's name (as text) and week.
            await v.TestScript("(()=>{const n=Date.now()/1000,u=(w,f)=>({at:n-600,five_hour:f,five_hour_resets_at:n+9000,seven_day:w,seven_day_resets_at:n+260000});src.nightstate={data:{usage:u(.79,.31),accounts:[{key:'b',name:'Second <b>',enabled:true,usage:u(.42,.66)},{key:'',name:'Mine',main:true,enabled:true,usage:u(.79,.31)}]}};draw()})()");
            Check(await v.TestScript("planUse().map((x)=>x.n+' '+x.v+' '+x.five).join()==='Second <b> 42 66,Mine 79 31'") == "true", "each Claude account's usage is shown");
            Check(await v.TestScript("(()=>{const d=document.createElement('div');d.innerHTML=useHtml();return d.querySelectorAll('.fu').length===2&&d.querySelector('.fu span').textContent==='Second <b>'})()") == "true", "account names are not treated as HTML");
            await Task.Delay(400);
            await v.TestPicture(Path.Combine(dir, "Accounts.png"));
            // Figures round the Swarm, and This PC at each size, with an hour of made-up readings.
            await v.TestScript("(()=>{const n=Date.now()/1000;src.nightstate={data:{usage:{at:n-600,five_hour:.08,five_hour_resets_at:n+9000,seven_day:.56,seven_day_resets_at:n+260000}}};src.pc={data:Array.from({length:60},(_,i)=>[n-3570+i*60,Math.max(2,Math.round(28+18*Math.sin(i/5)+14*Math.sin(i*1.7))),Math.round(52+6*Math.sin(i/14)),63])};draw()})()");
            foreach (var (name, size, tall, by) in new[] { ("small", "s", "0", "cpu"), ("normal", "", "", "cpu"), ("tall", "m", "1", "mem"), ("wide", "f", "0", "cpu") })
            {
                await v.TestScript($"opt('pc','size','{size}');opt('pc','tall','{tall}');opt('pc','by','{by}')");
                await Task.Delay(800);
                await v.TestScript("$('toast')?.remove();cards.pc.scrollIntoView({block:'center'})");
                await Task.Delay(400);
                await v.TestPicture(Path.Combine(dir, $"Pc-{name}.png"));
                Check(await v.TestScript("(()=>{const r=[...cards.pc.querySelectorAll('.pr')].filter(x=>x.offsetHeight),b=cards.pc.querySelector('.body');return r.length>1&&b.scrollHeight<=b.clientHeight+1})()") == "true", $"This PC, {name}: programs listed and nothing cut off: " + await v.TestScript("(()=>{const b=cards.pc.querySelector('.body'),c=b.querySelector('.c');return `${b.clientWidth}x${b.clientHeight}, chart ${c?.clientHeight}, needs ${b.scrollHeight}`})()"));
            }
            await v.TestScript("opt('pc','size','');opt('pc','tall','');opt('pc','by','');scrollTo(0,0)");
            await Task.Delay(500);
            Check(await v.TestScript("document.querySelector('.focus .use').innerText.replace(/\\s+/g,' ')") is var used && used.Contains("56%") && used.Contains("8%"), "the Needs you card shows how much of the plan is used: " + used);
            Check(await v.TestScript("!document.querySelector('.hero .fu, .hero .bl')&&(()=>{const b=cards.focus.querySelector('.body'),c=cards.focus.getBoundingClientRect(),u=cards.focus.querySelector('.use').getBoundingClientRect();return b.scrollHeight<=b.clientHeight+1&&u.bottom<=c.bottom&&u.top>c.top})()") == "true", "and not on the Swarm, with nothing cut off");
            await v.TestPicture(Path.Combine(dir, "Figures.png"));
            await v.TestScript("setHero('classic:left')");
            await Task.Delay(900);
            await v.TestPicture(Path.Combine(dir, "Figures-classic.png"));
            await v.TestScript("resetPanels()");
            await Task.Delay(700);
            await v.TestScript("arranging(true)");
            await Task.Delay(400);
            CaptureScreen(w, Path.Combine(dir, "Dashboard-arrange.png"));
            await v.TestScript("document.querySelector('[data-hide=net]').click()");
            await Task.Delay(700);
            await ArrangeTest(dir, v, Check);
            Check(set.Hidden.Contains("net") && set.Order.Count > 0, $"arranging is saved (hidden {string.Join(",", set.Hidden)})");
            await v.TestScript(click + "('#tray button','Put everything back')");
            await v.TestScript(click + "('#tools button','Done')");
            await Task.Delay(700);
            Check(set.Hidden.Count == 0, "everything can be put back");
            await HeroTest(w, dir, v, Check);

            // Notifications: a dot by Today until you've looked, then the list on Today itself.
            Services.NotificationCenter.Post("Backup <b>failed</b>", "The folder couldn't be reached.", popup: false);
            await Task.Delay(300);
            Check(w.TodayDotForTest, "a new notification puts a dot by Today");
            w.Navigate("Today");
            await Task.Delay(3000);
            Check(!w.TodayDotForTest && await v.TestScript("document.querySelector('.w-feed .nf.new1 b')?.textContent") == "\"Backup \\u003Cb>failed\\u003C/b>\"", "Today lists it as plain text, and the dot goes");
            Check(await v.TestScript("document.querySelectorAll('.wire path').length === document.querySelectorAll('.w-core .sat').length") == "true", "every module by the Swarm has its track");
            CaptureScreen(w, Path.Combine(dir, "Today.png"));
            Check(await v.TestScript("!$('today').hidden && $('dashboard').hidden") == "true", "Today shows in the same page");
            w.Navigate("Dashboard");
            await Task.Delay(1200);
            Check(Services.NotificationCenter.Unread == 0 && !w.TodayDotForTest, "leaving Today marks them read");
            await v.TestScript("send({t:'clearnotes'})");
            await Task.Delay(400);
            Check(Services.NotificationCenter.Items.Count == 0 && await v.TestScript("loc.notes.length") == "0", "and they can be cleared");

            // Right-click menus, the gallery and every kind of panel.
            await v.TestClick(".w-market .head h2, .w-market .head select", "right");
            await Task.Delay(400);
            Check(await v.TestScript("!!$('menu')&&$('menu').textContent.includes('Find another')") == "true", "right-clicking Markets opens its options");
            await v.TestPicture(Path.Combine(dir, "Menu-market.png"));
            await v.TestScript("[...$('menu').querySelectorAll('.mi')].find(b=>b.textContent==='Gold').click()");
            await Task.Delay(2500);
            Check(DashPanels.Symbol("market") == "GC=F" && await v.TestScript("!!cards.market.querySelector('[data-c] svg')") == "true", "the market can be changed, and its graph is fetched");
            var all = await v.TestScript("Object.keys(P).filter(t=>MANY.has(t)||P[t].off).map(t=>{const p=P[t];if(p.mod&&!mod(p.mod))return t+':needs module';const id=addPanel(t);return t+':'+(id||'already there')}).join(' ')");
            log.Add("added: " + all);
            await Task.Delay(1500);
            // A real town (London), so the outdoor panels fetch and draw.
            (set.Weather["lat"], set.Weather["lon"], set.Weather["place"]) = ("51.51", "-0.13", "London, GB");
            v.Reload();
            await v.TestScript("opt('fx','conv','1');opt('countdown','title','Trip');opt('countdown','date','2027-02-01');opt('clock','secs','1');opt('market','size','l');opt('market','label','My gold');");
            await Task.Delay(5000);
            log.Add("panels now: " + await v.TestScript("visible().map(i=>i+(cards[i].querySelector('.none')?'('+cards[i].querySelector('.none').textContent.slice(0,40)+')':'')).join(', ')"));
            int extra = set.Panels.Count(p => !DashPanels.Types.Contains(p.Id));
            Check(extra >= 4, $"second copies are saved ({extra})");
            Check(set.Order.Count > 25 && set.Panels.All(p => set.Order.Contains(p.Id)), "and have their place in the order");
            Check(await v.TestScript("cards.market.querySelector('h2')?.textContent") == "\"My gold\"", "a panel can be renamed");
            Check(await v.TestScript("/\\d:\\d\\d:\\d\\d/.test(cards.clock.textContent)") == "true", "the clock shows seconds when asked");
            await v.TestScript("{const t=cards.notes.querySelector('textarea');t.focus();t.value='Kept <b>';t.dispatchEvent(new Event('input',{bubbles:true}))}");
            await Task.Delay(1000);
            Check(DashPanels.Store("notes").Settings.GetValueOrDefault("text") == "Kept <b>", "a note is saved");
            var second = set.Panels.First(p => p.Type == "market" && p.Id != "market").Id;
            await v.TestScript($"opt('{second}','symbol','BTC-USD');opt('{second}','symbol','not a symbol!');opt('{second}','nonsense','1');opt('nothere','size','l')");
            await Task.Delay(600);
            var kept = set.Panels.First(p => p.Id == second).Settings;
            Check(kept.GetValueOrDefault("symbol") == "BTC-USD" && !kept.ContainsKey("nonsense") && set.Panels.All(p => p.Id != "nothere"), "only allowed options are kept");
            await v.TestScript($"removePanel('{second}')");
            await Task.Delay(500);
            bool gone = set.Panels.All(p => p.Id != second);
            await v.TestScript("document.querySelector('#toast button').click()");
            await Task.Delay(700);
            Check(gone && set.Panels.FirstOrDefault(p => p.Id == second)?.Settings.GetValueOrDefault("symbol") == "BTC-USD", "removing a panel can be undone, options and all");
            Check((await v.TestScript("JSON.stringify(loc)")).Contains("lights") && !(await v.TestScript("JSON.stringify(loc.lights||{})")).Contains("key", StringComparison.OrdinalIgnoreCase), "no light keys reach the page");
            var found = await DashData.FindSymbols("vanguard s&p 500");
            Check(found is { Count: > 0 }, $"markets can be found by name ({found?.Count})");
            Check(await v.TestScript("['weather','sun','air'].every(i=>cards[i].querySelector('[data-c] svg'))") == "true", "weather, daylight and air draw for a real town: " + await v.TestScript("['sun','air'].map(i=>cards[i].querySelector('.body').innerText.replace(/\\s+/g,' ')).join(' / ')"));
            for (int i = 0; i < 5; i++)
            {
                await v.TestScript($"scrollTo(0,{i * 850})");
                await Task.Delay(350);
                await v.TestPicture(Path.Combine(dir, $"All-{i}.png"));
            }
            log.Add("cut-off labels: " + await v.TestScript(CutOff));
            await v.TestScript("scrollTo(0,0);gallery()");
            await Task.Delay(500);
            await v.TestPicture(Path.Combine(dir, "Gallery.png"));
            await v.TestScript("document.querySelector('dialog').close()");
            await v.TestClick("#tools");
            await PullRequestPageTest(w, dir, v, Check); // last: it rearranges the dashboard
            w.Navigate("Settings");
            await Task.Delay(1200);
            Render(w, Path.Combine(dir, "Settings.png"));
            log.Add("page errors: " + await v.TestScript("__errs.join(' | ')"));
        }
        catch (Exception ex) { log.Add("FAILED: " + ex); }
        finally { File.WriteAllLines(Path.Combine(dir, "dash.txt"), log); }
    }

    /// <summary>Moving and resizing, the Swarm included, with real mouse and keys; then undoing it all.</summary>
    static async Task ArrangeTest(string dir, Views.Pages.DashView v, Action<bool, string> Check)
    {
        var set = ConfigService.Current.Dash;
        async Task<string> Now(string id) => await v.TestScript($"JSON.stringify(now1['{id}'])");
        string tier = (await v.TestScript("st.tier")).Trim('"');
        async Task<bool> Tidy() => await v.TestScript("(()=>{const v=Object.entries(now1);return v.length===visible().length&&v.every(([a,r])=>r[0]>=0&&r[1]>=0&&r[0]+r[2]<=COLS[st.tier]&&v.every(([b,q])=>a===b||!hit(r,q)))})()") == "true";
        string first = await v.TestScript("JSON.stringify(sorted(now1))"), hero = await Now("hero"), focus = await Now("focus");
        Check(await Tidy(), $"the first arrangement has every panel and no overlaps ({tier}): {first}");
        await v.TestDrag(".w-hero .arr", .5, .3, -500, 0, Path.Combine(dir, "Arrange-drag.png"));
        string moved = await Now("hero");
        Check(moved != hero && moved.StartsWith("\"[0,") && await Tidy(), $"the Swarm can be dragged to the other side: {hero} to {moved}, and the headline went {focus} to {await Now("focus")}");
        await Task.Delay(300);
        Check(set.Spots.TryGetValue(tier, out var kept) && kept.TryGetValue("hero", out var h) && $"\"[{string.Join(",", h)}]\"" == moved, "and Orpheus keeps where it is");
        double was = double.Parse(await v.TestScript("cards.hero.querySelector('canvas').clientWidth"));
        await v.TestDrag(".w-hero .grip", .5, .5, -190, -110, Path.Combine(dir, "Arrange-resize.png"));
        Check(await Now("hero") != moved && double.Parse(await v.TestScript("cards.hero.querySelector('canvas').clientWidth")) < was && await Tidy(), $"and made smaller by its corner, animation and all: {await Now("hero")}");
        string before = await Now("weather");
        await v.TestScript("cards.weather.querySelector('.arr').focus();for(const [key,shiftKey] of [['ArrowLeft',false],['ArrowDown',true]])cards.weather.querySelector('.arr').dispatchEvent(new KeyboardEvent('keydown',{key,shiftKey,bubbles:true}))");
        await Task.Delay(300);
        Check(await Now("weather") != before && await Tidy(), $"arrow keys move and resize too: {before} to {await Now("weather")}");
        await v.TestScript("while(past.length)unmove()");
        await Task.Delay(400);
        Check(await v.TestScript("JSON.stringify(sorted(now1))") == first, "Undo goes all the way back: " + await Now("hero"));
        await v.TestScript("st.arrange||arranging(true)");
        Check(await v.TestScript("(()=>{let bad=0;const r=seeded(9);for(let i=0;i<400;i++){const ids=Object.keys(now1),id=ids[r()*ids.length|0],c=COLS[st.tier],n=r()<.6?shift(now1,id,r()*c|0,r()*30|0,c):stretch(now1,id,1+r()*c|0,1+r()*14|0,c),v=Object.entries(n);if(v.length!==ids.length||v.some(([a,p])=>p[0]<0||p[1]<0||p[0]+p[2]>c||v.some(([b,q])=>a!==b&&hit(p,q))))bad++;now1=n}layout();return bad})()") == "0", "400 random moves and resizes never overlap or lose a panel");
    }

    /// <summary>Every way of showing the Swarm, picked as Settings does, on an untouched dashboard and on a rearranged one.</summary>
    static async Task HeroTest(MainWindow w, string dir, Views.Pages.DashView v, Action<bool, string> Check)
    {
        var set = ConfigService.Current.Dash;
        const string tidy = "(()=>{const v=Object.entries(now1);return v.length===visible().length&&v.every(([a,r])=>r[0]>=0&&r[1]>=0&&r[0]+r[2]<=COLS[st.tier]&&v.every(([b,q])=>a===b||!hit(r,q)))})()";
        string tier = (await v.TestScript("st.tier")).Trim('"'), screen = tier == "x" ? "x" : "m", first = await v.TestScript("JSON.stringify(sorted(now1))");
        foreach (var (style, _, _) in DashPanels.HeroStyles)
            foreach (var (side, _) in DashPanels.HeroSides)
            {
                DashPanels.SetHero(screen, style, side);
                await Task.Delay(500);
                var want = DashPanels.Plan(tier, style, side);
                bool ok = await v.TestScript(tidy) == "true" && await v.TestScript("JSON.stringify(now1.hero)") == $"\"[{string.Join(",", want["hero"])}]\""
                    && await v.TestScript("!cards.focus.hidden") == (style == "classic" ? "false" : "true") && await v.TestScript("!!cards.hero.querySelector('.brief')") == (style == "classic" ? "true" : "false");
                Check(ok, $"Swarm: {style}, {side} ({tier}): {await v.TestScript("JSON.stringify(now1.hero)")}");
                if (side == "left") await v.TestPicture(Path.Combine(dir, $"Hero-{style}.png"));
            }
        await Task.Delay(300);
        Check(set.Hero.GetValueOrDefault(screen) == "classic:right" && set.Placed.GetValueOrDefault(tier) == "classic:right", "the choice is saved");
        DashPanels.SetHero(screen, "beside", "right");
        await Task.Delay(500);
        if (screen == "m") Check(await v.TestScript("JSON.stringify(sorted(now1))") == first, "and back again puts every panel where it started");

        // Rearranged by hand: the other panels keep their places as far as they can.
        await v.TestScript("keep(shift(now1,'night',0,30,COLS[st.tier]))");
        await v.TestScript("setHero('beside:left')");
        await Task.Delay(500);
        Check(await v.TestScript(tidy) == "true" && await v.TestScript("now1.hero[0]===0") == "true", "on a rearranged dashboard the Swarm still moves and nothing overlaps");
        await v.TestScript("$('toast').querySelector('button').click()");
        await Task.Delay(500);
        Check(await v.TestScript("now1.hero[0]>0&&heroKey()==='beside:right'") == "true" && DashPanels.Hero(screen) == ("beside", "right"), "and Undo takes it back");
        await v.TestScript("nudge('hero',-1,0)");
        await Task.Delay(400);
        Check(DashPanels.Hero(screen).Side == "own", "moving the Swarm by hand is remembered as your own place");
        Check(await v.TestScript("(()=>{let bad=0;const r=seeded(4),T=st.tier;for(const t of ['m','x','s'])for(const key of Object.keys(PLANS[t]))for(let i=0;i<12;i++){let L=copy(PLANS[t][t==='x'?'under:centre':'beside:right']);for(let k=0;k<5;k++){const ids=Object.keys(L);L=shift(L,ids[r()*ids.length|0],r()*COLS[t]|0,r()*25|0,COLS[t])}const h=loc.setup.hero;loc.setup.hero={m:key,x:key};const n=around(t,L,Object.keys(L)),v=Object.entries(n);loc.setup.hero=h;if(v.length!==Object.keys(L).length||v.some(([a,p])=>p[0]<0||p[1]<0||p[0]+p[2]>COLS[t]||v.some(([b,q])=>a!==b&&hit(p,q))))bad++}return bad})()") == "0", "no overlaps from any arrangement, on any size of screen");
        w.Navigate("Settings:Dashboard");
        await Task.Delay(700);
        Render(w, Path.Combine(dir, "Settings-hero.png"));
        w.Navigate("Dashboard");
        await Task.Delay(500);
        await v.TestScript("resetPanels();$('toast')?.remove()");
        await Task.Delay(600);
        Check(await v.TestScript("JSON.stringify(sorted(now1))") == first && set.Hero.Count == 0, "Put everything back also puts the Swarm back: " + string.Join(",", set.Hero) + " " + await v.TestScript("JSON.stringify(sorted(now1))"));
    }

    const string CutOff = "[...document.querySelectorAll('.card:not([hidden]) svg')].flatMap(s=>{const r=s.getBoundingClientRect();return [...s.querySelectorAll('text')].filter(t=>{const b=t.getBoundingClientRect();return b.left<r.left-2||b.right>r.right+2}).map(t=>s.closest('.card').dataset.id+':'+t.textContent)}).join(', ')";

    /// <summary>
    /// The voice, end to end: speak a sentence, dictate it back, then ask Claude in the page through a pretend microphone (run
    /// with WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS="--use-fake-device-for-media-stream --use-file-for-fake-audio-capture=... --mute-audio").
    /// </summary>
    static async Task VoiceTest(MainWindow w, string dir)
    {
        var log = new List<string>();
        void Check(bool ok, string what) => log.Add($"{(ok ? "pass" : "FAIL")}  {what}");
        try
        {
            Check(Voice.VoiceEngine.Included && Voice.VoiceModels.Ready("say") && Voice.VoiceModels.Ready("hear"), "the engine and both models are here");
            Check(Voice.SpeechText.ForSpeaking("## Hi\n- **£5.50** and 50p, see [this](https://a.b/c) at 8°C") == "Hi 5 pounds 50 and 50 pence, see this at 8 degrees", "text is made speakable: " + Voice.SpeechText.ForSpeaking("## Hi\n- **£5.50** and 50p, see [this](https://a.b/c) at 8°C"));
            var sw = System.Diagnostics.Stopwatch.StartNew();
            long first = 0;
            int rate = 0;
            var pcm = new List<byte>();
            var said = new TaskCompletionSource<string?>();
            Voice.VoiceEngine.Say("It is raining in London this evening. Remind me to check the merge in program dot c s.", c =>
            {
                if (c.Pcm != null) { if (first == 0) first = sw.ElapsedMilliseconds; rate = c.Rate; pcm.AddRange(Convert.FromBase64String(c.Pcm)); }
                if (c.Done) said.TrySetResult(c.Error);
            });
            var error = await said.Task.WaitAsync(TimeSpan.FromSeconds(30));
            Check(error == null && pcm.Count > 48000, $"spoke: first sound {first} ms after a cold start, {pcm.Count / 2.0 / rate:F1} s of speech in {sw.ElapsedMilliseconds} ms {error}");
            // Back to 16 kHz, in tenths of a second, with quiet between, as the page sends it.
            var bytes = pcm.ToArray();
            int n = (int)(bytes.Length / 2 * 16000L / rate);
            var at16 = new byte[n * 2];
            for (int i = 0; i < n; i++) BitConverter.TryWriteBytes(at16.AsSpan(i * 2), BitConverter.ToInt16(bytes, (int)Math.Min(bytes.Length / 2 - 1, i * (long)rate / 16000) * 2));
            string heard = "";
            int live = 0;
            var d = new Voice.Dictation(p => Voice.VoiceEngine.Hear(p), (t, quiet, done) => { if (t != heard && !done) live++; heard = t; });
            foreach (var piece in at16.Chunk(3200).Concat(Enumerable.Repeat(new byte[3200], 12))) { d.Add(piece); await Task.Delay(100); }
            await d.Finish();
            Check(heard.Contains("raining in London") && heard.Contains("Program.cs"), $"dictated live ({live} updates): {heard}");
            log.Add($"engine memory: {System.Diagnostics.Process.GetProcessesByName("orpheus-voice").Select(p => p.WorkingSet64 / 1048576).DefaultIfEmpty().Max()} MB");

            w.Navigate("Dashboard");
            await Task.Delay(6000);
            var v = FindAll<Views.Pages.DashView>(w).First();
            await v.TestScript("window.__errs=[];window.__lv=0;addEventListener('error',e=>__errs.push(e.message));{const c=console.error;console.error=(...a)=>{__errs.push(a.join(' '));c(...a)}};{const l=swarm.level;swarm.level=x=>{if(st.voice==='talking')__lv=Math.max(__lv,x);l(x)}}");
            Check(await v.TestScript("document.querySelectorAll('.w-hero .word button').length===1&&document.querySelector('.w-hero .st').textContent==='Click to talk'") == "true", "at rest there is only Click to talk");
            await v.TestScript("read()");
            for (int i = 0; i < 40 && await v.TestScript("__lv>.1") != "true"; i++) await Task.Delay(250); // the engine may be starting
            Check(await v.TestScript("st.voice==='talking'&&__lv>.1") == "true", "reading out what's new talks, and the Swarm moves with the sound: " + await v.TestScript("st.voice+' '+__lv.toFixed(2)"));
            await v.TestPicture(Path.Combine(dir, "Voice-talking.png"));
            await v.TestClick(".w-hero canvas");
            await Task.Delay(300);
            Check(await v.TestScript("st.voice") == "\"idle\"", "clicking the Swarm stops it");
            await v.TestScript("voiceDialog()");
            await Task.Delay(500);
            await v.TestPicture(Path.Combine(dir, "Voice-options.png"));
            await v.TestScript("document.querySelector('dialog').close()");

            // Called off by voice, held once you click in the box, and quicker under the pointer.
            await v.TestScript("window.__feed=(text,quiet)=>heard({text,quiet,done:false});window.__sent=[];window.__send=submit");
            async Task Ask() { await v.TestScript("quiet(true)"); await v.TestClick(".w-hero canvas"); await Task.Delay(400); }
            await Ask();
            Check(await v.TestScript("!document.querySelector('.ask button')&&getComputedStyle($('ask')).backgroundColor==='rgba(0, 0, 0, 0)'") == "true", "asking is one see-through box with no buttons");
            await v.TestScript("__feed('What is the weather, never mind.',1.2)");
            Check(await v.TestScript("st.voice==='idle'&&!st.qa") == "true", "saying never mind cancels");
            await Ask();
            await v.TestScript("__feed('Cancel my three o clock reminder',1.2)");
            Check(await v.TestScript("st.voice") == "\"listening\"", "but not a question that only starts with cancel");
            await v.TestClick("#ask");
            await Task.Delay(200);
            await v.TestScript("__feed('Cancel my three o clock reminder',9)");
            await Task.Delay(500);
            Check(await v.TestScript("st.voice==='listening'&&mic.held&&!mic.on&&$('ask').value.startsWith('Cancel my')") == "true", "once you click in the box it stops listening, keeps the words and waits");
            await v.TestPicture(Path.Combine(dir, "Voice-typing.png"));
            await v.TestScript("$('ask').value='';$('ask').dispatchEvent(new Event('input',{bubbles:true}));quiet(true)");
            Check(await v.TestScript("(()=>{const b=['Never mind','Cancel.','Um, forget it','What time is it? Actually never mind.','Stop listening','Cancel that, please'],g=['Cancel my alarm','Stop the music in the kitchen','Remind me to cancel that','What does never mind the gap mean','Forget it was raining'];mic.held=false;mic.text='x';const r=b.filter(x=>!calledOff(x)).concat(g.filter(calledOff));mic.text='';return r.join('|')})()") == "\"\"", "the ways of calling it off, and what only sounds like one");
            await v.TestScript("{const c=document.querySelector('.w-hero canvas'),b=c.getBoundingClientRect();c.dispatchEvent(new PointerEvent('pointermove',{bubbles:true,clientX:b.left+b.width*c.dataset.cx,clientY:b.top+b.height*c.dataset.cy}))}");
            await Task.Delay(2500);
            var fast = await v.TestScript("swarm.pace()+' '+!!document.querySelector('.w-hero.near')+getComputedStyle(document.querySelector('.w-hero .st')).opacity");
            await v.TestScript("ptr.on=null");
            await Task.Delay(2500);
            Check(fast == "\"1.33 1.73 1.40 true1\"" && await v.TestScript("swarm.pace()+' '+!!document.querySelector('.w-hero.near')+getComputedStyle(document.querySelector('.w-hero .st')).opacity") == "\"1.00 1.00 1.00 false0\"", "pointing at the Swarm: faster, with Click to talk, and back again: " + fast);

            // Asked in Orpheus's own voice: with test data the real microphone is never opened.
            var question = await TrainTest.Speak("What is two plus two? Answer in one short sentence.");
            v.TestSound = true;
            await v.TestScript("__lv=0;__fakeMic=false");
            await v.TestClick(".w-hero canvas");
            for (int i = 0; i < 20 && await v.TestScript("mic.on&&!!mic.stream") != "true"; i++) await Task.Delay(200);
            Check(await v.TestScript("__fakeMic") == "true", "the microphone is a stand-in");
            _ = Task.Run(async () =>
            {
                foreach (var p in question.Chunk(3200).Concat(Enumerable.Repeat(new byte[3200], 80))) { await w.Dispatcher.InvokeAsync(() => v.TestHear(p)); await Task.Delay(100); }
            });
            string box = "";
            for (int i = 0; i < 24 && await v.TestScript("st.voice") == "\"listening\""; i++)
            {
                await Task.Delay(500);
                if (await v.TestScript("$('ask')?.value||''") is { Length: > 2 } t) box = t;
                if (i == 6) await v.TestPicture(Path.Combine(dir, "Voice-listening.png"));
            }
            Check(box.Length > 4, "the page heard: " + box + "  (" + await v.TestScript("mic.note") + ")");
            Check(await v.TestScript("st.voice") is "\"thinking\"" or "\"talking\"", "it was sent by itself once the talking stopped");
            await v.TestPicture(Path.Combine(dir, "Voice-thinking.png"));
            sw.Restart();
            long talks = 0;
            for (int i = 0; i < 160 && await v.TestScript("st.voice==='idle'") != "true"; i++) { await Task.Delay(250); if (talks == 0 && await v.TestScript("st.voice==='talking'") == "true") { talks = sw.ElapsedMilliseconds; await v.TestPicture(Path.Combine(dir, "Voice-answer.png")); } }
            Check(await v.TestScript("!!st.qa?.a&&!st.qa.err&&__lv>.1") == "true", $"Claude answered aloud (first sound after {talks / 1000.0:F1} s): " + await v.TestScript("st.qa?.a+' '+(st.qa?.err||'')"));
            await v.TestPicture(Path.Combine(dir, "Voice-heard.png"));
            await Task.Delay(3200);
            Check(await v.TestScript("!st.qa&&!!st.last?.a&&document.querySelector('.w-hero .st')?.textContent==='Click to talk'&&!document.querySelector('.w-hero .ans')") == "true", "a heard answer goes, and it says Click to talk again");
            await v.TestPicture(Path.Combine(dir, "Voice-after.png"));
            await v.TestScript("showLast()");
            await Task.Delay(3200);
            Check(await v.TestScript("!!document.querySelector('.w-hero .ans')?.textContent") == "true", "the last answer can be shown again, and stays");
            await v.TestPicture(Path.Combine(dir, "Voice-last.png"));
            await v.TestScript("quiet(true)");
            Check(await v.TestScript("mic.on===false&&mic.stream===null") == "true", "the microphone is off again");
            Voice.VoiceEngine.Stop();
            await Task.Delay(500);
            Check(!Voice.VoiceEngine.Running, "the engine closes and gives its memory back");
            log.Add("page errors: " + await v.TestScript("__errs.join(' | ')"));
        }
        catch (Exception ex) { log.Add("FAILED: " + ex); }
        finally { File.WriteAllLines(Path.Combine(dir, "voice.txt"), log); }
    }

    /// <summary>ORPHEUS_TEST_DASH=focal: picks focal colours in Settings on a few themes, and looks for them on the dashboard.</summary>
    static async Task FocalTest(MainWindow w, string dir)
    {
        var log = new List<string>();
        void Check(bool ok, string what) => log.Add($"{(ok ? "pass" : "FAIL")}  {what}");
        try
        {
            w.Navigate("Dashboard");
            await Task.Delay(6000);
            var v = FindAll<Views.Pages.DashView>(w).First();
            var t = ConfigService.Current.Theme;
            async Task<string> Page() { await Task.Delay(400); return (await v.TestScript("getComputedStyle(document.documentElement).getPropertyValue('--hub-accent-3').trim().toUpperCase()")).Trim('"'); }
            foreach (var name in new[] { "Graphite", "Ember", "Forest", "Paper" })
            {
                t.CopyColorsFrom(ThemePresets.Find(name)!);
                ThemeService.Apply(t);
                w.Navigate("Settings:Appearance");
                await Task.Delay(500);
                var s = FindAll<Views.Pages.SettingsView>(w).First();
                s.LoadValues();
                Color Acc() => ThemeService.ParseColor(t.Accent, Colors.Gray);
                Color Acc2() => ThemeService.ParseColor(t.Accent2, Colors.Gray);
                bool Ok(string hex) => Helpers.ChartColors.FocalAllowed(ThemeService.ParseColor(hex, Colors.Gray), Acc(), Acc2());
                var auto = ThemeService.ToHex(((SolidColorBrush)ThemeService.Brush("Accent3Brush")).Color);
                Check(t.Accent3 == null && Ok(auto), $"{name}: Auto is {auto}");
                var second = s.TestFocalClick(2);
                Check(second == t.Accent3 && Ok(second) && await Page() == second, $"{name}: a suggestion ({second}) reaches the page");
                var slid = await s.TestFocalSlide(1);
                Check(slid == t.Accent3 && Ok(slid), $"{name}: the slider's end is {slid}");
                var (got, note) = s.TestFocal(t.Accent);
                Check(got == t.Accent3 && Ok(got) && got != t.Accent && note.Contains("too close"), $"{name}: its own accent {t.Accent} isn't allowed: {note}");
                s.TestFocalPanel.BringIntoView(new Rect(0, -120, 10, s.TestFocalPanel.ActualHeight + 160));
                await Task.Delay(400);
                CaptureScreen(w, Path.Combine(dir, $"Focal-{name}.png"));
                Check(s.TestFocal("#808080").Note.Contains("Greys") && t.Accent3 == null, $"{name}: grey goes back to Auto");
                Check(s.TestFocal("banana").Note.Contains("isn't a colour"), $"{name}: nonsense is refused");
                s.TestFocalClick(3);
                w.Navigate("Dashboard");
                await Task.Delay(900);
                CaptureScreen(w, Path.Combine(dir, $"Dash-{name}.png"));
            }
            // A new accent can make the chosen colour break the rule: it's shown moved.
            t.Accent = t.Accent3!;
            ThemeService.Apply(t);
            var shown = ((SolidColorBrush)ThemeService.Brush("Accent3Brush")).Color;
            Check(Helpers.ChartColors.FocalAllowed(shown, ThemeService.ParseColor(t.Accent, Colors.Gray), ThemeService.ParseColor(t.Accent2, Colors.Gray)), $"a new accent moves it to {ThemeService.ToHex(shown)}");
        }
        catch (Exception ex) { log.Add("FAILED: " + ex); }
        finally { File.WriteAllLines(Path.Combine(dir, "focal.txt"), log); }
    }

    static async Task LooksTest(MainWindow w, string dir, Views.Pages.DashView v, List<string> log, Action<bool, string> Check)
    {
        {
            w.Navigate("Dashboard");
            await Task.Delay(1500);
            {
                // How hard it works at full size: frames a second, and this window's share of one processor core.
                w.WindowState = WindowState.Maximized;
                await Task.Delay(5000);
                static double Cpu() => System.Diagnostics.Process.GetProcessesByName("msedgewebview2").Append(System.Diagnostics.Process.GetCurrentProcess()).Sum(p => { try { return p.TotalProcessorTime.TotalSeconds; } catch (Exception) { return 0; } });
                double c0 = Cpu();
                await v.TestScript("{window.__n=0;const f=()=>{__n++;requestAnimationFrame(f)};f()}");
                await Task.Delay(5000);
                log.Add($"full size ({await v.TestScript("innerWidth+'x'+innerHeight+' '+st.tier")}): {double.Parse(await v.TestScript("__n")) / 5:F0} frames a second, {(Cpu() - c0) / 5:P0} of one core (every WebView2 on this PC)");
                CaptureScreen(w, Path.Combine(dir, "Full.png"));
                w.Navigate("Today");
                await Task.Delay(700);
                CaptureScreen(w, Path.Combine(dir, "Full-today.png"));
                w.Navigate("Dashboard");
                w.WindowState = WindowState.Normal;
                await Task.Delay(800);
            }
            var was = ConfigService.Current.Theme.Clone();
            foreach (var preset in ThemePresets.All)
            {
                ConfigService.Current.Theme.CopyColorsFrom(preset);
                ThemeService.Apply(ConfigService.Current.Theme);
                await Task.Delay(900);
                var got = await v.TestScript("getComputedStyle(document.documentElement).getPropertyValue('--hub-accent').trim().toUpperCase()");
                Check(got.Trim('"') == preset.Accent.ToUpperInvariant(), $"{preset.Name} reaches the page ({got})");
                CaptureScreen(w, Path.Combine(dir, $"Theme-{preset.Name}.png"));
                // Glass: the panels with nothing on them, to measure the text colours against the worst of what shows through.
                await v.TestScript("{const s=document.createElement('style');s.id='bare';s.textContent='.card>*,.word>*{visibility:hidden!important}';document.head.append(s)}");
                await Task.Delay(250);
                await v.TestPicture(Path.Combine(dir, $"Bare-{preset.Name}.png"));
                File.WriteAllText(Path.Combine(dir, $"Bare-{preset.Name}.json"), JsonSerializer.Deserialize<string>(await v.TestScript("(()=>{const px=(c,k)=>{const d=document.createElement('i');d.style.color=c;k.append(d);const x=getComputedStyle(d).color;d.remove();const g=document.createElement('canvas').getContext('2d');g.fillStyle=x;g.fillRect(0,0,1,1);return [...g.getImageData(0,0,1,1).data].slice(0,3)};return JSON.stringify([...document.querySelectorAll('#'+st.page+' .card')].filter(c=>!c.hidden&&!c.matches('.core,.hero')).map(c=>{const r=c.getBoundingClientRect();return {id:c.dataset.id,r:[r.left,r.top,r.right,r.bottom],w:innerWidth,c:Object.fromEntries(['text','text-2','sub','faint','a3','up','down','a1'].map(n=>[n,px(`var(--${n})`,c)]))}}))})()")) ?? "");
                await v.TestScript("document.getElementById('bare').remove()");
            }
            ConfigService.Current.Theme = was;
            ThemeService.Apply(was);
            foreach (var pair in Helpers.HubFonts.Pairings)
            {
                (was.HeadingFont, was.FontFamily, was.NumberFont) = (pair.Heading, pair.Text, pair.Numbers);
                ThemeService.Apply(was);
                w.Navigate("Dashboard");
                await Task.Delay(1300);
                CaptureScreen(w, Path.Combine(dir, $"Fonts-{pair.Name}.png"));
                log.Add($"{pair.Name}: cut-off labels " + await v.TestScript(CutOff));
            }
        }
        log.Add("page errors: " + await v.TestScript("__errs.join(' | ')"));
    }
}
#endif
