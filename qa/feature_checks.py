"""Production MCP contract probes. --live additionally uses two temporary demo windows."""
import argparse
import os
from pathlib import Path
import subprocess
import time
import uuid

from goal_test import Client, EXE


def child(*args):
    return subprocess.Popen(args, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                            encoding="utf8", creationflags=subprocess.CREATE_NO_WINDOW)


def prepare_panel(item):
    # The setup bridge can only reach Prepare. Exercise the subsequent
    # transition with another connection and the unmodified release binary.
    with child(EXE.with_name("PanelSetupFixture.exe"), "--stdio", "--allow-panel-uac") as proc:
        c = Client(proc)
        try:
            c.send(1, "initialize", protocolVersion="2025-11-25", capabilities={})
            c.get(1)
            print('{"jsonrpc":"2.0","method":"notifications/initialized"}', file=proc.stdin, flush=True)
            c.call(2, "status", window_title=item["window_title"])
            status = c.tool(2)
            assert status["target_pid"] == item["target_pid"] and status["can_request"] and status["input_idle"]
            c.call(3, "send", **item, instruction="仅核对测试窗口标题，不点击、不输入。", expected_text="UNUSED")
            result = c.tool(3, timeout=30)
            print("panel fixture", result["state"], "submitted", result["submitted"])
            assert result["state"] == "test_panel_ready" and result["finished"] and not result["submitted"]
            assert not result.get("draft_possible")
        finally:
            proc.stdin.close()
            proc.wait(timeout=8)


