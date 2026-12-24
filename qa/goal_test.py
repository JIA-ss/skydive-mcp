"""Run real stdio requests using a local synthetic endpoint and a temporary WAL."""
import json
import pathlib
import queue
import sqlite3
import subprocess
import tempfile
import threading
import time
import uuid

EXE = pathlib.Path(__file__).resolve().parents[1] / "dist" / "GoalFixture.exe"


class Client:
    def __init__(self, p):
        self.p = p
        self.responses = queue.Queue()
        self.progress = []
        self.out = {}
        threading.Thread(target=self.read, daemon=True).start()

    def read(self):
        for line in self.p.stdout:
            self.responses.put(json.loads(line))

    def send(self, n, method, **params):
        msg = dict(jsonrpc="2.0", id=n, method=method, params=params)
        print(json.dumps(msg), file=self.p.stdin, flush=True)

    def call(self, n, name, **args):
        self.send(n, "tools/call", name="skydive_" + name, arguments=args, _meta={"progressToken": n})

    def get(self, n, timeout=5):
        end = time.monotonic() + timeout
        while n not in self.out:
            msg = self.responses.get(timeout=max(0, end - time.monotonic()))
            if msg.get("method") == "notifications/progress":
                self.progress.append(msg["params"])
                continue
            assert "result" in msg, msg
            self.out[msg["id"]] = msg["result"]
        return self.out.pop(n)

    def tool(self, n, timeout=5):
        return json.loads(self.get(n, timeout)["content"][0]["text"])


