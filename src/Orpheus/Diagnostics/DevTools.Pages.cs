#if DEBUG
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Orpheus.Models;
using Orpheus.Services;

namespace Orpheus.Diagnostics;

/// <summary>Checks and pictures of the conversations, Local AI and Orpheus Link pages.</summary>
public static partial class DevTools
{
    /// <summary>
    /// The Sessions tab and projects. Reading and permissions are checked on made-up files; then a real Claude conversation is
    /// started with a code word, reopened on the Claude page, and a second one in the same project is asked for the word.
    /// </summary>
    static async Task SessionsTest(MainWindow w, string dir)
    {
        var log = new List<string>();
        void Check(bool ok, string what) { log.Add((ok ? "pass  " : "FAIL  ") + what); File.WriteAllLines(Path.Combine(dir, "sessions.txt"), log); }
        var root = Path.Combine(dir, "projects");
        Orpheus.Sessions.SessionIndex.TestRoot = root;
        string Make(string folder, string entry, string title, params (string Role, string Text)[] said)
        {
            var id = Guid.NewGuid().ToString();
            var d = Path.Combine(root, new string(folder.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray()));
            Directory.CreateDirectory(d);
            string Js(object o) => System.Text.Json.JsonSerializer.Serialize(o);
            var lines = new List<string> { Js(new { type = "mode", sessionId = id }) };
            lines.Add(Js(new { type = "user", isMeta = true, cwd = folder, entrypoint = entry, message = new { role = "user", content = "hidden caveat" } }));
            foreach (var (role, text) in said)
                lines.Add(Js(new { type = role, cwd = folder, entrypoint = entry, message = new { role, content = new object[] { new { type = "text", text }, new { type = "tool_use", name = "secret tool output" } } } }));
            if (title.Length > 0) lines.Add(Js(new { type = "ai-title", aiTitle = title, sessionId = id }));
            File.WriteAllText(Path.Combine(d, id + ".jsonl"), string.Join("\n", lines) + "\n");
            return "claude:" + id;
        }
        var code = Orpheus.Claude.ClaudeCode.WorkingFolder;
        var a = Make(code, "cli", "Plan the garden", ("user", "<system-reminder>noise</system-reminder>Where should the shed go?"), ("assistant", "By the north fence. " + new string('x', 60_000)), ("user", "And the pond?"), ("assistant", "Beside the apple tree."));
        var b = Make(@"C:\Code\Orpheus", "claude-vscode", "", ("user", "Second one, untitled"), ("assistant", "ok"));
        var shift = Make(@"C:\Code\_nightshift-worktrees\x-1", "sdk-cli", "Job", ("user", "do it"));
        Make(code, "cli", ""); // opened, never used
        var chat = new LocalAi.Conversation { Messages = { new() { Role = "user", Content = "Private local question" }, new() { Role = "assistant", Content = "Private answer", Model = "qwen3.5:4b" } } };
        LocalAi.ChatStore.Save(chat);
        var local = "local:" + chat.Id;
        var all = Orpheus.Sessions.SessionIndex.List(true, true);
        Check(all.Count == 4 && all.Single(s => s.Key == a).Title == "Plan the garden" && all.Single(s => s.Key == b) is { Title: "Second one, untitled", Source: "VS Code" }
              && all.Single(s => s.Key == shift).Background, "lists sessions with titles and where they came from, and skips unused ones");
        Check(Orpheus.Sessions.SessionIndex.ClaudeFile("..\\..\\x") == null, "ids that aren't ids are refused");

        var (me, p) = (Make(code, "cli", "Me", ("user", "hi")), new Orpheus.Sessions.WorkProject { Name = "Garden \"A\" & more", About = "Make it low effort." });
        Check(Orpheus.Sessions.ProjectTools.List(me).Contains("isn't in a project"), "no project, nothing to read");
        Orpheus.Sessions.WorkProjects.Add(p);
        foreach (var k in new[] { me, a, local }) Orpheus.Sessions.WorkProjects.Move(k, p, Orpheus.Sessions.SessionIndex.Find(k));
        var list = Orpheus.Sessions.ProjectTools.List(me);
        Check(list.Contains(a) && !list.Contains(b) && !list.Contains("Private") && list.Contains("1 Local AI chat"), "Claude sees its project only, and not the local chats");
        Check(Orpheus.Sessions.ProjectTools.Intro(me) is var intro && intro.Contains("low effort") && intro.Contains("Plan the garden") && !intro.Contains("Private"), "the project is introduced to Claude");
        var (end, _) = await Orpheus.Sessions.ProjectTools.Read(me, a, "");
        var (start, _) = await Orpheus.Sessions.ProjectTools.Read(me, "plan the garden", "1");
        Check(end.Contains("apple tree") && start.Contains("Where should the shed go?") && !(end + start).Contains("noise") && !(end + start).Contains("hidden caveat") && !(end + start).Contains("secret tool"), "reads a long session in parts, without the noise");
        Check((await Orpheus.Sessions.ProjectTools.Read(me, b, "")).Item2 && (await Orpheus.Sessions.ProjectTools.Read(me, local, "")).Item2 && (await Orpheus.Sessions.ProjectTools.Read(b, a, "")).Item2, "sessions outside the project, and private local chats, are refused");
        Check((await Orpheus.Sessions.ProjectTools.Search(me, "pond apple")).Item1 is var hit && hit.Contains("apple tree") && !hit.Contains("Private"), "search finds passages");
        p.ShareLocal = true;
        Check((await Orpheus.Sessions.ProjectTools.Read(me, local, "")).Item1.Contains("Private answer"), "local chats can be read once you allow it");
        p.ShareLocal = false;
        var told = await Orpheus.Sessions.ProjectTools.ForLocal(local, [a, b], 8192);
        Check(told != null && told.Contains("low effort") && told.Contains("apple tree") && told.Contains("shed go") && !told.Contains("Second one") && told.Length < 11_000, $"a local model is shown the referenced session, shortened ({told?.Length} characters)");
        Orpheus.Sessions.WorkProjects.Rename(a, "Garden plan");
        Check(File.ReadAllText(Path.Combine(ConfigService.DataDir, "projects.json")).Contains("Garden plan"), "projects and names are saved");

        // Kept for a year: Claude Code's own file goes, the project's copy stays, and it comes back when it's opened.
        await Orpheus.Sessions.WorkProjects.KeepSessions();
        string live = Orpheus.Sessions.SessionIndex.LiveFile(a[7..])!, whole = File.ReadAllText(live);
        File.AppendAllText(live, "\n");
        Check(Orpheus.Sessions.SessionArchive.File(a[7..]) is { } keptFile && File.ReadAllText(keptFile) == whole + "\n" && Orpheus.Sessions.SessionArchive.File(b[7..]) == null, "a project's session is held on to, and stays in step");
        File.SetLastWriteTimeUtc(live, DateTime.UtcNow.AddDays(-300));
        File.Delete(live);
        await Orpheus.Sessions.WorkProjects.KeepSessions();
        Check(Orpheus.Sessions.SessionIndex.List(true, false).Count(s => s.Key == a) == 1 && (await Orpheus.Sessions.ProjectTools.Read(me, a, "")).Item1.Contains("apple tree"), "300 days on, with Claude Code's copy gone, it's still listed and readable");
        Orpheus.Sessions.SessionArchive.GiveBack(a[7..], code);
        Check(Orpheus.Sessions.SessionIndex.LiveFile(a[7..]) is { } back && File.GetLastWriteTimeUtc(back) > DateTime.UtcNow.AddMinutes(-1), "opening it gives it back to Claude Code");
        File.SetLastWriteTimeUtc(Orpheus.Sessions.SessionIndex.LiveFile(a[7..])!, DateTime.UtcNow.AddDays(-366));
        var goner = Orpheus.Sessions.SessionIndex.LiveFile(a[7..])!;
        File.Copy(goner, goner + ".keep");
        File.Delete(goner);
        await Orpheus.Sessions.WorkProjects.KeepSessions();
        Check(Orpheus.Sessions.SessionArchive.File(a[7..]) == null, "after a year unused it's let go");
        File.Move(goner + ".keep", goner);
        var spare = Make(code, "cli", "Spare", ("user", "delete me"));
        Orpheus.Sessions.WorkProjects.Move(spare, p, Orpheus.Sessions.SessionIndex.Find(spare));
        await Orpheus.Sessions.WorkProjects.KeepSessions();
        Check(Orpheus.Sessions.SessionArchive.File(spare[7..]) != null && Orpheus.Sessions.SessionArchive.Delete(spare[7..]) == null && Orpheus.Sessions.SessionIndex.ClaudeFile(spare[7..]) == null, "deleting takes both copies");
        Orpheus.Sessions.WorkProjects.Forget(spare);

        // The Local AI page with its tab.
        LocalAi.Ollama.Offline = true;
        var local2 = w.LocalAiPage;
        local2.OpenChat(chat.Id);
        w.Navigate("LocalAI");
        await Task.Delay(2500);
        var panel = FindAll<Controls.SessionPanel>(local2).Single();
        Check(FindAll<System.Windows.Controls.Button>(panel).Any(x => (x.ToolTip as string)?.StartsWith("Garden plan") == true), "the renamed session is in the tab");
        Render(w, Path.Combine(dir, "Sessions-local.png"));

        // A real local model, if Ollama is running: does it use the session it was pointed at?
        LocalAi.Ollama.Offline = false;
        try
        {
            var model = LocalAi.LocalModels.DefaultFor(false, await LocalAi.Ollama.Tags());
            if (model != null)
            {
                var sb = new StringBuilder();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                double first = 0;
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(110));
                await LocalAi.Ollama.Chat(model, [new("system", told!), new("user", "Where did we decide the pond should go? One short sentence.")],
                    t => { if (first == 0) first = clock.Elapsed.TotalSeconds; sb.Append(t); }, _ => { }, stop.Token);
                Check(sb.ToString().Contains("apple", StringComparison.OrdinalIgnoreCase), $"{model} used the referenced session (first word after {first:F0} s): {sb}");
            }
        }
        catch (Exception ex) { log.Add("no local model test: " + ex.Message); }
        LocalAi.Ollama.Offline = true;

