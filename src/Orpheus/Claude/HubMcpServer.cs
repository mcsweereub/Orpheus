using System.IO;
using System.IO.Pipes;
using System.Net.Http;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using Orpheus.Modules;
using Orpheus.Services;

namespace Orpheus.Claude;

/// <summary>
/// Orpheus's tools for Claude Code, as an MCP server (JSON-RPC 2.0, one message per line).
/// Claude Code starts "Orpheus.exe --mcp-bridge", which connects here over a named pipe that only
/// this Windows account can open (<see cref="PipeOptions.CurrentUserOnly"/>). Module access tokens
/// never leave Orpheus: Claude names a module and an /api/ path, Orpheus makes the call.
/// Claude Code still asks you before each tool call unless you allow it.
/// </summary>
public static class HubMcpServer
{
    static readonly string UserTag = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
#if DEBUG
    // A test copy (with its own data folder) mustn't answer for the Orpheus you're using, or the other way round.
    public static string PipeName => $"Orpheus.Mcp.{UserTag}" + (Environment.GetEnvironmentVariable("ORPHEUS_DATA") is { Length: > 0 } ? ".Test" + (uint)StringHash(Environment.GetEnvironmentVariable("ORPHEUS_DATA")!) : "");
    static int StringHash(string s) => s.Aggregate(17, (h, c) => unchecked(h * 31 + char.ToLowerInvariant(c)));
#else
    public static string PipeName => $"Orpheus.Mcp.{UserTag}";
#endif

    const int MaxBody = 4 * 1024 * 1024;       // a few years of CSV statements
    const int MaxResponseChars = 200_000;      // keep tool results within Claude's context

