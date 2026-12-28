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
        self.closed = threading.Event()
        self.progress = []
        self.out = {}
        threading.Thread(target=self.read, daemon=True).start()

    def read(self):
        try:
            for line in self.p.stdout:
                self.responses.put(json.loads(line))
        finally:
            self.closed.set()
            self.responses.put(None)

    def send(self, n, method, **params):
        msg = dict(jsonrpc="2.0", id=n, method=method, params=params)
        print(json.dumps(msg), file=self.p.stdin, flush=True)

    def call(self, n, name, **args):
        self.send(n, "tools/call", name="skydive_" + name, arguments=args, _meta={"progressToken": n})

    def get(self, n, timeout=5):
        end = time.monotonic() + timeout
        while n not in self.out:
            msg = self.responses.get(timeout=max(0, end - time.monotonic()))
            if msg is None:
                raise ConnectionError(f"Bridge closed before response {n}, inspect the original receipt")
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
    assert init["serverInfo"]["version"] == "1.14.3"
    print('{"jsonrpc":"2.0","method":"notifications/initialized"}', file=p.stdin, flush=True)
    c.send(2, "tools/list")
    schema = {t["name"]: t["inputSchema"] for t in c.get(2)["tools"]}
    for key in ("skydive_send", "skydive_run"):
        assert {"constraints", "done_when"} <= set(schema[key]["properties"])
    assert {"after_progress","include_timeline"} <= set(schema["skydive_result"]["properties"])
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

    def publish(i, task, state, title="", reason=None, hidden=False):
        row = dict(id=i, request=task["prompt"], submission_id=task.setdefault("sid", str(uuid.uuid4())),
                   title=title+" "+task["tag"], created=1000.5, source="typed", state=state, reason=reason, hidden=hidden)
        db.execute("INSERT OR REPLACE INTO tasks(id,record) VALUES(?,?)",
                   (i, json.dumps(row, ensure_ascii=False).encode()))
        db.commit()

    assert init["serverInfo"]["name"] == "skydive-mcp"
    assert "background" in schema["skydive_self_test"]["properties"]
    c.call(3, "send", instruction="read and inspect", expected_text="Marker", progress_markers=["phase-A", "phase-B"], **base)
    first = submitted(1)
    assert all(s in first["prompt"] for s in ["只读", "看见标记", "read and inspect"])
    publish(1, first, "running")
    c.call(932, "stop", job_id="0"*32)
    assert c.tool(932)["state"] == "stop_target_mismatch"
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
        assert reply["first_command_after_creation_ms"] == reply["first_result_after_creation_ms"] == 500
        activity("reasoning", [111])
        activity("reasoning", [1], created=999)
        activity("reasoning", [1], created=1002)
        c.call(115, "result", job_id=first["id"], after_progress=reply["progress_seq"], wait_ms=30000)
        thinking = c.tool(115)
        assert thinking["native_reasoning_events"] == 1 and "private-data" not in str(thinking)
        assert thinking["last_native_event"] == "reasoning"
        assert thinking["native_commands"] == thinking["native_results"] == 1
        print("PASS task-scoped events, native timing, cursor wake, privacy, no duplicate dispatch")
    else:
        print("No native SQLite JSON support, using phase updates")
    # Optional read-only markers run independently of counters and never enter the prompt.
    assert "phase-" not in first["prompt"]
    c.call(116, "result", job_id=first["id"])
    baseline = c.tool(116)
    publish(1, first, "running", "正在查找 private-window")
    c.call(117, "result", job_id=first["id"], after_progress=baseline["progress_seq"], wait_ms=5000)
    hint = c.tool(117)
    assert hint["activity_hint"] == "search" and "private-window" not in str([hint,c.progress])
    publish(1, first, "paused", "private label")
    c.call(118, "result", job_id=first["id"], after_progress=hint["progress_seq"], wait_ms=5000)
    paused = c.tool(118)
    assert paused["activity_hint"] == "paused" and paused["next_action"] == "wait_for_event"
    assert not paused["verified"] and "private label" not in str(paused)
    publish(1, first, "running")
    c.call(119, "result", job_id=first["id"], after_progress=paused["progress_seq"], wait_ms=5000)
    assert "activity_hint" not in c.tool(119)
    print("PASS title to category, pause to resume, no raw text")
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
    assert seen_again["fixture_reader_opens"]==1
    print("PASS one read connection across multiple WAL updates and marker checks")
    print("PASS optional markers in observation order, no leaked text or premature completion")
    c.call(120, "result", job_id=first["id"], after_progress=seen_again["progress_seq"], wait_ms=30000)
    quiet = c.tool(120, timeout=20)
    assert quiet["quiet"] and quiet["no_progress_ms"] >= 15000 and 3 not in c.out
    assert quiet["next_action"] == "wait_for_event" and not quiet["verified"]
    c.call(121, "result", job_id=first["id"], after_progress=quiet["progress_seq"], wait_ms=480)
    assert c.tool(121)["progress_seq"] == quiet["progress_seq"]
    publish(1, first, "running", "Checking private-field")
    c.call(122, "result", job_id=first["id"], after_progress=quiet["progress_seq"], wait_ms=5000)
    resumed = c.tool(122)
    assert not resumed.get("quiet") and resumed["activity_hint"] == "check" and "private-field" not in str(resumed)
    print("PASS quiet wake, single transition, activity recovery without replay")
    c.call(5, "result", job_id=first["id"], include_timeline=True)
    progress = c.tool(5)
    assert 3 not in c.out and progress["next_action"] == "wait_for_event"
    assert progress["reply_state"] == "pending" and not progress["finished"]
    assert "timeline" not in resumed and not progress["timeline_truncated"]
    assert any(p.get("quiet") for p in progress["timeline"])
    assert {p.get("activity_hint") for p in progress["timeline"]} >= {"paused","check","search"}
    assert [p["progress_seq"] for p in progress["timeline"]] == list(range(progress["progress_seq"]+1))
    assert all(fragment not in str(progress["timeline"]) for fragment in ("private","phase-A","reply_text",first["tag"]))
    assert len(log.read_bytes().splitlines()) == 1
    publish(1, first, "done", "OK found")
    verified = c.tool(3)
    assert verified["next_action"] == "done" and verified["verified"] and verified["finished"]
    assert verified["progress_state"] == "verified" and verified["progress_seq"] > seq
    c.call(106, "result", job_id=first["id"], after_progress=verified["progress_seq"], wait_ms=30000)
    assert c.tool(106)["next_action"] == "done"
    c.call(123, "result", job_id=first["id"], include_timeline=True)
    replay = c.tool(123)
    assert replay["timeline"][-1]["progress_state"] == "verified"
    assert "found" not in str(replay["timeline"]) and "private" not in str(replay["timeline"])
    assert replay["timeline"][:len(progress["timeline"])] == progress["timeline"]
    print("PASS live and durable timeline, read-only with no text")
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
    c.call(8, "result", job_id=task["id"], include_timeline=True)
    again = c.tool(8)
    assert again["finished"] and not again["stop_attempted"] and again["next_action"] == "ask_user"
    assert not any("quiet" in p or "seen_markers" in p for p in again["timeline"])
    assert "选择" not in str(again["timeline"])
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
    publish(5, task, "failed", "NO unavailable", "focus_changed")
    result = c.tool(11)
    assert result["next_action"] == "inspect" and result["reply_text"] == "unavailable"
    assert result["event"] == "failed" and not result["ok"] and result["native_notice"] == "focus_changed"
    print("PASS takeover and failure interrupt default waits")

    time.sleep(.6)
    db.execute("CREATE TABLE pending(sequence INTEGER)")
    c.call(12, "send", instruction="cancellable", **base)
    task = submitted(6)
    publish(6, task, "running")
    (tmp/"stall.flag").touch()
    c.call(701, "status")
    deadline = time.monotonic()+4
    while not (tmp/"reading.flag").exists() and time.monotonic()<deadline:
        time.sleep(.005)
    assert (tmp/"reading.flag").exists()
    try:
        started=time.monotonic()
        c.call(13, "stop")
        ack=c.tool(13,timeout=1.5)
        ack_ms=round((time.monotonic()-started)*1000,1)
        assert ack["state"] == "cancellation_requested" and not ack["confirmed_stopped"]
        assert not (tmp/"released.flag").exists()
        print("PASS stop acknowledged before stalled status returns",ack_ms,"ms")
    finally:
        (tmp/"stall.flag").unlink()
    assert not c.tool(701)["can_request"]
    deadline=time.monotonic()+4
    while not (tmp/"stopped.flag").exists() and time.monotonic()<deadline:
        time.sleep(.005)
    assert (tmp/"stopped.flag").exists()
    publish(6,task,"done","",reason="paused")
    result = c.tool(12)
    assert result["stop_evidence"]=="bound_paused_and_idle"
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

    assert set(schema["skydive_send"]["properties"]["session_mode"]["enum"]) == {"warmup", "live"}
    assert "session_mode" not in schema["skydive_run"]["properties"]
    assert set(schema["skydive_steer"]["required"]) == {"job_id", "revision", "target_pid", "window_title", "instruction"}
    c.call(199, "send", session_mode="live", instruction="unsupported schema", **base)
    unavailable = c.tool(199)
    c.call(198, "result", job_id=unavailable["job_id"], wait_ms=5000)
    assert c.tool(198)["state"] == "session_unavailable" and len(log.read_bytes().splitlines()) == 7
    if "native_commands" not in live:
        return
    db.executescript("CREATE TABLE history_items(kind TEXT,created REAL,record BLOB);"
                     "CREATE TABLE history_session(singleton INTEGER, number INTEGER, confirmed INTEGER,id TEXT,writer_pid INTEGER);"
                     "INSERT INTO history_session VALUES(1,222,1,'fixture',1);"
                     "DELETE FROM pending;")
    def link(i, task):
        activity("user_text", [i], raw=json.dumps(dict(task_ids=[i], text=task["prompt"])).encode())
        db.commit()

    def watch(task, condition, timeout=5):
        end = time.monotonic() + timeout
        cursor = -1
        while time.monotonic() < end:
            options = {} if cursor < 0 else dict(after_progress=cursor, wait_ms=1000)
            c.call(201, "result", job_id=task["id"], include_timeline=True, **options)
            result = c.tool(201)
            if condition(result):
                return result
            assert not result["finished"], result
            cursor = result["progress_seq"]
        raise AssertionError(result)

    def start(index, i, mode):
        c.call(200, "send", session_mode=mode, instruction="inspect-row", expected_text="Marker", **base)
        ack = c.tool(200)
        task = submitted(index)
        assert ack["job_id"] == task["id"] and ack["next_action"] == "wait_for_event"
        assert ("inspect-row" in task["prompt"]) == (mode == "live")
        link(i, task)
        publish(i, task, "active")
        ready = watch(task, lambda x: x.get("steer_ready"))
        assert ready["steer_revision"] == 0 and ready["session_ready_ms"] >= 0
        return task

    def steer(task, **opts):
        args = dict(job_id=task["id"], revision=0, target_pid=1, window_title="Fixture", instruction="private-supplement")
        args.update(opts)
        c.call(202, "steer", **args)
        return c.tool(202)

    first_live = start(8, 8, "warmup")
    flag = tmp / "background.flag"
    flag.touch()
    assert steer(first_live)["state"] == "session_not_ready"
    blocked = watch(first_live, lambda x: x.get("steer_blocked") == "target_not_ready")
    assert not blocked["steer_ready"] and blocked["steer_revision"] == 0
    flag.unlink()
    watch(first_live, lambda x: x.get("steer_ready"))
    print("PASS foreground loss disables steering before acceptance without consuming a revision")
    for opts, error in [({"job_id": "0"*32}, "no_live_session"), ({"target_pid": 2}, "target_changed"),
                        ({"window_title": "different"}, "target_changed"), ({"revision": 1}, "stale_revision"),
                        ({"instruction": "password"}, "sensitive_or_high_risk_request"),
                        ({"instruction": "x"*401}, "invalid_text")]:
        refused = steer(first_live, **opts)
        assert refused["state"] == error and not refused["steer_accepted"], refused
    db.execute("INSERT INTO pending VALUES(1)")
    db.commit()
    assert steer(first_live)["state"] == "session_not_ready"
    db.execute("DELETE FROM pending")
    db.commit()
    watch(first_live, lambda x: x.get("steer_ready"))
    assert steer(first_live)["steer_accepted"]
    assert steer(first_live)["state"] == "stale_revision"
    changes = tmp / "changes.jsonl"
    watch(first_live, lambda x: x.get("steer_state") == "submitted")
    child = json.loads(changes.read_bytes())
    assert all(x in child["prompt"] for x in ["inspect-row", "private-supplement", "只读", "看见标记", first_live["tag"]])
    link(9, child)
    publish(9, child, "queued")
    time.sleep(.3)
    c.call(203, "result", job_id=first_live["id"])
    assert c.tool(203)["steer_state"] == "submitted"
    link(8, child)
    linked = watch(first_live, lambda x: x.get("steer_state") == "linked")
    assert not linked["steer_ready"] and linked["steer_linked_ms"] >= linked["session_ready_ms"]
    publish(9, child, "done", hidden=True)
    c.call(927, "status")
    busy_view = c.tool(927)
    assert busy_view["native_task_active"] and not busy_view["can_request"]
    merged = watch(first_live, lambda x: x.get("steer_ready"))
    assert merged["steer_revision"] == 1 and merged["steer_state"] == "merged" and not merged["verified"]
    assert steer(first_live, revision=1)["state"] == "duplicate_instruction"
    assert steer(first_live, revision=1, instruction="second-update")["steer_accepted"]
    watch(first_live, lambda x: x.get("steer_state") == "submitted")
    child2 = json.loads(changes.read_bytes().splitlines()[1])
    assert "inspect-row" not in child2["prompt"] and "second-update" in child2["prompt"]
    link(8, child2)
    publish(10, child2, "done", hidden=True)
    watch(first_live, lambda x: x.get("steer_ready") and x["steer_revision"] == 2)
    publish(8, first_live, "done", "OK found")
    finished = watch(first_live, lambda x: x["finished"])
    assert finished["verified"] and not finished["steer_ready"] and finished["next_action"] == "done"
    assert all(x not in str([finished,c.progress]) for x in ("private-supplement", "inspect-row", "second-update"))
    assert not steer(first_live, revision=2)["steer_accepted"]
    print("PASS on-demand session, single-use revisions, exact parent, two merged changes, original proof and privacy")

    other = start(9, 11, "live")
    assert steer(other)["steer_accepted"]
    watch(other, lambda x: x.get("steer_state") == "submitted")
    db.execute("UPDATE history_session SET number=223")
    db.commit()
    watch(other, lambda x: x.get("steer_state") == "unconfirmed")
    publish(11, other, "done", "OK found")
    ended = watch(other, lambda x: x["finished"])
    assert not ended["verified"] and not ended["retry_safe"] and ended["next_action"] != "done"
    print("PASS changed session cannot be steered or verified by an unrelated result")

    idle = start(10, 12, "warmup")
    until=time.monotonic()+14
    while time.monotonic()<until and (tmp/"stopped.flag").read_text()!=idle["id"]:
        time.sleep(.02)
    assert (tmp/"stopped.flag").read_text()==idle["id"]
    publish(12,idle,"done",reason="paused")
    expired = watch(idle, lambda x: x["finished"], timeout=5)
    assert expired["warmup_expired"] and not expired["verified"] and expired["confirmed_stopped"]
    assert not expired["steer_ready"] and not steer(idle)["steer_accepted"]
    assert len(changes.read_bytes().splitlines()) == 3 and len(log.read_bytes().splitlines()) == 10
    print("PASS unused warmup expires and never sends the goal")

    active = start(11, 13, "live")
    publish(13, active, "active", "ASK Which row?")
    question = watch(active, lambda x: x.get("question_pending"))
    assert question["next_action"] == "ask_user" and question["reply_text"] == "Which row?"
    assert not question["finished"] and question["steer_ready"]
    assert steer(active)["state"] == "question_changed"
    assert steer(active, question_id="0"*32)["state"] == "question_changed"
    (tmp/"check-reply.flag").touch()
    try:
        assert steer(active, question_id=question["question_id"],instruction="row 5")["steer_accepted"]
        watch(active, lambda x: x.get("steer_state") == "submitted")
    finally:
        (tmp/"check-reply.flag").unlink()
    update = json.loads(changes.read_bytes().splitlines()[3])
    assert "row 5" in update["prompt"] and "保持本任务活动" in update["prompt"] and "缺信息就停" not in update["prompt"]
    link(13, update)
    publish(14, update, "done", hidden=True)
    merged = watch(active, lambda x: x.get("steer_state") == "merged")
    assert not merged.get("question_pending") and not merged.get("reply_text")
    publish(13, active, "active", "ASK Which column?")
    again=watch(active,lambda x:x.get("question_pending"))
    assert again["steer_revision"]==1 and again["steer_ready"] and again["question_seq"]==2
    assert again["reply_text"]=="Which column?" and again["question_id"]!=question["question_id"]
    assert steer(active,revision=1,question_id=question["question_id"])["state"]=="question_changed"
    publish(13, active, "done", "OK done")
    assert watch(active,lambda x:x["finished"])["verified"]
    print("PASS active questions need exact tokens and answer in the existing session")

    c.call(207,"send",instruction="do first action", **base)
    question = submitted(12)
    publish(15, question, "done", "ASK Which section?")
    assert c.tool(207)["next_action"] == "ask_user"
    done = watch(question,lambda x:x["finished"])
    assert done["can_continue_question"]
    origin=dict(target_pid=1,window_title="Fixture")
    c.call(307,"send",answer_to=question["id"],target_pid=2,window_title="Second",instruction="wrong window")
    assert c.tool(307)["state"]=="answer_target_or_scope_changed"
    c.call(308,"send",answer_to="0"*32,instruction="wrong job",**origin)
    assert c.tool(308)["state"]=="continuation_unavailable"
    c.call(208,"send",answer_to=question["id"],instruction="inspect section B only",
           expected_text="Marker", task_note="section B", **origin)
    answer = submitted(13)
    assert "do first action" not in answer["prompt"] and "只读" in answer["prompt"]
    assert "inspect section B only" in answer["prompt"]
    db.executescript("CREATE TABLE file_task_refs(task_id INTEGER, name TEXT);"
                     "INSERT INTO file_task_refs VALUES(15,'unrelated'),(16,'private-file');")
    publish(16,answer,"active")
    watch(answer,lambda x:x["reply_state"]=="pending")
    db.execute("INSERT INTO file_task_refs VALUES(16,'another-file')")
    publish(16,answer,"done","OK B")
    done = c.tool(208)
    assert done["verified"] and done["answer_to"] == question["id"] and done["has_task_note"]
    c.call(209,"notes",job_id=answer["id"])
    notes=c.tool(209)
    assert notes["task_note"]=="section B" and notes["native_file_count"]==2
    assert not notes["native_contents_available"] and "private-file" not in str([notes,c.progress,done])
    print("PASS only task-scoped file counts, no native file names or contents")
    c.call(310,"send",window_title="Second",target_pid=2,context_job_id=answer["id"],instruction="X"*800)
    assert c.tool(310)["state"]=="invalid_text"
    c.call(309,"send",window_title="Second",target_pid=2,context_job_id=answer["id"],
           instruction="wrong ticket",wake_t3=True,wake_ticket="bad",wait_ms=0)
    assert c.tool(309)["state"]=="wake_ticket_invalid"
    c.call(210,"send",window_title="Second",target_pid=2,context_job_id=answer["id"],instruction="inspect",
           expected_text="Marker")
    carried = submitted(14)
    assert "section B" in carried["prompt"] and "do first action" not in carried["prompt"]
    publish(17,carried,"done","OK passed")
    assert c.tool(210)["context_job_id"]==answer["id"]
    c.call(211,"send",window_title="Second",target_pid=2,context_job_id=answer["id"],instruction="inspect")
    assert c.tool(211)["state"]=="continuation_unavailable"
    print("PASS closed question links a fresh goal without replay, explicit note handoff is single use")

    steps=[dict(origin,instruction="one",task_note="approved reference",expected_text="Marker"),
           dict(target_pid=2,window_title="Second",instruction="two",expected_text="Marker")]
    c.call(212,"chain",steps=[steps[0],dict(steps[1],expected_texts=["a","b"])])
    assert c.tool(212)["state"]=="invalid_expected_texts"
    c.call(213,"chain",steps=steps)
    for index in range(2):
        item=submitted(15+index)
        assert ("approved reference" in item["prompt"]) == bool(index)
        assert item["prompt"].startswith("仅操作窗口「"+["Fixture","Second"][index]+"」")
        publish(18+index,item,"active")
        time.sleep(.35)
        if index==0:
            db.execute("INSERT INTO pending VALUES(1)")
        publish(18+index,item,"done","OK verified")
        if index==0:
            time.sleep(.65)
            assert len(log.read_bytes().splitlines())==15
            db.execute("DELETE FROM pending")
            db.commit()
    result=c.tool(213)
    assert result["verified"] and len(result["steps"])==2
    assert result["steps"][1]["handoff_wait_ms"]>0
    print("PASS bound window handoff waits for the native queue")
    c.call(214,"chain",steps=steps)
    item=submitted(17)
    publish(20,item,"done","OK stopped","user_takeover")
    halted=c.tool(214)
    assert not halted["verified"] and halted["next_action"]=="stop" and len(halted["steps"])==1
    assert len(log.read_bytes().splitlines())==17
    print("PASS preflight rejects invalid step before dispatch, two ordered windows, no continuation after takeover")

    c.call(215,"send",instruction="show this field",guide_mode="point",**origin)
    item=submitted(18)
    assert "指示箭头" in item["prompt"] and "禁止操作目标程序" in item["prompt"]
    publish(21,item,"done","OK shown")
    assert not c.tool(215)["verified"]
    for index, (mode, phrase) in enumerate([("draw", "绘图标注"), ("note", "便签"), ("clear", "标注清除功能")]):
        c.call(216,"send",instruction="show this field",guide_mode=mode,**origin)
        item=submitted(19+index)
        assert phrase in item["prompt"] and "禁止操作目标程序" in item["prompt"]
        publish(22+index,item,"done","OK shown")
        outcome=c.tool(216)
        assert not outcome["verified"] and outcome["guide_mode"]==mode
    c.call(217,"send",instruction="inspect",guide_mode="draw",session_mode="live",wait_ms=4000,**origin)
    assert c.tool(217)["state"]=="invalid_guide_mode"
    print("PASS all native guidance modes, no blind verification or live-session conflict")

    c.call(218,"chain",steps=[dict(steps[0],expected_text="Absent"), steps[1]])
    item=submitted(22)
    publish(25,item,"done","OK claimed")
    result=c.tool(218,timeout=12)
    assert not result["verified"] and len(result["steps"])==1 and result["next_action"]!="done"
    c.call(219,"chain",steps=[steps[0],steps[1],steps[0]])
    item=submitted(23)
    publish(26,item,"active")
    time.sleep(.35)
    publish(26,item,"done","OK verified")
    item=submitted(24)
    publish(27,item,"done","ASK Which branch?")
    result=c.tool(219,timeout=12)
    assert not result["verified"] and len(result["steps"])==2 and result["next_action"]=="ask_user"
    assert len(log.read_bytes().splitlines())==24
    print("PASS no third window after a question, no second window after missing proof")

    c.call(220,"send",instruction="inspect",**origin)
    item=submitted(25)
    publish(28,item,"done","ASK Confirm payment?")
    assert c.tool(220)["next_action"]=="ask_user"
    halted=watch(item,lambda x:x["finished"])
    assert not halted.get("can_continue_question")
    c.call(221,"send",answer_to=item["id"],instruction="yes",**origin)
    assert c.tool(221)["state"]=="continuation_unavailable"
    assert len(log.read_bytes().splitlines())==25
    print("PASS consent questions cannot be continued")

    live=start(26,29,"live")
    publish(29,live,"active","ASK Row A?")
    first=watch(live,lambda x:x.get("question_pending"))
    publish(29,live,"active","ASK Row B?")
    changing=watch(live,lambda x:x.get("question_seq")==2)
    assert changing.get("question_confirming") and not changing.get("steer_ready")
    assert "question_id" not in changing and "reply_text" not in changing
    second=watch(live,lambda x:x.get("question_pending") and x.get("question_seq")==2)
    assert first["question_id"]!=second["question_id"]
    assert steer(live,question_id=first["question_id"])["state"]=="question_changed"
    publish(29,live,"done","OK stopped","user_takeover")
    assert watch(live,lambda x:x["finished"])["next_action"]=="stop"
    assert len(changes.read_bytes().splitlines())==4
    print("PASS revised question invalidates previous answer and takeover ends steering")

    brief=start(27,30,"live")
    assert "保持本任务活动" in brief["prompt"] and "缺信息就停" not in brief["prompt"]
    publish(30,brief,"active","ASK Which row?")
    settling=watch(brief,lambda x:x.get("question_confirming"))
    assert not settling["steer_ready"] and settling["next_action"]=="wait_for_event"
    assert not any(k in settling for k in ("question_id","question_pending","reply_text"))
    assert steer(brief)["state"]=="session_not_ready"
    publish(30,brief,"done","ASK Which row?")
    closed=watch(brief,lambda x:x["finished"])
    assert closed["reply_state"]=="question" and closed["next_action"]=="ask_user"
    assert closed["reply_text"]=="Which row?" and not closed["steer_ready"] and closed["can_continue_question"]
    assert not any(k in closed for k in ("question_id","question_confirming","question_pending"))
    assert closed["steer_revision"]==0 and len(changes.read_bytes().splitlines())==4
    print("PASS short-lived ASK relayed once at close without a steer token")

    c.call(710,"send",instruction="draft_changed",**origin)
    draft=c.tool(710)
    assert draft["reply_state"]=="not_submitted" and draft["submit_blocker"]=="draft_changed"
    assert draft["draft_possible"] and not draft["submitted"] and not draft["retry_safe"]
    assert not draft["stop_attempted"] and len(log.read_bytes().splitlines())==27
    c.call(711,"result",job_id=draft["job_id"])
    assert c.tool(711)["reply_state"]=="not_submitted"
    print("PASS unposted draft survives receipt recovery without stop or retry")

    c.call(712,"chain",steps=steps)
    item=submitted(28)
    publish(31,item,"active")
    time.sleep(.35)
    db.execute("INSERT INTO pending VALUES(2)")
    publish(31,item,"done","OK verified")
    time.sleep(.50)
    db.execute("DELETE FROM pending")
    publish(32,dict(prompt="unrelated",tag="other"),"done","OK unrelated")
    blocked=c.tool(712)
    assert blocked["state"]=="chain_stopped" and blocked["steps"][-1]["state"]=="handoff_changed",blocked
    assert len(log.read_bytes().splitlines())==28
    print("PASS unrelated newer job prevents delayed handoff")

    c.call(713,"send",instruction="cancellable",wait_ms=0,**origin)
    stale=submitted(29)
    publish(33,stale,"active")
    publish(34,dict(prompt="other",tag="other"),"active")
    assert c.tool(713)["job_id"]==stale["id"]
    c.call(714,"stop")
    assert c.tool(714)["state"]=="cancellation_requested"
    stopped=watch(stale,lambda x:x["finished"])
    assert not stopped["confirmed_stopped"] and (tmp/"stopped.flag").read_text()!=stale["id"]
    print("PASS changed task cannot receive Stop or supply stop evidence")

    c.call(715,"send",instruction="cancellable",wait_ms=0,**origin)
    no_proof=submitted(30)
    publish(35,no_proof,"active")
    assert c.tool(715)["job_id"]==no_proof["id"]
    ready=watch(no_proof,lambda x:x.get("request_matched"))
    assert ready["fixture_reader_opens"]==1
    db.execute("CREATE TABLE another_table(x INTEGER)")
    publish(35,no_proof,"active","正在查找 label")
    fresh=watch(no_proof,lambda x:x.get("activity_hint")=="search")
    assert fresh["fixture_reader_opens"]==2
    print("PASS reader reopens with a fresh snapshot on schema change")
    c.call(716,"stop")
    assert c.tool(716)["state"]=="cancellation_requested"
    idle_only=watch(no_proof,lambda x:x["finished"])
    assert idle_only["stop_idle_observed"] and not idle_only["confirmed_stopped"]
    assert "stop_evidence" not in idle_only and not idle_only["verified"]
    print("PASS idle panel without a matching terminal stop remains unconfirmed")

    c.call(717,"chain",steps=steps)
    item=submitted(31)
    publish(36,item,"active")
    time.sleep(.35)
    db.execute("INSERT INTO pending VALUES(3)")
    publish(36,item,"done","OK verified")
    expired=c.tool(717,timeout=8)
    assert expired["state"]=="chain_stopped" and expired["steps"][-1]["state"]=="handoff_not_ready"
    assert len(log.read_bytes().splitlines())==31
    print("PASS handoff timeout never replays or dispatches the next step")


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
