// Orpheus's Notes page. Runs inside Orpheus's embedded browser; Orpheus reads and writes the note files and answers
// requests sent with chrome.webview.postMessage. The editor (Milkdown Crepe) is WYSIWYG but saves plain Markdown.
import { CrepeBuilder } from "@milkdown/crepe/builder";
import { blockEdit } from "@milkdown/crepe/feature/block-edit";
import { cursor } from "@milkdown/crepe/feature/cursor";
import { linkTooltip } from "@milkdown/crepe/feature/link-tooltip";
import { listItem } from "@milkdown/crepe/feature/list-item";
import { placeholder } from "@milkdown/crepe/feature/placeholder";
import { table } from "@milkdown/crepe/feature/table";
import { toolbar } from "@milkdown/crepe/feature/toolbar";
import "@milkdown/crepe/theme/common/prosemirror.css";
import "@milkdown/crepe/theme/common/reset.css";
import "@milkdown/crepe/theme/common/block-edit.css";
import "@milkdown/crepe/theme/common/cursor.css";
import "@milkdown/crepe/theme/common/link-tooltip.css";
import "@milkdown/crepe/theme/common/list-item.css";
import "@milkdown/crepe/theme/common/placeholder.css";
import "@milkdown/crepe/theme/common/table.css";
import "@milkdown/crepe/theme/common/toolbar.css";
import "@milkdown/crepe/theme/classic.css";
import "./notes.css";

// ---------------------------------------------------------------- host bridge

interface NoteInfo { path: string; title: string; folder: string; tags: string[]; sources: string[]; sourceLabels: string[]; created: string; updated: string; version: string; }
interface Note extends NoteInfo { body: string; readOnly: boolean; }
interface ListData { notes: NoteInfo[]; folders: string[]; root: string; obsidian: boolean; inbox: string; }
interface Hit { path: string; title: string; snippet: string; }

const webview = (window as any).chrome?.webview;
let nextId = 1;
const pending = new Map<number, { resolve: (v: any) => void; reject: (e: Error) => void }>();

function call<T = any>(t: string, args: Record<string, unknown> = {}): Promise<T> {
  const id = nextId++;
  return new Promise<T>((resolve, reject) => {
    pending.set(id, { resolve, reject });
    webview?.postMessage({ t, id, ...args });
  });
}

webview?.addEventListener("message", (e: MessageEvent) => {
  const m = e.data;
  if (m.t === "reply") {
    const p = pending.get(m.id);
    if (!p) return;
    pending.delete(m.id);
    if (m.ok) p.resolve(m.data);
    else { const err = new Error(m.error || "Something went wrong."); (err as any).code = m.code; (err as any).data = m.data; p.reject(err); }
  } else if (m.t === "changed") onExternalChange();
  else if (m.t === "open") openNote(m.path);
});

// ---------------------------------------------------------------- helpers

const $ = <T extends HTMLElement = HTMLElement>(id: string) => document.getElementById(id) as T;
function h(tag: string, attrs: Record<string, any> = {}, ...kids: (Node | string | null | false | undefined)[]): HTMLElement {
  const el = document.createElement(tag);
  for (const [k, v] of Object.entries(attrs)) {
    if (v == null || v === false) continue;
    if (k === "class") el.className = v;
    else if (k.startsWith("on")) el.addEventListener(k.slice(2), v);
    else el.setAttribute(k, v === true ? "" : String(v));
  }
  for (const kid of kids) if (kid != null && kid !== false) el.append(kid instanceof Node ? kid : String(kid));
  return el;
}

// Tags are the same whatever their capitals, as in Obsidian.
const sameTag = (a: string, b: string) => a.toLowerCase() === b.toLowerCase();

function ago(iso: string): string {
  const d = new Date(iso);
  const s = (Date.now() - d.getTime()) / 1000;
  if (s < 60) return "just now";
  if (s < 3600) return `${Math.round(s / 60)} min ago`;
  if (s < 86400) return `${Math.round(s / 3600)} h ago`;
  if (s < 7 * 86400) return d.toLocaleDateString("en-GB", { weekday: "short" });
  return d.toLocaleDateString("en-GB", { day: "numeric", month: "short", year: d.getFullYear() === new Date().getFullYear() ? undefined : "numeric" });
}
const longDate = (iso: string) => new Date(iso).toLocaleString("en-GB", { day: "numeric", month: "short", year: "numeric", hour: "2-digit", minute: "2-digit" });

