#if DEBUG
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Orpheus.Link;

namespace Orpheus.Diagnostics;

/// <summary>
/// --linktest &lt;dir&gt;: two PCs' ends of Orpheus Link talking over loopback, with made-up module data in scratch
/// folders. Never touches Tailscale, the real settings or a real module's data.
/// </summary>
public static class LinkTest
{
    /// <summary>One pretend PC: its own state folder and its own copies of the modules' projects.</summary>
    sealed class Pc : IDisposable
    {
        public readonly string Root;
        public readonly HashSet<string> Running = new();
        public readonly LinkNode Node;
        public readonly List<string> Ids = ["alpha", "beta", "gamma", "delta", "epsilon", "zeta", "nightshift"];

        public Pc(string root, string name)
        {
            Root = root;
            foreach (var id in Ids) Directory.CreateDirectory(Project(id));
            Node = new LinkNode(Path.Combine(root, "local"), "test", () => Task.FromResult<IReadOnlyList<LinkModule>>(Ids.Select(Module).ToList()));
            Node.Update(s => { s.PcName = name; s.Enabled = true; });
            Node.Listen(IPAddress.Loopback, 0);
        }

        public LinkModule Module(string id) => new(id, id, Project(id), Running.Contains(id));
        public string Project(string id) => Path.Combine(Root, "projects", id);
        public string Data(string id) => Path.Combine(Project(id), $".{id}_data");
        public string Db(string id) => Path.Combine(Data(id), id + ".sqlite3");

        public void Write(string id, string value)
        {
            Directory.CreateDirectory(Data(id));
            WinSqlite.Exec(Db(id), $"PRAGMA journal_mode=WAL; CREATE TABLE IF NOT EXISTS t(v TEXT); DELETE FROM t; INSERT INTO t VALUES('{value}');");
        }

        public string? Read(string id) => File.Exists(Db(id)) ? WinSqlite.Scalar(Db(id), "SELECT v FROM t") : null;
        public LinkMeta Meta(string id) => LinkData.ReadMeta(Data(id));
        public LinkPeer Peer => Node.Peers[0];

        /// <summary>Opens a module (syncing first), as Orpheus does.</summary>
        public Task<LinkOutcome> Open(string id, LinkChoice? answer = null, bool force = true)
        {
            if (force) foreach (var p in Node.Peers) Node.SayHello(p, force: true).GetAwaiter().GetResult(); // forget "offline"
            return Node.BeforeStart(Module(id) with { Running = true }, answer is { } a ? _ => Task.FromResult(a) : null, default);
        }

        /// <summary>Opens a module, changes its data, and closes it.</summary>
        public async Task Use(string id, string value)
        {
            await Open(id).ConfigureAwait(false);
            Write(id, value);
            await Node.NoteStopped(id).ConfigureAwait(false);
        }

        public void Dispose() => Node.Dispose();
    }

