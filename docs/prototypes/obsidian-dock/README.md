# Docking test

Tests holding an Electron window (a stand-in for Obsidian) over part of a WPF window. Results and conclusions are in
[obsidian-in-orpheus.md](../../obsidian-in-orpheus.md). Not part of Orpheus or its build.

In `app`, run `npm install`, then `npx electron --version` (which downloads Electron). In this folder run
`dotnet build -c Release`, then, with full paths:

    host.exe <child|owned|follow> <app\node_modules\electron\dist\electron.exe> <app folder> <log file>

One run takes about 10 seconds. It moves the mouse and types a few letters, but only while a test window is in front. The app's log is
the log file; the host's is the same name plus `.host`. Run one mode at a time, as they share the keyboard.
