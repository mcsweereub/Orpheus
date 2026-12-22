// The demo page's own behaviour: the Paper switch and opening the menu. Modules don't need this file.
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

document.querySelector("form").addEventListener("submit", (e) => e.preventDefault());
