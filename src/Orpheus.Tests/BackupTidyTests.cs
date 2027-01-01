using System.IO;
using Orpheus.Services;
using Xunit;

namespace Orpheus.Tests;

public sealed class BackupTidyTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("orpheus-tidy-").FullName;
    string Cloud => Path.Combine(_root, "cloud");
    string Older => Path.Combine(_root, "older");

    public void Dispose() => Directory.Delete(_root, true);

    void Zip(string folder, string name, string text = "zip")
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, name), text);
    }

    static string[] Names(string folder) => Directory.Exists(folder) ? Directory.GetFiles(folder).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal).ToArray() : [];
    static string Day(int d) => $"Orpheus-auto-2026-12-{d:00}-120000.zip";

    [Fact]
    public void Only_the_newest_stays_and_the_rest_move()
    {
        foreach (var d in new[] { 1, 2, 3 }) Zip(Cloud, Day(d), "day " + d);
        BackupService.Tidy(Cloud, Older, 7);
        Assert.Equal([Day(3)], Names(Cloud));
        Assert.Equal([Day(1), Day(2)], Names(Older));
        Assert.Equal("day 2", File.ReadAllText(Path.Combine(Older, Day(2))));
    }

    [Fact]
    public void The_limit_counts_both_folders_and_other_files_are_left_alone()
    {
        foreach (var d in new[] { 1, 2, 3 }) Zip(Older, Day(d));
        Zip(Older, "MyHub-auto-2026-11-30-120000.zip");
        Zip(Older, "holiday.zip");
        foreach (var d in new[] { 4, 5 }) Zip(Cloud, Day(d));
        Zip(Cloud, "my-auto-parts.zip");
        BackupService.Tidy(Cloud, Older, 3);
        Assert.Equal([Day(5), "my-auto-parts.zip"], Names(Cloud));
        Assert.Equal([Day(3), Day(4), "holiday.zip"], Names(Older));
    }

    [Fact]
    public void One_folder_just_keeps_the_newest_few()
    {
        foreach (var d in new[] { 1, 2, 3 }) Zip(Cloud, Day(d));
        BackupService.Tidy(Cloud, Cloud + "\\", 2);
        Assert.Equal([Day(2), Day(3)], Names(Cloud));
    }

    [Fact]
    public void One_that_is_open_is_left_for_next_time()
    {
        foreach (var d in new[] { 1, 2, 3 }) Zip(Cloud, Day(d));
        using (File.Open(Path.Combine(Cloud, Day(2)), FileMode.Open, FileAccess.Read, FileShare.None)) BackupService.Tidy(Cloud, Older, 7);
        Assert.Equal([Day(2), Day(3)], Names(Cloud));
        BackupService.Tidy(Cloud, Older, 7);
        Assert.Equal([Day(3)], Names(Cloud));
        Assert.Equal([Day(1), Day(2)], Names(Older));
    }

    [Fact]
    public void The_newest_is_never_deleted()
    {
        Zip(Cloud, Day(1));
        BackupService.Tidy(Cloud, Older, 0);
        Assert.Equal([Day(1)], Names(Cloud));
    }
}