function status(text: string, error = false) {
  const s = $("status");
  s.textContent = text;
  s.classList.toggle("error", error);
}

// ---------------------------------------------------------------- state

let data: ListData = { notes: [], folders: [], root: "", obsidian: false, inbox: "Inbox.md" };
let view = "all";            // all | inbox | folder:<name> | tag:<name>
let when = "all";            // all | today | week | month
let query = "";
let hits: Hit[] | null = null;

let current: Note | null = null;
let editor: CrepeBuilder | null = null;
let baseline = "";           // the editor's Markdown as loaded, so opening a note never counts as an edit
let dirty = false;
let saving: Promise<void> | null = null;
let saveTimer = 0;
let editorGen = 0;

// ---------------------------------------------------------------- list

async function refresh() {
  data = await call<ListData>("list");
  $("obsidian").hidden = !data.obsidian;
  if (query) hits = await call<Hit[]>("search", { q: query });
  renderSide();
  renderList();
}

function inView(n: NoteInfo): boolean {
  if (view === "inbox" && n.path !== data.inbox) return false;
  if (view.startsWith("folder:")) { const f = view.slice(7); if (n.folder !== f && !n.folder.startsWith(f + "/")) return false; }
  if (view.startsWith("tag:") && !n.tags.some(t => sameTag(t, view.slice(4)))) return false;
  if (when !== "all") {
    const days = when === "today" ? 1 : when === "week" ? 7 : 30;
    const start = when === "today" ? new Date(new Date().toDateString()).getTime() : Date.now() - days * 86400000;
    if (new Date(n.updated).getTime() < start) return false;
  }
  return true;
}

function renderSide() {
  const nav = $("nav");
  nav.replaceChildren();
  const item = (key: string, label: string, count: number, icon: string, indent = 0) =>
    h("button", { class: "nav" + (view === key ? " on" : ""), style: indent ? `padding-left:${12 + indent * 14}px` : null, onclick: () => { view = key; renderSide(); renderList(); } },
      h("span", { class: "glyph" }, icon), h("span", { class: "label" }, label), h("span", { class: "count" }, String(count)));
  nav.append(item("all", "All notes", data.notes.length, ""));
  nav.append(item("inbox", "Inbox", data.notes.some(n => n.path === data.inbox) ? 1 : 0, ""));
  for (const f of data.folders) {
    const depth = f.split("/").length - 1;
    const count = data.notes.filter(n => n.folder === f || n.folder.startsWith(f + "/")).length;
    nav.append(item("folder:" + f, f.split("/").pop()!, count, "", depth));
  }
  nav.append(h("button", { class: "nav add", onclick: newFolder }, h("span", { class: "glyph" }, ""), h("span", { class: "label" }, "New folder")));

  const whenEl = $("when");
  whenEl.replaceChildren(...([["all", "Any time"], ["today", "Today"], ["week", "7 days"], ["month", "30 days"]] as const).map(([k, label]) =>
    h("button", { class: "chip" + (when === k ? " on" : ""), onclick: () => { when = k; renderSide(); renderList(); } }, label)));

  const counts = new Map<string, number>();
  const names = new Map<string, string>(); // one chip per tag, as first written
  for (const n of data.notes) for (const t of n.tags) {
    const name = names.get(t.toLowerCase()) ?? t;
    names.set(t.toLowerCase(), name);
    counts.set(name, (counts.get(name) ?? 0) + 1);
  }
  const tagsEl = $("tags");
  const sorted = [...counts.entries()].sort((a, b) => b[1] - a[1] || a[0].localeCompare(b[0]));
  tagsEl.replaceChildren(...(sorted.length ? sorted.map(([t, c]) =>
    h("button", { class: "chip" + (view === "tag:" + t ? " on" : ""), title: `${c} note(s)`, onclick: () => { view = view === "tag:" + t ? "all" : "tag:" + t; renderSide(); renderList(); } }, "#" + t))
    : [h("span", { class: "muted small" }, "No tags yet")]));
}

