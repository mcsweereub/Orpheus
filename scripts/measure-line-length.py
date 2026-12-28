"""Counts characters per line of .hk-reading text, to check --hub-measure (45-75 characters, spaces included).

CSS `ch` is the width of the digit 0, not of an average letter, so the count can only be found by measuring.
This lays out English prose in the embedded browser modules use (through `Orpheus --hubkit`), in every font a
font set uses for text, at several `ch` widths and at the current --hub-measure.

    uv run --no-project python scripts/measure-line-length.py

Needs a Windows desktop session with the .NET SDK (it builds the Debug app). Fails if a font is outside 45-75.
"""

import json
import re
import shutil
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
FONTS = ROOT / "src/Orpheus/Assets/fonts"
OUT = ROOT / ".scratch/line-length"
CANDIDATES = [46, 48, 49, 50, 52, 56, 60, 70]
WINDOWS_FONTS = {"Segoe UI Variable Text"}

# Ordinary English: short and long words, numbers, punctuation and names.
PROSE = [
    "The morning train was late again, so she sat on the bench outside the station and read through the notes "
    "from the last meeting. Most of them were short. A few ran on for several pages, full of half-finished ideas "
    "about what the team should build next and why nobody had found the time to start it. By the time the "
    "carriages pulled in she had crossed out a third of the list and circled two items that still seemed worth doing.",
    "Good software is mostly a matter of small decisions made carefully. Where does a setting live, what happens "
    "when the network drops, and how much should the screen say before someone has asked for anything? None of "
    "these questions is hard on its own. The difficulty is that there are hundreds of them, and each answer "
    "quietly limits the answers that can be given to the others later on.",
    "In 2024 the company reported revenue of 4.2 million pounds, up from 3.1 million the year before, although "
    "profit fell because it hired eleven people and moved into a larger office near King's Cross. The directors "
    "expect costs to settle during the second half of next year, provided that the two largest customers renew "
    "their contracts and the new product reaches the market before the summer.",
    "To make the bread, mix the flour and salt in a wide bowl, then add warm water a little at a time until the "
    "dough comes together. It will feel sticky at first. Resist the urge to add more flour; after ten minutes of "
    "kneading it becomes smooth and springs back when pressed. Cover the bowl with a damp cloth and leave it "
    "somewhere warm until it has roughly doubled in size.",
]

# check.js runs inside the page. It returns the shape `--hubkit` expects: `problems` fails the run, `lowest` is
# written to the log (the results go there), and the two counts only have to be big enough.
CHECK_JS = r"""(() => {
  const range = document.createRange();
  function lines(p) {
    const text = p.firstChild, found = [];
    let top = null, line = "";
    for (let i = 0; i < text.length; i++) {
      range.setStart(text, i); range.setEnd(text, i + 1);
      const r = range.getClientRects()[0];
      if (r && r.width > 0 && top !== null && r.top > top + 8) { found.push(line.trim()); line = ""; }
      if (r && r.width > 0) top = r.top;
      line += text.data[i];
    }
    return found; // the last line of a paragraph isn't full, so it's left out
  }
  const current = getComputedStyle(document.documentElement).getPropertyValue("--hub-measure").trim();
  const report = [], problems = [];
  let total = 0, paragraphs = 0;
  for (const font of FONTS) {
    if (!document.fonts.check(`16px "${font.css}"`)) problems.push(font.name + ": font not loaded");
    for (const width of [...CANDIDATES.map(n => n + "ch"), "var(--hub-measure)"]) {
      const box = document.createElement("div");
      box.className = "hk-reading";
      box.style.fontFamily = `"${font.css}"`;
      box.style.maxWidth = width;
      for (const s of PROSE) box.appendChild(document.createElement("p")).textContent = s;
      document.body.appendChild(box);
      const all = [...box.children].flatMap(lines), n = all.map(l => l.length);
      const mean = n.reduce((a, b) => a + b, 0) / n.length, min = Math.min(...n), max = Math.max(...n);
      const label = width.startsWith("var") ? `--hub-measure (${current})` : width;
      const row = `${font.name} | ${label} | ${box.getBoundingClientRect().width.toFixed(0)}px | ` +
                  `mean ${mean.toFixed(1)} | min ${min} | max ${max} | ${n.length} lines`;
      report.push(row);
      if (width.startsWith("var")) {
        total += n.length; paragraphs += PROSE.length;
        // In a narrow window the window sets the line length, not --hub-measure.
        if (innerWidth >= 700 && (mean < 45 || mean > 75)) problems.push("outside 45-75: " + row);
      }
      box.remove();
    }
  }
  return { problems, checked: total, focusable: paragraphs, lowest: "\n" + report.join("\n") + "\n" };
})()"""


def main() -> int:
    source = (ROOT / "src/Orpheus/Helpers/HubFonts.cs").read_text(encoding="utf-8")
    files = {name: stem for name, stem in re.findall(r'new\("([^"]+)", "([A-Za-z0-9]+)", \d', source)}
    names = list(dict.fromkeys(re.findall(r'new\("[^"]+", "[^"]+", "([^"]+)", "[^"]+", "', source)))

    kit = OUT / "page"
    shutil.rmtree(OUT, ignore_errors=True)
    kit.mkdir(parents=True)
    shutil.copy(ROOT / "hub-kit/hub-kit.css", kit)

    faces, fonts = [], []
    for name in names:
        if name in WINDOWS_FONTS:
            fonts.append({"name": name, "css": name})
            continue
        file = next(FONTS.glob(f"{files[name]}-[45]00.ttf"))
        shutil.copy(file, kit)
        faces.append(f'@font-face {{ font-family: "m {name}"; src: url("{file.name}"); }}')
        fonts.append({"name": name, "css": f"m {name}"})

    # The hidden spans make every font load before the page counts as loaded.
    preload = "".join(f"<span style='font-family:\"{f['css']}\"'>0 a</span>" for f in fonts)
    (kit / "demo.html").write_text(
        "<!doctype html><html lang='en'><meta charset='utf-8'><link rel='stylesheet' href='hub-kit.css'>"
        f"<style>{''.join(faces)} p {{ margin: 0 0 16px; }}</style><body><div style='opacity:0'>{preload}</div>",
        encoding="utf-8")
    script = (CHECK_JS.replace("FONTS)", json.dumps(fonts) + ")")
              .replace("CANDIDATES.map", json.dumps(CANDIDATES) + ".map")
              .replace("PROSE", json.dumps(PROSE)))
    (kit / "check.js").write_text(script, encoding="utf-8")

    done = subprocess.run(["dotnet", "run", "--project", str(ROOT / "src/Orpheus"), "--", "--hubkit", str(kit),
                           str(OUT / "result")])
    log = OUT / "result/hubkit.txt"
    if not log.exists():
        print("No result: the app didn't run the check.")
        return 1
    # The page is checked once per colour scheme; layout is the same in each, so show the first.
    text = log.read_text(encoding="utf-8-sig")
    first = re.search(r"^(?:pass|FAIL): Graphite: \d+ contrast.*?(?=^(?:pass|FAIL): )", text, re.M | re.S)
    print(first.group(0) if first else text)
    return done.returncode


if __name__ == "__main__":
    sys.exit(main())
