"""Exercise the bridge, DPAPI receipts and detached notification process without contacting T3."""
from contextlib import contextmanager
import json
import os
from pathlib import Path
import sqlite3
import subprocess
import tempfile
import time
import uuid

from goal_test import Client, EXE


def wait_for(check, timeout=6):
    end = time.monotonic() + timeout
    while time.monotonic() < end:
        if check():
            return
        time.sleep(.05)
    raise AssertionError("timed out waiting for " + check.__name__)


def test(root, db):
    directory = root / "test-cli"
    directory.mkdir()
    cli = directory / "t3.cmd"
    tid = str(uuid.uuid4())
    cli.write_text(f"""@echo off
if not "%~1"=="thread" exit /b 2
if not "%~3"=="{tid}" exit /b 3
if "%~2"=="show" (
    if not "%~4"=="--messages" exit /b 4
    if not "%~5"=="0" exit /b 5
    type "%~dp0state.json"
    exit /b 0
)
if "%~2"=="send" (
    if not "%~4"=="-" exit /b 6
    "%SystemRoot%\\System32\\findstr.exe" "^" >> "%~dp0sent.txt"
    exit /b 0
)
exit /b 7
""", encoding="ascii")
    missing = {k: v for k, v in os.environ.items() if not k.startswith(("T3CODE_", "SKYDIVE_WAKE_"))}
    host = dict(missing, T3CODE_CLI_PATH=str(cli), T3CODE_THREAD_ID=tid)
    sent = directory / "sent.txt"
    log = root / "submissions.jsonl"

    def state(status="running", run="origin", pending=0):
        obj = dict(threadId=tid, status=status, latestRunId=run, pendingRequestCount=pending,
                   activeRunId=run if status == "running" else None, settled=False, archived=False, snoozed=False)
        temp = directory / "next.json"
        temp.write_text(json.dumps(dict(thread=obj)), encoding="ascii")
        for attempt in range(10):
            try:
                temp.replace(directory / "state.json")
                break
            except PermissionError:
                if attempt == 9:
                    raise
                time.sleep(.05)

    def cmd(*args, env=host, expected=0):
        p = subprocess.run([EXE, *args], cwd=root, env=env, timeout=12, capture_output=True, text=True,
                           creationflags=subprocess.CREATE_NO_WINDOW)
        assert p.returncode == expected, (args[0], p.returncode, p.stderr)
        return p.stdout.strip()

    @contextmanager
    def bridge(env=missing):
        with subprocess.Popen([EXE, "--stdio"], cwd=root, env=env, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                              text=True, encoding="utf-8", creationflags=subprocess.CREATE_NO_WINDOW) as p:
            try:
                c = Client(p)
                c.send(1, "initialize", protocolVersion="2025-11-25", capabilities={})
                c.get(1)
                yield c
            finally:
                p.stdin.close()
                p.wait(timeout=6)
            assert p.returncode == 0

    def messages():
        return sent.read_text().splitlines() if sent.exists() else []

    def submit(c, **kwargs):
        c.call(2, "send", instruction="private-goal", window_title="Fixture", target_pid=1,
               expected_text="Marker", wait_ms=0, **kwargs)
        return c.tool(2, timeout=10)

    def finish(c, n, reason=None, **kwargs):
        ack = submit(c, **kwargs)
        assert ack.get("wake_armed", False) == kwargs.get("wake_t3", False), ack
        wait_for(lambda: log.is_file() and len(log.read_bytes().splitlines()) == n)
        task = json.loads(log.read_bytes().splitlines()[-1])
        assert ack["job_id"] == task["id"]
        row = dict(id=n, request=task["prompt"], submission_id=str(uuid.uuid4()),
                   title="ASK private-question? " + task["tag"], created=1000.5, source="typed",
                   state="done", reason=reason, hidden=False)
        db.execute("INSERT INTO tasks(id,record) VALUES(?,?)", (n, json.dumps(row).encode()))
        db.commit()
        def finished():
            c.call(3, "result", job_id=task["id"], wait_ms=400)
            reply = c.tool(3)
            if not reply["finished"]:
                return False
            assert reply["event"] == ("takeover" if reason else "question"), reply
            return True
        wait_for(finished)
        return task["id"]

    state()
    cmd("--prepare-t3", env=missing, expected=4)
    dry = cmd("--prepare-t3")
    cmd("--check-ticket-t3", dry)
    cmd("--check-ticket-t3", dry, expected=4)
    with bridge() as c:
        assert submit(c, wake_t3=True)["state"] == "wake_unavailable"
        assert submit(c, wake_t3=True, wake_ticket="malformed")["state"] == "wake_ticket_invalid"
        ticket = cmd("--prepare-t3")
        assert submit(c, wake_ticket=ticket)["state"] == "wake_opt_in_required"
        state(run="changed")
        assert submit(c, wake_t3=True, wake_ticket=ticket)["state"] == "wake_ticket_invalid"
        assert not log.exists()
        state()
        ticket = cmd("--prepare-t3")
        first = finish(c, 1, wake_t3=True, wake_ticket=ticket)
        assert not messages()
        assert submit(c, wake_t3=True, wake_ticket=ticket)["state"] == "wake_ticket_invalid"
        assert len(log.read_bytes().splitlines()) == 1
    state("completed")
    wait_for(lambda: len(messages()) == 1)
    assert first in messages()[0] and "private" not in messages()[0]
    print("PASS terminal ticket, same-run binding, one use, MCP disconnect and private notification")

    state()
    cmd("--arm-t3", first)
    with bridge(host) as c:
        direct = finish(c, 2, wake_t3=True)
    state("idle")
    wait_for(lambda: len(messages()) == 2)
    assert direct in messages()[1] and "private" not in messages()[1]
    state()
    with bridge() as c:
        late = finish(c, 3)
    cmd("--arm-t3", late)
    state("completed")
    wait_for(lambda: len(messages()) == 3)
    assert late in messages()[2]
    print("PASS direct binding, later arm and exactly one CLI attempt per job")

    for i, end in enumerate((dict(pending=1), dict(run="new"), {}), start=4):
        state()
        with bridge(host) as c:
            finish(c, i, "user_takeover" if not end else None, wake_t3=True)
        state("completed", **end)
        time.sleep(2.25)
        assert len(messages()) == 3
    cmd("--prepare-t3", expected=4)
    print("PASS no message on pending request, changed run or takeover")

    for action in ("cancel-before", "cancellable"):
        state()
        with bridge(host) as c:
            c.call(10, "send", instruction=action, window_title="Fixture", target_pid=1, wait_ms=0, wake_t3=True)
            ack = c.tool(10)
            assert ack["wake_armed"]
            job = ack["job_id"]
            if action == "cancel-before":
                flag = root / "preparing.flag"
                wait_for(lambda: flag.exists() and flag.read_text() == job)
            else:
                wait_for(lambda: job in log.read_text("utf-8"))
            c.call(11, "stop")
            assert c.tool(11)["state"] == "cancellation_requested"
            c.call(12, "result", job_id=job, wait_ms=5000)
            result = c.tool(12, timeout=7)
            assert result["finished"] and result["cancellation_requested"]
            assert result["state"] == ("cancelled_before_send" if action == "cancel-before" else "cancelled")
            assert result["submitted"] == (action == "cancellable")
            assert (job in log.read_text("utf-8")) == result["submitted"]
        cmd("--arm-t3", job, expected=3)
        state("completed")
        time.sleep(2.25)
        assert len(messages()) == 3 and not (root / "jobs" / (job + ".wake")).exists()
    print("PASS explicit stop before and after submit suppresses delivery and late re-arm")


if __name__ == "__main__":
    with tempfile.TemporaryDirectory(prefix="Skydive Wake-") as directory:
        folder = Path(directory).resolve()
        db = sqlite3.connect(folder / "primary.sqlite3")
        try:
            db.executescript("PRAGMA journal_mode=WAL;PRAGMA user_version=4;"
                             "CREATE TABLE history_items(kind TEXT,created REAL,record BLOB);"
                             "CREATE TABLE tasks(id INTEGER PRIMARY KEY,record BLOB);")
            test(folder, db)
        finally:
            db.close()