function viewLabel(): string {
  if (query) return `Results for “${query}”`;
  if (view === "inbox") return "Inbox";
  if (view.startsWith("folder:")) return view.slice(7);
  if (view.startsWith("tag:")) return "#" + view.slice(4);
  return "All notes";
}

function renderList() {
  const items = $("items");
  let rows: { path: string; title: string; sub: string; extra?: string; tags: string[]; sources: string[] }[];
  if (query && hits) {
    const byPath = new Map(data.notes.map(n => [n.path, n]));
    rows = hits.map(x => { const n = byPath.get(x.path); return { path: x.path, title: x.title, sub: n ? ago(n.updated) : "", extra: x.snippet, tags: n?.tags ?? [], sources: n?.sourceLabels ?? [] }; });
  } else {
    rows = data.notes.filter(inView).map(n => ({ path: n.path, title: n.title, sub: ago(n.updated) + (n.folder ? " · " + n.folder : ""), tags: n.tags, sources: n.sourceLabels }));
  }
  $("list-head").replaceChildren(h("div", { class: "list-title" }, viewLabel()), h("div", { class: "muted small" }, `${rows.length} note${rows.length === 1 ? "" : "s"}`));
  items.replaceChildren(...(rows.length ? rows.map(r =>
    h("button", { class: "item" + (current?.path === r.path ? " on" : ""), onclick: () => openNote(r.path) },
      h("div", { class: "item-title" }, r.title || "Untitled"),
      h("div", { class: "item-sub" }, r.sub, r.sources.filter(s => s !== "you").length ? h("span", { class: "src" }, r.sources.filter(s => s !== "you").join(", ")) : null),
      r.extra ? h("div", { class: "item-snippet" }, r.extra) : null,
      r.tags.length ? h("div", { class: "item-tags" }, r.tags.slice(0, 5).map(t => "#" + t).join(" ")) : null))
    : [h("div", { class: "empty small" }, query ? "Nothing matches." : "No notes here yet.")]));
}

// ---------------------------------------------------------------- opening and editing

async function openNote(path: string) {
  if (current?.path === path && !$("note").hidden) return;
  await flush();
  let note: Note;
  try { note = await call<Note>("read", { path }); }
  catch (e: any) { alert(e.message); await refresh(); return; }
  await show(note);
  renderList();
}

async function show(note: Note) {
  current = note;
  dirty = false;
  $("empty").hidden = true;
  $("note").hidden = false;
  $("conflict").hidden = true;
  ($("title") as HTMLTextAreaElement).value = note.title;
  renderFolderSelect();
  renderTags();
  renderMeta();
  status("");
  $("readonly").hidden = !note.readOnly;
  await mountEditor(note.body, note.readOnly);
}

// The + and drag buttons hang left of the text: 66px of them plus a 16px gap. A narrow note pane hasn't the room and
// would cut them off, so there only the drag button shows, slim enough for the padding ("/" still adds blocks).
// Called each time the handle is about to be placed; returns the gap.
function fitBlockHandle({ editorDom, blockDom }: { editorDom: HTMLElement; blockDom: HTMLElement }): number {
  const room = editorDom.getBoundingClientRect().left - $("pane").getBoundingClientRect().left;
  const compact = room < 82;
  blockDom.classList.toggle("compact", compact);
  return compact ? 0 : 16;
}

async function mountEditor(markdown: string, readOnly: boolean) {
  const gen = ++editorGen;
  if (editor) { const old = editor; editor = null; await old.destroy(); }
  if (gen !== editorGen) return;
  const root = $("editor");
  root.replaceChildren();
  const ed = new CrepeBuilder({ root, defaultValue: markdown });
  ed.addFeature(cursor)
    .addFeature(listItem)
    .addFeature(linkTooltip)
    .addFeature(placeholder, { text: "Type here. Press / for headings, lists, checklists and tables.", mode: "doc" })
    .addFeature(toolbar)
    .addFeature(table)
    .addFeature(blockEdit, { advancedGroup: { image: null, math: null }, blockHandle: { getOffset: fitBlockHandle } });
  ed.on(api => api.markdownUpdated((_ctx, md) => {
    if (ed !== editor || current?.readOnly) return;
    if (md !== baseline) markDirty();
  }));
  await ed.create();
  if (gen !== editorGen) { await ed.destroy(); return; }
  ed.setReadonly(readOnly);
  editor = ed;
  baseline = ed.getMarkdown();
}