def check(c, live, session=None, interrupt=False, click_first=False, from_panel=False):
    c.send(1, "initialize", protocolVersion="2025-11-25", capabilities={})
    version = c.get(1)["serverInfo"]["version"]
    print('{"jsonrpc":"2.0","method":"notifications/initialized"}', file=c.p.stdin, flush=True)
    c.send(2, "tools/list")
    tools = {tool["name"]: tool["inputSchema"] for tool in c.get(2)["tools"]}
    assert "wake_ticket" in tools["skydive_send"]["properties"]
    assert len(tools) == 14
    visited = set()

    def call(name, **kwargs):
        visited.add("skydive_" + name)
        c.call(3, name, **kwargs)
        return c.tool(3, timeout=210 if live else 10)

    status = call("status")
    assert status["bridge_version"] == version and status["wake_ticket_supported"]
    assert isinstance(status["input_idle"], bool)
    if "desktop_state" in status:
        assert status["desktop"] == (status["desktop_state"] in ("foreground", "no_foreground"))
    assert status["chain_limit"] == 4 and status["annotation_supported"] and status["context_supported"]
    print("Bridge", version, "desktop", status["state"], "can_request", status["can_request"])
    prefs = call("preferences")
    assert prefs["state"] in ("read", "unavailable") and not prefs["runtime_confirmed"]
    for setting, value in (("model_speed", "fastest"), ("action_speed", "fast"), ("reasoning", "high")):
        denied = call("preferences", setting=setting, value=value, confirmed=False)
        assert denied["state"] == "explicit_setting_confirmation_required"
    assert call("preferences") == prefs
    assert call("notes", native_file="example.txt")["state"] == "explicit_note_selection_required"
    assert call("notes", native_file=".env", native_directory="demo")["state"] == "explicit_note_selection_required"
    assert call("annotate", mode="clear")["state"] == "dismiss_requested"
    assert call("annotate", mode="invalid")["state"] == "invalid_mode"
    fake = dict(window_title="Missing " + uuid.uuid4().hex, target_pid=os.getpid())
    assert call("status", window_title=fake["window_title"])["can_request"] is False
    assert call("verify", **fake, expected_texts=["one", "one"])["state"] == "duplicate_expectation"
    assert call("chain", steps=[])["state"] == "invalid_steps"
    assert call("send", **fake, instruction="inspect", wake_ticket="invalid")["state"] == "wake_opt_in_required"
    assert call("run", **fake, instruction="", allow_uac=False)["state"] == "invalid_text"
    assert call("self_test", timeout_sec=1, allow_uac=False)["state"] == "invalid_timeout_sec"
    job = uuid.uuid4().hex
    assert not call("result", job_id=job)["ok"]
    assert call("steer", **fake, job_id=job, revision=0, instruction="inspect")["state"] == "no_live_session"
    assert len(call("inbox", limit=1)["jobs"]) <= 1
    assert "job_id" in tools["skydive_stop"]["properties"]
    assert isinstance(status["native_task_active"], bool)
    if "input_state" in status:
        assert status["input_state"] in ("idle", "recent", "held", "unavailable", "clock_changed")
        assert (status["input_state"] == "idle") == status["input_idle"]
    assert call("stop", job_id=job)["state"] == "stop_target_mismatch"
    assert call("stop")["state"] == "idle"
    assert call("end_task")["state"] == "idle"
    assert visited == set(tools)
    print("PASS all 14 entry points, read-only queries, invalid requests and idle cleanup")
    if not live:
        return
    status = call("status")
    if not status["can_request"] or not status.get("result_store") or not status.get("ui_access"):
        raise SystemExit("Live checks blocked before opening demo windows: " + status["state"])

    if not status["input_idle"]:
        raise SystemExit("Live checks paused, input state " + status.get("input_state", "not_idle"))

    def target(item, foreground=False):
        view = call("status", window_title=item["window_title"])
        assert view["can_request"] and view["target_state"] == "matched"
        assert view["target_pid"] == item["target_pid"]
        if foreground:
            assert view["target_foreground"]

    demos = []
    steps = []
    proofs = []
    count = 1 if session else 2
    try:
        for i in range(count):
            demo = (child(EXE.with_name("BridgeFixture.exe"), "--passive") if i or (from_panel and status["focused"])
                    else child(EXE.with_name("BridgeFixture.exe")))
            demos.append(demo)
            ready, pid, title, code, expected = demo.stdout.readline().strip().split("|")
            assert ready == "READY" and int(pid) == demo.pid and code.isdigit()
            item = dict(target_pid=demo.pid, window_title=title)
            target(item)
            for name, good, bad in (("测试码 Test code", "editable", "read_only"), ("验证  Verify", "enabled", "disabled")):
                for state, wanted in ((good, True), (bad, False)):
                    result = call("verify", **item, expected_control=dict(name=name, state=state))
                    assert result["verified"] is wanted
            labels = ["测试码 Test code", "验证  Verify"]
            assert call("verify", **item, expected_texts=labels)["verified"]
            assert not call("verify", **item, expected_texts=[expected, *labels])["verified"]
            assert not call("verify", **item, expected_text=expected)["verified"]
            instruction = "请将 " + code + " 输入当前窗口的 Test code 框，再点击一次 Verify 并停止。"
            if i:
                steps[0]["task_note"] = "下个窗口测试数字 " + code
                instruction = "把上一步备注中给出的六位数字输入本窗口的 Test code 输入框，再点击一次 Verify 并停止。"
            instruction = "卡片顶部绿色标题应为 " + title + "。" + instruction
            steps.append(dict(item, instruction=instruction, expected_texts=[expected, "验证  Verify"],
                              task_note="demo " + str(i+1), timeout_sec=55))
        for step in steps:
            target(step)
        preflight = call("status")
        if from_panel and not preflight["focused"]:
            if status["focused"] or not preflight["input_idle"]:
                raise SystemExit("Panel or input changed before setup")
            prepare_panel({k: steps[0][k] for k in ("window_title", "target_pid")})
            time.sleep(1.6)
            preflight = call("status")
            assert preflight["focused"] and preflight["can_request"], preflight["state"]
            for step in steps:
                target(step)
        if not preflight["input_idle"]:
            raise SystemExit("Live checks paused before dispatch due to recent input")
        start = time.monotonic()
        if session:
            result = interaction(call, item, session, code, expected, steps[0]["task_note"], interrupt, click_first)
            receipts = [result]
        else:
            result = call("chain", steps=steps)
            receipts = result.get("steps", [])
        print("elapsed_ms", round((time.monotonic()-start)*1000), "state", result.get("state"))
        if interrupt:
            print("pre-write return", result.get("reply_focus_return"))
            assert result.get("finished") and result.get("state") == "needs_input"
            assert result.get("steer_state") == "unconfirmed" and result.get("steer_error") == "not_available"
            assert result.get("reply_text") == "请输入测试数字" and not result.get("stop_attempted")
            return result["job_id"], result.get("reply_focus_return")
        if not result.get("verified") and result.get("job_id"):
            failed = call("result", job_id=result["job_id"])
            print("failure", {key: failed[key] for key in (
                "job_id", "state", "submitted", "reply_state", "focus_handoff", "activation_blocked", "activation_method",
                "focus_trace", "focused_editor_hint", "native_commands", "stop_attempted", "confirmed_stopped",
                "next_action", "handoff_wait_ms", "panel_release_guard", "panel_release_ms") if key in failed})
        assert result.get("verified") and len(receipts) == count, result.get("state")
        for i, receipt in enumerate(receipts):
            job = receipt["job_id"]
            final = call("result", job_id=job, include_timeline=True)
            print("verified job", job, "dispatch_ms", final.get("dispatch_ms"), "handoff", final.get("focus_handoff"),
                  "target_foreground_ms", final.get("target_foreground_ms"), "activation", final.get("activation_method"),
                  "reply_focus_settled", final.get("reply_focus_settled", False))
            if from_panel and i == 0:
                assert final["activation_method"] == "panel_handoff" and final["panel_released"]
            assert final["verified"] and final["finished"]
            assert call("notes", job_id=job)["task_note"] == steps[i]["task_note"]
            step = steps[i]
            target(step)
            assert call("verify", **{k: step[k] for k in ("window_title", "target_pid", "expected_texts")})["verified"]
        for mode in ("point", "outline", "note"):
            target(item, foreground=True)
            assert call("annotate", **item, mode=mode, anchor="验证  Verify", label="Test", seconds=2)["state"] == "shown"
        assert call("annotate", mode="clear")["state"] == "dismiss_requested"
    finally:
        for demo in demos:
            if demo.poll() is None:
                try:
                    demo.stdin.close()
                except OSError:
                    if demo.poll() is None:
                        raise
                proofs.append(demo.stdout.readline().strip())
                print("fixture", proofs[-1])
                demo.wait(timeout=5)
            demo.stdout.close()
        if not c.closed.is_set() and c.p.poll() is None:
            call("end_task")
        if interrupt:
            assert len(proofs) == 1 and proofs[0].startswith("matched=False clicks=0 typed=False ")
    assert len(proofs) == count and all(x.startswith("matched=True clicks=1 typed=True ") for x in proofs)
    print("PASS controls, annotations, note receipts and independent single-click proof", session or "chain")