    public static async Task<bool> RunAsync(string dir)
    {
        var scratch = Path.Combine(dir, "scratch-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(scratch);
        var log = new StringBuilder();
        bool all = true;
        void Check(bool ok, string what) { all &= ok; log.AppendLine((ok ? "pass: " : "FAIL: ") + what); }
        try
        {
            Files(scratch, Check);
            using var a = new Pc(Path.Combine(scratch, "a"), "PC-A");
            using var b = new Pc(Path.Combine(scratch, "b"), "PC-B");
            await Pairing(a, b, Check).ConfigureAwait(false);
            await Http(a, b, Check).ConfigureAwait(false);
            await Syncing(a, b, Check).ConfigureAwait(false);
            await BadCopies(a, b, Check).ConfigureAwait(false);
            await SharingOllama(a, b, Check).ConfigureAwait(false);
            await Prefetching(a, b, Check).ConfigureAwait(false);
            await NightShiftJobs(a, b, Check).ConfigureAwait(false);
            await Offline(a, b, Check).ConfigureAwait(false);
        }
        catch (Exception ex) { Check(false, "stopped early: " + ex); }
        log.AppendLine(all ? "ALL PASSED" : "SOME FAILED");
        File.WriteAllText(Path.Combine(dir, "linktest.txt"), log.ToString());
        if (all) LinkData.DeleteFolder(scratch);
        return all;
    }

    static void Files(string scratch, Action<bool, string> check)
    {
        foreach (var s in new[] { ".env", ".env.local", "prod.env", "a/server.key", "cert.PEM", "id_ed25519", "token.json", "access_token", "accessToken.json", ".ssh/config", "api-key.txt", "Credentials.json", "client_secret.json" })
            check(LinkData.IsSecret(s), $"never synced: {s}");
        foreach (var s in new[] { "finigan.sqlite3", "tokenizer.json", "keyboard.json", "environment.md", "monkey.txt", "reports/secretary.pdf", "keynote.pptx" })
            check(!LinkData.IsSecret(s), $"synced: {s}");
        foreach (var (ip, ok) in new[] { ("100.64.0.1", true), ("100.127.255.254", true), ("100.63.0.1", false), ("100.128.0.1", false), ("192.168.1.5", false), ("10.0.0.1", false), ("127.0.0.1", false) })
            check(Tailscale.InRange(IPAddress.Parse(ip)) == ok, $"Tailscale range: {ip} {(ok ? "in" : "out")}");

        // A database being written (changes only in its write-ahead log) copies whole, and hashes the same as its copy.
        var folder = Path.Combine(scratch, "files", ".x_data");
        Directory.CreateDirectory(folder);
        var db = Path.Combine(folder, "x.db");
        using (WinSqlite.HoldOpen(db, "PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0; CREATE TABLE t(v); INSERT INTO t VALUES('in the log');"))
        {
            check(new FileInfo(db + "-wal").Length > 0, "test database has changes in its write-ahead log");
            var copy = Path.Combine(scratch, "copy.db");
            WinSqlite.Backup(db, copy);
            check(WinSqlite.Scalar(copy, "SELECT v FROM t") == "in the log", "a copy includes the write-ahead log");
            var tmp = Path.Combine(scratch, "tmp");
            var before = LinkData.Measure(folder, tmp).Hash;
            var other = Path.Combine(scratch, "files2", ".x_data");
            Directory.CreateDirectory(other);
            File.Copy(copy, Path.Combine(other, "x.db"));
            check(before == LinkData.Measure(other, tmp).Hash, "a copy hashes the same as the original");
        }
        check(LinkData.List(folder).Files.Count == 1, "-wal and -shm files aren't listed");
    }

    static async Task Pairing(Pc a, Pc b, Action<bool, string> check)
    {
        async Task<string?> Try(string code)
        {
            try { await b.Node.PairWith("127.0.0.1", a.Node.ListenPort, code).ConfigureAwait(false); return null; }
            catch (IOException ex) { return ex.Message; }
        }
        static string Wrong(string code) => code == "000000" ? "000001" : "000000";

        check(await Try("123456").ConfigureAwait(false) is { } none && none.Contains("No pairing code"), "no code active: refused");
        var code = a.Node.NewCode();
        check(await Try(Wrong(code)).ConfigureAwait(false) is { } w && w.Contains("4 tries left"), "wrong code: refused, tries counted");
        for (int i = 0; i < 4; i++) await Try(Wrong(code)).ConfigureAwait(false);
        check(await Try(code).ConfigureAwait(false) != null, "right code after 5 wrong ones: refused");
        code = a.Node.NewCode();
        a.Node.Now = () => DateTime.UtcNow.AddMinutes(11);
        check(await Try(code).ConfigureAwait(false) is { } e && e.Contains("expired"), "code runs out after 10 minutes");
        a.Node.Now = () => DateTime.UtcNow;
        code = a.Node.NewCode();
        check(await Try(code).ConfigureAwait(false) == null && a.Node.Peers.Count == 1 && b.Node.Peers.Count == 1, "right code pairs both ends");
        check(a.Peer.Name == "PC-B" && b.Peer.Name == "PC-A", "each end knows the other's name");
        check(await Try(code).ConfigureAwait(false) != null, "a code works once");
        check(a.Peer.TheirKeyHash != b.Peer.TheirKeyHash, "each direction has its own key");
        var saved = File.ReadAllText(Path.Combine(a.Root, "local", "link.json"));
        check(!saved.Contains(KeyOf(a)) && !saved.Contains(KeyOf(b)), "no plain key in link.json");
        bool refused = false;
        try { await b.Node.PairWith("192.168.1.1", 1, "123456").ConfigureAwait(false); } catch (IOException) { refused = true; }
        check(refused, "won't contact an address outside the allowed network");
        foreach (var ip in new[] { "0.0.0.0", "192.168.1.5" })
        {
            bool no = false;
            using var n = new LinkNode(Path.Combine(a.Root, "listen"), "test", () => Task.FromResult<IReadOnlyList<LinkModule>>([]));
            try { n.Listen(IPAddress.Parse(ip), 0); } catch (InvalidOperationException) { no = true; }
            check(no, $"won't listen on {ip}");
        }
    }

    static async Task Http(Pc a, Pc b, Action<bool, string> check)
    {
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        string origin = $"http://127.0.0.1:{a.Node.ListenPort}";
        async Task<int> Status(string path, string? key, string? host = null, string? originHeader = null)
        {
            using var r = new HttpRequestMessage(HttpMethod.Get, origin + path);
            if (key != null) r.Headers.Add(LinkNode.KeyHeader, key);
            if (host != null) r.Headers.Host = host;
            if (originHeader != null) r.Headers.Add("Origin", originHeader);
            using var resp = await http.SendAsync(r).ConfigureAwait(false);
            return (int)resp.StatusCode;
        }
        var good = KeyOf(b);
        var wrong = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        a.Write("alpha", "seed"); // so there's something to refuse
        check(await Status("/link/hello", good).ConfigureAwait(false) == 200, "right key: hello answers");
        foreach (var path in new[] { "/link/hello", "/link/data/alpha", "/link/ollama/api/tags" })
        {
            check(await Status(path, null).ConfigureAwait(false) == 401, $"no key: {path} refused");
            check(await Status(path, wrong).ConfigureAwait(false) == 401, $"wrong key: {path} refused");
        }
        check(await Status("/link/hello", good, host: "evil.example").ConfigureAwait(false) == 403, "another host name: refused");
        check(await Status("/link/hello", good, originHeader: "http://evil.example").ConfigureAwait(false) == 403, "a request from a web page: refused");
        check(await Status("/link/data/..%2f..%2fsecret", good).ConfigureAwait(false) == 404, "odd module name: refused");
        check(await Status("/link/data/nightshift", good).ConfigureAwait(false) == 404, "a module that doesn't sync: refused");
        check(await Status("/", good).ConfigureAwait(false) == 404, "unknown path: refused");

        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, a.Node.ListenPort).ConfigureAwait(false);
        await tcp.GetStream().WriteAsync(Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\nX: " + new string('a', 20_000))).ConfigureAwait(false);
        using var reader = new StreamReader(tcp.GetStream());
        check((await reader.ReadLineAsync().ConfigureAwait(false))?.Contains("431") == true, "oversized headers: refused");
        LinkData.DeleteFolder(a.Data("alpha"));
    }

    /// <summary>The key a PC presents, read the way the node does.</summary>
    static string KeyOf(Pc pc)
    {
        pc.Node.Update(s => s.OllamaFrom = pc.Peer.Id);
        var key = pc.Node.RemoteOllama()!.Value.Key;
        pc.Node.Update(s => s.OllamaFrom = "");
        return key;
    }

    static async Task Syncing(Pc a, Pc b, Action<bool, string> check)
    {
        // First sync: A has data, B has none.
        a.Write("alpha", "one");
        File.WriteAllText(Path.Combine(a.Data("alpha"), "notes.txt"), "plain file");
        File.WriteAllText(Path.Combine(a.Data("alpha"), ".env"), "A_SECRET=1");
        Directory.CreateDirectory(Path.Combine(a.Data("alpha"), "sub"));
        File.WriteAllText(Path.Combine(a.Data("alpha"), "sub", "server.key"), "A KEY");
        var first = await b.Open("alpha").ConfigureAwait(false);
        check(first is { Kind: LinkOutcomeKind.NeedsChoice, Compare: LinkCompare.FirstSync } && b.Read("alpha") == null, "first sync: asks, copies nothing by itself");
        check(LinkNode.Suggest(first.Ours!, first.Theirs!) == LinkChoice.TakeTheirs, "first sync: suggests the side that has data");
        var (rows, _) = await b.Node.Review(b.Peer).ConfigureAwait(false);
        check(rows.Any(r => r.Module.Id == "alpha" && r.Ours.Version == 0 && r.Theirs is { Version: 1, Bytes: > 0 }) && b.Read("alpha") == null, "review shows both sides without copying");
        check((await b.Node.Resolve(b.Peer, "alpha", LinkChoice.TakeTheirs).ConfigureAwait(false)).Kind == LinkOutcomeKind.Received && b.Read("alpha") == "one", "first sync: takes the other PC's when told to");
        check(File.ReadAllText(Path.Combine(b.Data("alpha"), "notes.txt")) == "plain file", "plain files come too");
        check(!File.Exists(Path.Combine(b.Data("alpha"), ".env")) && !File.Exists(Path.Combine(b.Data("alpha"), "sub", "server.key")), "secret files stay behind");
        check(b.Meta("alpha") is { Version: 1, LastPc: "PC-A" }, "the version and who made it come along");
        check((await b.Open("alpha").ConfigureAwait(false)).Kind == LinkOutcomeKind.UpToDate && b.Meta("alpha").Version == 1, "opening without changes: up to date, same version");

        // Newer on A.
        File.WriteAllText(Path.Combine(b.Data("alpha"), ".env"), "B_SECRET=1");
        await a.Use("alpha", "two").ConfigureAwait(false);
        check(a.Meta("alpha").Version == 2, "a change makes a new version when the module stops");
        check((await b.Open("alpha").ConfigureAwait(false)).Kind == LinkOutcomeKind.Received && b.Read("alpha") == "two", "pull: newer data arrives on opening");
        check(File.ReadAllText(Path.Combine(b.Data("alpha"), ".env")) == "B_SECRET=1", "pull: this PC's own secret files are kept");
        check(b.Node.Backups("alpha").Count == 1, "pull: the replaced copy was backed up");
        using (var z = ZipFile.OpenRead(b.Node.Backups("alpha")[0].FullName))
            check(z.Entries.All(e => !LinkData.IsSecret(e.FullName)) && z.Entries.Any(e => e.FullName == "data/alpha.sqlite3"), "the backup has the data and no secrets");
        // And back the other way, twice, with no false conflicts.
        await b.Use("alpha", "three").ConfigureAwait(false);
        check((await a.Open("alpha").ConfigureAwait(false)).Kind == LinkOutcomeKind.Received && a.Read("alpha") == "three", "pull works in the other direction");
        await a.Use("alpha", "four").ConfigureAwait(false);
        await a.Use("alpha", "five").ConfigureAwait(false);
        check((await b.Open("alpha").ConfigureAwait(false)).Kind == LinkOutcomeKind.Received && b.Read("alpha") == "five", "several changes on one side aren't a conflict");

        // Open on the other PC.
        await a.Use("alpha", "six").ConfigureAwait(false);
        a.Running.Add("alpha");
        check((await b.Open("alpha").ConfigureAwait(false)).Kind == LinkOutcomeKind.OpenThere && b.Read("alpha") == "five", "open on the other PC: nothing fetched");
        using (var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }))
        using (var r = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{a.Node.ListenPort}/link/data/alpha"))
        {
            r.Headers.Add(LinkNode.KeyHeader, KeyOf(b));
            using var resp = await http.SendAsync(r).ConfigureAwait(false);
            check((int)resp.StatusCode == 409, "open on the other PC: it refuses to send");
        }
        a.Running.Clear();
        await b.Open("alpha").ConfigureAwait(false);
        check(b.Read("alpha") == "six", "closed there again: fetched");

        // Changed on both.
        await a.Node.NoteStopped("alpha").ConfigureAwait(false);
        a.Write("alpha", "A side");
        b.Write("alpha", "B side");
        var c = await b.Open("alpha").ConfigureAwait(false);
        check(c is { Kind: LinkOutcomeKind.NeedsChoice, Compare: LinkCompare.Conflict } && b.Read("alpha") == "B side" && a.Read("alpha") == "A side", "conflict: nothing overwritten, choice needed");
        check((await b.Open("alpha", LinkChoice.Later).ConfigureAwait(false)).Kind == LinkOutcomeKind.NeedsChoice && b.Read("alpha") == "B side", "conflict: decide later keeps this PC's");
        await b.Open("alpha", LinkChoice.KeepOurs).ConfigureAwait(false);
        check(b.Read("alpha") == "B side" && b.Node.Backups("alpha").Any(f => f.Name.Contains("-from-PC-A")), "conflict: keep this PC's, the other copy is in the backups");
        check((await a.Open("alpha").ConfigureAwait(false)).Kind == LinkOutcomeKind.Received && a.Read("alpha") == "B side", "conflict: the other PC then takes the kept copy without asking");
        a.Write("alpha", "A again");
        b.Write("alpha", "B again");
        await b.Open("alpha", LinkChoice.TakeTheirs).ConfigureAwait(false);
        check(b.Read("alpha") == "A again", "conflict: take the other PC's");
        check((await a.Open("alpha").ConfigureAwait(false)).Kind == LinkOutcomeKind.UpToDate && (await b.Open("alpha").ConfigureAwait(false)).Kind == LinkOutcomeKind.UpToDate, "after a choice both are up to date");

        // Backups rotate, and one can be put back.
        for (int i = 0; i < 7; i++)
        {
            await a.Use("alpha", "round " + i).ConfigureAwait(false);
            await b.Open("alpha").ConfigureAwait(false);
        }
        var backups = b.Node.Backups("alpha");
        check(backups.Count == LinkData.KeepBackups, $"backups: only the last {LinkData.KeepBackups} are kept");
        await b.Node.RestoreBackup("alpha", backups[^1].FullName).ConfigureAwait(false);
        check(b.Read("alpha") == "round 1", $"backups: the oldest one kept restores (\"{b.Read("alpha")}\")");
        check((await a.Open("alpha").ConfigureAwait(false)).Kind == LinkOutcomeKind.Received && a.Read("alpha") == "round 1", "a restored backup counts as the newest copy");

        // An emptied folder must not spread.
        LinkData.DeleteFolder(a.Data("alpha"));
        Directory.CreateDirectory(a.Data("alpha"));
        check((await b.Open("alpha").ConfigureAwait(false)).Kind == LinkOutcomeKind.UpToDate && b.Read("alpha") == "round 1", "an emptied folder on one PC doesn't empty the other");
        await a.Open("alpha").ConfigureAwait(false);
        check(a.Read("alpha") == "round 1", "an emptied folder is filled again from the other PC");

        // Left half-way through a swap (Orpheus was killed): the folder is put back.
        var parked = Path.Combine(b.Root, "local", "link-work", "alpha", "old", ".alpha_data");
        Directory.CreateDirectory(Path.GetDirectoryName(parked)!);
        Directory.Move(b.Data("alpha"), parked);
        await b.Open("alpha").ConfigureAwait(false);
        check(b.Read("alpha") == "round 1" && !Directory.Exists(parked), "a swap cut short is undone on the next start");

        // Something else has the database open here.
        await a.Use("alpha", "while busy").ConfigureAwait(false);
        using (WinSqlite.HoldOpen(b.Db("alpha"), "SELECT v FROM t"))
        {
            var busy = await b.Open("alpha").ConfigureAwait(false);
            check(busy.Kind == LinkOutcomeKind.Failed && busy.Detail.Contains("in use"), $"database in use by another program: not replaced ({busy.Detail})");
        }
        check(b.Read("alpha") == "round 1" && (await b.Open("alpha").ConfigureAwait(false)).Kind == LinkOutcomeKind.Received && b.Read("alpha") == "while busy", "and fetched once it's free");

        // Two different databases that never synced: the suggestion isn't a tiny new one over a big old one.
        check(LinkNode.Suggest(new CopyInfo { Version = 1, Bytes = 20_000, Modified = DateTime.UtcNow }, new CopyInfo { Version = 1, Bytes = 5_000_000, Modified = DateTime.UtcNow.AddDays(-30) }) == LinkChoice.Later,
            "first sync: a small newer copy isn't suggested over a big older one");
        // The same data on both already (moved by hand earlier).
        a.Write("beta", "same");
        Directory.CreateDirectory(b.Data("beta"));
        File.Copy(a.Db("beta"), b.Db("beta"));
        check((await b.Open("beta").ConfigureAwait(false)).Kind == LinkOutcomeKind.UpToDate, "identical data on both: no question asked");
        await a.Use("beta", "newer").ConfigureAwait(false);
        check((await b.Open("beta").ConfigureAwait(false)).Kind == LinkOutcomeKind.Received && b.Read("beta") == "newer", "and later changes are pulled");
        // Switched off for one module.
        b.Node.Update(s => s.Sync["beta"] = false);
        await a.Use("beta", "newest").ConfigureAwait(false);
        check((await b.Open("beta").ConfigureAwait(false)).Kind == LinkOutcomeKind.Off && b.Read("beta") == "newer", "sync off for a module: left alone");
        check(new[] { "guardian", "privacy", "nightshift" }.All(m => !LinkNode.SyncsByDefault(m)) && LinkNode.SyncsByDefault("finigan"), "every module syncs by default except Night Shift, Guardian and Privacy");
        b.Node.Update(s => s.Sync["nightshift"] = s.Sync["guardian"] = true);
        check(b.Node.Syncs("guardian") && !b.Node.Syncs("nightshift"), "Guardian can be switched on; Night Shift's folder is never copied, even if link.json says so");
        check(b.Node.Log.Any(l => l is { What: "received", Bytes: > 0 }) && a.Node.Log.Any(l => l is { What: "sent", Bytes: > 0 }), "transfers are logged on both ends");
    }