function markDirty() {
  dirty = true;
  status("Editing…");
  clearTimeout(saveTimer);
  saveTimer = window.setTimeout(() => void save(), 700);
}

async function save(force = false): Promise<void> {
  if (saving) { await saving; if (!dirty) return; }
  if (!current || !dirty) return;
  clearTimeout(saveTimer);
  const note = current;
  // The editor restyles Markdown, so the text is only sent if it was changed, with what it looked like before:
  // Orpheus then writes just the changed lines.
  const typed = editor && !note.readOnly ? editor.getMarkdown() : null;
  const loaded = baseline;
  const body = typed !== null && typed !== loaded ? typed : null;
  const title = ($("title") as HTMLTextAreaElement).value.replace(/[\r\n]+/g, " ").trim() || "Untitled";
  dirty = false;
  status("Saving…");
  saving = (async () => {
    try {
      const r = await call<{ path: string; version: string; updated: string }>("save", { path: note.path, version: note.version, title, folder: note.folder, tags: note.tags, body, loaded: body === null ? null : loaded, force });
      if (current === note) {
        Object.assign(note, { path: r.path, version: r.version, updated: r.updated, title, folder: r.path.includes("/") ? r.path.slice(0, r.path.lastIndexOf("/")) : "" });
        if (body !== null) baseline = body;
        status("Saved");
        renderMeta();
      }
      await refresh();
    } catch (e: any) {
      dirty = true;
      if (e.code === "conflict") showConflict();
      else status(e.message, true);
    } finally { saving = null; }
  })();
  await saving;
}

async function flush() {
  if (dirty) await save();
  else if (saving) await saving;
}

function showConflict() {
  const b = $("conflict");
  b.hidden = false;
  status("Not saved", true);
  b.replaceChildren(
    h("span", {}, "This note changed while you were editing (a module or another program added to it)."),
    h("button", { onclick: async () => { b.hidden = true; dirty = false; const p = current!.path; current = null; await openNote(p); } }, "Load the latest (lose my edits)"),
    h("button", { onclick: async () => { b.hidden = true; dirty = true; await save(true); } }, "Keep mine (replace it)"));
}

async function onExternalChange() {
  await refresh();
  if (!current || dirty || saving) return;
  const info = data.notes.find(n => n.path === current!.path);
  if (!info) {
    // Deleted or renamed elsewhere.
    current = null; $("note").hidden = true; $("empty").hidden = false; renderList();
    return;
  }
  if (info.version !== current.version) {
    const note = await call<Note>("read", { path: current.path });
    const scroller = $("pane");
    const top = scroller.scrollTop;
    await show(note);
    scroller.scrollTop = top;
  }
}

// ---------------------------------------------------------------- note header: folder, tags, meta

function renderFolderSelect() {
  const sel = $("folder") as HTMLSelectElement;
  sel.replaceChildren(h("option", { value: "" }, "No folder"), ...data.folders.map(f => h("option", { value: f }, f)), h("option", { value: "\u0000new" }, "New folder…"));
  sel.value = current?.folder ?? "";
}

($("folder") as HTMLSelectElement).addEventListener("change", async e => {
  const sel = e.target as HTMLSelectElement;
  if (!current) return;
  let folder = sel.value;
  if (folder === "\u0000new") {
    const name = prompt("Name of the new folder:");
    if (!name?.trim()) { sel.value = current.folder; return; }
    await call("newFolder", { name: name.trim() });
    folder = name.trim();
  }
  current.folder = folder;
  dirty = true;
  await save();
  renderFolderSelect();
});

