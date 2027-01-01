using System.IO;
using System.IO.Compression;
using Orpheus.Services;
using Xunit;

namespace Orpheus.Tests;

public sealed class BackupModuleDataTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("orpheus-moddata-").FullName;

    public void Dispose() => Directory.Delete(_root, true);

    string[] Backup(params string[] files)
    {
        var data = Path.Combine(_root, ".thing_data");
        foreach (var f in files)
        {
            var path = Path.Combine(data, f);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, f);
        }
        using var zip = new ZipArchive(new MemoryStream(), ZipArchiveMode.Update);
        BackupService.AddModuleData(zip, data, "modules/thing", []);
        return zip.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal).ToArray();
    }

    [Fact]
    public void A_browser_profile_is_left_out_but_everything_beside_it_is_kept() =>
        Assert.Equal(["modules/thing/browser-notes/a.txt", "modules/thing/thing.db"],
            Backup("thing.db", "browser-notes/a.txt", "browser/Local State", "browser/Default/Network/Cookies"));

    [Fact]
    public void A_folder_only_named_browser_is_kept() =>
        Assert.Equal(["modules/thing/browser/list.json"], Backup("browser/list.json"));
}
