using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Orpheus.Helpers;
using Orpheus.Interop;
using Orpheus.Models;
using Orpheus.Modules;
using Orpheus.Services;
using Orpheus.Widgets;

namespace Orpheus.Views.Pages;

// Settings → Notes: the notes folder, and sharing it with Obsidian.
public partial class SettingsView
{
    // ---------------- Notes ----------------

    void RefreshNotes()
    {
        var s = ConfigService.Current.Notes;
        NotesFolderText.Text = Services.Notes.NotesStore.Folder;
        NotesFolderText.ToolTip = Services.Notes.NotesStore.Folder;
        NotesFolderReset.Visibility = string.IsNullOrWhiteSpace(s.Folder) ? Visibility.Collapsed : Visibility.Visible;
        ObsidianUseFolder.Visibility = s.Obsidian ? Visibility.Collapsed : Visibility.Visible;
        ObsidianOpen.Visibility = s.Obsidian ? Visibility.Visible : Visibility.Collapsed;
        var sub = Services.Notes.NotesStore.Subfolder;
        ObsidianSubfolderBox.Text = sub.Length > 0 ? sub : s.ObsidianSubfolder;
        string status;
        if (!string.IsNullOrWhiteSpace(s.ObsidianVault))
            status = $"Your notes will move into {s.ObsidianVault} the next time Orpheus starts and can reach it.";
        else if (!s.Obsidian)
            status = "Orpheus and Obsidian can share the same files. With an existing vault, your notes are copied into it (the old folder is left as it is) and new notes from modules and Claude go in the folder named above.";
        else
        {
            status = sub.Length > 0
                ? $"Your vault is the notes folder. New notes from modules and Claude go in \"{sub}\"."
                : "Your notes folder is shared with Obsidian.";
            if (!Services.Notes.NotesVault.LooksLikeVault(Services.Notes.NotesStore.Folder))
                status += " In Obsidian, choose \"Open folder as vault\" and pick the notes folder.";
            status += " Backups hold your notes" + (sub.Length > 0 ? $" and everything in \"{sub}\", not the vault's other attachments." : ".");
        }
        ObsidianStatus.Text = status;
    }

    void NotesFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Where to keep your notes" };
        if (Directory.Exists(Services.Notes.NotesStore.Folder)) dlg.InitialDirectory = Services.Notes.NotesStore.Folder;
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        SetNotesFolder(dlg.FolderName);
    }

    void NotesFolderReset_Click(object sender, RoutedEventArgs e) => SetNotesFolder("");

    void SetNotesFolder(string folder)
    {
        var s = ConfigService.Current.Notes;
        s.Folder = folder;
        // A different folder is a fresh choice: share it with Obsidian again if wanted.
        s.Obsidian = false;
        s.Subfolder = "";
        s.ObsidianVault = "";
        ConfigService.Save();
        try { Services.Notes.NotesStore.Restart(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            HubDialog.Alert(Window.GetWindow(this), "Couldn't use that folder", ex.Message);
        }
        RefreshNotes();
    }

    void NotesFolderOpen_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(Services.Notes.NotesStore.Folder);
        Process.Start("explorer.exe", $"\"{Services.Notes.NotesStore.Folder}\"");
    }

    void ObsidianVault_Click(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this);
        var dlg = new OpenFolderDialog { Title = "Your Obsidian vault" };
        if (dlg.ShowDialog(owner) != true) return;
        var vault = dlg.FolderName;
        if (!Services.Notes.NotesVault.LooksLikeVault(vault)
            && !HubDialog.Confirm(owner, "This doesn't look like a vault",
                "There's no .obsidian folder here. Open the folder in Obsidian once to make it a vault, or use it anyway.", "Use it"))
            return;
        try
        {
            var said = Services.Notes.NotesVault.UseVault(vault, ObsidianSubfolderBox.Text);
            Services.Notes.NotesStore.Restart();
            HubDialog.Alert(owner, "Sharing with Obsidian", said + " Restart any running module so it sees the new folder.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            HubDialog.Alert(owner, "Couldn't use that vault", ex.Message);
        }
        RefreshNotes();
    }

    void ObsidianUseFolder_Click(object sender, RoutedEventArgs e)
    {
        Services.Notes.NotesVault.UseNotesFolder();
        RefreshNotes();
    }

    void ObsidianOpen_Click(object sender, RoutedEventArgs e)
    {
        string? problem;
        try
        {
            Services.Notes.NotesStore.Start();
            problem = Services.Notes.NotesVault.Open(Services.Notes.NotesStore.Resolve(Services.Notes.NotesStore.InboxPath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { problem = ex.Message; }
        if (problem != null) HubDialog.Alert(Window.GetWindow(this), "Open in Obsidian", problem);
    }
}
