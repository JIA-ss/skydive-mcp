"""Drive this bridge from a real Claude Code turn. Uses Claude plan usage.

Default: Claude discovers the server and makes one read-only status call.
--live: Claude completes one task in the bundled practice window. This shares the
visible desktop and uses Skydive plan usage. The window reports its own proof.
"""
import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import time

from mac_flows import bridge, expect, log, ready, window

PREFIX = "mcp__skydive__"
SAFE = ("state", "ok", "bridge_version", "can_request", "target_state", "reply_state", "request_matched",
        "verified", "finished", "next_action", "progress_seq", "wall_ms", "submit_blocker")


def claude(launcher, prompt, tools, options):
    """Run one isolated turn. Return the init event, paired tool calls and the final event."""
    config = {"mcpServers": {"skydive": {"type": "stdio", "command": str(launcher), "args": ["--stdio"]}}}
    argv = [shutil.which("claude") or "claude", "-p", "--output-format", "stream-json", "--verbose",
            "--strict-mcp-config", "--mcp-config", json.dumps(config), "--no-session-persistence",
            "--tools", "ToolSearch", "--allowedTools", ",".join(["ToolSearch"] + [PREFIX + t for t in tools])]
    if options.model:
        argv += ["--model", options.model]
    env = {k: v for k, v in os.environ.items() if k not in ("CLAUDECODE", "CLAUDE_CODE_CHILD_SESSION")}
    init, final, calls, pending = None, None, [], {}
    # A neutral directory keeps project instructions and project servers out of the check.
    with tempfile.TemporaryDirectory(prefix="skydive-claude-") as cwd:
        with subprocess.Popen(argv, cwd=cwd, env=env, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                              encoding="utf-8") as process:
            process.stdin.write(prompt)
            process.stdin.close()
            for line in process.stdout:
                event = json.loads(line)
                if event.get("type") == "system" and event.get("subtype") == "init":
                    init = event
                elif event.get("type") == "result":
                    final = event
                content = event.get("message", {}).get("content") if event.get("type") in ("assistant", "user") else None
                for block in content if isinstance(content, list) else ():
                    if block["type"] == "tool_use":
                        pending[block["id"]] = block
                    elif block["type"] == "tool_result":
                        use = pending.pop(block["tool_use_id"])
                        if not use["name"].startswith(PREFIX):
                            log(tool=use["name"])
                            continue
                        body = block["content"]
                        if isinstance(body, list):
                            body = "".join(part.get("text", "") for part in body)
                        try:
                            reply = json.loads(body)
                        except ValueError:
                            reply = dict(state="host_error", ok=False)
                            log(host_error=body[:200])
                        calls.append((use["name"][len(PREFIX):], use["input"], reply))
                        log(tool=calls[-1][0], **{k: reply[k] for k in SAFE if k in reply})
    expect(init and final, "Claude Code did not complete a turn")
    log(claude=init.get("claude_code_version"), model=init.get("model"),
        server=[s["status"] for s in init["mcp_servers"] if s["name"] == "skydive"],
        skill="skydive" in init.get("skills", ()), turns=final.get("num_turns"), duration_ms=final.get("duration_ms"))
    expect(not final.get("is_error"), "Claude Code reported: " + str(final.get("result"))[:200])
    denied = [d.get("tool_name") for d in final.get("permission_denials", ())]
    expect(not denied, "Denied tools: " + str(denied))
    return init, calls


def check_status(launcher, options):
    init, calls = claude(launcher, "Use the skydive MCP server to read its current status once, without a window "
                         "title. Do not dispatch anything. Reply with the bridge version.", ["skydive_status"], options)
    expect([name for name, _, _ in calls] == ["skydive_status"], "Expected exactly one status call")
    expect(calls[0][2].get("ok") and calls[0][2].get("bridge_version"), "Status was not readable")


def check_live(launcher, options):
    with bridge(launcher) as call:
        ready(call)
    proof = {}
    with window(launcher, proof) as info:
        time.sleep(0.45)
        prompt = (f"The user authorizes one visible desktop task in the practice window titled \"{info['window_title']}\". "
                  f"Use the skydive MCP server. Goal: {info['instruction']} The new label will read exactly "
                  f"\"{info['expected_text']}\". Report whether the bridge verified it.")
        _, calls = claude(launcher, prompt, ["skydive_status", "skydive_send", "skydive_result", "skydive_verify",
                                             "skydive_inbox", "skydive_stop", "skydive_end_task"], options)
    names = [name for name, _, _ in calls]
    sends = [(args, reply) for name, args, reply in calls if name == "skydive_send"]
    expect(names[0] == "skydive_status", "Status must be checked first")
    expect(len(sends) == 1, f"Expected exactly one dispatch, saw {len(sends)}")
    args, receipt = sends[0]
    expect(args.get("target_pid") == info["target_pid"], "Dispatch was not bound to the checked process")
    expect(args.get("wait_ms") == 0, "Expected asynchronous dispatch")
    waits = [(a, r) for name, a, r in calls if name == "skydive_result"]
    expect(waits and all(a["job_id"] == receipt["job_id"] for a, _ in waits), "Original job was not followed")
    expect(any("after_progress" in a for a, _ in waits), "Progress cursor was not used")
    expect(any(r.get("verified") and r.get("request_matched") for _, r in waits), "No verified native receipt")
    expect(proof.get("verified") and proof.get("input_exact") and proof.get("click_count") == 1,
           "Practice window did not confirm exact input and one click")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--live", action="store_true")
    parser.add_argument("--model", help="Claude model alias. Defaults to the configured model.")
    parser.add_argument("--launcher", type=Path, default=Path(__file__).resolve().parents[1] / "dist/skydive-mcp")
    selected = parser.parse_args()
    (check_live if selected.live else check_status)(selected.launcher.resolve(), selected)
    print("PASS Claude Code", "live task with independent window proof" if selected.live else "discovery and status")
