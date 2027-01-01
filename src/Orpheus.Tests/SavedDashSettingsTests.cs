using System.Text.Json;
using Orpheus.Models;
using Orpheus.Services;
using Xunit;

namespace Orpheus.Tests;

/// <summary>Settings saved by the old WPF widgets are still read, in the same format.</summary>
public class SavedDashSettingsTests
{
    [Fact]
    public void Saved_to_dos_load()
    {
        var items = JsonSerializer.Deserialize<List<TodoItem>>("""[{"Text":"Milk","Done":true},{"Text":"Post","Done":false}]""")!;
        Assert.Equal(["Milk", "Post"], items.Select(i => i.Text));
        Assert.Equal([true, false], items.Select(i => i.Done));
    }

    [Fact]
    public void Saved_speed_tests_load_and_bad_rows_are_skipped()
    {
        var cfg = new WidgetConfig
        {
            Type = "speedtest",
            Settings = new() { ["history"] = "1700000000,95.5,18.25,12.3,1.4,LHR,150000000;nonsense;1700000600,40,10,20,2,,1", ["auto"] = "6", ["chartDays"] = "7" },
        };
        var rows = InternetSpeed.ReadHistory(cfg);
        Assert.Equal(2, rows.Count);
        Assert.Equal([1700000000, 95.5, 18.25, 12.3], rows[0]);
        Assert.Equal([1700000600, 40, 10, 20], rows[1]);
    }

    [Fact]
    public void No_saved_speed_tests_is_an_empty_list() => Assert.Empty(InternetSpeed.ReadHistory(new WidgetConfig { Type = "speedtest" }));
}