    /// <summary>A stand-in for PC-A that answers hello truthfully but sends whatever the test gives it.</summary>
    static async Task BadCopies(Pc a, Pc b, Action<bool, string> check)
    {
        await a.Use("gamma", "good").ConfigureAwait(false);
        await b.Open("gamma", LinkChoice.TakeTheirs).ConfigureAwait(false);
        await a.Use("gamma", "better").ConfigureAwait(false);
        check(b.Read("gamma") == "good", "bad copies: set up");

        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        async Task<byte[]> FromA(string path)
        {
            using var r = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{a.Node.ListenPort}{path}");
            r.Headers.Add(LinkNode.KeyHeader, KeyOf(b));
            using var resp = await http.SendAsync(r).ConfigureAwait(false);
            return await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
        }
        var real = await FromA("/link/data/gamma").ConfigureAwait(false);
        var hello = await FromA("/link/hello").ConfigureAwait(false);
        byte[] data = [];
        using var fake = new LinkHttpServer(IPAddress.Loopback, _ => true, (r, _) =>
        {
            var body = r.Path == "/link/hello" ? hello : data;
            return Task.FromResult(new LinkResponse { Length = body.Length, Write = (s, ct) => s.WriteAsync(body, ct).AsTask() });
        });
        fake.Start(0);
        int port = b.Peer.Port;
        b.Node.Update(_ => b.Peer.Port = fake.Port);
        int backups = b.Node.Backups("gamma").Count;

        async Task Refused(string what, byte[] bytes)
        {
            data = bytes;
            var o = await b.Open("gamma").ConfigureAwait(false);
            bool clean = !Directory.Exists(Path.Combine(b.Root, "local", "link-work", "gamma", "new"));
            check(o.Kind == LinkOutcomeKind.Failed && b.Read("gamma") == "good" && clean && b.Node.Backups("gamma").Count == backups, $"{what}: refused, this PC's copy untouched ({o.Detail})");
        }

        await Refused("cut-off zip", real[..(real.Length / 2)]).ConfigureAwait(false);
        await Refused("not a zip", Encoding.UTF8.GetBytes("<html>hello</html>")).ConfigureAwait(false);
        await Refused("a changed byte", Repack(real, (name, bytes) => { if (name.EndsWith(".sqlite3", StringComparison.Ordinal)) bytes[^1] ^= 1; return bytes; })).ConfigureAwait(false);
        // Checksums all right, but the database itself is broken.
        await Refused("a broken database", Repack(real, (name, bytes) => { if (name.EndsWith(".sqlite3", StringComparison.Ordinal)) bytes.AsSpan(4096, Math.Min(2000, bytes.Length - 4096)).Fill(0x5A); return bytes; }, resign: true)).ConfigureAwait(false);
        foreach (var evil in new[] { "../../evil.txt", "C:/evil.txt", ".env", "sub/../../../evil.txt", "x.txt:stream", ".orpheus-link.json", "nul" })
            await Refused($"a file called {evil}", Repack(real, (_, bytes) => bytes, resign: true, add: evil)).ConfigureAwait(false);
        check(Directory.GetFiles(b.Root, "evil*", SearchOption.AllDirectories).Length == 0, "nothing written outside the data folder");

        data = real;
        check((await b.Open("gamma").ConfigureAwait(false)).Kind == LinkOutcomeKind.Received && b.Read("gamma") == "better", "and the good copy is accepted");
        b.Node.Update(_ => b.Peer.Port = port);
    }