def exercise(p, db, tmp):
    c = Client(p)
    c.send(1, "initialize", protocolVersion="2025-11-25", capabilities={})
    init = c.get(1)
    assert init["serverInfo"]["version"] == "1.10.0"
    print('{"jsonrpc":"2.0","method":"notifications/initialized"}', file=p.stdin, flush=True)
    c.send(2, "tools/list")
    schema = {t["name"]: t["inputSchema"] for t in c.get(2)["tools"]}
    for key in ("skydive_send", "skydive_run"):
        assert {"constraints", "done_when"} <= set(schema[key]["properties"])
    assert "after_progress" in schema["skydive_result"]["properties"]
    assert schema["skydive_send"]["properties"]["instruction"]["maxLength"] == 800
    base = dict(window_title="Fixture", target_pid=1, done_when="看见标记", constraints="只读")
    log = tmp / "submissions.jsonl"

    def submitted(n):
        end = time.monotonic() + 4
        while time.monotonic() < end:
            if log.exists():
                lines = log.read_bytes().splitlines(keepends=True)
                if len(lines) >= n and lines[-1].endswith(b"\n"):
                    assert len(lines) == n, "duplicate submit"
                    return json.loads(lines[-1])
            time.sleep(.02)
        raise AssertionError("missing submission")

    def publish(i, task, state, title="", reason=None):
        row = dict(id=i, request=task["prompt"], submission_id=task.setdefault("sid", str(uuid.uuid4())),
                   title=title+" "+task["tag"], created=1000.5, source="typed", state=state, reason=reason)
        db.execute("INSERT OR REPLACE INTO tasks(id,record) VALUES(?,?)",
                   (i, json.dumps(row, ensure_ascii=False).encode()))
        db.commit()

    assert init["serverInfo"]["name"] == "skydive-mcp"
    assert "background" in schema["skydive_self_test"]["properties"]
    c.call(3, "send", instruction="read and inspect", expected_text="Marker", progress_markers=["phase-A", "phase-B"], **base)
    first = submitted(1)
    assert all(s in first["prompt"] for s in ["只读", "看见标记", "read and inspect"])
    publish(1, first, "running")
    c.call(4, "send", instruction="must not submit", **base)
    assert c.tool(4)["state"] == "busy"
    # A long-running, already submitted goal should stream updates without
    # finishing the original call or letting unrelated events advance its cursor.
    c.call(101, "result", job_id=first["id"], after_progress=0, wait_ms=30000)
    live = c.tool(101)
    assert live["progress_state"] == "running" and live["progress_seq"] == 1 and not live["finished"]
    seq = live["progress_seq"]

    def activity(kind, task_ids, created=1001, raw=None):
        record = raw if raw is not None else json.dumps(dict(task_ids=task_ids, ciphertext="private-data")).encode()
        db.execute("INSERT INTO history_items(kind,created,record) VALUES(?,?,?)", (kind, created, record))
        db.commit()

    activity("command", [1], created=1000)
    activity("command", [11])
    activity("command", ["1"])
    activity("command", [1], raw=b"not json")
    activity("other", [1])
    c.call(102, "result", job_id=first["id"], after_progress=seq, wait_ms=400)
    unchanged = c.tool(102)
    assert unchanged["progress_seq"] == seq and unchanged.get("native_commands", 0) == 0
    if "native_commands" in live:
        c.call(103, "result", job_id=first["id"], after_progress=seq, wait_ms=30000)
        activity("command", [1, 12])
        step = c.tool(103)
        assert step["progress_seq"] > seq and step["native_commands"] == 1 and step["native_results"] == 0
        assert step["next_action"] == "wait_for_event" and 3 not in c.out and not step["verified"]
        activity("command_result", [1])
        c.call(104, "result", job_id=first["id"], after_progress=step["progress_seq"], wait_ms=30000)
        reply = c.tool(104)
        assert reply["native_results"] == 1 and reply["native_commands"] == 1
        assert reply["progress_seq"] > step["progress_seq"] and not reply["finished"]
        c.call(105, "result", job_id=first["id"], after_progress=seq, wait_ms=30000)
        assert c.tool(105)["progress_seq"] == reply["progress_seq"]
        assert "private-data" not in json.dumps([c.progress, step, reply]) and first["tag"] not in str(c.progress)
        print("PASS task-scoped live counts, cursor wake, privacy, no duplicate dispatch")
    else:
        print("No native SQLite JSON support, using phase updates")
    # Optional read-only markers run independently of counters and never enter the prompt.
    assert "phase-" not in first["prompt"]
    c.call(107, "result", job_id=first["id"])
    before_marker = c.tool(107)
    c.call(108, "result", job_id=first["id"], after_progress=before_marker["progress_seq"], wait_ms=30000)
    (tmp / "visible.txt").write_text("phase-B", encoding="utf-8")
    seen = c.tool(108)
    assert seen["seen_markers"] == [2] and 3 not in c.out and not seen["verified"]
    c.call(109, "result", job_id=first["id"], after_progress=seen["progress_seq"], wait_ms=30000)
    (tmp / "visible.txt").write_text("phase-A", encoding="utf-8")
    seen_again = c.tool(109)
    assert seen_again["seen_markers"] == [2, 1] and "phase-" not in str([seen_again, c.progress])
    assert seen_again["next_action"] == "wait_for_event" and not seen_again["finished"]
    print("PASS optional markers in observation order, no leaked text or premature completion")
    time.sleep(15.5)
    c.call(5, "result", job_id=first["id"])
    progress = c.tool(5)
    assert 3 not in c.out and progress["next_action"] == "wait_for_event"
    assert progress["reply_state"] == "pending" and not progress["finished"]
    assert len(log.read_bytes().splitlines()) == 1
    publish(1, first, "done", "OK found")
    verified = c.tool(3)
    assert verified["next_action"] == "done" and verified["verified"] and verified["finished"]
    assert verified["progress_state"] == "verified" and verified["progress_seq"] > seq
    c.call(106, "result", job_id=first["id"], after_progress=verified["progress_seq"], wait_ms=30000)
    assert c.tool(106)["next_action"] == "done"
    db.execute("DROP TABLE history_items")
    db.commit()
    assert verified["seen_markers"] == [2, 1]
    notifications = [n for n in c.progress if n["progressToken"] == 3]
    assert [n["progress"] for n in notifications] == list(range(1, len(notifications)+1))
    assert any("界面标记" in n["message"] for n in notifications)
    if "native_commands" in live:
        assert any("1 条命令" in n["message"] for n in notifications)
    assert verified["reply_text"] == "found" and verified["job_id"] == first["id"]
    assert 0 <= verified["dispatch_ms"] <= verified["busy_ms"] < verified["reply_ms"] <= verified["wall_ms"]
    assert all("inspect" not in i["message"] for i in c.progress)
    print("PASS single send across >15s, intermediate idle, busy lock, per-job snapshot and verified result")

    c.call(6, "send", instruction="question", wait_ms=0, **base)
    ack = c.tool(6)
    assert ack.get("next_action") == "wait_for_event" and not ack["retry_safe"], ack
    task = submitted(2)
    assert ack["job_id"] == task["id"]
    c.call(7, "result", job_id=task["id"], wait_ms=30000, after_progress=ack["progress_seq"])
    publish(2, task, "running", "ASK 选择哪个？")
    answer = c.tool(7)
    assert answer["next_action"] == "ask_user" and answer["reply_text"] == "选择哪个？"
    assert not answer["ok"] and not answer["verified"] and answer["progress_state"] == "question"
    time.sleep(.6)
    c.call(8, "result", job_id=task["id"])
    again = c.tool(8)
    assert again["finished"] and not again["stop_attempted"] and again["next_action"] == "ask_user"
    print("PASS async send, question interrupts 30s wait, persistence")

    c.call(9, "send", instruction="short", expected_text="Marker", **base)
    task = submitted(3)
    publish(3, task, "done", "OK already done")
    result = c.tool(9)
    assert result["next_action"] == "verify" and not result["verified"] and not result["observed_busy"]
    print("PASS no proof from a native title alone")

    c.call(10, "run", instruction="handover", **base)
    task = submitted(4)
    publish(4, task, "done", "OK ignore this", "user_takeover")
    result = c.tool(10)
    assert result["next_action"] == "stop" and not result["verified"] and not result["retry_safe"]
    time.sleep(.6)
    c.call(11, "send", instruction="failure", **base)
    task = submitted(5)
    publish(5, task, "failed", "NO unavailable")
    result = c.tool(11)
    assert result["next_action"] == "inspect" and result["reply_text"] == "unavailable"
    assert result["event"] == "failed" and not result["ok"]
    print("PASS takeover and failure interrupt default waits")

    time.sleep(.6)
    c.call(12, "send", instruction="cancellable", **base)
    task = submitted(6)
    publish(6, task, "running")
    c.call(13, "stop")
    assert c.tool(13)["state"] == "cancellation_requested"
    result = c.tool(12)
    assert result["state"] == "cancelled" and result["confirmed_stopped"] and not result["retry_safe"]
    c.call(14, "inbox")
    items = c.tool(14)["jobs"]
    assert len(items) == 6 and all("reply_text" not in i for i in items)
    assert len(log.read_bytes().splitlines()) == 6
    print("PASS cancellation, redacted inbox, six goals dispatched once each")

    c.call(15, "send", instruction="timeout", timeout_sec=10, wait_ms=50, **base)
    task = submitted(7)
    publish(7, task, "running")
    assert c.tool(15)["next_action"] == "wait_for_event"
    c.call(16, "result", job_id=task["id"], wait_ms=30000)
    timeout = c.tool(16, timeout=15)
    assert timeout["state"] == "timed_out" and timeout["next_action"] == "inspect"
    assert timeout["finished"] and not timeout["verified"] and not timeout["retry_safe"]
    publish(7, task, "done", "OK late")
    c.call(17, "result", job_id=task["id"], wait_ms=30000)
    late = c.tool(17)
    assert late["reply_text"] == "late" and late["next_action"] == "inspect" and not late["verified"]
    c.call(18, "send", instruction="a"*800, constraints="b"*160, done_when="c"*160, window_title="Fixture", target_pid=1)
    refused = c.tool(18)
    assert refused["state"] == "instruction_too_long" and not refused["submitted"]
    assert len(log.read_bytes().splitlines()) == 7
    print("PASS finite wait preserves native timeout, late reply cannot upgrade a timed-out goal")


def run():
    with tempfile.TemporaryDirectory(prefix="SkydiveGoal-") as temp:
        tmp = pathlib.Path(temp)
        db = sqlite3.connect(tmp / "primary.sqlite3")
        try:
            db.executescript("PRAGMA journal_mode=WAL;PRAGMA user_version=4;"
                             "CREATE TABLE history_items(kind TEXT,created REAL,record BLOB);"
                             "CREATE TABLE tasks(id INTEGER PRIMARY KEY,record BLOB);")
            with subprocess.Popen([EXE, "--stdio"], cwd=tmp, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                  text=True, encoding="utf-8", creationflags=subprocess.CREATE_NO_WINDOW) as p:
                try:
                    exercise(p, db, tmp)
                finally:
                    p.stdin.close()
                    try:
                        p.wait(timeout=6)
                    except subprocess.TimeoutExpired:
                        p.kill()
                assert p.returncode == 0
        finally:
            db.close()


if __name__ == "__main__":
    run()
