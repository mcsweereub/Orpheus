# Orpheus

A personal Windows hub (formerly MyHub): launch all your apps from one place, and keep a dashboard of mini-app widgets.

Built with WPF on .NET 10, with no third-party .NET packages. The optional voice engine is a small Rust program packed inside
the exe.

## Install

```powershell
./scripts/install.ps1            # builds, installs C:\Code\Orpheus.exe, adds a Start Menu entry, launches
./scripts/install.ps1 -Desktop   # also adds a desktop shortcut
./scripts/uninstall.ps1          # removes Orpheus.exe and the shortcuts (keeps your settings)
```

Run `scripts/install.ps1` again at any time to update the installed copy after making changes.

**Update everything at once** (say, on a second PC): double-click `scripts/update-all.cmd`. It gets the latest version of
Orpheus and every project folder beside it and in `PersonalApps`, then reinstalls or restarts Orpheus if needed. Folders
with work of their own are left alone and listed.

Voice and dictation need [Rust](https://rustup.rs) and the Visual Studio C++ build tools when building (a few minutes the
first time). Without them Orpheus still builds, and falls back to the voices and voice typing built into Windows.

## Project layout

```
Orpheus.sln
scripts/                 install.ps1, update-all.ps1 (Orpheus and every module), sync-contract.ps1 (shares hubcontract.py with the modules), uninstall.ps1, make-icon.ps1 (regenerates the app icon), build-voice.ps1 (builds and packs the voice engine)
shared/                  code the modules share: hubcontract.py (copied in by sync-contract.ps1), modulekit/ (Python package they pin: jobs, desktop window)
hub-kit/                 the shared look for module pages: hub-kit.css, a small React file, a demo page and the module shell rules
src/notes-editor/        Notes page source (Milkdown, TypeScript). npm install, then npm run build writes src/Orpheus/Assets/notes
src/voice-engine/        Voice engine (Rust): Phonon speaks, Parakeet listens; JSON lines over stdin and stdout
src/Orpheus.Tests/       unit tests: dotnet test
src/Orpheus/
  App.xaml, MainWindow.xaml    startup, single instance, sidebar shell, top bar (MainWindow.TopBar.cs), global hotkey
  Assets/                      app icon; claude/ (chat page, xterm.js), dash/ (Dashboard and Today), notes/ (built editor) and fonts/, embedded in the exe
  Themes/Styles.xaml           all control styles (colours come from ThemeService at runtime)
  Models/                      config, app entries, widget configs, themes, first-run defaults
  Services/                    config storage, theming, icons, launching, shortcuts, Start Menu scan, path safety; the dashboard panels' data (speed test, ports, air, sun)
  Services/Notes/              notes: Markdown files, module inbox, sharing with Obsidian
  Modules/                     hub modules: manifest validation, backend process host, manager
  Claude/                      Claude Code integration: finding claude.exe, the orpheus MCP server and its stdio bridge, QuickAsk (questions from the dashboard)
  Agent/                       what Claude can change (dashboard, to-dos, lights, notes), the undo journal and module snapshots
  Voice/                       the voice engine's process, model downloads, dictation, text made ready for speaking
  Sessions/                    past conversations (Claude Code's and Local AI's), projects, and what chats in a project can read of each other
  LocalAi/                     Local AI page: Ollama client, model groups and notes, chat history, Markdown → WPF document, nightshift.exe calls
  Link/                        Orpheus Link: pairing, the Tailscale-only listener, data snapshots and syncing (LinkNode has no UI, so tests run two)
  Interop/                     Win32 calls (DWM, hotkey, system stats, shell icons, colour dialog, job object, pseudo console)
  Controls/                    AnimatedBackground + Backgrounds/ (the generated backgrounds)
  Helpers/                     UI factory helpers, themed dialogs, converters, EmbeddedWeb (shared WebView2 setup and theme), HubFonts (bundled fonts and pairings), ChartColors (graph colours from the two accents, the focal colour)
  Views/Pages/                 DashView (Dashboard and Today), Apps, Settings (split by section into SettingsView.*.cs), ModuleView (embedded module UI), ClaudeView (chat), NotesView
  Views/Dialogs/               Add/edit app, Import from Start Menu
  Widgets/                     Smart lights, and small helpers (location, status colours, module API) used beyond them
  Diagnostics/                 --selftest, --linktest, --capture and --moduletest developer checks
```

## Features