    /// <summary>Rewrites a snapshot, changing files, optionally with its checksums made to match again.</summary>
    static byte[] Repack(byte[] zip, Func<string, byte[], byte[]> change, bool resign = false, string? add = null)
    {
        var files = new Dictionary<string, byte[]>();
        using (var z = new ZipArchive(new MemoryStream(zip)))
            foreach (var e in z.Entries)
            {
                var ms = new MemoryStream();
                using (var s = e.Open()) s.CopyTo(ms);
                files[e.FullName] = e.FullName == "meta.json" ? ms.ToArray() : change(e.FullName, ms.ToArray());
            }
        if (add != null) files["data/" + add] = "evil"u8.ToArray();
        if (resign)
        {
            var meta = JsonSerializer.Deserialize<SnapshotMeta>(files["meta.json"], LinkData.Json)!;
            var tmp = Path.GetTempFileName();
            meta.Files = files.Where(f => f.Key != "meta.json").Select(f =>
            {
                File.WriteAllBytes(tmp, f.Value);
                return new SnapshotFile { Path = f.Key["data/".Length..], Size = f.Value.Length, Sha = LinkData.HashFile(tmp), Modified = DateTime.UtcNow };
            }).ToList();
            File.Delete(tmp);
            meta.Hash = LinkData.CombineHash(meta.Files.Select(f => (f.Path, f.Sha)));
            files["meta.json"] = JsonSerializer.SerializeToUtf8Bytes(meta, LinkData.Json);
        }
        var o = new MemoryStream();
        using (var z = new ZipArchive(o, ZipArchiveMode.Create, true))
            foreach (var (name, bytes) in files)
                using (var s = z.CreateEntry(name).Open()) s.Write(bytes);
        return o.ToArray();
    }

