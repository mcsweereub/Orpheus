# Obsidian inside Orpheus: is it feasible, and how?

Researched 25 December 2026. Both steps were built on 26 December: the shared folder, and the docked window, which passed
`Diagnostics/ObsidianTest.cs` with Obsidian 1.16.2 (docking, moving, minimising, menus and dialogs in front, typing,
opening notes, popping out, closing). Not tried: several monitors with different scaling. The rest is the options paper.

## The short answer

**Yes, it's feasible.** Obsidian has no official way to be embedded in another app, but Orpheus can hold the real
Obsidian window over its Notes page, so it looks and works like part of Orpheus. A test with a stand-in app (built on
Electron, the framework Obsidian uses) worked. It still has to be tried with Obsidian itself.

**Recommendation: do it in two steps.**

1. **Share one folder.** Orpheus's notes folder becomes your Obsidian vault (a vault is just a folder of Markdown
   files). The one-way copy goes away. This is needed for every option and is useful alone.
2. **Dock Obsidian in the Notes page.** Clicking Notes shows real Obsidian. The current editor stays only as a fallback
   for a PC without Obsidian, and can be deleted once you're happy.

What you'd *replace* is the editor. The part that lets modules and Claude write notes should stay: it only reads and
writes Markdown files, so it carries on working with Obsidian on top.

## The options

| | What you'd see | Real Obsidian (plugins, graph, canvas)? | Main catch | Verdict |
|---|---|---|---|---|
| **A. Docked window** | Click Notes, Obsidian fills the page | Yes, all of it | Orpheus must keep two windows lined up; needs a test with real Obsidian | **Recommended** |
| **B. Shared folder + "Open in Obsidian"** | Orpheus's own notes page, with a button that jumps to the same note in Obsidian | Yes, in its own window | Not "inside" Orpheus; two editors to know | **Step 1 of A**, and the fallback |
| **C. Obsidian as a web page (Ignis)** | Obsidian in Orpheus's built-in browser | Most of it | Needs Docker, no login, young project, uncertain under Obsidian's terms | No |
| **D. Make Orpheus's editor Obsidian-like** | A better Orpheus notes page with links and callouts | No, a lookalike | The most code to own, and never the real thing | No |
| **E. Obsidian as a true child window** | Same as A | Yes | Typing didn't work in the test, and a crash in Orpheus took the app down | No |

### A. Docked window (recommended)

Orpheus starts Obsidian, makes itself the window's *owner* (a Windows setting that keeps one window above another), and
moves it whenever Orpheus moves, resizes or changes page. Obsidian stays a separate, unmodified program.

- **For:** the real app with all your plugins; it updates itself; no new editor code; if Orpheus freezes or crashes,
  Obsidian carries on.
- **Against:** Orpheus messages drawn inside its own window would be hidden behind Obsidian. Obsidian also adds its own
  memory use. Forum users report anything from about 150 MB to over 1 GB, depending on vault size and plugins
  (anecdotes, not measurements).

### B. Shared folder plus a button

The simplest and safest. Obsidian links can open a note by its full file path (`obsidian://open?path=…`), and Obsidian
picks up changes made by other programs by itself.

### C. Ignis

