# modulekit

The code every Python Orpheus module needs, kept once instead of copied into each:

- `modulekit.jobs`: background jobs, one worker thread per lane, polled by the page.
- `modulekit.desktop`: the standalone window (`<module>-gui`).

A module still runs without Orpheus installed: uv downloads this folder from GitHub at the commit the
module names.

## Using it in a module

In the module's `pyproject.toml`:

```toml
[project]
dependencies = [
    "modulekit",
]

[tool.uv.sources]
modulekit = { git = "https://github.com/mcsweereub/Orpheus", subdirectory = "shared/modulekit", rev = "<full commit hash>" }
```

`rev` is an Orpheus commit that contains the version you want, and it must already be pushed to GitHub.
A change here reaches a module only when you move its `rev` and run `uv sync`.

## Jobs

Delete the module's `jobs.py` and import from here:

```python
from modulekit.jobs import Job, JobError, Jobs, QueueFull

job_runner = Jobs("covr", ("write", "research"), ref_key="application_id", synchronous=synchronous)
job_runner.submit("letter", "Writing", work, ref=application_id)  # lane="research" for the second lane
job_runner.recent(application_id)
```

| Module | name | lanes (first is the default) | ref_key |
|---|---|---|---|
| Covr | `covr` | `write`, `research` | `application_id` |
| Questioner | `questioner` | `write`, `research`, `lookup` | `session_id` |
| Scholar | `scholar` | `think`, `research` | `question_id` |

The JSON the page receives is unchanged. In Python, `application_id=` (or `session_id=`, `question_id=`)
in `submit()` and `recent()` becomes `ref`.

## Desktop window

The module keeps a short `desktop.py`, so its `<module>-gui` script entry stays as it is:

```python
from modulekit import desktop

from .hubcontract import preferred_port
from .settings import default_static_dir


def _build(**kwargs):
    from .api.serve import build  # imported late, so --help stays quick

    return build(**kwargs)


def main() -> None:
    desktop.run("Covr", port=47620, width=1300, height=900, min_size=(900, 640),
                static_dir=default_static_dir, build=_build, preferred_port=preferred_port)
```

| Module | port | width, height | min_size |
|---|---|---|---|
| Dealer | 47616 | 1400, 900 | 960, 640 |
| Finigan | 47617 | 1400, 900 | 960, 640 |
| Momentum | 47619 | 1300, 880 | 900, 620 |
| Covr | 47620 | 1300, 900 | 900, 640 |
| Questioner | 47621 | 1300, 900 | 900, 640 |
| Scholar | 47622 | 1300, 900 | 900, 640 |

`hubcontract.py` is still copied into each module by `scripts/sync-contract.ps1`, which is why
`preferred_port` is passed in rather than kept here too.

## Not included

Guardian's `jobs.py` (timed checks) and The Informant GUI's jobs and window work differently, so they
stay in their own repositories.

## Tests

```
cd shared/modulekit
uv run pytest
```