**Apps** (off until you tick **Show the Apps page and app search** in Settings → General; apps you've added are kept either way)
- Add any program, shortcut, script, file, folder, or web/`ms-settings:` link (**Add app**, or drag files onto the window).
- **Import** picks from everything in your Start Menu, including Microsoft Store apps.
- Categories, search (Ctrl+F, Enter launches the top match), custom icons, arguments, "run as administrator".
- Right-click an app to pin it to Quick Launch, open its file location, edit or remove it.
- With the Apps page on, the sidebar also lists your recently launched apps.

**Dashboard** (Ctrl+1): graphs of what's going on, on frosted glass over a slow helix. It has one layout for laptop windows and
another for ultrawides. **Needs you** is the card that stands out, and the swarm is the moving core that stands for Orpheus. Panels: weather, a
market, the pound, Night Shift, this month's spending, this PC, to-dos, flight deals, habits, Claude spend, home and away,
internet speed, local model tokens (your chats and Night Shift apart) and budgets. Hover a graph for exact values. This PC also lists the busiest programs, by processor or memory. **Needs you** also shows how much of your
Claude plan is used, and a small figure by the swarm shows your to-dos (right-click either to hide them). Everything else is in the profile menu, top right. **Right-click a panel** (or use its ⋯) for its
options: what it shows, width and height, name, position, removing. **Add widget** lists every panel, including
clock, calendar, quick note, countdown, quick launch, web search, daylight, air and pollen, key numbers, lights, security,
modules, and Docker and ports. Most can be added more than once with different settings. **Arrange** lets you drag any
panel, including the swarm, and resize it by its corner (or use the arrow keys, with Shift to resize). Ctrl+Z undoes. Laptop and
ultrawide positions are saved separately. Tabs, panels and buttons move slightly as you use them, unless Windows'
animation effects are off. **Settings → Dashboard** (or a right-click on the swarm)
chooses how the swarm is shown, separately for normal screens and ultrawides: its card beside it, under it, or the original single
panel, on the left, in the centre or on the right. Helix, Embers and Laurel leaves are drawn in full behind this page; other backgrounds
show here as a soft glow.

**Today** (Ctrl+7): what needs you, what's been done for you, your notifications, and a timeline of today and
tomorrow. Both pages only *read* from your modules and never start one; a panel for a stopped module shows its last data with
the time, and a Start button. The last data is kept in
`%LOCALAPPDATA%\Orpheus\dash-cache.json`, unencrypted and on this PC only; it includes Finigan's totals and budgets.

**Voice**: click the swarm on either page and talk (or type). Your words appear as you speak, the question is sent when you
stop, and Claude's answer is written there and read aloud while the swarm moves with the sound. Say “never mind”,
“cancel” or “forget it” to call it off. Click in the box to type or correct the words: it stops listening and waits for Enter. Click the swarm again to
stop. Once you've heard the answer it's put away and the swarm is ready for the next question; right-click for the last answer, to
have what's new read out, to pick one of 15 voices, and to choose whether questions send themselves, are read out, or go to the
Claude page instead. Speech is made and recognised on this PC. The models are downloaded once, when you ask for them
(about 65 MB for speaking, 653 MB for dictation), into `%LOCALAPPDATA%\Orpheus\voice`. The engine closes after three
quiet minutes to free its memory. Speaking uses [Phonon](https://huggingface.co/gradium/phonon-31m-en) (Gradium, Apache 2.0) and
dictation uses [Parakeet TDT 0.6B v2](https://huggingface.co/nvidia/parakeet-tdt-0.6b-v2) (NVIDIA, CC BY 4.0;
[ONNX conversion](https://huggingface.co/istupakov/parakeet-tdt-0.6b-v2-onnx) by istupakov).

**Voice training** (Settings → Voice, or right-click the swarm): read about a dozen short lines aloud, with names and
words of your own worked in. Orpheus compares each line with what dictation wrote and offers a fix for each word it got wrong.
You choose what to keep: **Always fix it** changes the words as you dictate; **Only when it fits** leaves ordinary words alone and
tells Claude what you may have said. The speech model itself isn't changed, and Windows voice typing (the 🎤 button on the
Claude page) isn't affected.

**Layouts**: laptop and ultrawide screens each keep their own panels, places and swarm. **Profile menu → Layouts → Save this layout…** (also in
Settings → Dashboard) keeps the current one under a name, for that size of screen only; the other size has its own list. Pick one to switch to it, with Undo.

**Themes**: 13 presets built on two accent colours (Ember is the default), every colour editable (with the Windows colour
picker), and any look can be saved as your own theme. Graph colours are worked out from the accents so lines stay easy to
tell apart, or you can set them. The **focal colour** marks the one thing on the dashboard to look at first: pick a suggestion,
slide along the hues, or give any colour. It always stays more than 120° and less than 240° round the colour wheel from the
accent (a colour outside that moves to the nearest hue inside it), and readable on the background. **Fonts**: 13 sets, each pairing a title font, a text font and a number font, or choose the
three yourself from 25 bundled fonts (all under the SIL Open Font License, in `Assets/fonts`) and whatever is installed.
Also corner roundness, card opacity, a background image, an animated generated background (Settings → Appearance), shown on Orpheus's own pages and never behind a module: double helix, Helix 2.0 (the helix in perspective, growing as it comes toward the right with its near end two-thirds up the screen, wrapped in a cloud of loose dots in random colours), constellation, flow field, topographic lines, aurora, ripple grid, orbits, falling glyphs, Voronoi cells, starfield, or live weather (rain, snow, clouds, fog, storms, stars or sunny motes from the Weather widget's current conditions). Each reacts gently to the mouse. They're built to stay light: each frame's work is a few milliseconds at most, even on an ultrawide; glow and trail effects draw into a small bitmap the GPU scales up; and they slow to ~12 fps behind other windows, pause when minimised, and hold still when Windows animations are off. The title bar follows the theme.

**Hub modules**: your own programs with a web UI (for example TheInformantGUI) run *inside* Orpheus.
Click **Add module** in the sidebar (or Settings → Modules) and pick the project folder containing
its `manifest.json` (hub contract v1). Orpheus shows the command it will run and asks you to approve it.
Opening the module starts its backend on a local port, waits for `/health`, then shows the UI in an
embedded browser. Backends stop when Orpheus closes, and are killed even if Orpheus crashes.
Supported backend kinds: `python-uv`, `dotnet`, `exe`. Only the iframe UI mode is supported.
Orpheus starts the program itself rather than through `uv run` or `dotnet run`, which would stay open beside it: it runs
`uv sync` or `dotnet build` first only when the project's files have changed, and falls back to the manifest's own command
if the direct start fails. The token check and security headers every Python module uses are in `shared/hubcontract.py`;
after changing it, `scripts/sync-contract.ps1` copies it into each module.

**Claude**: the Claude page (Ctrl+4) runs *your own* Claude Code, signed in with your Claude account (no API key),
in a terminal styled as a chat card. Type in the terminal directly, or use the message box underneath (Enter sends,
Shift+Enter adds a line, drop or attach files). Claude reaches Orpheus through a `orpheus` MCP server: it can list and
read about your modules, call their local APIs (Orpheus starts them and supplies their tokens), add a module (you
approve it in a dialog), open pages and launch apps. **Import a bank statement to Finigan** attaches statements
(CSV, OFX, PDF…) and asks Claude to show you the import preview before anything is written. Claude Code still asks
your permission for each tool call. The session keeps running while you use other pages; ⟳ restarts it, + starts a
new conversation. Settings → Claude sets the program, working folder (default `C:\Code`) and whether to continue the
last conversation.

The 🎤 button (and **Log habits by voice**, shown once Momentum's skill is installed) opens Windows voice typing
(Win+H) in the message box. The model picker at the top switches Claude's model (`--model` at start, `/model` while
running). The module picker next to it says what you're working on: each module can be given its own model
(there or in Settings → Claude), and the chat switches to it. Orpheus also starts that module's backend with
`HUB_CLAUDE_MODEL` set, which Finigan (advice, PDF reading, categorising) and The Informant use in place of their
own Claude model setting; changing it restarts a running module.

**What Claude can change, and undoing it**: from the Claude page or a question on the dashboard, Claude can write, edit, move and
delete notes; tick, add and edit to-dos; add, move, hide and set up dashboard panels, and read what they show; control the smart lights;
and call your modules' APIs. Everything it changes is listed with an **Undo** button: under the answer on the dashboard, and in *What Claude
changed* (right-click the Swarm, or the ↶ button on the Claude page). "Undo that" works too, and anything undone can be put back. Undoing keeps
whatever you've changed yourself since. Before anything is written to a module, Orpheus copies that module's data folder, so undoing puts the
whole module back to that moment (it says so and asks first); Night Shift, modules with over 200 MB of data and anything a module did outside this PC can't be undone.
Changes are kept for 30 days on this PC. These tools work on the dashboard's panels, and local models don't have them.

**Sessions and projects**: a tab beside the Claude and Local AI chats lists your earlier sessions by date, with a search box;
the arrow folds it away. The Claude list includes sessions from VS Code and terminals (Night Shift's are hidden unless you
turn them on under ⋯). Click one to carry on with it. If it was used in the last three minutes somewhere else, Orpheus
opens a copy instead. Right-click a session to rename it or add it to a **project**: a group of sessions about the same work, from either
page, with an optional description that every chat in it is given. Claude can list, search and read the other sessions in its
project (`project_sessions`, `project_search`, `project_session_read`), and nothing outside it. For a local model, press + above the message box
to pick sessions to show it; long ones are shortened to fit. Claude can't read a project's Local AI chats unless you allow it
for that project, because what it reads is sent to Anthropic. Projects are saved in `projects.json` in the settings folder. Claude Code
deletes its own sessions after 30 days by default (`cleanupPeriodDays` in its settings); Orpheus keeps the ones in a project for **a year** after
you last used them, and Local AI chats in a project until you delete them. Right-click any session and choose **Delete** to remove it (Claude's go to the Recycle Bin).

**Saved prompts**: one-click buttons under the chat. Right-click one to edit, move or delete it; **Save a prompt**
makes a new one (optionally tied to a module, so the chat switches to that module's model first).

**Local AI** (sidebar → Local AI, Ctrl+6): chat with the models in [Ollama](https://ollama.com) on this PC. Nothing
leaves the laptop and it uses no Claude usage. Replies stream in (Esc or ■ stops one) and are shown with Markdown;
under each reply are the model, its speed (tokens/s), the tokens it wrote and the time taken. Chats are saved in
`%LOCALAPPDATA%\Orpheus\local-ai\chats` (newest 200, plus any in a project); the page reopens the last one and + starts a new one. Models come in two groups from Ollama's list: **Efficient** (the official models) and
**Uncensored (abliterated)** (`huihui_ai/*` and names containing "abliterated" or "uncensored"; refusals removed,
measured less accurate). The model menu shows each one's size, whether it fits in free memory, and a one-line note.
While an uncensored model is active a warning strip shows above the chat and its replies are labelled. **Load** /
**Unload** put the model in memory now or free it (`keep_alive: 0`). Every request sends the context size (`num_ctx`)
and a short keep-alive, so models leave memory when idle. Thinking is off unless you allow it (it's slow on a CPU).

With Night Shift installed (`C:\Code\PersonalApps\NightShift\bin\nightshift.exe`, or the Night Shift module's folder),
two buttons appear under the chat. **Queue as Night Shift job** opens a form filled in from the conversation: title,
project, and either a Claude prompt or a local job (task type summarise / extract / classify / research, model
profile Efficient or Uncensored, optional model, text or question, and run now). **Draft title and prompt** asks the
current model to write them; you always check the form and press Queue. **Show the queue** lists Night Shift's jobs
with **Run now** on waiting local jobs. Orpheus runs `nightshift add`, `add --local … --json`, `list --json`, `run <id>`
and `models --json` with each value as a separate argument (no shell), and the origin `you (Orpheus)`. Local jobs need
the Night Shift version with the local worker; until then the Local model option is greyed out with the reason.

Settings → Local AI: Ollama's address (default `http://127.0.0.1:11434`), the default model for each group,
context size (4k–32k, default 8k), how long a model stays in memory (default 5 minutes), thinking, reopening the last
chat, starting Ollama with Orpheus, and pulling (with progress) or removing models.

**Claude usage** (Settings → Claude): tokens used in the last 5 hours, today and the last 7 days, for the chat
(Claude Code's own session files for the working folder) and for each module. Orpheus starts every module with
`HUB_USAGE_FILE` set; a module appends one JSON line per Claude call (`at`, `model`, `input_tokens`,
`output_tokens`, `cache_read_tokens`, `cache_write_tokens`, optional `cost_usd`; counts only, never content).
Finigan and The Informant do this. Claude doesn't expose how much of a plan is left, so this shows use, not allowance.

**Module reliability**: a module gets at least 60 seconds to start, and a failed start is retried once. Each start
is logged in detail (Log button). **Settings → Modules** shows each module's typical start time, recent
failures and current memory. Optionally, modules you haven't used for a set time are stopped to free memory
(Settings → Modules; modules that start with Orpheus are kept). When free memory drops below 1.5 GB, a banner names
the programs using the most and offers to stop running modules.

**Notifications**: **Today** lists alerts from modules and Orpheus's own notices (a module that
stopped, a failed backup, low memory), optionally also as Windows notifications (per module). A module publishes
alerts by adding `"x-notifications": {"path": "/api/notifications"}` to its manifest; Orpheus polls running modules
every minute with `?after=<last id>` and the module's token, expecting `{"notifications": [{"id", "title", "body",
"created_at"}]}`. Dealer does this.

**Module theme**: Orpheus hands its theme to every module page as CSS custom properties on `<html>` (`--hub-bg`,
`--hub-surface`, `--hub-surface-alt`, `--hub-line`, `--hub-text`, `--hub-subtext`, `--hub-accent`, `--hub-accent-soft`,
`--hub-on-accent`, `--hub-radius`, `--hub-radius-small`, `--hub-font`), sets `data-hub-theme="dark|light"`, and fires a
`hubtheme` event when you change the theme. Only colours and sizes are passed. A module can use them with fallbacks,
e.g. `background: var(--hub-bg, #15171c)`; Guardian and Privacy do. Pages also get the shared **design language**
tokens (`data-hub-design="3"`): `--hub-accent-2`, `--hub-accent-3`, `--hub-accent-gradient`, `--hub-chart-1` to `-3`, `--hub-font-heading`, `--hub-line-strong`, `--hub-danger`/`-success`/`-warning`, `--hub-hover`, `--hub-pressed`,
`--hub-hover-solid`, `--hub-track`, `--hub-text-2`, `--hub-faint`, `--hub-accent-glow`, `--hub-label-tracking`,
`--hub-focus-ring`, spacing (`--hub-space-3xs` … `--hub-space-3xl`), type (`--hub-type-caption` … `--hub-type-display`,
`--hub-font-mono`, `--hub-measure`), depth (`--hub-radius-large`, `--hub-highlight`, `--hub-shadow-overlay`, `--hub-scrim`,
`--hub-glass`) and motion (`--hub-duration-*`, `--hub-ease-*`). See [docs/design-language.md](docs/design-language.md)
for values, before/after examples and a checklist for modules, and [hub-kit](hub-kit/README.md) for a stylesheet to copy
into a module that already has all of it.

**Automatic backups** (Settings → Data and backups): off, every 6 hours, daily, every 3 days or weekly; keeps the newest 3–30.
**Move older ones to** puts all but the newest in another folder (the limit counts both), so a synced folder only ever holds one.
Each is a zip of Orpheus's settings folder and your notes folder, plus, optionally, each module's `.<name>_data` folder (files over 100 MB, and any browser profile a module keeps, are
left out). The zips are **not encrypted**: if the folder you save to looks cloud-synced (OneDrive, Dropbox, Google Drive or
iCloud, judged from its path), Settings says so under it, and you can still use it. **Restore from backup** accepts these zips. If your notes folder is an Obsidian vault you already had, a backup
takes every note in it and everything in Orpheus's own folder, but not the vault's other pictures and attachments.

**Notes** (sidebar → Notes, Ctrl+5): a notes app for what your modules and Claude produce. Notes are plain Markdown files
with a small YAML header (title, tags, sources, created, updated) in `%USERPROFILE%\Notes` (change it in Settings → Notes),
with Topics, Trips and Ideas folders and an `Inbox.md`. The editor formats as you type (headings, lists, tasks, tables,
code, links), saves by itself, and filters by folder, tag and last-updated date. A topic note grows: each addition is a
new section headed with its title, then a line with its date, where it came from and its `#tags`. Edits made in another
program show up straight away; if both sides changed, Orpheus asks which to keep. Deleted notes go to the Recycle Bin.

A note's title is its file name (the header's `title` is used when it only adds characters a file name can't have, such
as `:` or `?`), and "updated" is the later of the header's date and the file's own. Orpheus changes as little of a file as
it can: header lines it doesn't manage, comments, tag capitals and line endings stay as they were, and an edit on the
Notes page writes only the lines you changed. Notes containing `[[links]]`, `![[embeds]]` or `> [!callouts]` are
read-only on the Notes page (title, tags and folder can still be changed), because its editor would damage them.

**Obsidian** (Settings → Notes): Orpheus and [Obsidian](https://obsidian.md) can edit the same files. Two choices:

- **Use an existing vault.** The vault becomes the notes folder. Your notes are copied into a folder in it (`Orpheus` by
  default), where new notes from modules and Claude also go; the old notes folder is left as it was. If a file is already
  there and differs, the vault's is kept and yours is put beside it as `Name (from Orpheus).md`. Modules can only add to
  notes in that folder; Claude and you can reach the whole vault.
- **Use my notes folder as a vault.** Nothing moves. In Obsidian, choose **Open folder as vault** and pick the folder.

With sharing on and Obsidian installed, the **Notes page is Obsidian itself**: its real window, held over the page, with
your plugins and settings. The first time, the page shows the one step needed in Obsidian. **Pop out** makes it an
ordinary window until you open Notes again, and **Use Orpheus's editor** switches back to the built-in one. Closing
Orpheus closes Obsidian too if Orpheus started it. While you're typing in Obsidian, its own shortcuts apply, not Orpheus's.

Then **Open in Obsidian** (Settings, or on a note) opens that file. Orpheus never edits Obsidian's own settings. Renaming
a note in Orpheus doesn't update `[[links]]` to it, so rename linked notes in Obsidian. Restart running modules after
changing the folder. Anyone who used the earlier one-way "Copy to Obsidian" is moved to the shared vault at the next
start, keeping files edited on either side.

**Notes from modules**: Orpheus gives every module two environment variables. `HUB_NOTES_INBOX` is a folder for that module
alone; `HUB_NOTES_DIR` is the notes folder (in an existing vault, Orpheus's folder in it), for reading notes. To add to a note, write a JSON file into the inbox under a
temporary name, then rename it to end in `.json`. Orpheus picks it up within a second, even after the module has stopped:

```json
{"action": "append", "topic": "Job interviews", "title": "Mock interview: system design",
 "markdown": "- Asked about caching\n- Follow up on queues", "tags": ["interview"], "folder": "Topics"}
```

`append` adds a section to the note called `topic`. If there's no such note it's created in `folder` (default Topics);
with no topic the section goes to the Inbox. `date` (ISO) is optional. `{"action": "create", "title": …, "folder": …,
"markdown": …, "tags": […]}` makes a new note. A request that can't be applied is renamed `.failed`, with a
`.failed.txt` beside it saying why, and you get a notification. Notes record which module wrote them. In Python:

```python
import json, os, uuid

def add_note(topic, markdown, title=None, tags=()):
    inbox = os.environ.get("HUB_NOTES_INBOX")
    if not inbox:
        return  # not running inside Orpheus
    os.makedirs(inbox, exist_ok=True)
    tmp = os.path.join(inbox, f"{uuid.uuid4().hex}.tmp")
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump({"action": "append", "topic": topic, "title": title,
                   "markdown": markdown, "tags": list(tags)}, f)
    os.replace(tmp, tmp[:-4] + ".json")
```

**Notes for Claude**: the `orpheus` MCP server has `notes_list`, `notes_read`, `notes_search`, `notes_append`,
`notes_create`, `notes_edit` and `notes_delete`, so you can ask Claude to look something up in your notes or file a summary into a topic.
`open_in_hub` with `notes:<path>` opens a note.

**Orpheus Link** (Settings → Devices, off by default): pairs two of your own PCs over [Tailscale](https://tailscale.com), so
each module opens with the latest copy of its data, whichever PC last used it, even if that one has since been shut.

*Pairing.* Both PCs need Tailscale (signed in to the same account), this version of Orpheus, and Orpheus open.
1. On both PCs: Settings → Devices → switch it on. It should say "On, at 100.…". If Windows Firewall asks about Orpheus, allow private networks.
2. On one PC: **Pair another PC**. It shows a 6-digit code (10 minutes, 5 tries, one use).
3. On the other: **Enter a code**, choose the first PC, type the code.
4. **Sync with …** opens: every module's size and date on both sides, and what to do with each. Nothing is copied until you
   press Apply. **Compare data** opens it again later.

*How it works.* A module's data stays in its own `.<name>_data` folder in its project, as before. A small
`.orpheus-link.json` in it holds a version number, a hash, and which PC made it. When a module stops with changed data,
the version goes up, and the other PC is told so it can fetch the copy straight away (see below). When you open a module,
Orpheus also asks the other PC what it has:

| The other PC | What happens here |
|---|---|
| has newer data | backed up here, fetched, checked, swapped in, then the module starts |
| is off or unreachable | starts with this PC's data; the title bar says "not synced: other PC offline" (adds about 2 s, once) |
| has the module open | starts with this PC's data; the title bar says so |
| changed too, since they last matched | nothing is overwritten. You choose: keep this PC's, take the other's, or decide later |

A fetched copy must pass a SHA-256 check for every file and SQLite's `integrity_check` before anything here is replaced, and
the swap is a folder rename, so it happens completely or not at all. The last 5 replaced copies per module are in
`%LOCALAPPDATA%\Orpheus\link-backups`; **Backups** next to a module puts one back. **Transfers** lists every copy sent and received.

*Sending changes when a module stops.* The PC that used it sends a short message ("this module changed", no data). If the
module is stopped on the other PC and only the first one changed it, the other fetches it in the background, with the same
checks and backup as above. A conflict or a first sync is left for you to choose. It's still only ever fetching: nothing is
written to a PC by the other one.

- If the other PC is asleep, off, or has the module open, the message is sent again every minute while Orpheus stays open, and
  once more the next time it starts.
- Closing Orpheus stops the modules and waits up to 5 seconds for the other PC to fetch what changed, with a window saying so
  (**Close now** skips it). Nothing waits when Windows is shutting down or signing out, and a laptop that sleeps when you shut
  the lid can't send: close the module or Orpheus first and give it a moment. A copy cut off part-way changes nothing.
- Both PCs need this version. An older one ignores the message and still fetches on opening.

*Things to know.* A PC gets the other's latest data only if both were on, with Orpheus open and the module stopped, at some
point after the change: when it stopped, or else when you open it. The two
copies are never merged: it's one whole copy or the other. Every module syncs by default except Guardian and Privacy, whose data
describes the PC they're on (you can switch them on), and Night Shift, whose folder is never copied: it shares its jobs instead. The Informant and Quizzler keep no `.<name>_data` folder in their module's project, so there's nothing to sync.

*Night Shift jobs.* Copying Night Shift's queue would make both PCs run every job, so each PC keeps its own queue and reads the other's
(**Share Night Shift's jobs**, on by default once the link is on). Every minute, each PC refreshes what the other is running, has
waiting and has finished in the last two weeks. You see it in Local AI → Show the queue, and in Settings → Link.

When the same job is on both (same project folder and same title; for local-model jobs the same input too), one PC does it and the
other moves its copy to Night Shift's Ideas and notifies you:

| The other PC has it | This PC's waiting copy |
|---|---|
| running, paused or waiting for a limit | held |
| waiting too | held if the other PC's was queued first |
| finished since this one was queued | held |

Queue a held job again to run it anyway; it isn't held twice. If both are already running, nothing is stopped: you're told, and choose.
A held job isn't queued again by itself if the other PC's copy fails or is deleted.
Titles, project names, status and progress are shared, never prompts, and a PC only ever changes its own queue. To move a job to the other PC,
use **Send to …** in Show the queue. That uses Night Shift's own link (its Settings → Other laptop), which keeps a job in one queue only.
Limits: both PCs need Orpheus open and connected, with the Night Shift module running to hold a job. While they can't reach each other, both may start the same job.

*Why not OneDrive?* A live SQLite database is up to three files that must stay in step (the database, its write-ahead log and an index).
OneDrive copies them one at a time while they're changing, which can corrupt the database, and when both PCs write it makes a
"-PCNAME" conflict copy that no module will ever read. The link only moves finished, consistent snapshots (made with
SQLite's backup API) while the module is stopped.

*Local models.* **Share my local models** lets a paired PC use this PC's Ollama (chat, embeddings and the model list; never adding,
removing or changing models). On the other PC, **Local AI uses models on** picks it.

**Lights by hand**: the Lights widget's menu can add a bulb from its device ID and local key (no Tuya account),
for keys you got another way.

**Pull requests**: a panel lists the open ones on your projects' GitHub repositories, and **Needs you** on the dashboard and
Today mentions any that aren't drafts. It asks through GitHub's own command line (`gh`), every ten minutes.

**Top bar and profile menu**: every page and module has the date, the time and a profile button at the top right. Its menu
opens Settings, keys, devices, updates and backups, and on the dashboard also adds, arranges and refreshes panels.
- **Settings** is split into sections: how Orpheus looks and behaves, your apps and AI, and you and this PC.
- **Keys and subscriptions**: whether you're signed in to Claude, GitHub and Tailscale, and which API keys each module has.
  A key you type is saved in that module's own `.env` file and never shown again.
- **Devices**: your Tailscale devices, phones paired with Night Shift, and Orpheus Link.
- **Setup and updates**: looks on GitHub once a day for new versions (it only looks; you can switch it off), updates
  everything in one go, installs missing programs, and gives you the command that sets up another PC. A dot on the profile
  button means something new is waiting.

**Sidebar**: Orpheus's own pages stay at the top and the modules scroll under them. A small arrow at the bottom means there
are more; scroll or click it. The arrow beside the name folds the sidebar down to just the icons. The logo takes the
theme's two accent colours.

**Windows integration**: Start Menu, desktop and start-with-Windows shortcuts (Settings page),
a single running instance, and **Ctrl+Alt+H** to summon or hide Orpheus from anywhere.

## Keyboard

| Keys | Action |
|---|---|
| Ctrl+Alt+H | Bring Orpheus to the front / minimise it (works anywhere) |
| Ctrl+F or Ctrl+K | Search apps (with the Apps page on) |
| Ctrl+N | Add an app (with the Apps page on) |
| Ctrl+1 / 2 / 3 / 4 / 5 / 6 / 7 | Dashboard / Apps / Settings / Claude / Notes / Local AI / Today |

## Security notes

- **No background network access to file shares.** Icons, previews and the background image are only
  loaded from local disks. Network paths (`\\server\share`, `file://host/…`, mapped network drives)
  are only touched when you launch an app or open its location, because merely probing such a path
  makes Windows send your login hash to that server. Apps on a network share show a letter instead of an icon.
- **Backups are trusted input.** A backup decides what every tile runs. Restoring one warns you how many
  apps run as administrator or point at a network share. Only restore backups you made yourself.
- **Web search only opens http(s) addresses**, and weather coordinates are validated before use.
- **Single instance per user and session.** Another account can't hijack or signal your Orpheus.
- **Running Orpheus as administrator** shows a warning, because every app launched from it inherits admin rights.
- **Hub modules are approved, then pinned.** Orpheus stores a hash of each approved manifest. If the manifest
  changes, Orpheus asks again before running it. Backends listen on 127.0.0.1 only and get a fresh random
  token each start. The token is passed in the environment and the URL fragment, never on the command line.
  The embedded browser can only navigate within the module's own origin (other links open in your browser),
  has no access to Orpheus, and denies all permission requests (camera, location and so on). Restoring a
  backup clears module approvals.
- **Claude stays local to you.** The `orpheus` MCP server listens on a named pipe only your Windows account can open.
  `Orpheus.exe --mcp-bridge` (started by Claude Code) just relays to it. Module calls are limited to each module's
  `/api/*` and `/health` routes on 127.0.0.1, adding a module always needs your approval in a dialog, and
  the orpheus tools only pass data on to your own local modules. Files you attach are read by Claude Code, so their
  contents are part of your Claude conversation (processed by Anthropic, like anything else you share with Claude). The chat page is served
  from inside the exe and can't navigate anywhere else.
- **The microphone is only open while you're dictating or in a training session.** Sound goes to the voice engine on this PC and is never saved. The
  words are sent to Claude when you ask a question. Voice training keeps only words: its fixes and scores are in Orpheus's settings. The voice models are pinned to one version and checked against a
  SHA-256 before use.
- **A question asked from the dashboard is held on a short lead**, because words can be misheard. Claude can read files in the chat's
  working folder (not `.env` files) and use Orpheus's tools, but can't edit files, run commands, go online or add a module. Notes, to-dos, panels
  and lights change at once, with Undo. Orpheus shows you exactly what would be sent and asks before anything is written to a module, and before an app is opened.
- **Local AI stays on this PC.** Chats go only to the Ollama address in Settings and are saved in your local profile.
  Model replies are shown as text only (Markdown is turned into document text, never markup that can run), and
  links open in your browser only if they're http(s). Night Shift is called with an argument list, never through a
  shell, and nothing is queued until you press Queue.
- **Orpheus Link listens only on Tailscale.** Off by default. When on, it binds this PC's own Tailscale address (100.64.0.0/10 on
  Tailscale's network adapter), never `0.0.0.0` or your Wi-Fi, and contacts only Tailscale addresses. It uses plain HTTP because Tailscale (WireGuard)
  already encrypts everything between the two PCs. Every request needs the paired PC's 256-bit key, one for each direction; incoming keys are
  stored as hashes and compared in constant time, outgoing ones are encrypted for your Windows account. A paired PC can read the data of
  every module that syncs and the titles of Night Shift's jobs, so only pair your own PCs. It can't write here: each PC only ever fetches (it can say a module
  changed, which only makes this PC look and fetch).
- **Secrets don't sync.** Files whose name looks like a key, password or token (`.env`, `*.pem`, `*.key`, `*token*.json`…) are left out when sending and refused
  when receiving, and each PC keeps its own. This goes by file name: something secret stored *inside* a module's database goes with the database.
- **Developer switches** (`--notestest`, `--selftest`, `--linktest`, `--capture`, `--hubkit`, `--data`, `ORPHEUS_DATA`) exist only in Debug builds, not in the installed exe.
- Settings (including notes and to-dos) are stored as plain JSON in your profile, protected by normal
  Windows account permissions. Don't keep passwords in the Notes widget.

## Data

Settings live in `%APPDATA%\Orpheus\config.json`. Module logs and the embedded browser profile live in `%LOCALAPPDATA%\Orpheus`. Use **Settings → Data and backups** to back up and restore it.

Orpheus used to be called MyHub. The first time Orpheus starts it renames the old `MyHub` folders in `%APPDATA%` and
`%LOCALAPPDATA%` to `Orpheus`, so nothing is lost; install.ps1 replaces `MyHub.exe` and its shortcuts.

## Adding a panel

1. Add it to `P` in `src/Orpheus/Assets/dash/dash.js` or `more.js`: a name and a `draw()` that returns HTML and its charts.
2. Add its type to `DashPanels.Types` (and `Extras` if it starts off the dashboard), and any options to `Rules`, which refuses everything else.
3. Give it a line in `ABOUT` (menu.js) so **Add a widget** offers it.
4. While its data is on the way, draw `wait(key, shape)`: a still placeholder in the shape of the panel (`SHAPES` in dash.js).

## Development

Open `Orpheus.sln` in Visual Studio or Rider, or from a terminal:

```powershell
dotnet test                 # unit tests (src/Orpheus.Tests)
cd src/Orpheus
dotnet run
# Checks that don't touch your real settings:
$env:ORPHEUS_DATA = "$env:TEMP\orpheus-test"   # or add: --data <folder>
dotnet run -- --selftest $env:TEMP\orpheus-test\out   # services, icons, app scan -> selftest.txt
dotnet run -- --capture  $env:TEMP\orpheus-test\shots # renders each page to PNG (Local AI with sample data, normal and
                                                      # short window, plus its forms; never contacts Ollama or runs Night Shift)
dotnet run -- --capture  $env:TEMP\orpheus-test\loading --part loading # slow, failing and stuck pages, and the dashboard's
                                                      # placeholders, in a dark and a light theme -> loading.txt
dotnet run -- --notestest $env:TEMP\orpheus-test\notes # notes shared with Obsidian, on temporary folders -> notestest.txt
# the docked Obsidian: set ORPHEUS_TEST_OBSIDIAN (made-up vault) and ORPHEUS_OBSIDIAN_PROFILE (scratch profile), then --capture <folder> -> obsidian.txt
dotnet run -- --linktest $env:TEMP\orpheus-test\link  # two link ends on loopback with made-up data -> linktest.txt
dotnet run -- --moduletest <module folder> <out dir> # end-to-end hub module check
dotnet run -- --hubkit ../../hub-kit <out dir>       # hub-kit: values match the hub's, contrast in every scheme, pictures
```
