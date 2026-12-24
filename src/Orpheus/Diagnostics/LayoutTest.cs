#if DEBUG
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using Orpheus.LocalAi;
using Orpheus.Services;

namespace Orpheus.Diagnostics;

/// <summary>ORPHEUS_TEST_DASH=layouts: saved layouts on the page and in Settings, and local chats counted in the tokens panel (with a pretend Ollama).</summary>
static class LayoutTest
{
    public static async Task Run(MainWindow w, string dir)
    {
        var log = new List<string>();
        void Check(bool ok, string what) => log.Add($"{(ok ? "pass" : "FAIL")}  {what}");
        try
        {
            w.Navigate("Dashboard");
            await Task.Delay(9000);
            var v = DevTools.FindAll<Views.Pages.DashView>(w).First();
            var set = ConfigService.Current.Dash;
            await v.TestScript("window.__errs=[];addEventListener('error',e=>__errs.push(e.message));addEventListener('unhandledrejection',e=>__errs.push(''+e.reason))");
            const string look = "JSON.stringify([sorted(now1),visible().sort(),heroKey()])";
            async Task Save(string name, bool twice = false)
            {
                await v.TestScript("openMenu(300,90,layoutRows())");
                await Task.Delay(200);
                await v.TestScript("[...document.querySelectorAll('#menu .mi')].find(b=>b.textContent.startsWith('Save this')).click()");
                await v.TestScript($"document.querySelector('dialog input').value={JsonSerializer.Serialize(name)}");
                await v.TestClick("dialog .go");
                if (twice) { await Task.Delay(200); Check(await v.TestScript("$('lynote')?.textContent.includes('Save again')") == "true", "a name that's taken asks first"); await v.TestClick("dialog .go"); }
                await Task.Delay(500);
            }
            async Task Use(string name)
            {
                await v.TestScript("openMenu(300,90,layoutRows())");
                await Task.Delay(200);
                await v.TestScript($"[...document.querySelectorAll('#menu .mi')].find(b=>b.textContent==={JsonSerializer.Serialize(name)}).click()");
                await Task.Delay(900);
            }
            await Save("Usual");
            var usual = await v.TestScript(look);
            Check(set.Layouts.Count == 1 && set.Layouts[0].Name == "Usual" && set.Layouts[0].Spots.Count > 0, "saved under a name");

            // Something quite different: a second market with options, panels gone, the Swarm in one panel, a drag.
            await v.TestScript("window.__new=addPanel('market')");
            await Task.Delay(500);
            await v.TestScript("opt(__new,'symbol','GC=F')");
            await Task.Delay(400);
            await v.TestScript("removePanel('weather');setHero('classic:left')");
            await Task.Delay(700);
            Check(await v.TestScript("!visible().includes('weather')&&heroKey()") == "\"classic:left\"", "the dashboard is rearranged");
            await v.TestScript("nudge('pc',0,-1);arranging(false)");
            await Task.Delay(700);
            await Save("Work <b>");
            var work = await v.TestScript(look);
            var extra = JsonSerializer.Deserialize<string>(await v.TestScript("__new"))!;
            Check(work != usual && set.Layouts.Count == 2 && set.Layouts[1].Panels.Any(p => p.Id == extra && p.Settings["symbol"] == "GC=F"), "a second, with its added panel");
            await v.TestScript("openMenu(300,90,layoutRows())");
            await Task.Delay(300);
            Check(await v.TestScript("[...document.querySelectorAll('#menu .on')].map(b=>b.textContent).join()") == "\"Work <b>\"" || (await v.TestScript("[...document.querySelectorAll('#menu .on')].map(b=>b.textContent).join()")).Contains("Work"), "the one in use is ticked: " + await v.TestScript("$('menu').innerText"));
            await v.TestPicture(Path.Combine(dir, "Layouts-menu.png"));
            await v.TestScript("closeMenu()");

            await Use("Usual");
            Check(await v.TestScript(look) == usual, "switching back puts everything where it was, and hides what was added");
            Check(set.Panels.Any(p => p.Id == extra), "the added panel isn't lost");
            await v.TestClick("#toast button");
            await Task.Delay(900);
            Check(await v.TestScript(look) == work, "Undo returns to the other");
            await Use("Usual");
            await v.TestScript($"send({{t:'unpanel',id:{JsonSerializer.Serialize(extra)}}})");
            await Task.Delay(500);
            Check(DashPanels.TypeOf(extra) == null, "(the added panel is deleted)");
            await Use("Work <b>");
            Check(await v.TestScript(look) == work && DashPanels.Get(extra, "symbol") == "GC=F", "a deleted panel comes back with its layout, options and all");
            await v.TestPicture(Path.Combine(dir, "Layouts-work.png"));
            await v.TestScript("nudge('pc',0,1)");
            await Task.Delay(500);
            Check(await v.TestScript("loc.layouts.some(l=>l.on)") == "false", "moving a panel means it's no longer that layout");
            await Save("work <B>", twice: true);
            Check(set.Layouts.Count == 2 && await v.TestScript("loc.layouts.filter(l=>l.on).length") == "1", "and then replaces it");
            // Rename and delete.
            await v.TestScript("layoutsDialog();{const i=document.querySelector('.ly input');i.value='work <b>';i.dispatchEvent(new Event('change',{bubbles:true}))}");
            await Task.Delay(300);
            Check(set.Layouts[0].Name == "Usual" && await v.TestScript("document.querySelector('.ly input').value") == "\"Usual\"", "two can't share a name");
            await v.TestScript("{const i=document.querySelector('.ly input');i.value='Home';i.dispatchEvent(new Event('change',{bubbles:true}))}");
            await Task.Delay(300);
            Check(set.Layouts[0].Name == "Home", "renamed");
            await v.TestPicture(Path.Combine(dir, "Layouts-manage.png"));
            await v.TestScript("document.querySelector('dialog').close()");
            var saved = JsonSerializer.Serialize(set.Layouts);
            var read = ConfigService.Parse(JsonSerializer.Serialize(ConfigService.Current))!;
            DashPanels.Clean(read.Dash);
            Check(JsonSerializer.Serialize(read.Dash.Layouts) == saved, "they survive a restart");
            w.Navigate("Settings:Dashboard");
            await Task.Delay(800);
            foreach (var p in DevTools.FindAll<System.Windows.Controls.StackPanel>(w).Where(p => p.Name == "LayoutPanel")) p.BringIntoView();
            await Task.Delay(500);
            DevTools.CaptureScreen(w, Path.Combine(dir, "Layouts-settings.png"));
            w.Navigate("Dashboard");
            await Task.Delay(700);
            await v.TestScript("layoutsDialog();document.querySelectorAll('[data-del]')[1].click()");
            Check(set.Layouts.Count == 2, "deleting asks first");
            await v.TestScript("document.querySelectorAll('[data-del]')[1].click()");
            await Task.Delay(300);
            Check(set.Layouts.Count == 1 && set.Layouts[0].Name == "Home", "then deletes");
            await v.TestScript("document.querySelector('dialog').close()");
            await Use("Home");
            Check(await v.TestScript(look) == usual, "the renamed one still works");

            // ---- an ultrawide has its own panels and its own saved layouts (the page is told it's on one)
            Check(await v.TestScript("document.querySelectorAll('#tools button').length") == "0", "the page has no button of its own at the top");
            async Task<bool> Asked(string what, string script) { v.Do(what); await Task.Delay(700); return await v.TestScript(script) == "true"; }
            Check(await Asked("add", "!!document.querySelector('dialog[open]')"), "the profile menu's Add a widget opens the gallery");
            await v.TestScript("document.querySelector('dialog').close()");
            Check(await Asked("layouts", "document.querySelector('#menu .mh')?.textContent.startsWith('Saved for')&&$('menu').getBoundingClientRect().right<=innerWidth"), "Layouts opens the saved layouts");
            await v.TestPicture(Path.Combine(dir, "Options.png"));
            await v.TestScript("closeMenu()");
            Check(await Asked("arrange", "st.arrange&&$('tools').textContent==='Done'"), "Arrange panels starts arranging, with Done to finish");
            await v.TestClick("#tools button");
            await Task.Delay(300);
            Check(await v.TestScript("!st.arrange") == "true", "and Done finishes it");
            await v.TestScript("closeMenu();window.__iw=Object.getOwnPropertyDescriptor(window,'innerWidth');Object.defineProperty(window,'innerWidth',{value:2600,configurable:true});layout()");
            await Task.Delay(700);
            Check(await v.TestScript("st.tier+JSON.stringify(loc.setup.hiddens.x)===`x${JSON.stringify(loc.setup.hiddens.m)}`") == "true" && set.WideHidden != null, "a first ultrawide starts with the laptop's panels");
            Check(await v.TestScript("layoutRows()[1].t") == "\"None yet\"", "the laptop's layouts aren't offered on it");
            await v.TestScript("window.__w=addPanel('market');removePanel('fx')");
            await Task.Delay(700);
            var wide = JsonSerializer.Deserialize<string>(await v.TestScript("__w"))!;
            Check(set.WideHidden!.Contains("fx") && !set.Hidden.Contains("fx") && set.Hidden.Contains(wide) && !set.WideHidden.Contains(wide), "changes there stay there");
            await Save("Home");
            Check(set.Layouts.Count == 2 && set.Layouts[1].Screen == "x" && set.Layouts[1].Spots.Keys.SequenceEqual(["x"]) && set.Layouts[0].Screen != "x", "saved for the ultrawide only, though the laptop has one of the same name");
            var there = await v.TestScript(look);
            await v.TestScript("Object.defineProperty(window,'innerWidth',__iw);layout()");
            await Task.Delay(700);
            Check(await v.TestScript(look) == usual, "back on the laptop nothing has changed");
            Check(await v.TestScript("layoutRows().filter(r=>r&&r.on!==undefined).map(r=>r.t+r.on).join()") == "\"Hometrue\"", "and only its own layout is offered");
            DashPanels.UseLayout(set.Layouts[1].Id); // as Settings does for the other size
            await Task.Delay(500);
            Check(await v.TestScript(look) == usual, "using the ultrawide's from here leaves the laptop alone");
            await v.TestScript("Object.defineProperty(window,'innerWidth',{value:2600,configurable:true});layout()");
            await Task.Delay(700);
            Check(await v.TestScript(look) == there, "the ultrawide is as it was left");
            await v.TestScript("Object.defineProperty(window,'innerWidth',__iw);layout()");
            await Task.Delay(500);
            await v.TestScript($"gallery()");
            Check(await v.TestScript($"!!document.querySelector('[data-back={wide}]')") == "true", "a panel added there can be added here");
            await v.TestScript("document.querySelector('dialog').close()");

            // ---- local chats in the tokens panel, with a pretend Ollama
            var today = DateTime.Now.ToString("yyyy-MM-dd");
            long Used() => LocalUse.Days()?.GetValueOrDefault(today) ?? 0;
            Check(Used() == 700, $"chats from before are counted once ({Used()})");
            using var srv = new HttpListener();
            int port = 20000 + Environment.ProcessId % 20000;
            srv.Prefixes.Add($"http://127.0.0.1:{port}/");
            srv.Start();
            Ollama.Offline = false; // only the pretend one, below
            var was = ConfigService.Current.LocalAi.Address;
            ConfigService.Current.LocalAi.Address = $"http://127.0.0.1:{port}";
            _ = Task.Run(async () =>
            {
                for (int n = 0; srv.IsListening; n++)
                {
                    HttpListenerContext c;
                    try { c = await srv.GetContextAsync(); } catch (Exception) { return; }
                    async Task Line(string s) { await c.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(s + "\n")); await c.Response.OutputStream.FlushAsync(); }
                    try
                    {
                        c.Response.SendChunked = true;
                        for (int i = 0; i < 5; i++) await Line("""{"message":{"content":"word "},"done":false}""");
                        if (n == 1) { await Task.Delay(8000); continue; } // the one that's stopped
                        await Line("""{"message":{"content":""},"done":true,"done_reason":"stop","eval_count":1500,"eval_duration":1000,"prompt_eval_count":800,"total_duration":2000}""");
                        c.Response.Close();
                    }
                    catch (Exception) { }
                }
            });
            await Task.Run(() => Ollama.Chat("test", [new("user", "hello")], _ => { }, _ => { }, CancellationToken.None));
            Check(Used() == 3000, $"a reply adds what was read and written ({Used()})");
            using (var stop = new CancellationTokenSource(1500))
                try { await Task.Run(() => Ollama.Chat("test", [new("user", "hello")], _ => { }, _ => { }, stop.Token)); } catch (OperationCanceledException) { }
            Check(Used() == 3005, $"a stopped one adds what had been written ({Used()})");
            srv.Stop();
            Ollama.Offline = true;
            ConfigService.Current.LocalAi.Address = was;
            await Task.Delay(600);
            var drawn = await v.TestScript("(()=>{const p=P.local.draw(),s=p.c.l.s;return s.map(x=>x.n+' '+x.v[13]).join()+' / '+cards.local.querySelector('.line1').innerText+' / '+cards.local.querySelectorAll('.key').length})()");
            Check(drawn.Contains("Your chats 3.005,Night Shift ") && drawn.Contains("/ 2"), "the panel shows it at once, apart from Night Shift: " + drawn);
            await v.TestScript("$('toast')?.remove();cards.local.scrollIntoView({block:'center'})");
            await Task.Delay(500);
            await v.TestPicture(Path.Combine(dir, "Local-tokens.png"));
            log.Add("page errors: " + await v.TestScript("__errs.join(' | ')"));
        }
        catch (Exception ex) { log.Add("FAILED: " + ex); }
        finally { File.WriteAllLines(Path.Combine(dir, "layouts.txt"), log); }
    }
}
#endif
