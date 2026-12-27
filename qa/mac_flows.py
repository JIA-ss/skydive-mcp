"""Opt-in real Mac tests. Use only the bundled, randomized local practice windows."""
import argparse
from contextlib import ExitStack, contextmanager
import json
from pathlib import Path
import plistlib
import select
import subprocess
import time

from goal_test import Client

SAFE = ("state", "step_state", "handoff_wait_ms", "event", "ok", "verified", "finished", "progress_seq", "reply_state",
        "request_matched", "next_action", "steer_ready", "steer_state", "steer_revision", "question_pending",
        "dispatch_ms", "matched_ms", "first_command_after_creation_ms", "wall_ms", "return_posted",
        "confirmed_stopped", "activation_blocked", "submit_blocker", "text_post_ms", "composer_wait_ms", "composer_busy_samples", "native_commands", "native_results",
        "click_count", "input_exact", "first_input_ms", "first_click_ms", "warmup_expired")


def log(**values):
    print(json.dumps(values), flush=True)


def show(phase, row):
    log(phase=phase, **{k: row[k] for k in SAFE if k in row})


def expect(condition, reason):
    if not condition:
        raise RuntimeError(reason)


def get_line(process):
    expect(select.select([process.stdout], [], [], 10)[0], "No independent window receipt")
    return json.loads(process.stdout.readline(4096))


@contextmanager
def window(launcher, proof):
    app = launcher.parent / "SkydiveTest.app/Contents/MacOS/SkydiveTest"
    with subprocess.Popen([app], stdin=subprocess.PIPE, stdout=subprocess.PIPE) as process:
        try:
            info = get_line(process)
            expect(info["target_pid"] == process.pid, "Unexpected window owner")
            yield info
        finally:
            process.stdin.close()
            outcome = get_line(process)
            for k in ("verified", "input_exact", "click_count"):
                proof[k] = outcome[k]
            log(window=proof)
            process.wait(timeout=8)


@contextmanager
def bridge(launcher):
    with subprocess.Popen([launcher, "--stdio"], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                          encoding="utf8") as process:
        client = Client(process)
        try:
            client.send(1, "initialize", protocolVersion="2025-11-25", capabilities={})
            version = client.get(1)["serverInfo"]["version"]
            print('{"jsonrpc":"2.0","method":"notifications/initialized"}', file=process.stdin, flush=True)
            client.send(2, "tools/list")
            expect(len(client.get(2)["tools"]) == 14, "Unexpected tool count")

            def call(tool, **args):
                client.call(3, tool, **args)
                return client.tool(3, timeout=180)

            status = call("status")
            expect(status.get("bridge_version") == version, "Host version mismatch")
            log(version=version, state=status["state"])
            yield call
        finally:
            process.stdin.close()
            process.wait(timeout=15)


def ready(call):
    prefs = Path.home() / "Library/Preferences/com.openai.sky.dive.plist"
    values = plistlib.loads(prefs.read_bytes())
    expect(values.get("skydive.launcherInput") == "text" and values.get("skydive.nativeMic") is False,
           "Text mode with microphone off required")
    for _ in range(50):
        s = call("status")
        expect(s["can_request"] and s["result_store"] and not s.get("draft") and s["state"] == "idle",
               "Bridge unavailable. No task sent.")
        if s.get("input_idle"):
            return
        time.sleep(0.4)
    raise RuntimeError("Desktop in use. No task sent.")


def observe(call, row, target, mode):
    sent = False
    end = time.monotonic()+95
    while True:
        show("snapshot", row)
        if row.get("finished"):
            break
        expect(time.monotonic() < end, "Deadline exceeded")
        if mode in ("live", "warmup") and not sent and row.get("steer_ready") and (
                mode == "warmup" or row.get("question_pending")):
            args = dict(target, job_id=row["job_id"], revision=row["steer_revision"])
            if mode == "live":
                fresh = call("result", job_id=row["job_id"])
                expect(fresh.get("question_pending") and fresh.get("question_id") == row.get("question_id")
                       and fresh.get("reply_text") == "Which button?" and fresh.get("steer_ready"),
                       "No stable, expected test question")
                args["question_id"] = fresh["question_id"]
            ack = call("steer", **args, instruction="Use the Verify button once after entering the six digits shown.")
            show("steer", ack)
            expect(ack.get("steer_accepted"), "Supplement was not confirmed")
            sent = True
        else:
            expect(row.get("next_action") == "wait_for_event", "Unexpected interrupt")
        row = call("result", job_id=row["job_id"], wait_ms=10000, after_progress=row["progress_seq"])
    if mode in ("live", "warmup"):
        expect(row.get("submitted"), "Session was not submitted")
        expect(sent and row.get("steer_state") == "merged", "Supplement not merged")
    return row


