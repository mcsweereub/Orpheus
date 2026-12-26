#if DEBUG
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Orpheus.Modules;
using Orpheus.Services;
using Orpheus.Services.Notes;

namespace Orpheus.Diagnostics;

/// <summary>
/// Orpheus.exe --notestest &lt;dir&gt; --data &lt;scratch&gt;: the notes folder shared with Obsidian, on made-up notes in
/// temporary folders. Writes notestest.txt; the exit code is 0 only if everything passed.
/// </summary>
public static class NotesTest
{
    const string Obsidian =
        "---\n" +
        "aliases:\n  - KT\n  - \"Kyoto: the plan\"\n" +
        "# a comment of mine\n" +
        "tags:\n  - Travel\n  - JapanTrip\n" +
        "cssclasses: [wide]\n" +
        "rating:   5\n" +
        "---\n" +
        "See [[Japan]] and [[Japan|the country]].\n\n" +
        "![[photo.png]]\n![[Ryokan#Rooms]]\n\n" +
        "> [!note] Title\n> Book early.\n\n\n" +
        "- [ ] Flights\n- [ ] Rail pass\n";

    public static async Task<bool> RunAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        var log = new List<string>();
        bool all = true;
        void Check(bool ok, string what)
        {
            all &= ok;
            log.Add((ok ? "pass  " : "FAIL  ") + what);
            File.WriteAllLines(Path.Combine(dir, "notestest.txt"), log);
        }
        if (!ConfigService.IsScratch) { Check(false, "run with --data <scratch folder>, so your settings aren't touched"); return false; }

