#if DEBUG
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Orpheus.Agent;
using Orpheus.Models;
using Orpheus.Modules;
using Orpheus.Services;
using Orpheus.Services.Notes;
using Orpheus.Widgets;

namespace Orpheus.Diagnostics;

/// <summary>Claude's tools and undoing, over the real pipe with a made-up module, notes folder and bulb ("tools"), then with the real Claude ("agent").</summary>
static class AgentTest
{
    /// <summary>Presses a button in the next dialog whose title starts this way; the dialog's own text comes back.</summary>
    static Task<string> Press(string title, bool ok, string? picture = null)
    {
        var done = new TaskCompletionSource<string>();
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        int tries = 0;
        t.Tick += async (_, _) =>
        {
            var w = Application.Current.Windows.OfType<Window>().FirstOrDefault(x => x.IsLoaded && x.Title.StartsWith(title, StringComparison.Ordinal));
            if (w == null) { if (++tries > 600) { t.Stop(); done.TrySetResult("(no dialog)"); } return; }
            t.Stop();
            await Task.Delay(500);
            if (picture != null) DevTools.CaptureScreen(w, picture);
            var text = string.Join(" ", DevTools.FindAll<TextBlock>(w).Select(x => x.Text).Concat(DevTools.FindAll<TextBox>(w).Select(x => x.Text)));
            var b = DevTools.FindAll<Button>(w).First(x => ok ? x.IsDefault : x.IsCancel);
            _ = w.Dispatcher.BeginInvoke(() => { if (ok) b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); else w.Close(); });
            done.TrySetResult(text);
        };
        t.Start();
        return done.Task;
    }

    sealed class Client : IDisposable
    {
        readonly NamedPipeClientStream _pipe = new(".", Claude.HubMcpServer.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        StreamReader? _in;
        StreamWriter? _out;
        int _id;
        public async Task Open(string session, bool quick)
        {
            await _pipe.ConnectAsync(5000);
            _in = new(_pipe, new UTF8Encoding(false));
            _out = new(_pipe, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
            await _out.WriteLineAsync(JsonSerializer.Serialize(new { orpheus_session = session, quick }));
        }
        public async Task<JsonNode> Ask(string method, object? p = null)
        {
            await _out!.WriteLineAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = ++_id, method, @params = p ?? new { } }));
            return JsonNode.Parse((await _in!.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(60)))!)!;
        }
        public async Task<(string Text, bool Bad)> Call(string tool, object args)
        {
            var r = await Ask("tools/call", new { name = tool, arguments = args });
            return r["result"] is { } x ? ((string)x["content"]![0]!["text"]!, (bool)x["isError"]!) : (r.ToJsonString(), true);
        }
        public void Dispose() => _pipe.Dispose();
    }

    const string Server = """
        import http.server, json, os, sqlite3
        os.makedirs('.tester_data', exist_ok=True)
        db = sqlite3.connect('.tester_data/t.db', check_same_thread=False, isolation_level=None)
        db.execute('pragma journal_mode=wal'); db.execute('create table if not exists t(v)')
        class H(http.server.BaseHTTPRequestHandler):
            def log_message(self, *a): pass
            def reply(self, o, code=200):
                b = json.dumps(o).encode(); self.send_response(code); self.send_header('Content-Type', 'application/json'); self.send_header('Content-Length', str(len(b))); self.end_headers(); self.wfile.write(b)
            def do_GET(self):
                if self.path == '/health': return self.reply({'status': 'ok', 'app': 'tester'})
                if self.headers.get('X-Hub-Token') != os.environ['HUB_TOKEN']: return self.reply({}, 403)
                self.reply({'items': [r[0] for r in db.execute('select v from t')], 'file': open('.tester_data/f.txt').read() if os.path.exists('.tester_data/f.txt') else None})
            def do_POST(self):
                v = json.loads(self.rfile.read(int(self.headers['Content-Length'])))['v']; db.execute('insert into t values(?)', (v,)); open('.tester_data/f.txt', 'w').write(v); self.reply({'ok': True})
        http.server.ThreadingHTTPServer(('127.0.0.1', int(os.environ['HUB_PORT'])), H).serve_forever()
        """;

    static ModuleHost MakeModule(string dir)
    {
        var folder = Path.Combine(dir, "module");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "server.py"), Server);
        File.WriteAllText(Path.Combine(folder, "README.md"), "Tester keeps a list of short texts. GET /api/items lists them. POST /api/items with {\"v\": \"text\"} adds one.");
        File.WriteAllText(Path.Combine(folder, "manifest.json"), """
            {"manifestVersion":1,"id":"tester","name":"Tester","description":"A list of short texts","backend":{"kind":"python-uv","project":".","command":["uv","run","--no-project","python","server.py"],"env":{"HUB_TOKEN":"{token}","HUB_PORT":"{port}"},"health":"/health"},"ui":{"iframe":{"path":"/"}}}
            """);
        var m = ModuleManifest.Load(folder);
        var entry = new ModuleEntry { Id = m.Id, Name = m.Name, Folder = folder, ApprovedHash = m.Hash };
        ConfigService.Current.Modules.Add(entry);
        return ModuleManager.Get(entry);
    }

    public static async Task Tools(MainWindow w, string dir)
    {
        // Without a scratch folder its tool calls could reach the Orpheus you have open.
        if (!ConfigService.IsScratch) { File.WriteAllText(Path.Combine(dir, "tools.txt"), "FAIL  run with --data <scratch folder>"); return; }
        var log = new List<string>();
        void Check(bool ok, string what) { log.Add((ok ? "pass  " : "FAIL  ") + what); File.WriteAllLines(Path.Combine(dir, "tools.txt"), log); }
        using var stop = new CancellationTokenSource();
        try
        {
            ConfigService.Current.Notes.Folder = Path.Combine(dir, "notes");
            ConfigService.Current.Notes.ObsidianVault = "";
            NotesStore.Restart();
            Claude.HubMcpServer.Start();
            w.Navigate("Dashboard");
            var v = DevTools.FindAll<Views.Pages.DashView>(w).Single();
            for (int i = 0; i < 60 && !v.TestReady; i++) await Task.Delay(250);
            await Task.Delay(1000);
            using var c = new Client();
            await c.Open("claude:aaaa", quick: false);
            using var q = new Client();
            await q.Open("claude:bbbb", quick: true);
            string Names(JsonNode n) => string.Join(",", n["result"]!["tools"]!.AsArray().Select(t => (string)t!["name"]!));
            string all = Names(await c.Ask("tools/list")), few = Names(await q.Ask("tools/list"));
            Check(all.Contains("add_module") && !few.Contains("add_module") && few.Contains("undo_change") && all.Split(',').Distinct().Count() == all.Split(',').Length, "the tools are listed, without add_module for a dashboard question: " + few);
            Check((await q.Call("add_module", new { folder = dir })).Bad, "and add_module is refused there");
            async Task<(string Text, bool Bad)> Undo(string id = "last", bool back = false) => await c.Call("undo_change", new { change = id, put_back = back ? "yes" : "" });

            // Notes
            await c.Call("notes_create", new { title = "Plan", markdown = "one\ntwo\nthree", folder = "Trips" });
            string Note(string p) => NotesStore.Exists(p) ? NotesStore.Read(p).Note.Body.Trim() : "(gone)";
            var original = NotesStore.ReadText("Trips/Plan.md");
            await c.Call("notes_edit", new { note = "Plan", find = "two", replace = "TWO" });
            Check(Note("Trips/Plan.md") == "one\nTWO\nthree" && NotesStore.Read("Trips/Plan.md").Note.Sources.SequenceEqual(["claude"]), "edits a note");
            Check((await c.Call("notes_edit", new { note = "Plan", find = "e", replace = "x" })).Bad && (await c.Call("notes_edit", new { note = "Plan", find = "zzz", replace = "x" })).Bad, "refuses an edit that could be meant for two places, or none");
            await Undo();
            Check(NotesStore.ReadText("Trips/Plan.md") == original, "undo gives back exactly the same file");
            await Undo(back: true);
            Check(Note("Trips/Plan.md") == "one\nTWO\nthree", "and it can be put back");
            var edit = AgentJournal.All[^1].Id;
            NotesStore.Save("Trips/Plan.md", "", "Plan", null, null, "zero\none\nTWO\nthree\nmy own line");
            await Undo(edit);
            Check(Note("Trips/Plan.md") == "zero\none\ntwo\nthree\nmy own line", "undo after you've added to the note takes out only Claude's part: " + Note("Trips/Plan.md").Replace('\n', '|'));
            await c.Call("notes_edit", new { note = "Plan", markdown = "all new", title = "Better plan", folder = "Ideas" });
            Check(Note("Ideas/Better plan.md") == "all new" && Note("Trips/Plan.md") == "(gone)", "renames and moves");
            NotesStore.Save("Ideas/Better plan.md", "", "Better plan", null, null, "all different, by me");
            var said = (await Undo()).Text;
            Check(Note("Ideas/Better plan.md") == "all different, by me" && NotesStore.List().Any(n => n.Title.Contains("before Claude's change") && Note(n.Path).Contains("my own line")), "undo never overwrites what you've written since: " + said);
            await c.Call("notes_delete", new { note = "Better plan" });
            Check(Note("Ideas/Better plan.md") == "(gone)", "deletes");
            await Undo();
            Check(Note("Ideas/Better plan.md") == "all different, by me", "and undoes that");
            await c.Call("notes_append", new { note = "Career", markdown = "first entry" });
            await c.Call("notes_append", new { note = "Career", markdown = "second entry" });
            await Undo(AgentJournal.All[^2].Id);
            Check(!Note("Topics/Career.md").Contains("first entry") && Note("Topics/Career.md").Contains("second entry"), "an earlier entry is undone without the later one: " + Note("Topics/Career.md").Replace('\n', '|'));

            // To-dos
            DashPanels.SaveTodos([new() { Text = "Milk" }, new() { Text = "Post", Done = true }, new() { Text = "Bins" }]);
            string List() => string.Join(",", DashPanels.Todos().Select(t => (t.Done ? "x" : "") + t.Text));
            await c.Call("todo", new { action = "done", item = "bins" });
            await c.Call("todo", new { action = "remove", item = "Milk" });
            await c.Call("todo", new { action = "edit", item = "post", text = "Post letter" });
            Check(List() == "xPost letter,xBins", "ticks, removes and edits to-dos: " + List());
            var mine = DashPanels.Todos(); mine.Add(new() { Text = "Mine" }); DashPanels.SaveTodos(mine);
            await Undo(); await Undo(); await Undo();
            Check(List() == "Milk,xPost,Bins,Mine", "all undone, with what you added kept: " + List());
            for (int i = 0; i < 30 && await v.TestScript("loc.todo.length") != "4"; i++) await Task.Delay(100);
            Check(await v.TestScript("loc.todo.length") == "4", "the page shows it");

            // Panels
            var page = await v.TestScript("visible().join()");
            Check(page.Trim('"').Split(',').SequenceEqual(DashPanels.FullOrder().Where(i => DashPanels.Shown(i) && i is not ("money" or "fares" or "habits"))) , $"the page and the tools agree on the order: {page} / {string.Join(",", DashPanels.FullOrder())}");
            string was = await v.TestScript("JSON.stringify(visible())");
            await Task.Delay(4500); // the page settles its first arrangement and hands it over
            string where = await v.TestScript("JSON.stringify(sorted(now1))");
            Check((await c.Call("dashboard_list", new { })).Text is var dl && dl.Contains("1. hero") && dl.Contains("nz Auckland") && dl.Contains("google"), "lists the dashboard:\n" + dl);
            await c.Call("dashboard_change", new { action = "show", panel = "clock", place = "2" });
            await Task.Delay(300);
            Check((await v.TestScript("visible().slice(0,2).join()")).Contains("hero,clock"), "puts the clock second");
            var add = (await c.Call("dashboard_change", new { action = "add", panel = "market" })).Text;
            var id2 = DashPanels.Ids.Last();
            await c.Call("dashboard_change", new { action = "set", panel = id2, option = "symbol", value = "AAPL" });
            await c.Call("dashboard_change", new { action = "set", panel = id2, option = "label", value = "Apple, Inc" });
            await Task.Delay(300);
            Check(await v.TestScript($"nameOf('{id2}')+pan('{id2}').s.symbol") == "\"Apple, IncAAPL\"", "adds a second market and sets it up: " + add);
            await c.Call("dashboard_change", new { action = "set", panel = "weather", option = "size", value = "l" });
            await Task.Delay(400);
            Check(await v.TestScript("now1.weather[2]===SIZES.l[st.tier]") == "true", "makes a panel wider");
            await Undo();
            Check((await c.Call("dashboard_change", new { action = "set", panel = id2, option = "symbol", value = "<script>" })).Bad && (await c.Call("dashboard_change", new { action = "add", panel = "hero" })).Bad && (await c.Call("dashboard_change", new { action = "set", panel = "nope", option = "a", value = "b" })).Bad, "refuses what isn't allowed");
            await c.Call("dashboard_change", new { action = "remove", panel = id2 });
            Check(DashPanels.TypeOf(id2) == null, "removes it");
            await Undo();
            Check(DashPanels.Get(id2, "label") == "Apple, Inc" && DashPanels.Shown(id2), "undo brings it back with its settings");
            await c.Call("dashboard_change", new { action = "set", panel = "notes", option = "text", value = "from Claude" });
            DashPanels.SetNote("notes", "typed by me");
            await Undo();
            Check(DashPanels.Text("notes") is null or "" && NotesStore.List().Any(n => Note(n.Path) == "typed by me"), "undoing a quick note keeps what you'd typed since, as a note");
            for (int i = 0; i < 4; i++) await Undo();
            await Task.Delay(300);
            Check(await v.TestScript("JSON.stringify(visible())") == was, "and undone one by one, the dashboard is as it was: " + await v.TestScript("JSON.stringify(visible())") + " / " + was);
            Check(await v.TestScript("JSON.stringify(sorted(now1))") == where, "with every panel exactly where it was");
            Check((await c.Call("dashboard_read", new { panel = "todo" })).Text.Contains("Milk") && (await c.Call("dashboard_read", new { panel = "clock" })).Text.Contains(DateTime.Now.Year.ToString()) && !(await c.Call("dashboard_read", new { panel = "ports" })).Bad, "reads panels, on screen or not");

            // A light
            var state = TuyaTest.Bulb();
            var ep = TuyaTest.StartFake(3.3, state, stop.Token);
            Smart.TuyaLocal.TestEndpoint = ep;
            DashPanels.Store("lights").Settings["lights"] = TuyaTest.SavedLight("Lamp", 3.3);
            var lamp = (await c.Call("lights", new { action = "list" })).Text;
            Check(lamp.Contains("Lamp: on, 6") && !lamp.Contains("127.0.0.1"), "sees the light: " + lamp);
            await c.Call("lights", new { action = "colour", light = "lamp", value = "Blue" });
            Check(state["21"].GetString() == "colour", "makes it blue: " + state["24"]);
            await c.Call("lights", new { action = "off" });
            Check(!state["20"].GetBoolean(), "turns it off");
            await Undo();
            Check(state["20"].GetBoolean() && state["21"].GetString() == "colour", "undo turns it back on, still blue");
            await Undo();
            Check(state["21"].GetString() == "white" && state["22"].GetInt32() == 600, "and back to white at the same brightness");
            Check((await c.Call("lights", new { action = "colour", value = "Sausage" })).Bad && (await c.Call("lights", new { action = "on", light = "Shed" })).Bad, "refuses a colour or a light there isn't");

            // A module
            var h = MakeModule(dir);
            async Task<string> Items() => (await c.Call("module_request", new { module_id = "tester", method = "GET", path = "/api/items" })).Text;
            Check((await Items()).Contains("\"items\": []"), "a module starts and answers: " + (await Items()).Replace("\n", " "));
            foreach (var x in new[] { "a", "b" }) { var r = await c.Call("module_request", new { module_id = "tester", method = "POST", path = "/api/items", body = $"{{\"v\":\"{x}\"}}" }); Check(!r.Bad && r.Text.Contains("can undo it"), "writes: " + r.Text.Replace("\n", " ")); }
            var ids = AgentJournal.All.Where(x => x.Kind == "module").Select(x => x.Id).ToList();
            var no = Press("Undo this in Tester", false);
            Check((await Undo(ids[1])).Bad && (await Items()).Contains("\"b\""), "undoing asks first, and Cancel changes nothing: " + await no);
            var yes = Press("Undo this in Tester", true, Path.Combine(dir, "Undo-module.png"));
            var r1 = await Undo(ids[1]);
            await yes;
            Check((await Items()) is var i1 && i1.Contains("[\"a\"]") && i1.Contains("\"file\": \"a\""), $"undo puts its database and files back: {r1.Text} {i1.Replace("\n", " ")}");
            yes = Press("Put the change back in Tester", true); await Undo(ids[1], back: true); await yes;
            Check((await Items()).Contains("[\"a\", \"b\"]"), "and forward again");
            yes = Press("Undo this in Tester", true); await Undo(ids[0]);
            Check((await yes).Contains("1 more of Claude") && (await Items()).Contains("\"items\": []") && AgentJournal.Find(ids[1])!.Undone, "undoing the first undoes both, and says so");
            yes = Press("Put the change back in Tester", true); await Undo(ids[1], back: true); await yes;
            Check((await Items()).Contains("[\"a\", \"b\"]") && !AgentJournal.Find(ids[0])!.Undone, "and both come back together");
            // Data in use by another program: nothing is lost.
            using (var hold = new FileStream(Path.Combine(dir, "module", ".tester_data", "f.txt"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                yes = Press("Undo this in Tester", true);
                var r = await Undo(ids[1]);
                await yes;
                Check(r.Bad && r.Text.Contains("nothing was changed"), "if the data is in use it says so: " + r.Text);
            }
            Check((await Items()).Contains("[\"a\", \"b\"]") && (await Items()).Contains("\"file\": \"b\""), "and everything is still there");
            no = Press("Let Claude change something", false, Path.Combine(dir, "Ask-module.png"));
            Check((await q.Call("module_request", new { module_id = "tester", method = "POST", path = "/api/items", body = "{\"v\":\"c\"}" })).Bad && !(await Items()).Contains("\"c\""), "from the dashboard, a module is only changed if you allow it: " + await no);
            h.Stop();

            File.WriteAllText(Path.Combine(dir, "changes.txt"), (await c.Call("recent_changes", new { })).Text);
            var list = Press("What Claude changed", true, Path.Combine(dir, "Changes.png"));
            ChangesDialog.Show(w);
            Check((await list).Contains("Deleted the note"), "the list of changes opens");
            DevTools.CaptureScreen(w, Path.Combine(dir, "Dashboard-after.png"));
        }
        catch (Exception ex) { Check(false, "stopped: " + ex); }
        finally { stop.Cancel(); Smart.TuyaLocal.TestEndpoint = null; ModuleManager.StopAll(); }
    }

    /// <summary>The real Claude, asked from the dashboard.</summary>
    public static async Task Agent(MainWindow w, string dir)
    {
        // Without a scratch folder its tool calls could reach the Orpheus you have open.
        if (!ConfigService.IsScratch) { File.WriteAllText(Path.Combine(dir, "agent.txt"), "FAIL  run with --data <scratch folder>"); return; }
        var log = new List<string>();
        void Check(bool ok, string what) { log.Add((ok ? "pass  " : "FAIL  ") + what); File.WriteAllLines(Path.Combine(dir, "agent.txt"), log); }
        try
        {
            ConfigService.Current.Notes.Folder = Path.Combine(dir, "notes");
            ConfigService.Current.Notes.ObsidianVault = "";
            ConfigService.Current.Voice.SpeakAnswers = false;
            ConfigService.Current.Claude.Model = "";
            NotesStore.Restart();
            Claude.HubMcpServer.Start();
            MakeModule(dir);
            DashPanels.SaveTodos([new() { Text = "Milk" }, new() { Text = "Bins" }]);
            w.Navigate("Dashboard");
            var v = DevTools.FindAll<Views.Pages.DashView>(w).Single();
            for (int i = 0; i < 60 && !v.TestReady; i++) await Task.Delay(250);
            await Task.Delay(1500);
            async Task<string> Say(string text, string picture)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                await v.TestScript($"st.voice='listening';submit({JsonSerializer.Serialize(text)})");
                for (int i = 0; i < 400 && await v.TestScript("!!st.qa?.done") != "true"; i++) await Task.Delay(250);
                await Task.Delay(400);
                DevTools.CaptureScreen(w, Path.Combine(dir, picture));
                return $"{await v.TestScript("st.qa.a+' '+(st.qa.err||'')")} ({sw.Elapsed.TotalSeconds:F0} s)";
            }
            var a = await Say("Tick off milk on my to do list, add buy marmalade to it, and put a clock on my dashboard.", "Agent-1.png");
            Check(DashPanels.Todos() is var t && t.Count == 3 && t[0].Done && t[2].Text.Contains("marmalade", StringComparison.OrdinalIgnoreCase) && DashPanels.Shown("clock"), "did three things: " + a);
            Check(await v.TestScript("document.querySelectorAll('.w-hero .did button').length") == "3", "each has its Undo under the answer");
            await v.TestClick(".w-hero .did button");
            await Task.Delay(500);
            Check(!DashPanels.Todos()[0].Done && await v.TestScript("document.querySelector('.w-hero .did').className") == "\"did off\"", "Undo works from there");
            a = await Say("Undo the clock.", "Agent-2.png");
            Check(!DashPanels.Shown("clock"), "undoes by asking: " + a);
            var yes = Press("Let Claude change something", true, Path.Combine(dir, "Agent-ask.png"));
            a = await Say("Add marmalade to the list in Tester.", "Agent-3.png");
            Check((await yes).Contains("marmalade", StringComparison.OrdinalIgnoreCase) && AgentJournal.All.Any(c => c.Kind == "module" && c.Can), "changed the module after asking: " + a);
            File.WriteAllText(Path.Combine(dir, "made.txt"), AgentJournal.All[^1].Session);
        }
        catch (Exception ex) { Check(false, "stopped: " + ex); }
        finally { ModuleManager.StopAll(); }
    }
}
#endif