def interaction(call, item, mode, code, marker, note, interrupt=False, click_first=False):
    # The fixture supplies the only possible answer. Never answer a different
    # question, consent request or a superseded revision.
    goal = "等我提供本窗口的六位测试数字后，在 Test code 输入框填入该数字并点击一次 Verify，出现 PASS 就停止。"
    if mode == "live":
        first = ("先在本窗口单击一次空白的 Test code 输入框使其聚焦，收到数字前不输入。" if click_first
                 else "先核对本窗口标题。收到数字前不点击、不输入。")
        goal = first + "把任务标题设为 ASK 请输入测试数字 加上规定的末尾标记。保持同一任务活动并原地等待补充，最长等待 15 秒。等待时不操作，不猜数字，不提前结束。" + goal
    reply = call("send", **item, instruction=goal, expected_text=marker, progress_markers=[marker],
                 session_mode=mode, task_note=note, wait_ms=0, timeout_sec=35)
    job = reply["job_id"]
    print("session job", job, flush=True)
    sent = False
    while not reply.get("finished"):
        if reply.get("next_action") == "stop" or reply.get("event") == "failed":
            break
        if not sent and reply.get("steer_ready") and (mode == "warmup" or reply.get("question_pending")):
            options = {}
            if mode == "live":
                if reply.get("reply_text") != "请输入测试数字" or not reply.get("question_id"):
                    break
                # Recheck the stable question token immediately before answering.
                question = reply["question_id"]
                reply = call("result", job_id=job)
                if (reply.get("finished") or not reply.get("steer_ready") or not reply.get("question_pending")
                        or reply.get("question_id") != question):
                    break
                options["question_id"] = question
            ack = call("steer", **item, job_id=job, revision=reply["steer_revision"],
                       instruction="本次测试数字是 " + code + "。仅在本测试窗口输入并验证一次。", **options)
            assert ack.get("steer_accepted"), ack.get("state")
            sent = True
        elif reply.get("next_action") != "wait_for_event":
            break
        reply = call("result", job_id=job, after_progress=reply["progress_seq"], wait_ms=15000)
        print("event", reply.get("progress_ms"), reply.get("progress_state"), reply.get("steer_state"), reply.get("steer_blocked", ""), flush=True)
    if not reply.get("finished") and reply.get("next_action") != "stop":
        call("stop")
        deadline = time.monotonic() + 5
        while time.monotonic() < deadline and not reply.get("finished"):
            time.sleep(.1)
            reply = call("result", job_id=job, wait_ms=300)
        print("session stopped", reply.get("state"), reply.get("confirmed_stopped"), reply.get("focus_handoff"))
    if interrupt and sent:
        return reply
    if not sent or reply.get("steer_state") != "merged":
        print("session incomplete", {k: reply.get(k) for k in (
            "state", "reply_state", "next_action", "submitted", "activation_method", "activation_blocked",
            "focus_trace", "steer_state", "steer_blocked", "steer_error", "confirmed_stopped",
            "reply_focus_guard", "reply_focus_return", "panel_release_guard")})
    assert sent and reply.get("steer_state") == "merged", reply.get("state")
    return reply


