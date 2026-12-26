"""Opt-in native AX test. Opens only the disposable local fixture, never calls send/run."""
from goal_test import Client
import json
from pathlib import Path
import plistlib
import subprocess
import tempfile
import time
import uuid

ROOT = Path(__file__).resolve().parents[1]
TITLE = "Skydive MCP " + uuid.uuid4().hex[:8]


def call(tool, **args):
    request = dict(jsonrpc="2.0", id=1, method="tools/call",
                   params=dict(name="skydive_" + tool, arguments=args))
    wire = subprocess.run([ROOT / "dist/skydive-mcp"], input=json.dumps(request) + "\n",
                          capture_output=True, encoding="utf-8", timeout=8, check=True)
    return json.loads(wire.stdout)["result"]["structuredContent"]


def check(pid):
    end = time.monotonic() + 5
    while True:
        status = call("status", window_title=TITLE)
        if status.get("target_state") == "matched" and status.get("target_foreground"):
            break
        if time.monotonic() >= end or status.get("target_state") == "accessibility_required":
            raise RuntimeError(status.get("target_state", status["state"]))
        time.sleep(0.15)
    assert status["target_pid"] == pid
    window = dict(window_title=TITLE, target_pid=pid)
    labels = ["核验通过", "Skydive MCP"]
    all_found = call("verify", **window, expected_texts=labels)
    assert all_found["verified"] and all_found["matched_indices"] == [1, 2], all_found
    partial = call("verify", **window, expected_texts=["Skydive", labels[0], "Hidden fixture", "Private fixture"])
    assert partial.get("verified") is False and partial["matched_indices"] == [2], partial
    assert call("verify", **window, expected_text=labels[1])["verified"]
    assert not call("verify", window_title=TITLE, target_pid=1, expected_text=labels[1])["ok"]
    assert not call("verify", window_title=TITLE + "x", target_pid=pid, expected_text=labels[1])["ok"]
    for state, wanted in (("enabled", True), ("disabled", False)):
        result = call("verify", **window, expected_control=dict(name="Verify", state=state))
        assert result.get("verified") is wanted, result
    with subprocess.Popen([ROOT / "dist/skydive-mcp"], stdin=subprocess.PIPE,
                          stdout=subprocess.PIPE, encoding="utf8") as proc:
        try:
            client = Client(proc)
            for mode in ("point", "outline", "note"):
                client.call(1, "annotate", **window, anchor="Verify", label="Test", mode=mode, seconds=2)
                response = client.tool(1)
                assert response["state"] == "shown", (mode, response, call("status", window_title=TITLE).get("target_foreground"))
            client.call(2, "annotate", mode="clear")
            assert client.tool(2)["state"] == "dismiss_requested"
        finally:
            proc.stdin.close()
            proc.wait(timeout=8)
    print("PASS native foreground, PID, partial labels, hidden and secure fields, controls, three overlay modes")


with tempfile.TemporaryDirectory(dir=ROOT / "dist") as directory:
    bundle = Path(directory) / "Fixture.app/Contents"
    executable = bundle / "MacOS/Fixture"
    executable.parent.mkdir(parents=True)
    (bundle / "Info.plist").write_bytes(plistlib.dumps(dict(CFBundleIdentifier="local.skydive.fixture",
                                          CFBundleExecutable="Fixture", CFBundlePackageType="APPL")))
    subprocess.run(["xcrun", "swiftc", ROOT / "qa/MacFixture.swift", "-o", executable], check=True)
    with subprocess.Popen([executable, TITLE], stdin=subprocess.PIPE) as fixture:
        try:
            check(fixture.pid)
            other_title = TITLE + " second"
            with subprocess.Popen([executable, other_title], stdin=subprocess.PIPE) as second:
                time.sleep(0.7)
                for pid, title in ((fixture.pid, TITLE), (second.pid, other_title)):
                    target = dict(target_pid=pid, window_title=title)
                    response = subprocess.run([ROOT / "dist/skydive-target", "--activate"],
                                              input=json.dumps(target), encoding="utf8",
                                              capture_output=True, timeout=5, check=True)
                    observation = json.loads(response.stdout)
                    if not observation["target_foreground"]:
                        print("Fresh target observation", title == TITLE, call("status",window_title=title).get("target_foreground"))
                    assert observation["target_foreground"] and observation["target_pid"] == pid, observation
                    assert call("verify", **target, expected_text="核验通过")["verified"]
                print("PASS activation and verification across two disposable windows")
        finally:
            fixture.stdin.close()
            fixture.wait(timeout=17)