        var work = Path.Combine(Path.GetTempPath(), "orpheus-notestest-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var cfg = ConfigService.Current.Notes;
            cfg.Folder = Path.Combine(work, "notes");
            cfg.Subfolder = ""; cfg.ObsidianVault = ""; cfg.Obsidian = false;
            NotesStore.Restart();
            string Full(string rel) => Path.Combine(NotesStore.Folder, rel);
            string Text(string rel) => File.ReadAllText(Full(rel));
            void Put(string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }
            (string, string) Save(string rel, string title, IEnumerable<string>? tags = null, string? body = null, string? loaded = null, string? folder = null)
            {
                var (path, version, _) = NotesStore.Save(rel, "", title, folder, tags, body, loadedBody: loaded);
                return (path, version);
            }

            // ---- writing changes only what was meant
            Put(Full("Trips/Kyoto.md"), Obsidian);
            var (read, _) = NotesStore.Read("Trips/Kyoto.md");
            Check(read.Title == "Kyoto" && read.Tags.SequenceEqual(["Travel", "JapanTrip"]), "reads an Obsidian note: file name as title, tag capitals kept");
            Save("Trips/Kyoto.md", read.Title, read.Tags, read.Body);
            Check(Text("Trips/Kyoto.md") == Obsidian, "saving what was read leaves the file byte for byte");

            NotesStore.Append("Trips/Kyoto.md", "Later", "More [[Nara]].", ["Deer", "travel"], "claude", new DateTime(2026, 12, 26));
            var expected = Obsidian.Replace("  - JapanTrip\n", "  - JapanTrip\n  - Deer\n").Replace("rating:   5\n", "rating:   5\nsources: [claude]\n")
                + "\n## Later\n*26 Dec 2026 · Claude* #Deer #travel\n\nMore [[Nara]].\n";
            Check(Text("Trips/Kyoto.md") == expected, "appending keeps unknown front matter, comments, links, embeds and callouts:\n" + Text("Trips/Kyoto.md"));

            Put(Full("Trips/Kyoto.md"), Obsidian.Replace("\n", "\r\n"));
            NotesStore.Append("Trips/Kyoto.md", "x", "y", null, "claude");
            var crlf = Text("Trips/Kyoto.md");
            Check(crlf.Replace("\r\n", "").IndexOf('\n') < 0 && crlf.Contains("![[photo.png]]\r\n![[Ryokan#Rooms]]"), "Windows line endings stay");

            Put(Full("Inline.md"), "---\ntitle: Inline\ntags: [Work, 'Q&A']   # mine\nupdated: 2020-01-01T00:00:00Z\n---\n\nBody\n");
            Save("Inline.md", "Inline", ["Work", "Q&A", "#New Tag"]);
            var inline = Text("Inline.md");
            Check(inline.Contains("tags: [Work, 'Q&A', New-Tag]   # mine\n") && inline.EndsWith("---\n\nBody\n") && !inline.Contains("2020-01-01"), "a new tag is added to the list as written:\n" + inline);

            // ---- the built-in editor restyles the whole text; only your change is written
            var original = "Intro to [[Japan]].\n\n- one\n- two\n\n\n> [!tip] Pack light\n> really\n\nLast line  ";
            var loaded = "Intro to \\[\\[Japan]].\n\n* one\n* two\n\n> \\[!tip] Pack light\\\n> really\n\nLast line\n";
            var merged = NotesMerge.Apply(original, loaded, loaded.Replace("* two", "* two and a half"));
            Check(merged == original.Replace("- two", "* two and a half"), "one edited line, the rest as written: " + merged.Replace("\n", "|"));
            Check(NotesMerge.Apply(original, loaded, loaded) == original, "no edit, no change");
            Check(NotesMerge.Apply("- one\n- two\n\n\nPara.", "* one\n* two\n\nPara.", "* one\n* two\n\nPara. Added.") == "- one\n- two\n\n\nPara. Added.", "double blank lines beside an edit stay");
            Check(NotesMerge.Apply("a\n\nb", "a\n\nb", "a\n\nb\n\nSee \\[\\[Nara]]") == "a\n\nb\n\nSee [[Nara]]", "a link you type isn't escaped");
            Check(NotesMerge.Apply("a\n%%hidden%%\nb", "a\nb", "a\nb!") is var kept && kept.Contains("%%hidden%%"), "a line the editor doesn't show survives an edit beside it: " + kept.Replace("\n", "|"));
            Check(new[] { "x [[a]]", "![[p.png]]", "> [!note] T", "> > [!warning]" }.All(NoteFile.HasObsidianSyntax) && !NoteFile.HasObsidianSyntax("[a](b) > [x]"),
                "notes with links, embeds or callouts are spotted (they open read-only)");

            // ---- a note made in Obsidian, with no front matter
            Put(Full("Plain.md"), "Just [[text]].\n");
            Save("Plain.md", "Plain", [], "Just [[text]].\n");
            Check(Text("Plain.md") == "Just [[text]].\n", "saving an untouched plain note writes nothing");
            Save("Plain.md", "Plain", [], "Changed.");
            Check(Text("Plain.md") == "Changed.\n", "editing it doesn't give it a header");
            NotesStore.Append("Plain", "t", "from a module", null, "tester");
            Check(Text("Plain.md").StartsWith("---\nsources: [tester]\n---\n\nChanged.\n\n## t\n"), "a module's addition records only where it came from:\n" + Text("Plain.md"));

            // ---- renamed outside Orpheus
            var made = NotesStore.Create("Plan", "Ideas", "text", ["MixedCase"], "you");
            File.Move(Full(made), Full("Ideas/Better Plan.md"));
            Check(NotesStore.Read("Ideas/Better Plan.md").Note.Title == "Better Plan" && NotesStore.List().Any(n => n.Title == "Better Plan"), "a rename made elsewhere is the title");
            var (after, _) = Save("Ideas/Better Plan.md", "Better Plan", ["MixedCase", "two"], "text, edited");
            Check(after == "Ideas/Better Plan.md" && !File.Exists(Full(made)) && NotesStore.Read(after).Note.Tags.SequenceEqual(["MixedCase", "two"]), "and saving doesn't rename it back");
            (after, _) = Save(after, "Better Plan", folder: "Topics");
            Check(after == "Topics/Better Plan.md", "a move keeps the name");
            (after, _) = Save(after, "better plan");
            Check(Directory.GetFiles(Full("Topics"), "*.md").Select(Path.GetFileName).Contains("better plan.md"), "a change of capitals renames the file");
            (after, _) = Save(after, "What now: part 2?");
            Check(after == "Topics/What now part 2.md" && NotesStore.Read(after).Note.Title == "What now: part 2?", "a title a file name can't hold is kept in the header");
            var one = NotesStore.Create("Twin", "", "", null, "you");
            var two = NotesStore.Create("Twin", "", "", null, "you");
            Check(two == "Twin 2.md" && NotesStore.Read(two).Note.Title == "Twin 2", "a second note of the same name is titled like its file");

            // ---- dates
            Put(Full("Old.md"), "---\nupdated: 2020-01-01T00:00:00Z\ncreated: 2019-01-01T00:00:00Z\n---\nx\n");
            var when = new DateTime(2025, 6, 1, 12, 0, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(Full("Old.md"), when);
            Check(NotesStore.Read("Old.md").Note.Updated == when, "a file changed since its 'updated' line uses the file's time");
            Put(Full("Dateless.md"), "x\n");
            File.SetLastWriteTimeUtc(Full("Dateless.md"), when);
            Check(NotesStore.Read("Dateless.md").Note.Updated == when && NotesStore.List().Single(n => n.Path == "Dateless.md").Updated == when, "and so does one without");

            // ---- moving from the old one-way copy
            var old = Path.Combine(work, "old");
            var vault = Path.Combine(work, "vault");
            var sub = Path.Combine(vault, "Orpheus");
            Put(Path.Combine(vault, ".obsidian", "app.json"), "{\"mine\":true}");
            Put(Path.Combine(vault, "Career.md"), "My own career note.\n");
            var state = new Dictionary<string, string>();
            string HashOf(string t) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(t.Replace("\r\n", "\n"))));
            void Both(string rel, string? mine, string? theirs, string? copied)
            {
                if (mine != null) Put(Path.Combine(old, rel), mine);
                if (theirs != null) Put(Path.Combine(sub, rel), theirs);
                if (copied != null) state[rel] = HashOf(copied);
            }
            Both("Topics/Same.md", "same\n", "same\n", "same\n");
            Both("Topics/InObsidian.md", "v1\n", "v1, edited in Obsidian\n", "v1\n");
            Both("Topics/InOrpheus.md", "v2 from Orpheus\n", "v1\n", "v1\n");
            Both("Topics/Both.md", "mine\n", "theirs\n", "v1\n");
            Both("Topics/Never.md", "never copied\n", null, null);
            Both("Topics/Moved.md", "moved\n", null, "moved\n");
            Put(Path.Combine(sub, "Topics", "Moved elsewhere.md"), "moved\n");
            Both("Topics/Deleted there.md", "kept\n", null, null);
            Both("Trips/map.png", "png", null, null);
            Both("Inbox.md", "inbox\n", null, null);
            Put(Path.Combine(ConfigService.LocalDataDir, "notes-mirror.json"), JsonSerializer.Serialize(state));
            var before = Directory.GetFiles(old, "*", SearchOption.AllDirectories).ToDictionary(f => f, File.ReadAllText);

