"""Run the Mac self-test tool with a local AppKit driver in place of the networked client."""
import json
from pathlib import Path
import subprocess
import sys
import tempfile
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import skydive_mcp as m
from macos.resident import Connection

native = m.native


def fixture(binary, *args, payload=None, **options):
    if binary == "skydive-target":
        return native(binary, *args, payload=payload, **options)
    if binary == "skydive" and args == ("status",):
        return dict(state="idle", ready=True, result_store=True)
    assert (binary, *args) == ("skydive", "send", "--mcp")
    request = json.loads(payload)
    window = request["target"]
    assert window["expected_text"] not in request["task"]
    for label, state in (("测试码 Test code","editable"), ("验证  Verify","enabled")):
        check = dict(window_title=window["window_title"], target_pid=window["target_pid"],
                     expected_control=dict(name=label, state=state))
        assert m.verify(check)["verified"], label
    proc = subprocess.run([m.DIST / "mac-exercise", str(window["target_pid"]), window["window_title"]],
                          timeout=5)
    if proc.returncode:
        raise m.BridgeError("fixture_driver_failed_" + str(proc.returncode))
    receipt = m.JOBS / request["job_id"]
    receipt.write_text(json.dumps(dict(window, ticket="ZK123456")))
    receipt.chmod(0o600)
    return dict(state="result", id="ZK123456", request_matched=True, text="Done")


with tempfile.TemporaryDirectory() as temp, patch.object(m, "JOBS", Path(temp) / "jobs"), patch.object(m, "native", fixture):
    client = Connection(m)
    try:
        result = client.handle("skydive_self_test", {})
        assert result.get("verified") and result["input_exact"] and result["click_count"] == 1, result["state"]
        print("PASS local self-test with real AppKit field, one AX press and independent proof (no Skydive dispatch)")
    finally:
        client.close()
