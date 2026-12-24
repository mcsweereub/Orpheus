# Orpheus Setup

Installs Orpheus and any of its modules on a Windows PC, or checks an existing install.

## Install

1. Download [setup.ps1](setup.ps1) and [workspace.json](workspace.json) into the same folder (or clone this repo).
2. Open PowerShell in that folder and run:

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\setup.ps1
   ```

3. Pick the modules you want from the list (Enter = all).

It installs what's missing (Git, .NET 10, uv, Node.js) with `winget`, downloads each project into `C:\Code`
(`-Root D:\Somewhere` to change), builds it, installs the other programs it uses, and installs Orpheus with a Start Menu
entry. For The Informant those programs are a windowless browser, Tesseract and Claude Code. Windows may ask
for permission while tools install. Run it again at any time: it updates what's there and fills in what's missing.

Then open Orpheus, click **Add module** and pick each module's folder under `C:\Code\PersonalApps`.
Orpheus shows the command each module will run and asks you to approve it.

## Options

| | |
|---|---|
| `-All` | install everything without asking |
| `-Projects Momentum,Scholar` | install just these (plus Orpheus and anything they need) |
| `-Check` | report what's installed, missing or has unsaved changes; changes nothing |
| `-WithOptional` | also install Ollama (free local AI) and the GitHub CLI |
| `-NoLaunch` | don't start Orpheus at the end |

## What it doesn't do

- **Copy anyone's data or keys.** Settings, notes, module data and `.env` files stay on the PC they were made on.
  To share module data between your own PCs, pair them with Orpheus Link (Settings → Devices); see the main README.
- **Sign you in to Claude.** Claude features need [Claude Code](https://claude.com/claude-code) and your own Claude
  account; everything else works without it.
- **Install private modules** unless you're signed in to GitHub (`gh auth login`) with access to them.

Windows SmartScreen may warn about an unknown publisher: the scripts aren't code-signed. Read them first if you like;
they're plain text.