            cfg.Folder = old; cfg.Subfolder = ""; cfg.Obsidian = false;
            cfg.ObsidianVault = Path.Combine(work, "unplugged");
            NotesStore.Restart();
            Check(cfg.Folder == old && cfg.ObsidianVault.Length > 0, "with the vault missing, nothing changes and it waits");
            cfg.ObsidianVault = vault; cfg.ObsidianSubfolder = "Orpheus";
            NotesStore.Restart();
            string In(string rel) => File.Exists(Path.Combine(sub, rel)) ? File.ReadAllText(Path.Combine(sub, rel)) : "(none)";
            Check(cfg.Folder == vault && cfg.Subfolder == "Orpheus" && cfg.Obsidian && cfg.ObsidianVault == "" && NotesStore.Home == sub, "the vault becomes the notes folder");
            Check(In("Topics/Same.md") == "same\n" && !File.Exists(Path.Combine(sub, "Topics", "Same (from Orpheus).md")), "identical notes aren't doubled");
            Check(In("Topics/InObsidian.md") == "v1, edited in Obsidian\n", "a note edited only in Obsidian is kept");
            Check(In("Topics/InOrpheus.md") == "v2 from Orpheus\n", "a note edited only in Orpheus is brought up to date");
            Check(In("Topics/Both.md") == "theirs\n" && In("Topics/Both (from Orpheus).md") == "mine\n", "edited in both: both are kept, side by side");
            Check(In("Topics/Never.md") == "never copied\n" && In("Trips/map.png") == "png" && In("Topics/Deleted there.md") == "kept\n", "notes and attachments the copy never had are brought");
            Check(In("Topics/Moved.md") == "(none)", "a note moved in Obsidian doesn't come back under its old name");
            Check(before.All(f => File.ReadAllText(f.Key) == f.Value), "the old folder is left exactly as it was");
            Check(File.ReadAllText(Path.Combine(vault, ".obsidian", "app.json")) == "{\"mine\":true}" && Directory.GetFiles(Path.Combine(vault, ".obsidian")).Length == 1, "Obsidian's settings aren't touched");
            Check(NotesVault.MigrateMirror() == null, "and it only happens once");