def confirmed(row):
    expect(row.get("finished") and row.get("verified") and row.get("request_matched")
           and row.get("next_action") == "done", "Missing task or UI proof")


def run(launcher, mode):
    proofs, jobs = [], []
    with bridge(launcher) as call:
        ready(call)
        start = time.perf_counter()
        if mode in ("self", "cancel"):
            row = call("self_test", background=True, cancel=mode=="cancel", timeout_sec=70)
            log(ack_ms=round((time.perf_counter()-start)*1000))
            row = observe(call, row, {}, mode)
            if mode == "cancel":
                expect(row.get("confirmed_stopped") and row.get("state") == "cancelled"
                       and row["click_count"] == 0 and not row["input_exact"], "Cancellation not proved")
            else:
                confirmed(row)
                expect(row["input_exact"] and row["click_count"] == 1, "Independent proof failed")
                expect(0 < row["dispatch_ms"] <= row["matched_ms"] <= row["wall_ms"]
                       and row["dispatch_ms"] <= row["first_input_ms"] <= row["first_click_ms"] <= row["wall_ms"],
                       "Unexpected delivery or input timing")
                jobs.append(row["job_id"])
        else:
            with ExitStack() as windows:
                steps = []
                for _ in range(2 if mode=="chain" else 1):
                    proofs.append({})
                    info = windows.enter_context(window(launcher, proofs[-1]))
                    time.sleep(0.45)
                    target = {k:info[k] for k in ("target_pid", "window_title")}
                    view = call("status", window_title=target["window_title"])
                    expect(view.get("target_pid") == target["target_pid"] and view.get("can_request"),
                           "Test window not ready")
                    expect(call("verify", **target, expected_control=dict(name="验证  Verify",state="enabled")).get("verified"),
                           "Button unavailable")
                    expect(not call("verify", **target, expected_text=info["expected_text"])["verified"],
                           "Marker already present")
                    steps.append(dict(info, task_note="Practice window", timeout_sec=60))
                if mode == "chain":
                    row = call("chain", steps=steps)
                    show("chain", row)
                    expect(row.get("verified") and len(row["steps"]) == 2, "Chain stopped")
                    jobs = [s["job_id"] for s in row["steps"]]
                elif mode == "draft":
                    row = call("run", **target, draft_only=True, timeout_sec=60, save_receipt=True,
                               instruction="Enter the six digits shown into the empty field. Leave it unsaved. Do not press any button.")
                    show("draft", row)
                    expect(row["state"]=="review_required" and row["request_matched"] and not row["verified"],
                           "Expected draft review state")
                    export = json.loads(Path(row["receipt_path"]).read_bytes())
                    expect("reply_text" not in export and "instruction" not in export, "Receipt exposed content")
                else:
                    args = steps[0]
                    if mode == "live":
                        args["instruction"] = ("Before acting set the task title to ASK Which button? followed by the "
                                               "required space and tag. Stay active and wait for my answer for up to 15 seconds. "
                                               "Only then enter the six digits shown and use the button I name once.")
                    if mode in ("warmup", "live"):
                        args.update(session_mode=mode)
                    row = call("send", **args, wait_ms=0, progress_markers=[args["expected_text"]])
                    row = observe(call, row, target, mode)
                    confirmed(row)
                    jobs.append(row["job_id"])
                for token in jobs:
                    final = call("result", job_id=token, include_timeline=True)
                    show("result", final)
                    confirmed(final)
                    expect(final.get("timeline") and call("notes", job_id=token)["task_note"]=="Practice window",
                           "Incomplete timeline or note")
        log(client_elapsed_ms=round((time.perf_counter()-start)*1000))
        for proof in proofs:
            expect(proof["input_exact"] and proof["click_count"] == int(mode != "draft")
                   and proof["verified"] == (mode != "draft"), "Independent proof failed")
        expect(call("end_task").get("helper_exited"), "Helper still busy")
    if jobs:
        with bridge(launcher) as read:
            inbox = read("inbox", limit=10)["jobs"]
            for token in jobs:
                expect(any(item["job_id"] == token for item in inbox), "Missing job in inbox")
                recovered = read("result", job_id=token, include_timeline=True)
                confirmed(recovered)
                expect(recovered["timeline"] and not recovered.get("steer_ready"), "Unsafe recovered state")
    log(mode=mode, passed=True, recovered=len(jobs))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--live", required=True, action="store_true", help="Allow real screen sharing, input and Skydive usage")
    parser.add_argument("--case", choices=["self","send","chain","live","warmup","draft","cancel"], required=True)
    parser.add_argument("--launcher", type=Path, default=Path(__file__).resolve().parents[1] / "dist/skydive-mcp")
    options = parser.parse_args()
    run(options.launcher.resolve(), options.case)