    static async Task SharingOllama(Pc a, Pc b, Action<bool, string> check)
    {
        var seen = new List<string>();
        using var ollama = new LinkHttpServer(IPAddress.Loopback, _ => true, async (r, ct) =>
        {
            seen.Add($"{r.Method} {r.Path} {Encoding.UTF8.GetString(await r.ReadBody(1000, ct).ConfigureAwait(false))}");
            return new LinkResponse { ContentType = "application/x-ndjson", Write = async (s, c) =>
            {
                await s.WriteAsync("{\"n\":1}\n"u8.ToArray(), c).ConfigureAwait(false);
                await s.WriteAsync("{\"done\":true}\n"u8.ToArray(), c).ConfigureAwait(false);
            } };
        });
        ollama.Start(0);
        a.Node.OllamaBase = new Uri($"http://127.0.0.1:{ollama.Port}");
        b.Node.Update(s => s.OllamaFrom = b.Peer.Id);
        var (origin, key) = b.Node.RemoteOllama()!.Value;
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        async Task<(int, string)> Call(HttpMethod m, string path, string? body = null)
        {
            using var r = new HttpRequestMessage(m, origin + path);
            r.Headers.Add(LinkNode.KeyHeader, key);
            if (body != null) r.Content = new StringContent(body, Encoding.UTF8, "application/json");
            using var resp = await http.SendAsync(r).ConfigureAwait(false);
            return ((int)resp.StatusCode, await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
        }
        check((await Call(HttpMethod.Get, "/api/tags").ConfigureAwait(false)).Item1 == 403 && seen.Count == 0, "Ollama sharing is off by default");
        a.Node.Update(s => s.ShareOllama = true);
        check((await Call(HttpMethod.Get, "/api/tags").ConfigureAwait(false)).Item1 == 200, "sharing on: model list");
        var chat = await Call(HttpMethod.Post, "/api/chat", "{\"model\":\"m\"}").ConfigureAwait(false);
        check(chat is (200, "{\"n\":1}\n{\"done\":true}\n") && seen[^1] == "POST /api/chat {\"model\":\"m\"}", "sharing on: a chat goes through and streams back");
        // Night Shift sends its key as a bearer token, and that key opens nothing but the models.
        var (nsAddress, nsKey) = b.Node.ForNightShift(b.Peer)!.Value;
        async Task<int> Bearer(string url)
        {
            using var r = new HttpRequestMessage(HttpMethod.Get, url);
            r.Headers.TryAddWithoutValidation("Authorization", "Bearer " + nsKey);
            using var resp = await http.SendAsync(r).ConfigureAwait(false);
            return (int)resp.StatusCode;
        }
        var root = nsAddress[..^"/link/ollama".Length];
        check(nsKey != key && await Bearer(nsAddress + "/api/tags").ConfigureAwait(false) == 200, "Night Shift's key: model list");
        foreach (var path in new[] { "/link/hello", "/link/state", "/link/data/alpha", "/link/ollamax/api/tags" })
            check(await Bearer(root + path).ConfigureAwait(false) == 401, $"Night Shift's key: {path} refused");
        a.Node.Update(s => s.ShareOllama = false);
        check(await Bearer(nsAddress + "/api/tags").ConfigureAwait(false) == 403, "Night Shift's key: nothing once sharing is off");
        a.Node.Update(s => s.ShareOllama = true);

        int before = seen.Count;
        foreach (var (m, path) in new[] { (HttpMethod.Delete, "/api/delete"), (HttpMethod.Post, "/api/pull"), (HttpMethod.Post, "/api/push"), (HttpMethod.Post, "/api/create"), (HttpMethod.Post, "/api/copy"), (HttpMethod.Get, "/api/../x"), (HttpMethod.Post, "/v1/chat/completions"), (HttpMethod.Post, "/api/tags") })
            check((await Call(m, path, m == HttpMethod.Get ? null : "{}").ConfigureAwait(false)).Item1 is 403 or 404, $"sharing on: {m} {path} refused");
        check(seen.Count == before, "none of those reached Ollama");
        b.Node.Update(s => s.OllamaFrom = "");
    }

    /// <summary>A pretend Night Shift: a job list in the shape `nightshift list --json` prints, whose jobs can be held.</summary>
    sealed class Queue
    {
        public readonly JsonArray Jobs = new();
        public readonly List<string> Told = new();
        public bool CanHold = true;
        public Action? AfterRead;

        public Queue(Pc pc)
        {
            pc.Node.OwnJobs = () =>
            {
                var read = LinkJobs.Read((JsonArray)Jobs.DeepClone(), DateTimeOffset.UtcNow);
                AfterRead?.Invoke();
                return Task.FromResult<List<LinkJob>?>(read);
            };
            pc.Node.HoldJob = id =>
            {
                if (!CanHold || Status(id) != "queued") return Task.FromResult(false);
                Set(id, "idea");
                return Task.FromResult(true);
            };
            pc.Node.JobClashed += (j, _, clash, held) => Told.Add($"{j.Id} {clash} {held}");
        }

        public JsonObject Job(long id) => Jobs.OfType<JsonObject>().First(j => (long)j["id"]! == id);
        public string Status(long id) => (string)Job(id)["status"]!;
        public void Set(long id, string status) => Job(id)["status"] = status;

        public void Add(long id, string title, string status, long created, string project = @"C:\Code\Finigan", string kind = "task", string? text = null, long finished = 0) => Jobs.Add(new JsonObject
        {
            ["id"] = id, ["title"] = title, ["status"] = status, ["created_at"] = created, ["finished_at"] = finished == 0 ? null : finished, ["repo"] = project,
            ["kind"] = kind, ["kind_name"] = "build", ["prompt"] = "A PRIVATE PROMPT", ["progress"] = "Step 3", ["local"] = text == null ? null : new JsonObject { ["text"] = text },
        });
    }

    static async Task NightShiftJobs(Pc a, Pc b, Action<bool, string> check)
    {
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        async Task<(int Status, string Body)> AskA(string? key)
        {
            using var r = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{a.Node.ListenPort}/link/nightshift/jobs");
            if (key != null) r.Headers.Add(LinkNode.KeyHeader, key);
            using var resp = await http.SendAsync(r).ConfigureAwait(false);
            return ((int)resp.StatusCode, await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
        }
        async Task Both() { await a.Node.SyncJobs().ConfigureAwait(false); await b.Node.SyncJobs().ConfigureAwait(false); }

        check((await AskA(KeyOf(b)).ConfigureAwait(false)).Status == 503, "jobs: no Night Shift on that PC says so");
        var (qa, qb) = (new Queue(a), new Queue(b));
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        qa.Add(1, "Dark mode", "running", now - 900);
        qa.Add(2, "Only on A", "queued", now - 800);
        qa.Add(3, "Just an idea", "idea", now - 800);
        qa.Add(4, "Given away", "sent", now - 800);
        check((await AskA(null).ConfigureAwait(false)).Status == 401, "jobs: no key, refused");
        var (code, body) = await AskA(KeyOf(b)).ConfigureAwait(false);
        check(code == 200 && body.Contains("Dark mode") && !body.Contains("PRIVATE") && !body.Contains("Code") && !body.Contains("Just an idea") && !body.Contains("Given away"),
            "jobs: running and waiting ones are shared, without prompts, paths, ideas or sent jobs");

        // Running on A, waiting on B (typed a little differently, in a projects folder elsewhere).
        qb.Add(11, "dark  mode!", "queued", now - 1000, @"D:\Work\finigan\");
        qb.Add(12, "Dark mode", "queued", now - 1000, @"C:\Code\Quizzler");
        qb.Add(13, "Only on B", "queued", now - 1000);
        await Both().ConfigureAwait(false);
        check(qb.Status(11) == "idea" && qa.Status(1) == "running" && qb.Told.SequenceEqual(["11 StartedThere True"]), "same job started on A: B holds its copy and says so once");
        check(qb.Status(12) == "queued" && qb.Status(13) == "queued" && qa.Status(2) == "queued", "the same title in another project, and other jobs, are left alone");
        check(b.Node.OtherJobs is [{ Problem: "" } seen] && seen.Jobs.Count == 2 && seen.Jobs[0] is { Status: "running", Progress: "Step 3" }, "B sees A's running and waiting jobs");
        qa.Set(2, "running");
        await b.Node.SyncJobs().ConfigureAwait(false);
        check(b.Node.OtherJobs[0].Jobs.Count(j => j.Status == "running") == 2, "a job that starts on A shows as running on B");
        qb.Set(11, "queued");
        await Both().ConfigureAwait(false);
        check(qb.Status(11) == "queued", "queued again by hand after being held: left alone");

        // Waiting on both: one stays, whichever PC looks first and even if both look at once.
        for (int round = 0; round < 3; round++)
        {
            long id = 20 + round;
            qa.Add(id, $"On both {round}", "queued", now - 500 + (round == 1 ? 50 : 0));
            qb.Add(id, $"On both {round}", "queued", now - 500 + (round == 0 ? 50 : 0));
            if (round == 1) { await b.Node.SyncJobs().ConfigureAwait(false); await a.Node.SyncJobs().ConfigureAwait(false); }
            else await Task.WhenAll(a.Node.SyncJobs(), b.Node.SyncJobs()).ConfigureAwait(false);
            await Both().ConfigureAwait(false);
            var left = (qa.Status(id), qb.Status(id));
            check(round switch { 0 => left == ("queued", "idea"), 1 => left == ("idea", "queued"), _ => left is ("queued", "idea") or ("idea", "queued") },
                $"waiting on both ({(round == 0 ? "A's is older" : round == 1 ? "B's is older" : "same second")}): exactly one stays");
        }

        // Done on A while B couldn't see it; and an old one from before B's was queued.
        qa.Add(30, "Finished meanwhile", "done", now - 700, finished: now - 60);
        qb.Add(30, "Finished meanwhile", "queued", now - 600);
        qa.Add(31, "Weekly tidy", "done", now - 90_000, finished: now - 80_000);
        qb.Add(31, "Weekly tidy", "queued", now - 600);
        await Both().ConfigureAwait(false);
        check(qb.Status(30) == "idea" && qb.Status(31) == "queued", "done there since it was queued here: held; done long before: runs");

        // Local jobs share titles, so their text counts; Night Shift's own upkeep and follow-ups never match.
        qa.Add(40, "Summarise notes", "running", now - 400, "", "local", "Monday");
        qb.Add(40, "Summarise notes", "queued", now - 300, "", "local", "Tuesday");
        qb.Add(41, "Summarise notes", "queued", now - 300, "", "local", "Monday");
        qa.Add(42, "Check which ideas are still needed", "running", now - 400);
        qb.Add(42, "Check which ideas are still needed", "queued", now - 300);
        qa.Add(43, "Revise: a choice", "running", now - 400, kind: "revise");
        qb.Add(43, "Revise: a choice", "queued", now - 300, kind: "revise");
        await Both().ConfigureAwait(false);
        check((qb.Status(40), qb.Status(41)) == ("queued", "idea"), "local jobs match only with the same text");
        check(qb.Status(42) == "queued" && qb.Status(43) == "queued", "upkeep jobs and follow-ups are left alone");

        // A job being sent from A to B: B read its queue after it arrived, so A must already show it as sent.
        qa.Add(50, "Handed over", "queued", now - 200);
        qb.AfterRead = () => { qb.AfterRead = null; qa.Set(50, "sent"); qb.Add(50, "Handed over", "queued", now); };
        await b.Node.SyncJobs().ConfigureAwait(false);
        await Both().ConfigureAwait(false);
        check(qb.Status(50) == "queued", "a job sent from A to B isn't held on B");

        // Running on both, and one that can't be held: said once each.
        qa.Add(60, "Too late", "running", now - 100);
        qb.Add(60, "Too late", "running", now - 100);
        qa.Add(61, "Stuck", "running", now - 100);
        qb.Add(61, "Stuck", "queued", now - 100);
        qb.CanHold = false;
        await Both().ConfigureAwait(false);
        await Both().ConfigureAwait(false);
        check(qb.Told.Count(t => t == "60 RunningOnBoth False") == 1 && qb.Status(60) == "running", "running on both: said once, neither stopped");
        check(qb.Told.Count(t => t == "61 StartedThere False") == 1, "can't be held yet: said once");
        qb.CanHold = true;
        await b.Node.SyncJobs().ConfigureAwait(false);
        check(qb.Status(61) == "idea", "and held as soon as it can be");

        // Sharing off, and unreachable.
        a.Node.Update(s => s.ShareJobs = false);
        qa.Add(70, "Not shared", "running", now - 100);
        qb.Add(70, "Not shared", "queued", now - 100);
        await Both().ConfigureAwait(false);
        check((await AskA(KeyOf(b)).ConfigureAwait(false)).Status == 403 && b.Node.OtherJobs[0].Problem.Contains("isn't sharing") && qb.Status(70) == "queued", "sharing off on A: refused, nothing held on B");
        check(a.Node.OtherJobs.Count == 0, "sharing off: this PC shows nothing either");
        a.Node.Update(s => s.ShareJobs = true);
        int port = b.Peer.Port;
        a.Node.StopListening();
        await b.Node.SyncJobs().ConfigureAwait(false);
        check(b.Node.OtherJobs[0] is { Problem.Length: > 0, Jobs.Count: > 0 } && qb.Status(70) == "queued", "A offline: its last known jobs are shown as such, nothing held");
        a.Node.Listen(IPAddress.Loopback, port);
        await b.Node.SyncJobs().ConfigureAwait(false);
        check(b.Node.OtherJobs[0].Problem == "" && qb.Status(70) == "idea", "A back: caught up");
        check(File.ReadAllText(Path.Combine(b.Root, "local", "link.json")).Contains("\"held_jobs\""), "held jobs are remembered across restarts");
    }

    /// <summary>A module stops on one PC, which tells the other, which fetches without anyone opening anything.</summary>
    static async Task Prefetching(Pc a, Pc b, Action<bool, string> check)
    {
        var heard = new List<(string Module, LinkOutcome Outcome)>();
        void Heard(LinkModule m, LinkOutcome o) { lock (heard) heard.Add((m.Id, o)); }
        b.Node.Prefetched += Heard;
        async Task Change(Pc pc, string id, string value)
        {
            pc.Write(id, value);
            await pc.Node.StoppedAndTell(id).ConfigureAwait(false);
        }

        await a.Use("epsilon", "one").ConfigureAwait(false);
        await b.Open("epsilon", LinkChoice.TakeTheirs).ConfigureAwait(false);
        int backups = b.Node.Backups("epsilon").Count;
        await Change(a, "epsilon", "two").ConfigureAwait(false);
        check(b.Read("epsilon") == "two", "prefetch: the change has arrived by the time the sender is done, without opening the module");
        check(b.Node.Backups("epsilon").Count == backups + 1 && heard is [("epsilon", { Kind: LinkOutcomeKind.Received })], "prefetch: backed up first, and reported");
        await a.Node.StoppedAndTell("epsilon").ConfigureAwait(false);
        check(heard.Count == 1, "prefetch: nothing new, nothing sent");
        check((await b.Open("epsilon").ConfigureAwait(false)).Kind == LinkOutcomeKind.UpToDate, "prefetch: opening then finds it up to date");

        // Only a key from pairing gets a message through.
        a.Write("epsilon", "three");
        await a.Node.NoteStopped("epsilon").ConfigureAwait(false);
        using (var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }))
        {
            async Task<int> Post(string? key, HttpMethod? method = null)
            {
                using var r = new HttpRequestMessage(method ?? HttpMethod.Post, $"http://127.0.0.1:{b.Node.ListenPort}/link/changed/epsilon");
                if (key != null) r.Headers.Add(LinkNode.KeyHeader, key);
                using var resp = await http.SendAsync(r).ConfigureAwait(false);
                return (int)resp.StatusCode;
            }
            check(await Post(null).ConfigureAwait(false) == 401, "prefetch: no key, refused");
            check(await Post(Convert.ToHexString(RandomNumberGenerator.GetBytes(32))).ConfigureAwait(false) == 401, "prefetch: wrong key, refused");
            check(await Post(KeyOf(b)).ConfigureAwait(false) == 401, "prefetch: that PC's own key, refused");
            check(await Post(KeyOf(a), HttpMethod.Get).ConfigureAwait(false) == 404, "prefetch: only as a POST");
            check(b.Read("epsilon") == "two" && heard.Count == 1, "prefetch: none of those fetched anything");
        }

        // Open here: left alone, and said again later.
        b.Running.Add("epsilon");
        await a.Node.StoppedAndTell("epsilon").ConfigureAwait(false);
        check(b.Read("epsilon") == "two" && heard.Count == 1, "prefetch: module running here, untouched");
        b.Running.Clear();
        await a.Node.TellAgain().ConfigureAwait(false);
        check(b.Read("epsilon") == "three", "prefetch: fetched once it's closed");

        // Open on the sender again: nothing to say yet.
        a.Running.Add("epsilon");
        a.Write("epsilon", "still open");
        await a.Node.StoppedAndTell("epsilon").ConfigureAwait(false);
        check(b.Read("epsilon") == "three", "prefetch: nothing sent while the module is running on the sender");
        a.Running.Clear();

        // Changed on both.
        b.Write("epsilon", "B side");
        var meta = b.Meta("epsilon");
        backups = b.Node.Backups("epsilon").Count;
        await Change(a, "epsilon", "A side").ConfigureAwait(false);
        check(b.Read("epsilon") == "B side" && a.Read("epsilon") == "A side" && heard[^1].Outcome is { Kind: LinkOutcomeKind.NeedsChoice, Compare: LinkCompare.Conflict },
            "prefetch: conflict, nothing overwritten on either PC");
        check(b.Node.Backups("epsilon").Count == backups && b.Meta("epsilon").SyncedFrom.SequenceEqual(meta.SyncedFrom), "prefetch: conflict leaves no backup and no new match");

        // Never matched.
        b.Write("zeta", "only on B");
        await Change(a, "zeta", "only on A").ConfigureAwait(false);
        check(b.Read("zeta") == "only on B" && heard[^1].Outcome is { Kind: LinkOutcomeKind.NeedsChoice, Compare: LinkCompare.FirstSync }, "prefetch: first sync, untouched");

        // The other PC is asleep.
        await b.Node.Resolve(b.Peer, "epsilon", LinkChoice.TakeTheirs).ConfigureAwait(false);
        int port = a.Peer.Port;
        b.Node.StopListening();
        await Change(a, "epsilon", "while asleep").ConfigureAwait(false);
        check(b.Read("epsilon") == "A side", "prefetch: other PC unreachable, the sender just carries on");
        b.Node.Listen(IPAddress.Loopback, port);
        await a.Node.TellAgain().ConfigureAwait(false);
        check(b.Read("epsilon") == "while asleep", "prefetch: arrives when it's back");

        // This PC's own link isn't up yet (Tailscale still connecting).
        int own = a.Node.ListenPort;
        a.Node.StopListening();
        await Change(a, "epsilon", "before Tailscale").ConfigureAwait(false);
        a.Node.Listen(IPAddress.Loopback, own);
        await a.Node.TellAgain().ConfigureAwait(false);
        check(b.Read("epsilon") == "before Tailscale", "prefetch: said once this PC's link is up");

        // Both PCs close a module at the same moment: neither waits on the other for good.
        await a.Use("delta", "start").ConfigureAwait(false);
        await b.Open("delta", LinkChoice.TakeTheirs).ConfigureAwait(false);
        a.Write("epsilon", "from A");
        b.Write("delta", "from B");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        await Task.WhenAll(a.Node.StoppedAndTell("epsilon"), b.Node.StoppedAndTell("delta")).ConfigureAwait(false);
        await a.Node.TellAgain().ConfigureAwait(false);
        await b.Node.TellAgain().ConfigureAwait(false);
        check(b.Read("epsilon") == "from A" && a.Read("delta") == "from B" && clock.Elapsed < TimeSpan.FromSeconds(10), $"prefetch: both directions at once ({clock.ElapsedMilliseconds} ms)");
        b.Node.Prefetched -= Heard;
    }

    static async Task Offline(Pc a, Pc b, Action<bool, string> check)
    {
        await a.Use("delta", "from A").ConfigureAwait(false);
        await b.Open("delta", LinkChoice.TakeTheirs).ConfigureAwait(false);
        await a.Use("delta", "missed").ConfigureAwait(false);
        a.Node.StopListening();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var o = await b.Open("delta").ConfigureAwait(false);
        check(o.Kind == LinkOutcomeKind.Offline && b.Read("delta") == "from A", $"other PC offline: opens with this PC's data ({clock.ElapsedMilliseconds} ms)");
        clock.Restart();
        await b.Open("delta", force: false).ConfigureAwait(false);
        check(clock.ElapsedMilliseconds < 1000, "other PC offline: the next module doesn't wait again");

        // Back, but this PC was removed there.
        a.Node.Listen(IPAddress.Loopback, b.Peer.Port);
        a.Node.RemovePeer(a.Peer.Id);
        LinkOutcome gone;
        try { gone = await b.Open("delta").ConfigureAwait(false); }
        catch (IOException) { gone = await b.Open("delta", force: false).ConfigureAwait(false); }
        check(gone.Kind == LinkOutcomeKind.Failed && gone.Detail.Contains("isn't paired") && b.Read("delta") == "from A", $"removed on the other PC: refused, data untouched ({gone.Kind}: {gone.Detail})");
    }
}
#endif