        // Real conversations from here on.
        Orpheus.Sessions.SessionIndex.TestRoot = null;
        Orpheus.Claude.HubMcpServer.Start();
        var word = "marmalade-" + Random.Shared.Next(1000, 9999);
        var made = new List<string>();
        async Task<string> Run(string id, string ask, params string[] more)
        {
            made.Add(id);
            var psi = new System.Diagnostics.ProcessStartInfo(Orpheus.Claude.ClaudeCode.FindExe()!) { WorkingDirectory = code, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardInput = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
            foreach (var x in new[] { "-p", ask, "--session-id", id, "--model", "haiku" }.Concat(more)) psi.ArgumentList.Add(x);
            foreach (var (k, v) in Orpheus.Claude.ClaudeCode.CleanEnvironment()) if (v == null) psi.Environment.Remove(k);
            using var proc = System.Diagnostics.Process.Start(psi)!;
            proc.StandardInput.Close();
            var text = await proc.StandardOutput.ReadToEndAsync();
            await proc.WaitForExitAsync();
            return text.Trim();
        }
        string one = Guid.NewGuid().ToString(), two = Guid.NewGuid().ToString();
        var said1 = await Run(one, $"We picked the code word {word} for the shed door. Reply with just: noted.");
        var info = Orpheus.Sessions.SessionIndex.Find("claude:" + one);
        Check(info != null && Orpheus.Sessions.SessionIndex.SameFolder(info.Folder, code), $"a real session is found: \"{info?.Title}\" ({said1})");
        Orpheus.Sessions.WorkProjects.Move("claude:" + one, p, info);
        Orpheus.Sessions.WorkProjects.Move("claude:" + two, p);
        var launch = Orpheus.Claude.ClaudeCode.BuildLaunch(two)!.Value.Args;
        var cfg = launch[launch.IndexOf("--mcp-config") + 1];
        var answer = await Run(two, "What code word did we pick for the shed door? Use the orpheus project tools to look it up. Reply with just the word.", "--mcp-config", cfg, "--strict-mcp-config",
            "--allowedTools", "mcp__orpheus__project_sessions,mcp__orpheus__project_session_read,mcp__orpheus__project_search");
        Check(answer.Contains(word), $"a second session looked the word up in the first: \"{answer}\"");

        // The page picks the first one up.
        w.OpenSession("claude:" + one);
        await Task.Delay(9000);
        CaptureScreen(w, Path.Combine(dir, "Sessions-claude.png"));
        var shown = await FindAll<Views.Pages.ClaudeView>(w).Single().TestScreen();
        Check(shown.Contains(word), "and shows what was said: " + shown);
        Check(w.ClaudeSession == "claude:" + one && ConfigService.Current.Sessions.LastClaude == one, "the Claude page opened it");
        var tab = FindAll<Controls.SessionPanel>(FindAll<Views.Pages.ClaudeView>(w).Single()).Single();
        FindAll<System.Windows.Controls.Button>(tab).First(x => (x.ToolTip as string)?.StartsWith("New chat in Garden") == true)
            .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        await Task.Delay(7000);
        shown = await FindAll<Views.Pages.ClaudeView>(w).Single().TestScreen();
        Check(w.ClaudeSession is { } fresh && fresh != "claude:" + one && Orpheus.Sessions.WorkProjects.Of(fresh) == p && shown.Contains("Claude Code v") && !shown.Contains(word), "a new chat starts in the project: " + shown.Length);
        Check(p.Collapsed == false, "the new-chat button doesn't fold the project");
        w.WindowState = WindowState.Normal;
        w.Width = 1000;
        await Task.Delay(1500);
        CaptureScreen(w, Path.Combine(dir, "Sessions-narrow.png"));
        File.WriteAllLines(Path.Combine(dir, "made.txt"), made);
    }

