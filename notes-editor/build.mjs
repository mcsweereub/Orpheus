// Builds Orpheus's Notes page into src/Orpheus/Assets/notes (embedded in Orpheus.exe). Run: npm run build
import * as esbuild from "esbuild";
import { copyFileSync, mkdirSync } from "node:fs";

const out = "../src/Orpheus/Assets/notes";
mkdirSync(out, { recursive: true });

await esbuild.build({
  entryPoints: { notes: "src/main.ts" },
  bundle: true,
  minify: true,
  format: "iife",
  target: "es2022",
  outdir: out,
  legalComments: "external",
  logLevel: "info",
  loader: { ".svg": "text" },
});
copyFileSync("src/notes.html", `${out}/notes.html`);
