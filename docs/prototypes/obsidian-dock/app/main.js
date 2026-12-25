// Stand-in for Obsidian: a frameless Electron window with a text box. Logs what it receives.
const { app, BrowserWindow, ipcMain } = require("electron");
const fs = require("fs");
const log = process.env.DOCK_LOG, hostPid = Number(process.env.DOCK_HOST);
const say = (o) => fs.appendFileSync(log, JSON.stringify({ at: Date.now(), ...o }) + "\n");
app.setPath("userData", __dirname + "/userdata");
app.on("window-all-closed", () => say({ e: "all-windows-closed" }));
app.whenReady().then(async () => {
  const w = new BrowserWindow({ width: 600, height: 400, frame: false, webPreferences: { nodeIntegration: true, contextIsolation: false } });
  w.on("focus", () => say({ e: "focus" })); w.on("blur", () => say({ e: "blur" })); w.on("closed", () => say({ e: "closed" }));
  ipcMain.on("log", (_e, o) => say(o));
  await w.loadFile("dock.html");
  say({ e: "loaded" });
  const alive = (pid) => { try { process.kill(pid, 0); return true; } catch { return false; } };
  const t = setInterval(() => {
    if (alive(hostPid)) return;
    clearInterval(t);
    setTimeout(() => { say({ e: "host-gone", destroyed: w.isDestroyed(), visible: !w.isDestroyed() && w.isVisible() }); app.exit(0); }, 1000);
  }, 200);
  setTimeout(() => { say({ e: "timeout" }); app.exit(1); }, 40000);
});
