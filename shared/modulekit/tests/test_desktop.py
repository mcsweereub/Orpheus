import socket
import sys
import types

import pytest

from modulekit import desktop


class Exited(Exception):
    pass


def free_port(_wanted: int = 0) -> int:
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]


async def healthy_app(scope, receive, send):
    if scope["type"] != "http":
        raise RuntimeError("no lifespan")  # uvicorn carries on without it
    await send({"type": "http.response.start", "status": 200, "headers": []})
    await send({"type": "http.response.body", "body": b"ok"})


@pytest.fixture
def window(monkeypatch):
    """Stands in for pywebview, and stops run() ending the test process."""
    seen: dict = {}

    def create_window(title, url, **size):
        seen.update(title=title, url=url, size=size)

    def start(debug):
        seen["debug"] = debug

    def leave(code):
        raise Exited(code)

    monkeypatch.setitem(sys.modules, "webview", types.SimpleNamespace(create_window=create_window, start=start))
    monkeypatch.setattr(desktop.os, "_exit", leave)
    monkeypatch.delenv("NOTES_GUI_PORT", raising=False)
    return seen


def run(tmp_path, wanted: list[int], built: dict, **kwargs):
    def build(**args):
        built.update(args)
        return healthy_app

    def preferred(port: int) -> int:
        wanted.append(port)
        built["port"] = free_port()
        return built["port"]

    desktop.run("Notes", port=47999, width=1300, height=900, min_size=(900, 640),
                static_dir=lambda: tmp_path, build=build, preferred_port=preferred, **kwargs)


def test_serves_the_app_and_opens_a_window(tmp_path, window, monkeypatch):
    (tmp_path / "index.html").write_text("page")
    monkeypatch.setattr(sys, "argv", ["notes-gui"])
    wanted, built = [], {}
    with pytest.raises(Exited):
        run(tmp_path, wanted, built)
    base = f"http://127.0.0.1:{built['port']}"
    assert wanted == [47999]
    assert built["origins"] == []
    assert window["title"] == "Notes"
    assert window["url"] == f"{base}/#api={base}&token={built['token']}"
    assert window["size"] == {"width": 1300, "height": 900, "min_size": (900, 640)}
    assert window["debug"] is False


def test_dev_server_and_port_override(tmp_path, window, monkeypatch):
    monkeypatch.setattr(sys, "argv", ["notes-gui", "--dev", "http://localhost:5173/", "--debug"])
    monkeypatch.setenv("NOTES_GUI_PORT", "48111")
    wanted, built = [], {}
    with pytest.raises(Exited):
        run(tmp_path, wanted, built)  # no built UI needed with --dev
    assert wanted == [48111]
    assert built["origins"] == ["http://localhost:5173"]
    assert window["url"].startswith("http://localhost:5173//#api=http://127.0.0.1:")
    assert window["debug"] is True


def test_missing_ui_stops_before_building(tmp_path, window, monkeypatch):
    monkeypatch.setattr(sys, "argv", ["notes-gui"])
    built: dict = {}
    with pytest.raises(SystemExit, match="hasn't been built"):
        run(tmp_path, [], built)
    assert built == {}


def test_description_in_help(tmp_path, window, monkeypatch, capsys):
    monkeypatch.setattr(sys, "argv", ["notes-gui", "--help"])
    for kwargs, text in (({}, "Notes desktop app"), ({"description": "My notes"}, "My notes")):
        with pytest.raises(SystemExit):
            run(tmp_path, [], {}, **kwargs)
        assert text in capsys.readouterr().out


def test_gives_up_if_the_api_never_answers():
    with pytest.raises(RuntimeError, match="did not become healthy"):
        desktop._wait_healthy(f"http://127.0.0.1:{free_port()}", timeout=0.1)
