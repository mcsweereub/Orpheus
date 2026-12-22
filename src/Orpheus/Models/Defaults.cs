using System.IO;

namespace Orpheus.Models;

public static class Defaults
{
    public static HubConfig Create()
    {
        var name = Environment.UserName;
        var c = new HubConfig
        {
            Version = HubConfig.CurrentVersion,
            DisplayName = name.Length > 0 ? char.ToUpper(name[0]) + name[1..] : "there",
        };

        string sys = Environment.SystemDirectory;
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        void Add(string n, string path, string cat, bool fav = false) =>
            c.Apps.Add(new AppEntry { Name = n, Path = path, Category = cat, Favourite = fav });

        Add("File Explorer", Path.Combine(win, "explorer.exe"), "System", true);
        Add("Settings", "ms-settings:", "System", true);
        Add("Task Manager", Path.Combine(sys, "Taskmgr.exe"), "System", true);
        Add("Control Panel", Path.Combine(sys, "control.exe"), "System");
        Add("Command Prompt", Path.Combine(sys, "cmd.exe"), "Tools");
        Add("Notepad", Path.Combine(sys, "notepad.exe"), "Tools", true);
        Add("Calculator", Path.Combine(sys, "calc.exe"), "Tools", true);

        c.Widgets = DefaultWidgets();
        return c;
    }

    /// <summary>
    /// The Instrument arrangement (docs/mockups/dashboard-instrument.dc.html): header, one hero, the number strip
    /// and module chips across the top, then a few everyday widgets. Every one can be removed or moved.
    /// </summary>
    public static List<WidgetConfig> DefaultWidgets() => new()
    {
        new() { Type = "header", Size = "Full" },
        new() { Type = "nightshift", Size = "Full" },
        new() { Type = "keynumbers", Size = "Full" },
        new() { Type = "modulechips", Size = "Full" },
        new() { Type = "calendar", Size = "Large" },
        new() { Type = "quicklaunch", Size = "Wide" },
        new() { Type = "weather", Size = "Small" },
        new() { Type = "notes", Size = "Tall" },
        new() { Type = "todo", Size = "Tall" },
        new() { Type = "countdown", Size = "Small" },
    };
}