[Ignis](https://github.com/Nystik-gh/ignis) runs Obsidian's own code in a browser. It's impressive, but its documented
install is Docker only, it has no built-in login ("anyone who reaches an open instance can read and write the whole
vault"), and its open bugs include notes being overwritten with empty files. Obsidian's terms forbid modifying or
reverse engineering the app. Ignis argues EU law allows what it does; I can't settle that.

### D. Obsidian-like editor

Obsidian's editor is built on an open-source part (CodeMirror 6), and there are open-source lookalikes. You'd still
have no plugins, graph or canvas, and it would need maintaining forever.

### E. True child window

This is the usual advice online for putting one app inside another. Microsoft's Raymond Chen calls it technically legal but
"very difficult to manage", and it failed here (below).

## What I tested

**Docking.** A small WPF window (what Orpheus is built with) held a stand-in Electron app with no title bar. Child and
owned were each run twice with the same results; "follow only" once. One monitor at 125% scaling. The code is in
[`prototypes/obsidian-dock`](prototypes/obsidian-dock).

| | E. Child window | A. Owned window | Follow only (no owner) |
|---|---|---|---|
| Lines up after 5 moves and resizes | 5 of 5 | 5 of 5 | 5 of 5 |
| Typing reaches the app | **No** | Yes | Yes |
| Typing back in the host works | Yes | Yes | Yes |
| Stays visible after clicking the host | Yes | Yes | **No**, drops behind |
| Typing while the host is frozen for 3 s | Didn't arrive | Arrived at once | Not tested (focus was on the host) |
| Host is killed | **App dies too** | App keeps running | App keeps running |

I didn't try workarounds for the child window's typing, since dying with the host already rules it out.

**The current editor damages Obsidian notes.** I put Obsidian syntax through the same editor set-up as the Notes page:

| Written in Obsidian | After an edit is saved in Orpheus |
|---|---|
| `[[Kyoto trip]]` | `\[\[Kyoto trip]]` (no longer a link) |
| `![[photo.png]]` | `!\[\[photo.png]]` (no longer a picture) |
| `> [!note] Title` | `> \[!note] Title` (no longer a callout) |

Tasks, tags, highlights, comments, footnotes, maths and code blocks survived. Just opening a note does no harm; changing
its text, title, tags or folder does. **So don't point Orpheus's notes folder at your vault until step 1 fixes this.**

**Not tested:** Obsidian itself (this job isn't allowed to look outside the projects folder, so I don't know if it's
installed), several monitors with different scaling, or minimising.

## How to make it user friendly

- **One-time setup, on the Notes page:** "Use Obsidian for notes" with two choices, *Use my existing vault* or
  *Make my notes folder a vault*. If Obsidian isn't installed, show a link to download it. The second choice needs one
  click inside Obsidian ("Open folder as vault"); Orpheus should show that step and not edit Obsidian's own settings.
- **Existing vault:** new notes from modules and Claude go in one subfolder (`Orpheus`), so your vault stays tidy.
- **After that:** Notes (or Ctrl+5) shows Obsidian. Start it the first time you open Notes, not with Orpheus, to save
  memory. Show "Opening Obsidian…" while it starts.
- **"Pop out" button:** lets Obsidian go back to being a normal window, and is the escape hatch if docking misbehaves.
- **Every "open this note" in Orpheus** (Claude, notifications) opens that note in Obsidian.
- **Closing Orpheus** releases Obsidian first, so it's never closed in the middle of an edit.

## What has to change in the code

**Step 1, shared folder**

- `Services/Notes/NoteFile.cs`, `NotesStore.cs`: adding to a note must leave everything else in the file alone. Today
  each write rebuilds the header, and lowercases tags.
- **Renames:** Orpheus takes the title from the header, but Obsidian uses the file name. Rename a note in Obsidian and
  Orpheus shows the old title, then renames the file *back* at the next edit on the Notes page. The file name should win.
- **Dates:** Orpheus sorts by its own `updated` line, which Obsidian doesn't change, and treats a note without one as
  updated now. Use the file's own date.
- **Built-in editor:** protect links, embeds and callouts, or show such notes read-only.
- **Retire** `ObsidianMirror.cs` and its settings, with a careful move for anyone using the copy: vault files edited in
  Obsidian must win or be kept beside the original.
- **Backups** include the whole notes folder, so a big vault with attachments makes every backup bigger.

**Step 2, docking**

- A new `ObsidianView` page beside `NotesView`, using the owned-window method in the prototype.
- Cases to handle: page changes, minimise and restore, maximise, being dragged by Obsidian's own top bar, Obsidian
  already open or closed by the user, dialogs and pop-ups, and Orpheus closing.
- Try it with real Obsidian first. If it's unreliable, stop at step 1: nothing is wasted.

## Sources and confidence

| Finding | Confidence | Source |
|---|---|---|
| Any folder can be a vault; outside changes are picked up; vaults inside vaults are discouraged | High for documented behaviour (one origin, official) | [Obsidian: data storage](https://obsidian.md/help/data-storage) |
| Links can open a note by full path, make notes and search | High for documented behaviour (one origin, official) | [Obsidian: URI](https://obsidian.md/help/uri) |
| There's an official command line, but it needs the app running (installer 1.12.7+) | High for documented behaviour (one origin, official) | [Obsidian: CLI](https://obsidian.md/help/cli) |
| Free, including for work | High. The licence page is clear; the full terms still describe personal and commercial use separately | [Licence](https://obsidian.md/license), [announcement](https://obsidian.md/blog/free-for-work/) (via search index), [terms](https://obsidian.md/terms) |
| Terms don't mention showing the app's window in another app; they do ban modifying and reverse engineering it | Medium: my reading, not legal advice | [Terms](https://obsidian.md/terms), updated 20 Feb 2025 |
| No official way to embed Obsidian | Medium: I found none in the CLI, URI or storage docs, which isn't proof | as above |
| Owned windows stay above their owner, hide when it's minimised, and are destroyed when it's closed | High; official, via search index | [Microsoft: window features](https://learn.microsoft.com/en-us/windows/win32/winmsg/window-features) |
| Child windows across programs are allowed but risky | High | [Microsoft: SetParent](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setparent), [Raymond Chen](https://devblogs.microsoft.com/oldnewthing/20130412-00/?p=4683), test above |
| Owned docking works with an Electron app | Medium: measured here, on one PC, not with Obsidian | [Prototype](prototypes/obsidian-dock) |
| The current editor breaks links, embeds and callouts | High: measured here, and a [bug report](https://github.com/Milkdown/milkdown/issues/1278) (via search index) describes the same escaping | test above |
| Ignis's limits | Medium: its own pages on 25 Dec 2026 | [Project](https://github.com/Nystik-gh/ignis), [issues](https://github.com/Nystik-gh/ignis/issues), [requirements](https://ignis.thiefling.com/docs/requirements/) |
| Obsidian's memory use | Low: forum anecdotes, via search index | [One](https://forum.obsidian.md/t/obsidian-remained-open/26346), [two](https://forum.obsidian.md/t/pc-memory-issues-with-obsidian/83978) |

One risk to know about: Microsoft's page says a window's owner can't be changed after it's created, but the prototype
does exactly that and it worked on this PC. So it isn't something Microsoft promises, and an update could break it.
