"""Production MCP contract probes. --live additionally uses two temporary demo windows."""
import argparse
import os
from pathlib import Path
import subprocess
import uuid

from goal_test import Client, EXE


def child(*args):
    return subprocess.Popen(args, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                            encoding="utf8", creationflags=subprocess.CREATE_NO_WINDOW)


def check(c, live):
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
    assert call("stop")["state"] == "idle"
    assert call("end_task")["state"] == "idle"
    assert visited == set(tools)
    print("PASS all 14 entry points, read-only queries, invalid requests and idle cleanup")
    if not live:
        return
    status = call("status")
    if not status["can_request"] or not status.get("result_store") or not status.get("ui_access"):
        raise SystemExit("Live checks blocked before opening demo windows: " + status["state"])

    def target(item, foreground=False):
        view = call("status", window_title=item["window_title"])
        assert view["can_request"] and view["target_state"] == "matched"
        assert view["target_pid"] == item["target_pid"]
        if foreground:
            assert view["target_foreground"]

    demos = []
    steps = []
    proofs = []
    try:
        for i in range(2):
            demo = child(EXE.with_name("BridgeFixture.exe"))
            demos.append(demo)
            ready, pid, title, code, expected = demo.stdout.readline().strip().split("|")
            assert ready == "READY" and int(pid) == demo.pid and code.isdigit()
            item = dict(target_pid=demo.pid, window_title=title)
            target(item, foreground=True)
            for name, good, bad in (("测试码 Test code", "editable", "read_only"), ("验证  Verify", "enabled", "disabled")):
                for state, wanted in ((good, True), (bad, False)):
                    result = call("verify", **item, expected_control=dict(name=name, state=state))
                    assert result["verified"] is wanted
            assert not call("verify", **item, expected_text=expected)["verified"]
            if not i:
                for mode in ("point", "outline", "note"):
                    target(item, foreground=True)
                    assert call("annotate", **item, mode=mode, anchor="验证  Verify", label="Test", seconds=2)["state"] == "shown"
                assert call("annotate", mode="clear")["state"] == "dismiss_requested"
            steps.append(dict(item, instruction="在测试框输入 " + code + "，点击一次 Verify 后停止。",
                              expected_texts=[expected, "验证  Verify"], task_note="demo " + str(i+1), timeout_sec=55))
        for step in steps:
            target(step)
        result = call("chain", steps=steps)
        assert result.get("verified") and len(result["steps"]) == 2, result.get("state")
        for i, receipt in enumerate(result["steps"]):
            job = receipt["job_id"]
            assert call("result", job_id=job, include_timeline=True)["verified"]
            assert call("notes", job_id=job)["task_note"] == steps[i]["task_note"]
            step = steps[i]
            target(step)
            assert call("verify", **{k: step[k] for k in ("window_title", "target_pid", "expected_texts")})["verified"]
    finally:
        for demo in demos:
            if demo.poll() is None:
                demo.stdin.close()
                proofs.append(demo.stdout.readline().strip())
                demo.wait(timeout=5)
            demo.stdout.close()
        call("end_task")
    assert len(proofs) == 2 and all(x.startswith("matched=True clicks=1 typed=True ") for x in proofs)
    print("PASS live controls, annotations, two-window chain, note receipts and independent single-click proof")
    for proof in proofs:
        print(proof)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--exe", type=Path, default=EXE.with_name("SkydiveMCP.exe"))
    parser.add_argument("--live", action="store_true", help="Allow Skydive screen sharing, foreground input and usage")
    options = parser.parse_args()
    flags = ["--allow-panel-uac", "--session-panel"] if options.live else ["--no-panel-uac"]
    with child(options.exe, "--stdio", *flags) as proc:
        try:
            check(Client(proc), options.live)
        finally:
            proc.stdin.close()
            proc.wait(timeout=8)
        assert proc.returncode == 0
