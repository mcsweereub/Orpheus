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

// Settings → Notes: the notes folder and the Obsidian copy.
public partial class SettingsView
{
    // ---------------- Notes ----------------

    void RefreshNotes()
    {
        var s = ConfigService.Current.Notes;
        NotesFolderText.Text = Services.Notes.NotesStore.Folder;
        NotesFolderText.ToolTip = Services.Notes.NotesStore.Folder;
        NotesFolderReset.Visibility = string.IsNullOrWhiteSpace(s.Folder) ? Visibility.Collapsed : Visibility.Visible;
        bool on = !string.IsNullOrWhiteSpace(s.ObsidianVault);
        ObsidianVaultText.Text = on ? s.ObsidianVault : "Off";
        ObsidianVaultText.ToolTip = on ? s.ObsidianVault : null;
        ObsidianOff.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        ObsidianCopyAll.IsEnabled = Services.Notes.ObsidianMirror.Enabled;
        ObsidianSubfolderBox.Text = s.ObsidianSubfolder;
        string status;
        if (!on) status = "Pick a vault to keep a copy of every note there. The copy goes one way: edits made in Obsidian aren't brought back, and a file you changed in Obsidian is never overwritten.";
        else if (!Directory.Exists(s.ObsidianVault)) status = "The vault folder can't be found, so nothing is being copied.";
        else
        {
            var where = Services.Notes.ObsidianMirror.VaultFolder();
            status = $"Notes are copied to {where}.";
            if (s.LastMirror is { } last) status += $" Last copy: {last:ddd d MMM, HH:mm}.";
            if (s.MirrorError is { } err) status += " " + err;
        }
        ObsidianStatus.Text = status;
    }

    static bool SameOrInside(string a, string b)
    {
        var x = Path.GetFullPath(a).TrimEnd('\\') + "\\";
        var y = Path.GetFullPath(b).TrimEnd('\\') + "\\";
        return x.StartsWith(y, StringComparison.OrdinalIgnoreCase) || y.StartsWith(x, StringComparison.OrdinalIgnoreCase);
    }

    void NotesFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Where to keep your notes" };
        if (Directory.Exists(Services.Notes.NotesStore.Folder)) dlg.InitialDirectory = Services.Notes.NotesStore.Folder;
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        if (Services.Notes.ObsidianMirror.VaultFolder() is { } mirror && SameOrInside(dlg.FolderName, mirror))
        {
            HubDialog.Alert(Window.GetWindow(this), "Choose another folder", "That folder overlaps the Obsidian copy. Pick a folder outside it, or turn the Obsidian copy off first.");
            return;
        }
        SetNotesFolder(dlg.FolderName);
    }

    void NotesFolderReset_Click(object sender, RoutedEventArgs e) => SetNotesFolder("");

    void SetNotesFolder(string folder)
    {
        ConfigService.Current.Notes.Folder = folder;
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
        var s = ConfigService.Current.Notes;
        if (Directory.Exists(s.ObsidianVault)) dlg.InitialDirectory = s.ObsidianVault;
        if (dlg.ShowDialog(owner) != true) return;
        var vault = dlg.FolderName;
        if (!Services.Notes.ObsidianMirror.LooksLikeVault(vault)
            && !HubDialog.Confirm(owner, "This doesn't look like a vault",
                "There's no .obsidian folder here. Open the folder in Obsidian once to make it a vault, or use it anyway.", "Use it"))
            return;
        var sub = Services.Notes.NotesStore.CleanFolder(s.ObsidianSubfolder);
        var target = sub.Length == 0 ? vault : Path.Combine(vault, sub);
        if (SameOrInside(target, Services.Notes.NotesStore.Folder))
        {
            HubDialog.Alert(owner, "Choose another vault", "The notes folder is inside that vault folder, so Orpheus would copy notes onto themselves. Pick another vault or subfolder.");
            return;
        }
        s.ObsidianVault = vault;
        s.MirrorError = null;
        ConfigService.Save();
        Services.Notes.ObsidianMirror.Reset();
        CopyAllNotes();
    }

    void ObsidianOff_Click(object sender, RoutedEventArgs e)
    {
        var s = ConfigService.Current.Notes;
        s.ObsidianVault = "";
        s.MirrorError = null;
        s.LastMirror = null;
        ConfigService.Save();
        Services.Notes.ObsidianMirror.Reset();
        RefreshNotes();
    }

    void ObsidianSubfolder_Click(object sender, RoutedEventArgs e)
    {
        var s = ConfigService.Current.Notes;
        var sub = Services.Notes.NotesStore.CleanFolder(ObsidianSubfolderBox.Text);
        if (sub == Services.Notes.NotesStore.CleanFolder(s.ObsidianSubfolder)) { RefreshNotes(); return; }
        if (Directory.Exists(s.ObsidianVault))
        {
            var target = sub.Length == 0 ? s.ObsidianVault : Path.Combine(s.ObsidianVault, sub);
            if (SameOrInside(target, Services.Notes.NotesStore.Folder))
            {
                HubDialog.Alert(Window.GetWindow(this), "Choose another subfolder", "That subfolder overlaps the notes folder.");
                return;
            }
        }
        s.ObsidianSubfolder = sub;
        s.MirrorError = null;
        ConfigService.Save();
        Services.Notes.ObsidianMirror.Reset();
        if (Services.Notes.ObsidianMirror.Enabled) CopyAllNotes(); else RefreshNotes();
    }

    void ObsidianCopyAll_Click(object sender, RoutedEventArgs e) => CopyAllNotes();

    async void CopyAllNotes()
    {
        ObsidianCopyAll.IsEnabled = false;
        ObsidianCopyAll.Content = "Copying…";
        var (copied, skipped) = await Task.Run(Services.Notes.ObsidianMirror.CopyAll);
        ObsidianCopyAll.Content = "Copy all now";
        RefreshNotes();
        ObsidianStatus.Text = $"Copied {copied} note(s){(skipped > 0 ? $", skipped {skipped}" : "")}. " + ObsidianStatus.Text;
    }
}