            // ---- inside a vault
            var career = File.ReadAllText(Path.Combine(vault, "Career.md"));
            var viaModule = NotesInbox.Apply("""{"action":"append","topic":"Career","markdown":"from the module"}""", "tester");
            Check(viaModule == "Orpheus/Topics/Career.md" && File.ReadAllText(Path.Combine(vault, "Career.md")) == career, "a module's note goes in Orpheus's folder, not into your note of the same name: " + viaModule);
            var again = NotesInbox.Apply("""{"action":"append","topic":"Topics/Career.md","markdown":"by path"}""", "tester");
            Check(again == viaModule, "a module's path is relative to that folder");
            Check(NotesInbox.Apply("""{"action":"create","title":"Lisbon","folder":"Trips","markdown":"x"}""", "tester") == "Orpheus/Trips/Lisbon.md"
                && NotesInbox.Apply("""{"action":"append","markdown":"loose"}""", "tester") == "Orpheus/Inbox.md", "new notes and the Inbox are in it too");
            Put(Path.Combine(vault, "Recipes.md"), "soup\n");
            Check(NotesStore.Find("Recipes") == "Recipes.md" && NotesStore.Find("Recipes", ownOnly: true) == null, "Claude can find your own notes; modules can't");
            Check(NotesStore.Create("Mine", "", "", null, "you") == "Mine.md", "your own new notes go where you put them");
            Check(NotesVault.OpenUri(Path.Combine(vault, "A b & c.md")) is var uri && uri.StartsWith("obsidian://open?path=") && uri.EndsWith("A%20b%20%26%20c.md") && !uri.Contains(' '), "the Obsidian link: " + uri);

            // ---- backups of a vault
            Put(Path.Combine(vault, "Attachments", "big.pdf"), "pdf");
            Put(Path.Combine(vault, ".trash", "gone.md"), "gone");
            ConfigService.Current.Backup.Folder = Path.Combine(work, "backups");
            ConfigService.Current.Backup.IncludeModuleData = false;
            var zip = await BackupService.RunAsync();
            var names = new List<string>();
            if (zip != null) using (var z = ZipFile.OpenRead(zip)) names = z.Entries.Select(e => e.FullName).ToList();
            Check(names.Contains("notes/Career.md") && names.Contains("notes/Orpheus/Trips/map.png") && !names.Contains("notes/Attachments/big.pdf") && !names.Contains("notes/.trash/gone.md"),
                "a vault's backup has every note and Orpheus's folder, not your other attachments or the trash");

            // ---- choosing a vault
            var mineNow = Path.Combine(work, "vault2", "Notes");
            Put(Path.Combine(mineNow, "A.md"), "a\n");
            cfg.Folder = mineNow; cfg.Subfolder = ""; cfg.Obsidian = false;
            NotesVault.UseVault(Path.Combine(work, "vault2"), "Orpheus");
            Check(cfg.Folder == Path.Combine(work, "vault2") && cfg.Subfolder == "Notes" && !Directory.Exists(Path.Combine(work, "vault2", "Orpheus")), "notes already inside the vault stay where they are");
            Directory.CreateDirectory(Path.Combine(work, "vault2", "Notes", "inner"));
            bool refused = false;
            try { NotesVault.UseVault(Path.Combine(work, "vault2", "Notes", "inner"), "Orpheus"); } catch (ArgumentException) { refused = true; }
            Check(refused && cfg.Subfolder == "Notes", "a vault inside the notes folder is refused");
            var vault3 = Path.Combine(work, "vault3");
            Directory.CreateDirectory(vault3);
            NotesVault.UseVault(vault3, "Orpheus");
            Check(File.ReadAllText(Path.Combine(vault3, "Orpheus", "A.md")) == "a\n" && File.Exists(Path.Combine(mineNow, "A.md")), "changing vaults brings Orpheus's notes, leaving the originals");
        }
        catch (Exception ex) { Check(false, "stopped: " + ex); }
        finally
        {
            try { Directory.Delete(work, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return all;
    }
}
#endif