    static readonly HttpClient Http = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromMinutes(3),
    };

    static bool _started;

    public static void Start()
    {
        if (_started) return;
        _started = true;
        _ = Task.Run(AcceptLoop);
    }

    static async Task AcceptLoop()
    {
        while (true)
        {
            NamedPipeServerStream pipe;
            try
            {
                pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync();
            }
            catch
            {
                await Task.Delay(2000);
                continue;
            }
            _ = Task.Run(() => Serve(pipe));
        }
    }

    static async Task Serve(NamedPipeServerStream pipe)
    {
        using (pipe)
        {
            var reader = new StreamReader(pipe, new UTF8Encoding(false));
            var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
            try
            {
                string? line, session = null; // the conversation these tools were started for
                bool quick = false;           // a question on the dashboard: nobody is there to answer Claude Code's own permission questions
                while ((line = await reader.ReadLineAsync()) != null)
                {
                    if (line.Length == 0 || line.Length > MaxBody * 2) continue;
                    if (session == null && line.StartsWith("{\"orpheus_session\":", StringComparison.Ordinal))
                    {
                        var hello = JsonNode.Parse(line);
                        session = hello?["orpheus_session"]?.GetValue<string>();
                        quick = hello?["quick"]?.GetValue<bool>() == true;
                        continue;
                    }
                    var reply = await Handle(line, session, quick);
                    if (reply != null) await writer.WriteLineAsync(reply.ToJsonString());
                }
            }
            catch { /* client went away */ }
        }
    }

    static async Task<JsonNode?> Handle(string line, string? session, bool quick)
    {
        JsonNode? msg;
        try { msg = JsonNode.Parse(line); }
        catch { return Error(null, -32700, "Parse error"); }
        if (msg is not JsonObject o) return Error(null, -32600, "Invalid request");

        var id = o["id"]?.DeepClone();
        string method = o["method"]?.GetValue<string>() ?? "";
        if (id == null) return null; // notification (e.g. notifications/initialized): no reply

        try
        {
            switch (method)
            {
                case "initialize":
                    return Result(id, new JsonObject
                    {
                        ["protocolVersion"] = o["params"]?["protocolVersion"]?.GetValue<string>() ?? "2025-06-18",
                        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                        ["serverInfo"] = new JsonObject { ["name"] = "orpheus", ["version"] = "1.0" },
                        ["instructions"] = "Tools for the user's Orpheus desktop hub: its modules (the user's own local apps), notes, dashboard panels, to-dos and smart lights. " +
                            "What you change with them is listed for the user with an Undo button, and undo_change undoes it, so fix a mistake by undoing it." +
                            await OnUi(() => Task.FromResult(Sessions.ProjectTools.Intro(session))),
                    });
                case "ping":
                    return Result(id, new JsonObject());
                case "tools/list":
                    return Result(id, new JsonObject { ["tools"] = ToolList(quick) });
                case "tools/call":
                    var name = o["params"]?["name"]?.GetValue<string>() ?? "";
                    var args = o["params"]?["arguments"] as JsonObject ?? new JsonObject();
                    var (text, isError) = await OnUi(() => CallTool(name, args, session, quick));
                    return Result(id, new JsonObject
                    {
                        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
                        ["isError"] = isError,
                    });
                default:
                    return Error(id, -32601, "Method not found: " + method);
            }
        }
        catch (Exception ex)
        {
            return Error(id, -32603, ex.Message);
        }
    }

    static JsonObject Result(JsonNode id, JsonNode result) => new() { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };
    static JsonObject Error(JsonNode? id, int code, string message) =>
        new() { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };

    /// <summary>Tools touch config, modules and windows, which live on the UI thread.</summary>
    static Task<T> OnUi<T>(Func<Task<T>> f) => Application.Current.Dispatcher.InvokeAsync(f).Task.Unwrap();

    // ------------------------------------------------------------ tools

    static JsonObject Schema(params (string Name, string Type, string Desc, bool Required)[] props)
    {
        var p = new JsonObject();
        var req = new JsonArray();
        foreach (var (n, t, d, r) in props)
        {
            p[n] = new JsonObject { ["type"] = t, ["description"] = d };
            if (r) req.Add(n);
        }
        return new JsonObject { ["type"] = "object", ["properties"] = p, ["required"] = req, ["additionalProperties"] = false };
    }

    /// <summary>Not from a dashboard question: it could run a program you've never approved, on a misheard word.</summary>
    static readonly HashSet<string> NotQuick = new() { "add_module" };

    static JsonArray ToolList(bool quick) => new(BasicTools().Concat(Agent.AgentTools.List(Schema)).Where(t => !quick || !NotQuick.Contains((string)t["name"]!)).ToArray());

    static List<JsonNode> BasicTools() => new()
    {
        Tool("list_modules", "List the hub modules (the user's local apps) with their id, name, description and whether they're running.",
            Schema()),
        Tool("module_info", "Describe one module: what it does, its project folder (its source and README are readable there), and its state. Read this before calling a module's API.",
            Schema(("module_id", "string", "Module id from list_modules, e.g. \"finigan\".", true))),
        Tool("module_request",
            "Call a module's local HTTP API through Orpheus, which starts the module if needed and adds its access token. " +
            "Only paths under /api/ (or /health). Returns the HTTP status and response body. Orpheus copies the module's data before a write, so it can be undone.",
            Schema(("module_id", "string", "Module id, e.g. \"finigan\".", true),
                   ("method", "string", "GET, POST, PUT, PATCH or DELETE.", true),
                   ("path", "string", "Path and query, starting with /api/, e.g. /api/accounts.", true),
                   ("body", "string", "JSON request body as a string (for POST/PUT/PATCH).", false))),
        Tool("add_module", "Ask the user to add a module from a project folder that contains a manifest.json. Orpheus shows its own approval dialog; nothing is added without the user approving.",
            Schema(("folder", "string", "Absolute path of the module's project folder.", true))),
        Tool("open_in_hub", "Show a page in Orpheus and bring it to the front: \"dashboard\", \"apps\", \"settings\", \"claude\", \"notes\", \"notes:<path>\" (opens that note) or \"module:<id>\".",
            Schema(("page", "string", "Page to show.", true))),
        Tool("notes_list", "List the user's notes in Orpheus Notes (path, title, folder, tags, sources, last updated), newest first. Optionally only one folder or tag.",
            Schema(("folder", "string", "Only notes in this folder, e.g. \"Topics\" or \"Trips\".", false),
                   ("tag", "string", "Only notes with this tag (without #).", false))),
        Tool("notes_read", "Read one note (Markdown) by its path or title.",
            Schema(("note", "string", "The note's path (\"Topics/Career.md\") or title (\"Career\").", true))),
        Tool("notes_search", "Search all notes for words (every word must appear). Returns paths, titles and snippets.",
            Schema(("query", "string", "Words to find.", true))),
        Tool("notes_append",
            "Add an entry to a growing note, e.g. what was discussed about a topic. The entry gets a heading, today's date, \"from Claude\" and the tags. " +
            "A title that doesn't exist yet becomes a new note (in Topics unless you give a folder). Prefer this for topics the user returns to. " +
            "Write clean Markdown: short headings, bullet points, checklists for actions.",
            Schema(("note", "string", "The note's title or path, e.g. \"Career\". Empty = the Inbox.", true),
                   ("markdown", "string", "The entry's text, in Markdown.", true),
                   ("entry_title", "string", "Heading for this entry, e.g. \"Goals for 2027\" (default: the date).", false),
                   ("tags", "string", "Comma-separated tags, e.g. \"goals, 2027\".", false),
                   ("folder", "string", "Folder for a new note (default Topics), e.g. \"Trips\" or \"Ideas\".", false))),
        Tool("notes_create", "Create a new note (for something that isn't an ongoing topic, e.g. a trip plan or a module idea). Returns its path.",
            Schema(("title", "string", "The note's title.", true),
                   ("markdown", "string", "The note's text, in Markdown.", true),
                   ("folder", "string", "Folder, e.g. \"Trips\", \"Ideas\" or \"Topics\" (empty = top level).", false),
                   ("tags", "string", "Comma-separated tags.", false))),
        Tool("project_sessions", "List the other conversations in this conversation's project (a group of the user's Claude and Local AI chats about the same work), and what the project is about.",
            Schema()),
        Tool("project_session_read", "Read another conversation in this project: what the user and the assistant said, without tool output. Long ones come in parts; you get the last part unless you ask for another.",
            Schema(("session", "string", "Its key from project_sessions, or its exact title.", true),
                   ("part", "string", "Part number, e.g. \"1\" for the start (default: the last part).", false))),
        Tool("project_search", "Search the other conversations in this project for words. Returns matching passages with their conversation.",
            Schema(("query", "string", "Words to find.", true))),
        Tool("list_apps", "List the apps on the user's Orpheus app launcher (name and category).", Schema()),
        Tool("launch_app", "Launch one of the user's Orpheus apps by its exact name from list_apps.",
            Schema(("name", "string", "App name.", true))),
    };

    static JsonObject Tool(string name, string desc, JsonObject schema) =>
        new() { ["name"] = name, ["description"] = desc, ["inputSchema"] = schema };

    static List<string> SplitTags(string s) => s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    static string Arg(JsonObject a, string k) => a[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    static async Task<(string, bool)> CallTool(string name, JsonObject a, string? session, bool quick = false)
    {
        var owner = Application.Current.MainWindow;
        if (quick && NotQuick.Contains(name)) return ("That can't be done from the dashboard. Suggest Open in Claude.", true);
        if (await Agent.AgentTools.Call(name, k => Arg(a, k), k => a[k] is JsonValue, session ?? "") is { } done) return done;
        switch (name)
        {
            case "list_modules":
            {
                var list = new JsonArray();
                foreach (var h in ModuleManager.All)
                {
                    string desc = "";
                    try { desc = ModuleManifest.Load(h.Entry.Folder).Description; } catch { }
                    list.Add(new JsonObject { ["id"] = h.Entry.Id, ["name"] = h.Entry.Name, ["description"] = desc, ["state"] = h.State.ToString() });
                }
                return (list.Count == 0
                    ? "No modules are added to Orpheus yet. Use add_module with a project folder that has a manifest.json."
                    : list.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), false);
            }

            case "module_info":
            {
                if (ModuleManager.Find(Arg(a, "module_id")) is not { } h) return ("No module with that id. Call list_modules.", true);
                var sb = new StringBuilder();
                sb.AppendLine($"id: {h.Entry.Id}\nname: {h.Entry.Name}\nstate: {h.State}\nproject folder: {h.Entry.Folder}");
                try { sb.AppendLine("description: " + ModuleManifest.Load(h.Entry.Folder).Description); } catch { }
                foreach (var doc in new[] { "HUB_API.md", "README.md" })
                {
                    var p = Path.Combine(h.Entry.Folder, doc);
                    if (!File.Exists(p)) continue;
                    var text = File.ReadAllText(p);
                    sb.AppendLine($"\n--- {doc} ---\n" + (text.Length > 12000 ? text[..12000] + "\n…(truncated; read the file for more)" : text));
                    break;
                }
                sb.AppendLine("\nTo find exact endpoints and request shapes, read the module's API source in its project folder.");
                return (sb.ToString(), false);
            }

            case "module_request":
                return await ModuleRequest(owner, Arg(a, "module_id"), Arg(a, "method").ToUpperInvariant(), Arg(a, "path"), Arg(a, "body"), session ?? "", quick);

            case "add_module":
            {
                var folder = Arg(a, "folder");
                if (!Path.IsPathRooted(folder) || PathSafety.IsRemote(folder) || !Directory.Exists(folder))
                    return ("Give an absolute path to an existing local folder.", true);
                owner?.Activate();
                var (entry, error) = ModuleManager.AddFromFolder(owner, folder);
                return entry != null ? ($"Added module \"{entry.Id}\".", false) : (error ?? "Not added.", true);
            }

            case "open_in_hub":
            {
                var page = Arg(a, "page").Trim();
                if (owner is not MainWindow mw) return ("Orpheus's window isn't available.", true);
                string target = page.ToLowerInvariant() switch
                {
                    "dashboard" => "Dashboard",
                    "apps" => "Apps",
                    "settings" => "Settings",
                    "claude" => "Claude",
                    "notes" => "Notes",
                    _ when page.StartsWith("notes:", StringComparison.OrdinalIgnoreCase) && Services.Notes.NotesStore.Find(page[6..]) is { } np => "notes:" + np,
                    _ when page.StartsWith("module:", StringComparison.OrdinalIgnoreCase) => "module:" + page[7..].ToLowerInvariant(),
                    _ => "",
                };
                if (target == "") return ("Unknown page.", true);
                if (target == "Apps" && !ConfigService.Current.ShowAppsPage) return ("The Apps page is switched off (Settings, under General).", true);
                mw.Navigate(target);
                mw.Summon();
                return ($"Showing {page} in Orpheus.", false);
            }

            case "notes_list":
            {
                var folder = Arg(a, "folder").Trim().Trim('/');
                var tag = Arg(a, "tag").Trim().TrimStart('#');
                var home = Services.Notes.NotesStore.Subfolder;
                bool InFolder(string f, string wanted) => f.Equals(wanted, StringComparison.OrdinalIgnoreCase) || f.StartsWith(wanted + "/", StringComparison.OrdinalIgnoreCase);
                var notes = Services.Notes.NotesStore.List()
                    .Where(n => folder.Length == 0 || InFolder(n.Folder, folder) || (home.Length > 0 && InFolder(n.Folder, home + "/" + folder)))
                    .Where(n => tag.Length == 0 || n.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase))
                    .Take(300)
                    .Select(n => (JsonNode)new JsonObject
                    {
                        ["path"] = n.Path, ["title"] = n.Title, ["tags"] = new JsonArray(n.Tags.Select(t => (JsonNode)t).ToArray()),
                        ["sources"] = new JsonArray(n.Sources.Select(t => (JsonNode)t).ToArray()), ["updated"] = n.Updated.ToString("yyyy-MM-dd HH:mm"),
                    }).ToArray();
                return (notes.Length == 0 ? "No notes match." : new JsonArray(notes).ToJsonString(new JsonSerializerOptions { WriteIndented = true }), false);
            }

            case "notes_read":
            {
                var path = Services.Notes.NotesStore.Find(Arg(a, "note"));
                if (path == null) return ("No note with that title or path. Use notes_list or notes_search.", true);
                var (note, _) = Services.Notes.NotesStore.Read(path);
                var body = note.Body.Length > MaxResponseChars ? note.Body[..MaxResponseChars] + "\n…(truncated)" : note.Body;
                return ($"path: {path}\ntitle: {note.Title}\ntags: {string.Join(", ", note.Tags)}\nupdated: {note.Updated:yyyy-MM-dd HH:mm}\n\n{body}", false);
            }

            case "notes_search":
            {
                var hits = Services.Notes.NotesStore.Search(Arg(a, "query"));
                return (hits.Count == 0 ? "Nothing matches." : string.Join("\n", hits.Select(h => $"- {h.Title} ({h.Path}): {h.Snippet}")), false);
            }

            case "project_sessions": return (Sessions.ProjectTools.List(session), false);
            case "project_session_read": return await Sessions.ProjectTools.Read(session, Arg(a, "session"), Arg(a, "part"));
            case "project_search": return await Sessions.ProjectTools.Search(session, Arg(a, "query"));

            case "list_apps":
                return (new JsonArray(ConfigService.Current.Apps
                    .Select(x => (JsonNode)new JsonObject { ["name"] = x.Name, ["category"] = x.Category }).ToArray())
                    .ToJsonString(), false);

            case "launch_app":
            {
                var app = ConfigService.Current.Apps.FirstOrDefault(x => string.Equals(x.Name, Arg(a, "name"), StringComparison.OrdinalIgnoreCase));
                if (app == null) return ("No app with that name. Call list_apps.", true);
                if (quick && (!Helpers.HubDialog.Confirm(owner, $"Open {app.Name}?", "Claude would like to open it for you.", "Open") || !QuickAsk.Asking(session))) return ("The user said no.", true);
                Launcher.Launch(app);
                return ($"Launched {app.Name}.", false);
            }

            default:
                return ("Unknown tool: " + name, true);
        }
    }

    static async Task<(string, bool)> ModuleRequest(Window? owner, string id, string method, string path, string body, string session, bool quick)
    {
        if (ModuleManager.Find(id) is not { } h) return ("No module with that id. Call list_modules.", true);
        if (method is not ("GET" or "POST" or "PUT" or "PATCH" or "DELETE")) return ("method must be GET, POST, PUT, PATCH or DELETE.", true);
        // Only the module's API: no other origin, no traversal, no scheme tricks.
        if (!(path.StartsWith("/api/", StringComparison.Ordinal) || path == "/health") || path.Contains("..") || path.Contains("://") ||
            path.Contains('\\') || path.Contains('#') || path.Any(char.IsControl))
            return ("path must start with /api/ (or be /health).", true);
        if (body.Length > MaxBody) return ($"Body is too large (max {MaxBody / 1024 / 1024} MB).", true);
        h.Touch();

        if (h.State != ModuleState.Running)
        {
            await ModuleManager.StartAsync(h, owner);
            if (h.State != ModuleState.Running) return ($"{h.Entry.Name} isn't running: {h.Message}", true);
        }

        // Anything but reading: keep a copy of the module's data first. From the dashboard you're asked, with what it will send.
        Agent.AgentChange? change = null;
        if (method != "GET")
        {
            if (quick && (!Agent.AgentTools.AskModule(h, method, path, body) || !QuickAsk.Asking(session))) return ("The user said no. Nothing was sent.", true);
            change = new() { Session = session, Kind = "module", Target = h.Entry.Id, What = $"{Verb(method)} {h.Entry.Name} ({method} {Uri.UnescapeDataString(path)})" };
            change.Stuck = await Agent.ModuleSnapshots.Take(h, Agent.AgentJournal.Before(change.Id));
        }

        using var req = new HttpRequestMessage(new HttpMethod(method), h.Origin + path);
        req.Headers.Add("X-Hub-Token", h.Token);
        if (body.Length > 0 && method != "GET") req.Content = new StringContent(body, Encoding.UTF8, "application/json");
        try
        {
            using var resp = await Http.SendAsync(req);
            var text = await resp.Content.ReadAsStringAsync();
            if (change != null) { Agent.AgentJournal.Add(change); DashData.Refresh(now: true); } // even an error may have changed something first
            if (text.Length > MaxResponseChars) text = text[..MaxResponseChars] + "\n…(response truncated; ask for less, e.g. with paging or a date range)";
            var kept = change == null ? "" : change.Can ? $"\n(change {change.Id}; the user can undo it)" : $"\n(this can't be undone: {change.Stuck})";
            return ($"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}\n{text}{kept}", !resp.IsSuccessStatusCode);
        }
        catch (Exception ex)
        {
            if (change != null) Agent.AgentJournal.Add(change);
            return ($"Request failed: {ex.Message}", true);
        }
    }

    static string Verb(string method) => method switch { "DELETE" => "Removed something in", "POST" => "Sent something to", _ => "Changed something in" };
}