function renderTags() {
  const box = $("tag-edit");
  const input = h("input", { class: "tag-input", placeholder: current?.tags.length ? "" : "Add tags", spellcheck: "false" }) as HTMLInputElement;
  const add = (raw: string) => {
    const t = raw.trim().replace(/^#/, "").replace(/\s+/g, "-").replace(/[^\p{L}\p{N}\-_/]/gu, "");
    if (!t || !current || current.tags.some(x => sameTag(x, t))) return;
    current.tags.push(t);
    renderTags();
    markDirty();
    ($("tag-edit").querySelector(".tag-input") as HTMLInputElement)?.focus();
  };
  input.addEventListener("keydown", e => {
    if ((e.key === "Enter" || e.key === "," || e.key === " ") && input.value.trim()) { e.preventDefault(); add(input.value); }
    else if (e.key === "Backspace" && !input.value && current?.tags.length) { current.tags.pop(); renderTags(); markDirty(); }
  });
  input.addEventListener("blur", () => { if (input.value.trim()) add(input.value); });
  box.replaceChildren(...(current?.tags ?? []).map(t =>
    h("span", { class: "tag" }, "#" + t, h("button", { title: "Remove tag", onclick: () => { current!.tags = current!.tags.filter(x => x !== t); renderTags(); markDirty(); } }, "×"))), input);
}

function renderMeta() {
  if (!current) return;
  const from = current.sourceLabels.filter(s => s !== "you");
  $("meta").textContent = [
    from.length ? "From " + from.join(", ") : null,
    "Created " + longDate(current.created),
    "Updated " + longDate(current.updated),
  ].filter(Boolean).join(" · ");
}

$("title").addEventListener("input", markDirty);
$("title").addEventListener("keydown", e => { if (e.key === "Enter") { e.preventDefault(); (document.querySelector("#editor .ProseMirror") as HTMLElement)?.focus(); } });

async function openInObsidian() {
  if (!current) return;
  await flush();
  try { await call("obsidian", { path: current.path }); }
  catch (e: any) { alert(e.message); }
}
$("obsidian").addEventListener("click", openInObsidian);
$("readonly-open").addEventListener("click", openInObsidian);
$("reveal").addEventListener("click", () => current && call("reveal", { path: current.path }));
$("delete").addEventListener("click", async () => {
  if (!current || !confirm(`Delete “${current.title}”? It goes to the Recycle Bin.`)) return;
  const path = current.path;
  dirty = false;
  clearTimeout(saveTimer);
  await call("delete", { path });
  current = null;
  $("note").hidden = true;
  $("empty").hidden = false;
  await refresh();
});

// ---------------------------------------------------------------- sidebar actions

async function newNote() {
  await flush();
  const folder = view.startsWith("folder:") ? view.slice(7) : "";
  const tags = view.startsWith("tag:") ? [view.slice(4)] : [];
  const note = await call<Note>("create", { title: "Untitled", folder, tags });
  await refresh();
  await show(note);
  renderList();
  const t = $("title") as HTMLTextAreaElement;
  t.focus();
  t.select();
}

async function newFolder() {
  const name = prompt("Name of the new folder:");
  if (!name?.trim()) return;
  try { await call("newFolder", { name: name.trim() }); view = "folder:" + name.trim(); await refresh(); }
  catch (e: any) { alert(e.message); }
}

$("new").addEventListener("click", newNote);

let searchTimer = 0;
$("search").addEventListener("input", e => {
  clearTimeout(searchTimer);
  searchTimer = window.setTimeout(async () => {
    query = (e.target as HTMLInputElement).value.trim();
    hits = query ? await call<Hit[]>("search", { q: query }) : null;
    renderList();
  }, 200);
});

document.addEventListener("keydown", e => {
  if (e.ctrlKey && e.key.toLowerCase() === "n") { e.preventDefault(); void newNote(); }
  if (e.ctrlKey && e.key.toLowerCase() === "f" && !(document.activeElement as HTMLElement)?.closest?.("#editor")) { e.preventDefault(); $("search").focus(); }
  if (e.ctrlKey && e.key.toLowerCase() === "s") { e.preventDefault(); void flush(); }
});

// Links in notes open in your browser (Orpheus decides what's allowed).
document.addEventListener("click", e => {
  const a = (e.target as HTMLElement).closest?.("a[href]") as HTMLAnchorElement | null;
  if (!a || !a.closest("#editor")) return;
  e.preventDefault();
  if (e.ctrlKey || e.metaKey || !a.isContentEditable) call("link", { url: a.href });
});

window.addEventListener("beforeunload", () => { if (dirty) void save(); });

refresh().then(() => webview?.postMessage({ t: "ready" }));
