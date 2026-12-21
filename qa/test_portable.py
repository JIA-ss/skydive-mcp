"""Portable MCP contract tests. No app, network, desktop or account required."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

import skydive_mcp as m


class Contract(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        for p in (patch.object(m, "JOBS", Path(tmp.name) / "jobs"), patch.object(m, "native")):
            value = p.start()
            self.addCleanup(p.stop)
        self.native = value
        if os.name == "nt":
            directory = patch.object(m, "check_directory", lambda: m.JOBS.mkdir(exist_ok=True))
            directory.start()
            self.addCleanup(directory.stop)
        self.args = dict(window_title="Example", instruction="Mark one item", expected_text="Complete")
        self.ready = dict(state="idle", ready=True, result_store=True)
        self.target = dict(target_state="matched", target_pid=33, observed=False)
        self.submitted = dict(state="submitted", id="ZK123456")
        self.reply = dict(state="result", id="ZK123456", request_matched=True, text="OK")

    def tool(self, name, args):
        data = m.rpc(dict(method="tools/call", params=dict(name="skydive_"+name, arguments=args)))
        self.assertEqual(data["structuredContent"], json.loads(data["content"][0]["text"]))
        return data["structuredContent"]

    def test_handshake(self):
        info = m.rpc(dict(method="initialize", params={"protocolVersion": "2025-06-18"}))
        self.assertEqual(info["protocolVersion"], "2025-06-18")
        self.assertEqual(info["serverInfo"]["name"], "skydive-mcp")

    def test_invalid(self):
        for fields in [dict(instruction="one\ntwo"), dict(instruction=""), dict(target_pid=True),
                       dict(instruction="password"), dict(instruction="😀"*201), dict(other="value")]:
            self.assertFalse(self.tool("send", dict(self.args, **fields))["ok"])
        for job in ["../receipt", "1"*33, "ZK123456", ""]:
            self.assertFalse(self.tool("result", dict(job_id=job))["ok"])
        self.native.assert_not_called()

    def test_status(self):
        self.native.side_effect = [self.ready, self.target]
        status = self.tool("status", {"window_title": "Example"})
        self.assertTrue(status["can_request"])
        self.assertEqual(status["target_pid"], 33)

    def test_no_submission(self):
        for state, obs in [(dict(self.ready, draft=True), self.target),
                           (self.ready, dict(self.target, observed=True)),
                           (self.ready, dict(self.target, target_state="target_changed")),
                           (self.ready, dict(self.target, target_pid=34))]:
            self.native.reset_mock()
            self.native.side_effect = [state, obs]
            self.assertFalse(self.tool("send", dict(self.args, target_pid=33))["ok"])
            self.assertEqual(self.native.call_count, 2)

    def test_async_verify(self):
        self.native.side_effect = [self.ready, self.target, self.submitted,
                                   dict(state="pending", id="ZK123456"), self.reply,
                                   dict(self.target, observed=True)]
        ack = self.tool("send", self.args)
        self.assertRegex(ack["job_id"], "^[0-9a-f]{32}$")
        query = dict(job_id=ack["job_id"])
        self.assertFalse(self.tool("result", query)["finished"])
        receipt = self.tool("result", query)
        self.assertTrue(receipt["verified"] and receipt["request_matched"])
        self.assertEqual(receipt["reply_text"], "OK")
        self.assertEqual([c.args[1] for c in self.native.call_args_list if c.args[0] == "skydive"],
                         ["status", "send", "result", "result"])
        self.assertNotIn(self.args["instruction"], (m.JOBS / query["job_id"]).read_text())

    def test_no_false_proof(self):
        self.native.side_effect = [self.ready, self.target, self.reply, dict(self.target, target_pid=34, observed=True)]
        got = self.tool("run", self.args)
        self.assertTrue(got["request_matched"])
        self.assertFalse(got["verified"])

    def test_wrong_ticket(self):
        self.native.side_effect = [self.ready, self.target, self.submitted, dict(self.reply, id="ZK234567")]
        ack = self.tool("send", self.args)
        self.assertEqual(self.tool("result", dict(job_id=ack["job_id"]))["state"], "reply_mismatch")

    def test_unavailable_no_resend(self):
        self.native.side_effect = [self.ready, self.target, m.BridgeError("timeout")]
        self.assertFalse(self.tool("send", self.args)["retry_safe"])
        self.assertEqual(self.native.call_count, 3)

    def test_stdio(self):
        requests = [dict(id=1, method="initialize", params={"protocolVersion": "2025-06-18"}),
                    dict(method="notifications/initialized"), dict(id=2, method="tools/list"),
                    dict(id=3, method="tools/call", params={"name": "skydive_result",
                                                         "arguments": {"job_id": "../"}})]
        wire = "".join(json.dumps(dict(r, jsonrpc="2.0"))+"\n" for r in requests)
        p = subprocess.run([sys.executable, "-B", str(Path(m.__file__))], input=wire, encoding="utf-8",
                           capture_output=True, check=True, timeout=15)
        replies = [json.loads(line) for line in p.stdout.splitlines()]
        self.assertEqual([r["id"] for r in replies], [1, 2, 3])
        self.assertEqual(replies[0]["result"]["serverInfo"]["name"], "skydive-mcp")
        tools = {t["name"]:t["inputSchema"] for t in replies[1]["result"]["tools"]}
        for tool in m.TOOLS:
            schema = tools[tool["name"]]
            self.assertEqual(schema["required"], tool["inputSchema"]["required"])
            self.assertTrue(tool["inputSchema"]["properties"].keys() <= schema["properties"].keys())
        self.assertTrue(replies[2]["result"]["isError"])


if __name__ == "__main__":
    unittest.main()