    static async Task CaptureLocalAi(MainWindow w, string dir)
    {
        LocalAi.NightShiftCli.TestExe = "nightshift.exe (capture)";
        Services.PullRequests.TestOff = true;
        LocalAi.ChatStore.InMemory = true;
        var log = new System.Text.StringBuilder();
        w.Navigate("LocalAI");
        await Task.Delay(900);
        Render(w, Path.Combine(dir, "LocalAI-offline.png"));
        var page = w.LocalAiPage;
        page.ShowSample(false);
        await Task.Delay(700);
        Render(w, Path.Combine(dir, "LocalAI.png"));
        // The short window size (as in the dashboard captures), whatever state the window was saved in.
        {
            var state = w.WindowState;
            double ow = w.Width, oh = w.Height;
            w.WindowState = WindowState.Normal;
            w.Width = 1020; w.Height = 560;
            await Task.Delay(900);
            Render(w, Path.Combine(dir, "LocalAI-short.png"));
            w.Width = ow; w.Height = oh;
            w.WindowState = state;
            await Task.Delay(600);
        }

        // The queue form (Claude, then local) and the queue list, from sample Night Shift output.
        async Task Dialog(string title, string file, Func<Window, Task>? more = null)
        {
            Window? win = null;
            for (int i = 0; i < 60 && win == null; i++)
            {
                await Task.Delay(100);
                win = Application.Current.Windows.OfType<Window>().FirstOrDefault(x => x.Title == title && x.IsVisible);
            }
            if (win == null) { log.AppendLine("FAIL: no dialog " + title); return; }
            await Task.Delay(1200);
            Render(win, Path.Combine(dir, file));
            if (more != null) await more(win);
            win.Close();
        }
        var form = Dialog("Queue as Night Shift job", "LocalAI-queue-claude.png", async win =>
        {
            if (FindAll<System.Windows.Controls.RadioButton>(win).FirstOrDefault(r => r.Content as string == "Local model") is { } local)
            {
                local.IsChecked = true;
                await Task.Delay(600);
                Render(win, Path.Combine(dir, "LocalAI-queue-local.png"));
            }
        });
        page.QueueJobForTest();
        await form;
        var queue = Dialog("Night Shift queue", "LocalAI-queue-list.png");
        page.ShowQueueForTest();
        await queue;
        page.ShowSample(true);
        await Task.Delay(700);
        Render(w, Path.Combine(dir, "LocalAI-uncensored.png"));

        var menu = new System.Windows.Controls.Border { Child = page.ModelMenuPreview(), Width = 520 };
        menu.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "SurfaceSolidBrush");
        menu.Measure(new Size(520, double.PositiveInfinity));
        menu.Arrange(new Rect(menu.DesiredSize));
        menu.UpdateLayout();
        var rtb = new RenderTargetBitmap((int)Math.Ceiling(menu.ActualWidth), (int)Math.Ceiling(menu.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        rtb.Render(menu);
        SavePng(rtb, Path.Combine(dir, "LocalAI-models.png"));

        w.Navigate("Settings:LocalAi");
        await Task.Delay(1200);
        Render(w, Path.Combine(dir, "Settings-localai.png"));

        // Checks that don't need eyes: grouping, Markdown blocks, and Night Shift arguments kept apart.
        void Check(bool ok, string what) => log.AppendLine((ok ? "pass: " : "FAIL: ") + what);
        Check(LocalAi.LocalModels.IsUncensored("huihui_ai/qwen3.5-abliterated:9b") && LocalAi.LocalModels.IsUncensored("someone/llama-abliterated")
              && !LocalAi.LocalModels.IsUncensored("qwen3.5:4b") && !LocalAi.LocalModels.IsUncensored("gemma4:26b"), "efficient/uncensored grouping");
        var blocks = LocalAi.Markdown.ToBlocks("# Title\n\nSome **bold** and `code`.\n\n- a\n- b\n  - nested\n\n```\nx = 1\n```\n\n> quote\n\n| a | b |\n|---|---|\n").ToList();
        Check(blocks.Count == 6 && blocks[0] is System.Windows.Documents.Paragraph && blocks[2] is System.Windows.Documents.List
              && blocks[4] is System.Windows.Documents.Section, $"Markdown blocks ({string.Join(", ", blocks.Select(b => b.GetType().Name))})");
        var tricky = "Fix \"quotes\" & pipes | ; rm -rf --prompt x";
        var args = LocalAi.NightShiftCli.LocalArgs(new LocalAi.NightShiftCli.LocalJob { Task = "summarise", Title = tricky, Text = "text\nwith lines", MaxWords = 120, RunNow = true });
        Check(args.Contains(tricky) && args.Contains("text\nwith lines") && args[0] == "add" && args[1] == "--local" && args.Contains("--run")
              && args[args.IndexOf("--origin") + 1] == "you (Orpheus)", "local job arguments: " + string.Join(" ¦ ", args));
        var research = LocalAi.NightShiftCli.LocalArgs(new LocalAi.NightShiftCli.LocalJob { Task = "research", Title = "Q", Text = "Why?", Profile = "uncensored", Model = "huihui_ai/qwen3.5-abliterated:9b" });
        Check(research.Contains("--question") && !research.Contains("--text") && research.Contains("uncensored"), "research job arguments: " + string.Join(" ¦ ", research));
        Check(LocalAi.Ollama.IsValidName("huihui_ai/qwen3.5-abliterated:9b") && !LocalAi.Ollama.IsValidName("x; rm") && !LocalAi.Ollama.IsValidName(""), "model name check");
        Check(!LocalAi.LocalModels.Fits(new LocalAi.OllamaModel("big", 17_000_000_000, "", "", ""), 12_000_000_000, false)
              && LocalAi.LocalModels.Fits(new LocalAi.OllamaModel("small", 3_400_000_000, "", "", ""), 12_000_000_000, false), "fits in free RAM");
        Check(LocalAi.NightShiftCli.Projects().All(p => Directory.Exists(Path.Combine(p, ".git")) || File.Exists(Path.Combine(p, ".git"))), $"project picker ({LocalAi.NightShiftCli.Projects().Count} repos)");
        File.WriteAllText(Path.Combine(dir, "localai.txt"), log.ToString());
        LocalAi.NightShiftCli.TestExe = null;
    }

    /// <summary>Settings → Devices and its dialogs with made-up PCs. Only with a scratch data folder, as it writes link.json.</summary>
    static async Task CaptureLink(MainWindow w, string dir)
    {
        if (!ConfigService.IsScratch) return;
        var node = Link.LinkService.Node;
        var peer = new Link.LinkPeer { Id = new string('a', 32), Name = "OLD-LAPTOP", Address = "100.101.102.103", Port = 47811, PairedAt = DateTime.UtcNow, LastSeen = DateTime.UtcNow.AddMinutes(-4) };
        var modules = ConfigService.Current.Modules;
        var added = new[] { ("finigan", "Finigan"), ("momentum", "Momentum"), ("scholar", "Scholar"), ("guardian", "Guardian") }
            .Where(x => modules.All(m => m.Id != x.Item1)).Select(x => new ModuleEntry { Id = x.Item1, Name = x.Item2, Folder = Path.Combine(dir, x.Item1) }).ToList();
        modules.AddRange(added);
        node.Update(s =>
        {
            s.Enabled = true;
            s.PcName = "NEW-LAPTOP";
            s.Peers = [peer];
            s.Log =
            [
                new() { At = DateTime.Now, Module = "Finigan", What = "received", Pc = peer.Name, Bytes = 4_200_000, FromVersion = 6, ToVersion = 7 },
                new() { At = DateTime.Now.AddHours(-2), Module = "Momentum", What = "sent", Pc = peer.Name, Bytes = 310_000, ToVersion = 12 },
                new() { At = DateTime.Now.AddHours(-3), Module = "Scholar", What = "failed", Pc = peer.Name, Note = "The connection dropped part-way." },
            ];
        });
        node.ShowJobsForTest(new Link.PeerJobs(peer.Id, peer.Name,
        [
            new() { Id = 12, Title = "Finigan: import Monzo pots", Status = "running", Kind = "build", Project = "Finigan", Progress = "Running the tests" },
            new() { Id = 14, Title = "Quizzler: switch scheduling to FSRS-6", Status = "queued", Kind = "build", Project = "Quizzler" },
            new() { Id = 9, Title = "Research: train delay refunds", Status = "done", Kind = "research", Project = "claude-config" },
        ], DateTime.UtcNow, ""));
        w.Navigate("Settings:Link");
        await Task.Delay(1200);
        Render(w, Path.Combine(dir, "Settings-link.png"));
        if (FindAll<Views.Pages.SettingsView>(w).FirstOrDefault()?.FindName("SectionScroll") is System.Windows.Controls.ScrollViewer sv)
        {
            sv.ScrollToVerticalOffset(sv.VerticalOffset + 620);
            await Task.Delay(400);
            Render(w, Path.Combine(dir, "Settings-link-2.png"));
        }

        async Task Shot(string title, string file)
        {
            for (int i = 0; i < 60; i++)
            {
                await Task.Delay(100);
                if (Application.Current.Windows.OfType<Window>().FirstOrDefault(x => x.Title == title && x.IsVisible) is not { } win) continue;
                await Task.Delay(700);
                Render(win, Path.Combine(dir, file));
                win.Close();
                return;
            }
        }
        Link.CopyInfo Copy(long version, long bytes, int daysAgo) => new() { Version = version, Bytes = bytes, Files = 1, Hash = version.ToString(), Modified = version == 0 ? default : DateTime.UtcNow.AddDays(-daysAgo) };
        Link.LinkModule Mod(string name) => new(name.ToLowerInvariant(), name, dir, false);
        LocalAi.NightShiftCli.TestExe = "nightshift.exe (capture)";
        var queue = Shot("Night Shift queue", "Link-queue.png");
        w.LocalAiPage.ShowQueueForTest();
        await queue;
        LocalAi.NightShiftCli.TestExe = null;
        var review = Shot("Sync with OLD-LAPTOP", "Link-review.png");
        Views.Dialogs.LinkDialogs.ShowReview(w, peer,
        [
            (Mod("Finigan"), Copy(1, 90_000, 1), Copy(1, 4_200_000, 9), Link.LinkCompare.FirstSync),
            (Mod("Momentum"), Copy(1, 310_000, 2), Copy(1, 290_000, 12), Link.LinkCompare.FirstSync),
            (Mod("Scholar"), Copy(0, 0, 0), Copy(1, 18_400_000, 20), Link.LinkCompare.FirstSync),
            (Mod("Quizzler"), Copy(3, 120_000, 3), Copy(3, 120_000, 3), Link.LinkCompare.Same),
        ], ["Covr"]);
        await review;
        var conflict = Shot("Finigan changed on both PCs", "Link-conflict.png");
        Views.Dialogs.LinkDialogs.Choose(w, "Finigan", new Link.LinkOutcome(Link.LinkOutcomeKind.NeedsChoice, peer) { Ours = Copy(8, 4_300_000, 0), Theirs = Copy(9, 4_250_000, 1), Compare = Link.LinkCompare.Conflict });
        await conflict;
        var code = Shot("Pair another PC", "Link-code.png");
        Views.Dialogs.LinkDialogs.ShowCode(w);
        await code;
        node.Update(s => { s.Enabled = false; s.Peers.Clear(); s.Log.Clear(); });
        foreach (var a in added) modules.Remove(a);
        await LinkedModuleStart(w, dir);
    }

    /// <summary>
    /// The real path a module takes when you open it, with a second PC's end on loopback: its page is opened, the newer
    /// data is fetched before its program runs, and the title bar says so. (The program is whoami.exe, so the start itself fails.)
    /// </summary>
    static async Task LinkedModuleStart(MainWindow w, string dir)
    {
        var log = new StringBuilder();
        void Check(bool ok, string what) => log.AppendLine((ok ? "pass: " : "FAIL: ") + what);
        ConfigService.Current.Notifications.WindowsPopups = false;
        string Project(string pc)
        {
            var p = Path.Combine(dir, "linked", pc);
            if (Directory.Exists(p)) Directory.Delete(p, true);
            Directory.CreateDirectory(p);
            File.WriteAllText(Path.Combine(p, "manifest.json"), """{"manifestVersion":1,"id":"linkdemo","name":"Link demo","backend":{"kind":"exe","command":["whoami.exe"]},"ui":{"iframe":{"path":"/"}}}""");
            return p;
        }
        string here = Project("here"), there = Project("there");
        void Write(string project, string v)
        {
            Directory.CreateDirectory(Path.Combine(project, ".linkdemo_data"));
            Link.WinSqlite.Exec(Path.Combine(project, ".linkdemo_data", "d.db"), $"CREATE TABLE IF NOT EXISTS t(v); DELETE FROM t; INSERT INTO t VALUES('{v}');");
        }
        string? Read() => Link.WinSqlite.Scalar(Path.Combine(here, ".linkdemo_data", "d.db"), "SELECT v FROM t");
        using var other = new Link.LinkNode(Path.Combine(there, "local"), "test", () => Task.FromResult<IReadOnlyList<Link.LinkModule>>([new("linkdemo", "Link demo", there, false)]));
        other.Update(s => { s.Enabled = true; s.PcName = "OLD-LAPTOP"; });
        other.Listen(System.Net.IPAddress.Loopback, 0);
        var node = Link.LinkService.Node;
        node.Update(s => s.Enabled = true);
        node.Listen(System.Net.IPAddress.Loopback, 0);
        await node.PairWith("127.0.0.1", other.ListenPort, other.NewCode());

        Write(there, "one");
        var m = Modules.ModuleManifest.Load(here);
        var entry = new ModuleEntry { Id = m.Id, Name = m.Name, Folder = m.ModuleFolder, ApprovedHash = m.Hash };
        ConfigService.Current.Modules.Add(entry);
        Modules.ModuleManager.Reload();
        var first = await Link.LinkService.Resolve(node.Peers[0], "linkdemo", Link.LinkChoice.TakeTheirs, w);
        Check(first.Kind == Link.LinkOutcomeKind.Received && Read() == "one", "first sync applied from Orpheus");
        Write(there, "two");
        var host = Modules.ModuleManager.Find("linkdemo")!;
        w.Navigate("module:linkdemo");
        for (int i = 0; i < 100 && host.State is not Modules.ModuleState.Failed; i++) await Task.Delay(100);
        await Task.Delay(500);
        Check(Read() == "two", "opening the module's page fetched the newer data first");
        Check(Link.LinkService.Status("linkdemo")?.Kind == Link.LinkOutcomeKind.Received, "status: " + Link.LinkService.Describe(Link.LinkService.Status("linkdemo")!).Text);
        Render(w, Path.Combine(dir, "Link-module.png"));
        other.StopListening();
        await Task.Delay(200);
        await Modules.ModuleManager.StartAsync(host, w);
        await Task.Delay(300);
        Check(Link.LinkService.Status("linkdemo")?.Kind == Link.LinkOutcomeKind.Offline && Read() == "two", "status: " + Link.LinkService.Describe(Link.LinkService.Status("linkdemo")!).Text);
        Render(w, Path.Combine(dir, "Link-module-offline.png"));
        File.WriteAllText(Path.Combine(dir, "link.txt"), log.ToString());

        node.StopListening();
        node.Update(s => { s.Enabled = false; s.Peers.Clear(); s.Log.Clear(); });
        w.Navigate("Dashboard");
        Modules.ModuleManager.Remove(entry);
    }
}
#endif
