using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using Orpheus.Helpers;
using Orpheus.LocalAi;

namespace Orpheus.Views.Pages;

// Local AI → Night Shift: queue a job from the conversation, see the queue, run a local job now.
// The model may draft a title and prompt, but nothing is queued until you press Queue in the form.
public sealed partial class LocalAiView
{
    /// <summary>The Night Shift buttons under the chat, shown only when nightshift.exe is installed.</summary>
    void BuildActions()
    {
        _actions.Children.Clear();
        if (NightShiftCli.FindExe() == null) { _actions.Visibility = Visibility.Collapsed; return; }
        _actions.Visibility = Visibility.Visible;
        var queue = ActionChip("\uE8F4", "Queue as Night Shift job", () => QueueJob());
        queue.ToolTip = "Turn this conversation into a Night Shift job. You check the title and prompt before it's queued.";
        _actions.Children.Add(queue);
        var show = ActionChip("\uE8FD", "Show the queue", () => ShowQueue());
        show.ToolTip = "Night Shift's jobs, with Run now for local ones";
        _actions.Children.Add(show);
    }

    static Button ActionChip(string glyph, string text, Action onClick)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var g = Ui.Glyph(glyph, 12.5, "AccentBrush");
        g.Margin = new Thickness(0, 0, 8, 0);
        g.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(g);
        row.Children.Add(Ui.Text(text, 12.5));
        var b = new Button { Content = row, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(12, 6, 12, 6) };
        b.Styled("GhostButton");
        b.Click += (_, _) => onClick();
        return b;
    }

    // ---------- what the form starts with ----------

    /// <summary>The conversation as plain text, newest part kept if it's long.</summary>
    string Transcript(int max = 6000)
    {
        var sb = new StringBuilder();
        foreach (var m in _chat.Messages.Where(m => m.Content.Length > 0))
            sb.Append(m.Role == "user" ? "Me: " : $"Model ({m.Model}): ").Append(m.Content.Trim()).Append("\n\n");
        var t = sb.ToString().Trim();
        return t.Length <= max ? t : "…" + t[^max..];
    }

    string LastOf(string role) => _chat.Messages.LastOrDefault(m => m.Role == role && m.Content.Length > 0)?.Content.Trim() ?? "";

    string StartingTitle() => _chat.Messages.Count == 0 ? "" : Conversation.Shorten(Markdown.Plain(_chat.DisplayTitle), 80);

    string StartingText(string task) => task switch
    {
        "research" => LastOf("user"),
        "summarise" => Transcript(),
        _ => LastOf("assistant").Length > 0 ? LastOf("assistant") : LastOf("user"),
    };

    // ---------- queue a job ----------

    async void QueueJob()
    {
        var owner = Window.GetWindow(this);
        var title = new TextBox { Text = StartingTitle(), Tag = "Short title, e.g. Compare UK energy tariffs", Margin = new Thickness(0, 6, 0, 0) };

        // Claude or local
        var claudeChip = new RadioButton { Content = "Claude", GroupName = "NsWho", IsChecked = true, Margin = new Thickness(0, 0, 6, 0) };
        var localChip = new RadioButton { Content = "Local model", GroupName = "NsWho", Margin = new Thickness(0, 0, 6, 0), ToolTip = "Runs in Night Shift's local worker on this PC: no Claude usage" };
        claudeChip.Styled("ChipButton");
        localChip.Styled("ChipButton");
        var who = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        who.Children.Add(claudeChip);
        who.Children.Add(localChip);
        var localNote = Ui.Text("Checking whether this Night Shift has the local worker…", 12, "SubTextBrush");
        localNote.TextWrapping = TextWrapping.Wrap;
        localNote.TextTrimming = TextTrimming.None;
        localNote.Margin = new Thickness(0, 4, 0, 0);

        // Project
        var project = new Controls.ChoiceButton("Choose a project") { Margin = new Thickness(0, 6, 0, 0) };
        var projects = NightShiftCli.Projects();

        // Claude: the prompt
        var prompt = MultiLine(StartingPromptForClaude(), "What to do, written for someone who hasn't seen this chat");
        var claudePanel = new StackPanel();
        claudePanel.Children.Add(FieldLabel("Prompt"));
        claudePanel.Children.Add(prompt);

        // Local: task type, profile, model, text, the task's own field, instructions, run now
        var tasks = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        string task = "summarise";
        var profileEff = new RadioButton { Content = "Efficient", GroupName = "NsProfile", Margin = new Thickness(0, 0, 6, 0), ToolTip = "Official models (Night Shift picks the fastest that passed its test)" };
        var profileUnc = new RadioButton { Content = "Uncensored (abliterated)", GroupName = "NsProfile", Margin = new Thickness(0, 0, 6, 0), ToolTip = "Refusals removed, less accurate. Allowed because you're queueing it yourself." };
        profileEff.Styled("ChipButton");
        profileUnc.Styled("ChipButton");
        (IsUncensored ? profileUnc : profileEff).IsChecked = true;
        var profiles = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        profiles.Children.Add(profileEff);
        profiles.Children.Add(profileUnc);
        var localModel = new Controls.ChoiceButton("Let the profile pick") { Margin = new Thickness(0, 8, 0, 0), ToolTip = "Model" };
        var textLabel = FieldLabel("");
        var text = MultiLine(StartingText(task), "");
        var extraLabel = FieldLabel("");
        var extra = new TextBox { Margin = new Thickness(0, 6, 0, 0) };
        var instructions = new TextBox { Tag = "Optional, e.g. Keep the numbers; bullet points", Margin = new Thickness(0, 6, 0, 0) };
        var runNow = new CheckBox { Content = "Run it now (still waits if there isn't enough free memory)", Margin = new Thickness(0, 12, 0, 0) };
        var localPanel = new StackPanel { Visibility = Visibility.Collapsed };
        localPanel.Children.Add(FieldLabel("Task"));
        localPanel.Children.Add(tasks);
        localPanel.Children.Add(FieldLabel("Model profile"));
        localPanel.Children.Add(profiles);
        localPanel.Children.Add(localModel);
        localPanel.Children.Add(textLabel);
        localPanel.Children.Add(text);
        localPanel.Children.Add(extraLabel);
        localPanel.Children.Add(extra);
        localPanel.Children.Add(FieldLabel("Instructions"));
        localPanel.Children.Add(instructions);
        localPanel.Children.Add(runNow);

        JsonNode? nsView = null;
        string lastPrefill = text.Text;
        void ShowTask()
        {
            (string label, string extraName, string extraHint, string extraValue) = task switch
            {
                "summarise" => ("Text to summarise", "Most words", "e.g. 150", "150"),
                "extract" => ("Text to extract from", "Fields (name:type, comma-separated)", "e.g. merchant:string, total:number, date:string", ""),
                "classify" => ("Text to sort", "Labels (comma-separated)", "e.g. bill, delivery, personal", ""),
                _ => ("Question", "Sources (optional, comma-separated)", "wikipedia, arxiv, openalex, crossref, hn, inbox", ""),
            };
            textLabel.Text = label;
            extraLabel.Text = extraName;
            extra.Tag = extraHint;
            extra.Text = extraValue;
            // Replace the text only if it's still what the form put there.
            if (text.Text == lastPrefill) { text.Text = StartingText(task); lastPrefill = text.Text; }
        }
        foreach (var t in NightShiftCli.LocalTasks)
        {
            var name = t;
            var rb = new RadioButton { Content = char.ToUpperInvariant(t[0]) + t[1..], GroupName = "NsTask", IsChecked = t == task, Margin = new Thickness(0, 0, 6, 0) };
            rb.Styled("ChipButton");
            rb.Checked += (_, _) => { task = name; ShowTask(); };
            tasks.Children.Add(rb);
        }
        void FillModels()
        {
            bool unc = profileUnc.IsChecked == true;
            var names = (nsView?["models"]?.AsArray().Select(m => m?["name"]?.GetValue<string>() ?? "").Where(n => n.Length > 0)
                        ?? _models.Select(m => m.Name)).Where(n => LocalModels.IsUncensored(n) == unc).ToList();
            var options = new List<(string, string)> { ("Let the profile pick", "") };
            options.AddRange(names.Select(n => (n, n)));
            localModel.SetOptions(options, names.Contains(_model) ? _model : "");
        }
        profileEff.Checked += (_, _) => FillModels();
        profileUnc.Checked += (_, _) => FillModels();
        ShowTask();
        FillModels();

        void FillProjects(bool local)
        {
            var keep = project.Value;
            var options = new List<(string, string)>();
            if (local) options.Add(("No project (report only)", ""));
            options.AddRange(projects.Select(p => (p, p)));
            project.SetOptions(options, keep.Length > 0 && projects.Contains(keep) ? keep : local ? ""
                : projects.FirstOrDefault(p => p.EndsWith(@"\Orpheus", StringComparison.OrdinalIgnoreCase)) ?? "");
        }
        FillProjects(false);
        claudeChip.Checked += (_, _) => { claudePanel.Visibility = Visibility.Visible; localPanel.Visibility = Visibility.Collapsed; FillProjects(false); };
        localChip.Checked += (_, _) => { claudePanel.Visibility = Visibility.Collapsed; localPanel.Visibility = Visibility.Visible; FillProjects(true); };

        // Drafting with the local model: fills the boxes, you still check them.
        var draftStatus = Ui.Text("", 12, "SubTextBrush");
        draftStatus.TextWrapping = TextWrapping.Wrap;
        draftStatus.Margin = new Thickness(10, 0, 0, 0);
        draftStatus.VerticalAlignment = VerticalAlignment.Center;
        var draft = new Button { Content = "Draft title and prompt with " + (_model.Length > 0 ? _model : "the local model"), Padding = new Thickness(12, 5, 12, 5), FontSize = 12.5 };
        draft.IsEnabled = _model.Length > 0 && _ollamaError == null && _chat.Messages.Count > 0;
        draft.Click += async (_, _) =>
        {
            draft.IsEnabled = false;
            draftStatus.Text = "Drafting… (a minute or so on this PC)";
            var (t, p, err) = await Draft(localChip.IsChecked == true ? task : "claude");
            draft.IsEnabled = true;
            if (err != null) { draftStatus.Text = err; return; }
            if (t.Length > 0) title.Text = t;
            if (p.Length > 0)
            {
                if (localChip.IsChecked != true) prompt.Text = p;
                else if (task == "research") text.Text = p;
                else instructions.Text = p;
            }
            draftStatus.Text = "Drafted. Check it before queueing.";
        };
        var draftRow = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
        DockPanel.SetDock(draft, Dock.Left);
        draftRow.Children.Add(draft);
        draftRow.Children.Add(draftStatus);

        var form = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        form.Children.Add(draftRow);
        form.Children.Add(FieldLabel("Who does it"));
        form.Children.Add(who);
        form.Children.Add(localNote);
        form.Children.Add(FieldLabel("Title"));
        form.Children.Add(title);
        form.Children.Add(FieldLabel("Project"));
        form.Children.Add(project);
        form.Children.Add(claudePanel);
        form.Children.Add(localPanel);
        var scroll = new ScrollViewer { Content = form, MaxHeight = 560, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 8, 0) };

        // Whether this Night Shift has the local worker (an older one hasn't), found out while the form is open.
        _ = Dispatcher.InvokeAsync(async () =>
        {
            var (view, error) = await NightShiftCli.Models();
            nsView = view;
            if (view == null)
            {
                localChip.IsEnabled = false;
                localNote.Text = "Local jobs need the Night Shift update with the local worker. " + error;
            }
            else
            {
                localNote.Text = view["ollama"]?["ok"]?.GetValue<bool>() == false
                    ? "Night Shift can't reach Ollama right now; local jobs wait until it can."
                    : "Local jobs use no Claude usage. Their reports are marked as not checked by Claude.";
                FillModels();
            }
        });

        string Repo() => project.Value;
        bool ok = HubDialog.Form(owner, "Queue as Night Shift job", "Nothing is queued until you press Queue.", scroll, "Queue", () =>
        {
            if (title.Text.Trim().Length == 0) return "Give it a title.";
            if (localChip.IsChecked != true)
            {
                if (Repo().Length == 0) return "Choose the project it works in.";
                if (prompt.Text.Trim().Length == 0) return "Write what it should do.";
                return null;
            }
            if (text.Text.Trim().Length == 0) return task == "research" ? "Write the question." : "Give it the text to work on.";
            if (task is "extract" or "classify" && extra.Text.Trim().Length == 0) return task == "extract" ? "List the fields to extract." : "List the labels to choose from.";
            if (task == "summarise" && extra.Text.Trim().Length > 0 && !int.TryParse(extra.Text.Trim(), out _)) return "Most words should be a number.";
            return null;
        });
        if (!ok) return;

        NightShiftCli.Result result;
        if (localChip.IsChecked == true)
        {
            var job = new NightShiftCli.LocalJob
            {
                Task = task, Title = title.Text.Trim(), Repo = Repo(), Text = text.Text.Trim(), Instructions = instructions.Text.Trim(),
                Profile = profileUnc.IsChecked == true ? "uncensored" : "efficient",
                Model = localModel.Value,
                RunNow = runNow.IsChecked == true,
            };
            if (task == "summarise" && int.TryParse(extra.Text.Trim(), out var words)) job.MaxWords = words;
            if (task == "extract") job.Fields = extra.Text.Trim();
            if (task == "classify") job.Labels = extra.Text.Trim();
            if (task == "research") job.Sources = extra.Text.Trim();
            result = await NightShiftCli.AddLocal(job);
        }
        else result = await NightShiftCli.AddClaude(Repo(), title.Text.Trim(), prompt.Text.Trim());

        if (result.Ok) _ = Link.LinkService.SyncJobs(); // says so soon if the other PC has it already
        if (result.Ok) HubDialog.Alert(owner, "Queued", QueuedMessage(result.Out));
        else HubDialog.Alert(owner, "Night Shift didn't queue it", result.Message);
    }

    string StartingPromptForClaude() => _chat.Messages.Count == 0 ? "" :
        "Follow up on this conversation I had with a local model on my laptop. Treat the model's answers as unchecked.\n\n" + Transcript();

    /// <summary>`add --json` prints {"id", "status", "describe"}; the Claude form prints a line of text.</summary>
    static string QueuedMessage(string output)
    {
        var lines = output.Trim().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        try
        {
            if (lines.Length > 0 && JsonNode.Parse(lines[0]) is JsonObject o)
            {
                var msg = $"Local job #{o["id"]} is {o["status"]}: {o["describe"]}";
                return lines.Length > 1 ? msg + "\n\n" + string.Join("\n", lines.Skip(1)) : msg;
            }
        }
        catch (System.Text.Json.JsonException) { }
        return output.Trim();
    }

    /// <summary>Asks the current model for a title and a prompt as JSON. Returns empty strings and an error on failure.</summary>
    async Task<(string Title, string Prompt, string? Error)> Draft(string kind)
    {
        var what = kind switch
        {
            "claude" => "\"prompt\": complete instructions for a coding and research assistant that hasn't seen this chat: the goal, what to change or find out, and what done means",
            "research" => "\"prompt\": the one research question to answer, self-contained",
            _ => $"\"prompt\": one or two sentences of instructions for a model that will {kind} the text",
        };
        var messages = new List<ChatTurn>
        {
            new("system", "You turn a conversation into a job for an unattended worker. Reply with JSON only, with two keys: " +
                          "\"title\": a short title (under 80 characters), and " + what + ". Use only what the conversation says."),
            new("user", "The conversation:\n\n" + Transcript(5000)),
        };
        try
        {
            var model = _model;
            var reply = await Task.Run(() => Ollama.Complete(model, messages, json: true, CancellationToken.None));
            var j = JsonNode.Parse(reply);
            string Str(string key) => j?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : "";
            var (t, p) = (Str("title"), Str("prompt"));
            return t.Length == 0 && p.Length == 0 ? ("", "", "The model's answer wasn't usable; write them yourself.") : (Conversation.Shorten(t, 100), p, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or InvalidOperationException)
        {
            return ("", "", "Couldn't draft: " + ex.Message);
        }
    }

    static TextBlock FieldLabel(string text)
    {
        var t = Ui.Text(text, 12.5, "SubTextBrush");
        t.Margin = new Thickness(0, 12, 0, 0);
        return t;
    }

    static TextBox MultiLine(string text, string hint) => new()
    {
        Text = text, Tag = hint, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 90, MaxHeight = 220,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 6, 0, 0),
    };

    /// <summary>Capture tool: opens the forms (the capture photographs and closes them).</summary>
    internal void QueueJobForTest() => QueueJob();
    internal void ShowQueueForTest() => ShowQueue();

    // ---------- the queue ----------

    static readonly string[] RunnableStatuses = { "queued", "idea", "paused", "failed", "stopped", "waiting_limit" };

    async void ShowQueue()
    {
        var owner = Window.GetWindow(this);
        var list = new StackPanel();
        var status = Ui.Text("Loading…", 12.5, "SubTextBrush");
        status.TextWrapping = TextWrapping.Wrap;
        status.TextTrimming = TextTrimming.None;
        status.Margin = new Thickness(0, 10, 0, 0);
        var body = new StackPanel();
        body.Children.Add(new ScrollViewer { Content = list, MaxHeight = 480, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 12, 0, 0), Padding = new Thickness(0, 0, 8, 0) });
        body.Children.Add(status);

        async Task Fill()
        {
            var (jobs, error) = await NightShiftCli.List();
            var sendTo = await OtherNightShift();
            list.Children.Clear();
            if (jobs == null) { status.Text = error ?? "Couldn't read the queue."; return; }
            status.Text = "";
            static string S(JsonNode? j, string key) => j?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : j?[key]?.ToString() ?? "";
            var all = jobs.Where(j => j != null).Select(j => j!).ToList();
            var groups = new (string Label, Func<JsonNode, bool> Has)[]
            {
                ("Running", j => S(j, "status") == "running"),
                ("Waiting", j => S(j, "status") is "queued" or "paused" or "waiting_limit"),
                ("Ideas", j => S(j, "status") == "idea"),
                ("Recently finished", j => S(j, "status") is "done" or "failed" or "stopped" or "merged"),
            };
            foreach (var (label, has) in groups)
            {
                var items = all.Where(has).ToList();
                if (label == "Recently finished") items = items.OrderByDescending(j => j["finished_at"] is JsonValue v && v.TryGetValue<long>(out var at) ? at : 0).Take(8).ToList();
                if (items.Count == 0) continue;
                var head = Ui.Label(label);
                head.Margin = new Thickness(0, list.Children.Count == 0 ? 0 : 16, 0, 6);
                list.Children.Add(head);
                foreach (var j in items) list.Children.Add(JobRow(j, S, Fill, status, sendTo));
            }
            if (list.Children.Count == 0) list.Children.Add(Ui.Text("The queue is empty.", 13, "SubTextBrush"));
            if (Link.LinkService.Active)
                foreach (var other in Link.LinkService.Node.OtherJobs) AddOtherPc(list, other);
        }

        _ = Dispatcher.InvokeAsync(async () =>
        {
            await Fill();
            if (!Link.LinkService.Active || Link.LinkService.Offline) return;
            await Link.LinkService.SyncJobs(); // the other PC's jobs as they are now, and any duplicate held
            await Fill();
        });
        HubDialog.Show(owner, "Night Shift queue", "Run now starts a local job straight away (it still waits for enough free memory). Open the Night Shift page for everything else.", body, 620);
    }

    /// <summary>What the paired PC's Night Shift is doing: running, waiting, and lately finished.</summary>
    static void AddOtherPc(StackPanel list, Link.PeerJobs other)
    {
        var head = Ui.Label("On " + other.Pc);
        head.Margin = new Thickness(0, 16, 0, 6);
        list.Children.Add(head);
        if (other.Problem.Length > 0)
        {
            var why = Ui.Text(other.Problem + (other.At is { } at ? $" This is from {Dialogs.LinkDialogs.When(at)}." : ""), 12.5, "SubTextBrush");
            why.TextWrapping = TextWrapping.Wrap;
            why.Margin = new Thickness(0, 0, 0, 8);
            list.Children.Add(why);
        }
        var jobs = other.Jobs.Where(j => j.Status == "running").Concat(other.Jobs.Where(j => j.Status is not ("running" or "done")))
            .Concat(other.Jobs.Where(j => j.Status == "done").Take(3)).ToList();
        if (jobs.Count == 0 && other.Problem.Length == 0) list.Children.Add(Ui.Text("Nothing running or waiting.", 13, "SubTextBrush"));
        foreach (var j in jobs)
        {
            var row = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            row.Children.Add(Ui.Text($"#{j.Id}  {j.Title}", 13.5));
            var meta = new[] { j.Status.Replace('_', ' '), j.Kind, j.Project, j.Status == "running" ? j.Progress : "" };
            row.Children.Add(Ui.Text(string.Join(" · ", meta.Where(m => m.Length > 0)), 12, "SubTextBrush"));
            list.Children.Add(row);
        }
    }

    /// <summary>The PC Night Shift itself can send jobs to (its Settings, Other laptop), or null.</summary>
    static async Task<string?> OtherNightShift()
    {
        if (Modules.ModuleManager.Find("nightshift") is not { State: Modules.ModuleState.Running } h) return null;
        try { return JsonNode.Parse(await Widgets.ModuleApi.GetAsync(h, "/api/state"))?["peer"]?["name"]?.ToString(); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or System.Text.Json.JsonException) { return null; }
    }

    /// <summary>Hands a waiting job to the other PC through Night Shift, which makes sure it's only ever in one queue.</summary>
    async Task<string> SendJob(long id, string pc)
    {
        if (Modules.ModuleManager.Find("nightshift") is not { State: Modules.ModuleState.Running } h) return "Night Shift isn't running.";
        try
        {
            async Task<JsonNode?> Send(bool anyway) =>
                JsonNode.Parse(await Widgets.ModuleApi.SendAsync(h, HttpMethod.Post, $"/api/jobs/{id}/send", new JsonObject { ["anyway"] = anyway }));
            var r = await Send(false);
            if (r?["confirm"]?.ToString() is { Length: > 0 } why)
            {
                if (!HubDialog.Confirm(Window.GetWindow(this), $"Send it to {pc} anyway?", why, "Send")) return "Nothing was sent.";
                r = await Send(true);
            }
            return r?["message"]?.ToString() ?? $"Sent to {pc}.";
        }
        catch (TaskCanceledException) { return "Night Shift didn't answer in time. Check its Sent list before trying again."; }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or System.Text.Json.JsonException) { return ex.Message; }
    }

    FrameworkElement JobRow(JsonNode j, Func<JsonNode?, string, string> s, Func<Task> refill, TextBlock status, string? sendTo)
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        bool local = s(j, "kind") == "local";
        if (sendTo != null && s(j, "kind") == "task" && s(j, "status") == "queued" && j["id"] is JsonValue sendId && sendId.TryGetValue<long>(out var toSend))
        {
            var send = new Button { Content = "Send to " + sendTo, Padding = new Thickness(10, 3, 10, 3), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), ToolTip = $"{sendTo} runs it instead of this PC" };
            send.Click += async (_, _) =>
            {
                send.IsEnabled = false;
                var said = await SendJob(toSend, sendTo);
                await refill();
                status.Text = said;
            };
            DockPanel.SetDock(send, Dock.Right);
            row.Children.Add(send);
        }
        if (local && RunnableStatuses.Contains(s(j, "status")) && j["id"] is JsonValue idv && idv.TryGetValue<long>(out var id))
        {
            var run = new Button { Content = "Run now", Padding = new Thickness(10, 3, 10, 3), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            run.Click += async (_, _) =>
            {
                run.IsEnabled = false;
                var r = await NightShiftCli.RunNow(id);
                status.Text = r.Message;
                await refill();
            };
            DockPanel.SetDock(run, Dock.Right);
            row.Children.Add(run);
        }
        var info = new StackPanel();
        var titleRow = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 13.5 };
        titleRow.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        titleRow.Inlines.Add(new System.Windows.Documents.Run($"#{s(j, "id")}  ") { Foreground = (System.Windows.Media.Brush)FindResource("FaintBrush") });
        titleRow.Inlines.Add(new System.Windows.Documents.Run(s(j, "title")));
        info.Children.Add(titleRow);
        var bits = new List<string> { s(j, "status").Replace('_', ' '), s(j, "kind_name"), s(j, "model_effective") };
        var repo = s(j, "repo");
        if (repo.Length > 0) bits.Add(System.IO.Path.GetFileName(repo.TrimEnd('\\')));
        var meta = Ui.Text(string.Join(" · ", bits.Where(b => b.Length > 0)), 12, "SubTextBrush");
        info.Children.Add(meta);
        if (s(j, "status") == "idea" && j["id"] is JsonValue heldId && heldId.TryGetValue<long>(out var hid) && j["created_at"] is JsonValue madeAt && madeAt.TryGetValue<long>(out var made)
            && Link.LinkService.Active && Link.LinkService.Node.HeldFor(hid, made) is { } held)
            info.Children.Add(Ui.Text($"Held: {held.Pc} has the same job", 11.5, "WarningBrush"));
        if (j["abliterated"]?.GetValue<bool>() == true)
        {
            var tag = Ui.Text("Abliterated model", 11.5, "WarningBrush");
            info.Children.Add(tag);
        }
        row.Children.Add(info);
        return row;
    }
}
