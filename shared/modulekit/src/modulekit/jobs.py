"""Background jobs in memory: one worker thread per lane, polled by the UI.

A slow job in one lane never holds up another. A restart forgets the jobs, so a module keeps their
results in its database. The UI polls GET /api/jobs/<id>.
"""

from __future__ import annotations

import queue
import threading
import traceback
import uuid
from collections.abc import Callable
from datetime import UTC, datetime
from typing import Any

MAX_PENDING = 10
KEEP = 50


class QueueFull(Exception):
    pass


class JobError(Exception):
    """An expected failure, shown to the user as is."""


def _now() -> str:
    return datetime.now(UTC).isoformat(timespec="seconds")


class Job:
    def __init__(self, kind: str, label: str, lane: str, ref: int | None, ref_key: str):
        self.id = uuid.uuid4().hex[:12]
        self.kind = kind
        self.label = label
        self.lane = lane
        self.ref = ref  # which record the job is for
        self.ref_key = ref_key  # what to_dict() calls it
        self.state = "queued"  # queued | running | done | failed | cancelled
        self.messages: list[str] = []
        self.error: str | None = None
        self.result: dict[str, Any] | None = None
        self.created_at = _now()
        self.finished_at: str | None = None
        self.cancel = threading.Event()

    def note(self, msg: str) -> None:
        self.messages.append(msg)
        del self.messages[:-30]

    def to_dict(self) -> dict[str, Any]:
        return {"id": self.id, "kind": self.kind, "label": self.label, "lane": self.lane,
                self.ref_key: self.ref, "state": self.state, "messages": list(self.messages),
                "error": self.error, "result": self.result, "created_at": self.created_at,
                "finished_at": self.finished_at}


Work = Callable[[Job], dict[str, Any] | None]


class Jobs:
    def __init__(self, name: str, lanes: tuple[str, ...], *, ref_key: str, synchronous: bool = False):
        """name: thread name prefix (the module's id). lanes: the first is the default.
        ref_key: the JSON name of `ref` (e.g. "session_id"), as the module's page expects it.
        synchronous: run each job in submit() (tests)."""
        self.lanes = lanes
        self.ref_key = ref_key
        self.synchronous = synchronous
        self.jobs: dict[str, Job] = {}
        self.order: list[str] = []
        self.lock = threading.Lock()
        self.queues: dict[str, queue.Queue[tuple[Job, Work]]] = {lane: queue.Queue() for lane in lanes}
        if not synchronous:
            for lane in lanes:
                threading.Thread(target=self._worker, args=(lane,), daemon=True, name=f"{name}-{lane}").start()

    def submit(self, kind: str, label: str, work: Work, *, lane: str | None = None,
               ref: int | None = None) -> dict[str, Any]:
        lane = self.lanes[0] if lane is None else lane
        with self.lock:
            pending = sum(1 for j in self.jobs.values() if j.state in ("queued", "running"))
            if pending >= MAX_PENDING:
                raise QueueFull("Too many jobs waiting; try again when some have finished.")
            job = Job(kind, label, lane, ref, self.ref_key)
            self.jobs[job.id] = job
            self.order.append(job.id)
            for old in self.order[:-KEEP]:
                if self.jobs[old].state not in ("queued", "running"):
                    self.jobs.pop(old, None)
            self.order = [i for i in self.order if i in self.jobs]
        if self.synchronous:
            self._run(job, work)
        else:
            self.queues[lane].put((job, work))
        return job.to_dict()

    def get(self, job_id: str) -> dict[str, Any] | None:
        j = self.jobs.get(job_id)
        return j.to_dict() if j else None

    def active(self) -> list[dict[str, Any]]:
        return [self.jobs[i].to_dict() for i in self.order
                if i in self.jobs and self.jobs[i].state in ("queued", "running")]

    def recent(self, ref: int | None = None) -> list[dict[str, Any]]:
        out = [self.jobs[i].to_dict() for i in reversed(self.order) if i in self.jobs]
        return [j for j in out if ref is None or j[self.ref_key] == ref]

    def cancel(self, job_id: str) -> bool:
        j = self.jobs.get(job_id)
        if not j or j.state not in ("queued", "running"):
            return False
        j.cancel.set()
        if j.state == "queued":
            j.state = "cancelled"
            j.finished_at = _now()
        return True

    def _worker(self, lane: str) -> None:
        while True:
            job, work = self.queues[lane].get()
            if job.state == "cancelled":
                continue
            self._run(job, work)

    def _run(self, job: Job, work: Work) -> None:
        job.state = "running"
        try:
            job.result = work(job) or {}
            job.state = "cancelled" if job.cancel.is_set() else "done"
        except JobError as e:
            job.error = str(e)
            job.state = "cancelled" if job.cancel.is_set() else "failed"
        except Exception as e:  # noqa: BLE001 - a job must never kill its worker
            job.error = f"Unexpected error: {e.__class__.__name__}: {e}"
            job.note(traceback.format_exc(limit=3)[-600:])
            job.state = "failed"
        job.finished_at = _now()
