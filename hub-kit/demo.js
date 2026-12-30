// The demo page's own behaviour: the Paper switch, opening the menu and the loading examples. Modules don't need this file.
"use strict";

// Shows Paper from the kit's own values. Inside Orpheus the hub's scheme is set on <html> and wins, so the switch hides.
const paper = document.getElementById("paper");
if (window.__hubTheme) paper.closest("label").hidden = true;
paper.addEventListener("change", () => {
  document.documentElement.setAttribute("data-hub-theme", paper.checked ? "light" : "dark");
});

const button = document.getElementById("menu-button");
const menu = document.getElementById("menu");
function show(open) {
  menu.toggleAttribute("data-open", open);
  button.setAttribute("aria-expanded", String(open));
}
button.addEventListener("click", () => show(!menu.hasAttribute("data-open")));
document.addEventListener("keydown", (e) => {
  if (e.key === "Escape" && menu.hasAttribute("data-open")) { show(false); button.focus(); }
});

// A new element each time, so the 300ms wait of hk-delay starts again.
document.getElementById("again").addEventListener("click", () => {
  const spinner = document.createElement("span");
  spinner.className = "hk-spinner hk-delay";
  spinner.setAttribute("role", "status");
  spinner.innerHTML = '<span class="hk-sr">Loading</span>';
  document.getElementById("delayed").replaceChildren(spinner);
});

// A busy button without React: check aria-busy first, so a second click does nothing.
const work = document.getElementById("work");
const pretendWork = 3000; // stands in for a real request; not a motion value
let runs = 0;
work.addEventListener("click", () => {
  if (work.getAttribute("aria-busy") === "true") return;
  work.setAttribute("aria-busy", "true");
  work.setAttribute("aria-disabled", "true");
  document.getElementById("runs").textContent = `Run ${++runs} ${runs === 1 ? "time" : "times"}`;
  setTimeout(() => {
    work.removeAttribute("aria-busy");
    work.removeAttribute("aria-disabled");
  }, pretendWork);
});

document.querySelector("form").addEventListener("submit", (e) => e.preventDefault());
