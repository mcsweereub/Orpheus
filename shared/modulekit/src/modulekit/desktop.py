"""A module's standalone Windows app: starts its API, then opens a native window on it (the hub does the
same for every app it hosts)."""

from __future__ import annotations

import argparse
import os
import secrets
import threading
import time
from collections.abc import Callable
from pathlib import Path
from typing import Any

import httpx
import uvicorn


def _wait_healthy(base: str, timeout: float = 20) -> None:
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        try:
            if httpx.get(f"{base}/health", timeout=1).status_code == 200:
                return
        except httpx.HTTPError:
            pass
        time.sleep(0.2)
    raise RuntimeError(f"API did not become healthy at {base}")


def run(
    app_name: str,
    *,
    port: int,
    width: int,
    height: int,
    min_size: tuple[int, int],
    static_dir: Callable[[], Path],
    build: Callable[..., Any],
    preferred_port: Callable[[int], int],
    description: str | None = None,
) -> None:
    """Parses the command line, serves the module and shows it until the window is closed, then exits
    the process (it never returns).

    app_name: window title; in capitals it also names the port override, <APP_NAME>_GUI_PORT.
    port: the port to use when free. A stable one keeps the UI on the same origin between launches,
        so its browser storage survives.
    static_dir: the module's settings.default_static_dir.
    build: called as build(token=..., origins=[...]), returns the ASGI app (the module's api.serve.build).
    preferred_port: the module's hubcontract.preferred_port.
    description: shown by --help; "<app_name> desktop app" if not given.
    """
    ap = argparse.ArgumentParser(description=description or f"{app_name} desktop app")
    ap.add_argument("--dev", metavar="URL", help="load the UI from a dev server (e.g. http://localhost:5173)")
    ap.add_argument("--debug", action="store_true", help="enable the webview dev tools")
    args = ap.parse_args()

    if not args.dev and not (static_dir() / "index.html").is_file():
        raise SystemExit("The UI hasn't been built: run `npm install && npm run build` in ui/ "
                         "(or pass --dev http://localhost:5173 with `npm run dev` running).")

    port = preferred_port(int(os.environ.get(f"{app_name.upper()}_GUI_PORT") or port))
    token = secrets.token_urlsafe(24)
    app = build(token=token, origins=[args.dev.rstrip("/")] if args.dev else [])
    server = uvicorn.Server(uvicorn.Config(app, host="127.0.0.1", port=port, log_level="warning"))
    thread = threading.Thread(target=server.run, daemon=True)
    thread.start()
    base = f"http://127.0.0.1:{port}"
    _wait_healthy(base)

    import webview

    # The token travels in the fragment: never sent to a server, read once by the UI.
    url = f"{args.dev or base}/#api={base}&token={token}"
    webview.create_window(app_name, url, width=width, height=height, min_size=min_size)
    webview.start(debug=args.debug)
    server.should_exit = True
    thread.join(timeout=5)
    os._exit(0)  # a job thread mid-request shouldn't keep a windowless process alive
