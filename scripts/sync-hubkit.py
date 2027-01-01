"""Copies hub-kit (hub-kit.css, and HubKit.tsx where a module has one) into the modules that hold a copy.

Each module keeps its own copy so it builds and runs without Orpheus; this keeps the copies the same. It changes files
only: look at each project's changes, run its tests and commit them there. Line endings don't count as a difference,
and an updated copy keeps the ones it had.

    uv run --no-project python scripts/sync-hubkit.py           # update every copy
    uv run --no-project python scripts/sync-hubkit.py --check   # change nothing; exit code 1 if a copy is out of date

A module that starts using hub-kit goes in COPIES below and in the table in hub-kit/README.md. If the modules aren't
in the PersonalApps folder beside this repo, give their folder with --apps.
"""
import argparse
import sys
from pathlib import Path

COPIES = [
    "Quizzler/src/Quizzler.Web/ui",
    "NightOut/ui",
    "NightShift/ui",
    "Dealer/ui/src",
]
REPO = Path(__file__).resolve().parent.parent


def read(path: Path) -> str:
    return path.read_bytes().decode("utf-8")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--check", action="store_true", help="change nothing; exit code 1 if a copy is out of date")
    parser.add_argument("--apps", type=Path, default=REPO.parent / "PersonalApps", help="folder the modules are in")
    args = parser.parse_args()

    different = 0
    for folder in COPIES:
        for name in ("hub-kit.css", "HubKit.tsx"):
            file = args.apps / folder / name
            shown = f"{folder}/{name}"
            if not file.is_file():
                # Only React modules that use it have HubKit.tsx; every folder listed has the CSS.
                if name == "hub-kit.css":
                    different += 1
                    print(f"  MISSING    {shown}")
                continue
            source = read(REPO / "hub-kit" / name).replace("\r\n", "\n")
            old = read(file)
            if old.replace("\r\n", "\n") == source:
                print(f"  same       {shown}")
                continue
            different += 1
            if args.check:
                print(f"  DIFFERENT  {shown}")
                continue
            if "\r\n" in old:
                source = source.replace("\n", "\r\n")
            file.write_bytes(source.encode("utf-8"))
            print(f"  updated    {shown}")

    if args.check and different:
        print(f"{different} out of date or missing: run scripts/sync-hubkit.py")
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