def recover_question(exe, job):
    # A fresh production process must bind the existing receipt, without editing it
    # in the harness or submitting any new task.
    with child(exe, "--stdio", "--allow-panel-uac", "--session-panel") as proc:
        c = Client(proc)
        c.send(1, "initialize", protocolVersion="2025-11-25", capabilities={})
        print("recovery bridge", c.get(1)["serverInfo"]["version"])
        print('{"jsonrpc":"2.0","method":"notifications/initialized"}', file=proc.stdin, flush=True)

        def call(name, **args):
            c.call(2, name, **args)
            return c.tool(2, timeout=20)

        try:
            status = call("status")
            old = call("result", job_id=job)
            assert status["desktop"] and status["input_idle"] and status["ui_access"] and not status["busy"]
            assert status["native_task_active"] and not status["can_request"]
            assert old["finished"] and old["submitted"] and old["request_matched"] and not old.get("stop_attempted")
            assert old.get("reply_text") == "请输入测试数字" and old["steer_error"] == "not_available"
            result = call("stop", job_id=job)
            print("bound stop", result.get("state"), result.get("stop_evidence"))
            assert result.get("confirmed_stopped")
            assert not call("status")["native_task_active"]
            assert call("result", job_id=job)["confirmed_stopped"]
            print("PASS real stop after a pre-write fault and reconnect")
        finally:
            proc.stdin.close()
            proc.wait(timeout=8)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--exe", type=Path, default=EXE.with_name("SkydiveMCP.exe"))
    parser.add_argument("--live", action="store_true", help="Allow Skydive screen sharing, foreground input and usage")
    parser.add_argument("--session", choices=["warmup", "live"], help="Use one disposable session instead of a chain")
    parser.add_argument("--interrupt-exe", type=Path,
                        help="Optional test bridge that fails before writing the live reply. --exe performs recovery.")
    parser.add_argument("--click-first", action="store_true", help="Request an input field click before asking")
    parser.add_argument("--from-panel", action="store_true", help="Exercise a focused idle panel using the test-only setup bridge if necessary")
    options = parser.parse_args()
    if options.click_first and options.session != "live" or options.from_panel and not options.live:
        parser.error("--click-first requires --session live and --from-panel requires --live")
    if options.interrupt_exe and (not options.live or options.session != "live" or
                                  options.interrupt_exe.resolve() == options.exe.resolve()):
        parser.error("--interrupt-exe requires --live --session live and a separate test build")
    if options.session and not options.live:
        parser.error("--session requires --live")
    flags = ["--allow-panel-uac", "--session-panel"] if options.live else ["--no-panel-uac"]
    with child(options.interrupt_exe or options.exe, "--stdio", *flags) as proc:
        try:
            interrupted = check(Client(proc), options.live, options.session, bool(options.interrupt_exe),
                                options.click_first, options.from_panel)
        finally:
            proc.stdin.close()
            proc.wait(timeout=8)
        assert proc.returncode == 0
    if options.interrupt_exe:
        assert interrupted
        time.sleep(1.6)
        recover_question(options.exe, interrupted[0])
        assert interrupted[1] == "target", interrupted[1]
