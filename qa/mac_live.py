"""Explicit opt-in. Run exactly one real Skydive self-test and follow events over stdio."""
import argparse
import json
from pathlib import Path
import subprocess
import time
from goal_test import Client

parser = argparse.ArgumentParser()
parser.add_argument("--live", action="store_true", required=True,
                    help="Share the visible desktop and use Skydive plan usage for the test window.")
parser.add_argument("--launcher", default=Path(__file__).resolve().parents[1] / "dist/skydive-mcp")
options = parser.parse_args()
with subprocess.Popen([options.launcher, "--stdio"], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                      encoding="utf8") as process:
    client = Client(process)
    client.send(1, "initialize", protocolVersion="2025-11-25", capabilities={})
    client.get(1)
    print(json.dumps(dict(jsonrpc="2.0", method="notifications/initialized")), file=process.stdin, flush=True)
    client.send(2, "tools/list")
    tools = client.get(2)["tools"]
    assert len(tools) == 14 and any(t["name"] == "skydive_self_test" for t in tools)
    def call(name, **args):
        client.call(3, name, **args)
        return client.tool(3, timeout=42)
    def show(row):
        safe = ("state","ok","event","finished","progress_seq","reply_state","request_matched","verified",
                "native_commands","native_results","next_action","quiet","click_count","input_exact","wall_ms",
                "activation_blocked","focus_handoff","confirmed_stopped","submit_blocker","text_post_ms","composer_wait_ms","composer_busy_samples","return_posted","dispatch_ms","matched_ms",
                "first_command_after_creation_ms","first_input_ms","first_click_ms")
        print(json.dumps({key:row[key] for key in safe if key in row}), flush=True)
    try:
        for _ in range(40):
            status = call("status")
            if not status["can_request"] or not status["result_store"]:
                raise SystemExit("Not ready: " + status["state"])
            if status["input_idle"]:
                break
            time.sleep(0.45)
        else:
            raise SystemExit("Desktop in use. No request sent.")
        reply = call("self_test", background=True, timeout_sec=75)
        show(reply)
        while not reply.get("finished") and reply.get("next_action") == "wait_for_event":
            reply = call("result", job_id=reply["job_id"], after_progress=reply["progress_seq"], wait_ms=15000)
            show(reply)
        if not (reply.get("verified") and reply.get("input_exact") and reply.get("click_count")==1
                and reply.get("request_matched") and reply.get("finished")):
            raise SystemExit("Unverified. Inspect the existing job and native state before further action.")
        print("PASS native receipt, exact input, one click and visible result", flush=True)
        call("end_task")
    finally:
        process.stdin.close()
        process.wait(timeout=15)
