import threading
import time

import pytest

from modulekit import jobs
from modulekit.jobs import Job, JobError, Jobs, QueueFull


def make(**kwargs) -> Jobs:
    kwargs.setdefault("synchronous", True)
    return Jobs("notes", ("write", "research"), ref_key="session_id", **kwargs)


def wait_for(condition) -> None:
    deadline = time.monotonic() + 5
    while not condition():
        assert time.monotonic() < deadline, "timed out"
        time.sleep(0.01)


def fail(error: Exception):
    def work(job: Job):
        raise error

    return work


def test_done_job_has_the_fields_the_ui_reads():
    out = make().submit("report", "Report", lambda job: {"n": 1}, ref=7)
    assert list(out) == ["id", "kind", "label", "lane", "session_id", "state", "messages", "error", "result",
                         "created_at", "finished_at"]
    assert (out["lane"], out["session_id"], out["state"], out["result"]) == ("write", 7, "done", {"n": 1})
    assert out["finished_at"]


def test_no_result_becomes_empty_dict():
    assert make().submit("k", "l", lambda job: None)["result"] == {}


def test_expected_and_unexpected_errors():
    runner = make()
    expected = runner.submit("k", "l", fail(JobError("No CV yet.")))
    assert (expected["state"], expected["error"], expected["messages"]) == ("failed", "No CV yet.", [])
    unexpected = runner.submit("k", "l", fail(KeyError("x")))
    assert unexpected["state"] == "failed"
    assert unexpected["error"] == "Unexpected error: KeyError: 'x'"
    assert "Traceback" in unexpected["messages"][0]


def test_only_the_last_30_messages_are_kept():
    def work(job: Job):
        for i in range(40):
            job.note(str(i))

    out = make().submit("k", "l", work)
    assert out["messages"] == [str(i) for i in range(10, 40)]


def test_recent_is_newest_first_and_filters_by_ref():
    runner = make()
    for ref in (1, 2, 1):
        runner.submit("k", f"for {ref}", lambda job: None, ref=ref)
    assert [j["session_id"] for j in runner.recent()] == [1, 2, 1]
    assert [j["session_id"] for j in runner.recent(2)] == [2]
    first = runner.recent()[0]
    assert runner.get(first["id"]) == first
    assert runner.get("missing") is None


def test_old_finished_jobs_are_dropped(monkeypatch):
    monkeypatch.setattr(jobs, "KEEP", 3)
    runner = make()
    for i in range(5):
        runner.submit("k", str(i), lambda job: None)
    assert [j["label"] for j in runner.recent()] == ["4", "3", "2"]


def test_each_lane_has_its_own_named_thread():
    runner = make(synchronous=False)
    release = threading.Event()
    names: dict[str, str] = {}

    def work(job: Job):
        names[job.lane] = threading.current_thread().name
        if job.lane == "write":
            release.wait(5)

    slow = runner.submit("k", "slow", work)
    quick = runner.submit("k", "quick", work, lane="research")
    wait_for(lambda: runner.get(quick["id"])["state"] == "done")  # not held up by the other lane
    assert [j["id"] for j in runner.active()] == [slow["id"]]
    release.set()
    wait_for(lambda: runner.get(slow["id"])["state"] == "done")
    assert names == {"write": "notes-write", "research": "notes-research"}


def test_cancel_running_and_queued_jobs_and_full_queue(monkeypatch):
    monkeypatch.setattr(jobs, "MAX_PENDING", 2)
    runner = make(synchronous=False)
    release = threading.Event()
    ran: list[str] = []

    def work(job: Job):
        ran.append(job.label)
        release.wait(5)

    running = runner.submit("k", "running", work)
    wait_for(lambda: ran)
    queued = runner.submit("k", "queued", work)
    with pytest.raises(QueueFull):
        runner.submit("k", "too many", work)

    assert runner.cancel(queued["id"])
    assert runner.get(queued["id"])["state"] == "cancelled"
    assert runner.cancel(running["id"])
    release.set()
    wait_for(lambda: runner.get(running["id"])["state"] == "cancelled")
    assert not runner.cancel(running["id"])
    assert not runner.cancel("missing")

    after = runner.submit("k", "after", work)
    wait_for(lambda: runner.get(after["id"])["state"] == "done")
    assert ran == ["running", "after"]  # the cancelled job never started
