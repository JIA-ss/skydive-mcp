"""Portable MCP contract tests. No app, network, desktop or account required."""
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import time
import unittest
from unittest.mock import Mock, patch

import skydive_mcp as m


class Contract(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.native = Mock()
        for p in (patch.object(m, "JOBS", Path(tmp.name) / "jobs"),
                  patch.object(m, "native", self.fake_native)):
            p.start()
            self.addCleanup(p.stop)
        if os.name == "nt":
            directory = patch.object(m, "check_directory", lambda: m.JOBS.mkdir(exist_ok=True))
            directory.start()
            self.addCleanup(directory.stop)
        self.args = dict(window_title="Example", instruction="Mark one item", expected_text="Complete")
        self.ready = dict(state="idle", ready=True, result_store=True)
        self.target = dict(target_state="matched", target_pid=33, observed=False)
        self.submitted = dict(state="submitted", id="ZK123456")
        self.reply = dict(state="result", id="ZK123456", request_matched=True, text="OK")

    def fake_native(self, *argv, **kwargs):
        reply = self.native(*argv, **kwargs)
        if argv[1:] in (("send", "--mcp"), ("run", "--mcp")) and "id" in reply:
            request = json.loads(kwargs["payload"])
            self.save_handle(request, reply["id"])
        return reply

    def save_handle(self, request, ticket):
        path = m.JOBS / request["job_id"]
        path.write_text(json.dumps(dict(request["target"], ticket=ticket)))
        path.chmod(0o600)

    def tool(self, name, args):
        data = m.rpc(dict(method="tools/call", params=dict(name="skydive_"+name, arguments=args)))
        self.assertEqual(data["structuredContent"], json.loads(data["content"][0]["text"]))
        return data["structuredContent"]

    def test_handshake(self):
        info = m.rpc(dict(method="initialize", params={"protocolVersion": "2025-06-18"}))
        self.assertEqual(info["protocolVersion"], "2025-06-18")
        self.assertEqual(info["serverInfo"]["name"], "skydive-mcp")
        # Claude Code truncates server instructions at 4096 characters.
        self.assertLessEqual(len(info["instructions"]), 4096)
        named = set(re.findall(r"skydive_[a-z_]+", info["instructions"]))
        self.assertLessEqual({"skydive_status", "skydive_send", "skydive_result", "skydive_stop"}, named)
        self.assertLessEqual(named, {tool["name"] for tool in m.TOOLS})

    def test_invalid(self):
        for fields in [dict(instruction="one\ntwo"), dict(instruction=""), dict(target_pid=True),
                       dict(instruction="password"), dict(instruction="😀"*401), dict(other="value")]:
            self.assertFalse(self.tool("send", dict(self.args, **fields))["ok"])
        for job in ["../receipt", "1"*33, "ZK123456", ""]:
            self.assertFalse(self.tool("result", dict(job_id=job))["ok"])
        self.native.assert_not_called()

    def test_status(self):
        self.native.side_effect = [self.ready, self.target]
        status = self.tool("status", {"window_title": "Example"})
        self.assertTrue(status["can_request"])
        self.assertEqual(status["execution_surface"], "shared_desktop")
        self.assertTrue(status["foreground_required"])
        self.assertFalse(status["independent_input"])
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

    def test_send_does_not_hide_native_outcome(self):
        for state in ("unconfirmed", "timeout", "failed", "unverified", "result"):
            reply = dict(self.reply, state=state)
            if state not in ("result", "failed"):
                reply = dict(self.submitted, state=state)
            self.native.side_effect = [self.ready.copy(), self.target, reply]
            response = self.tool("send", dict(window_title="Example", instruction="Read label", target_pid=33))
            self.assertEqual(response["state"], state)
            self.assertFalse(response["retry_safe"])
            self.assertEqual(response["next_action"], "verify" if state == "result" else "inspect")
            self.assertIn("job_id", response)
            self.assertFalse(response["verified"])
            if state in ("unconfirmed", "failed", "timeout"):
                self.assertFalse(response["ok"])

    def test_lost_native_reply_can_be_recovered(self):
        def disconnected(binary, *argv, **kwargs):
            if binary == "skydive-target":
                return self.target
            if argv == ("status",):
                return self.ready
            self.save_handle(json.loads(kwargs["payload"]), self.submitted["id"])
            raise m.BridgeError("native_unavailable_or_timed_out")

        self.native.side_effect = disconnected
        failed = self.tool("send", self.args)
        self.assertFalse(failed["ok"] or failed["retry_safe"])
        job_id = self.tool("inbox", {})["jobs"][0]["job_id"]
        self.assertEqual(failed["job_id"], job_id)
        self.native.side_effect = [self.reply, dict(self.target, observed=True)]
        self.assertTrue(self.tool("result", dict(job_id=job_id))["verified"])
        self.assertEqual(self.native.call_count, 5)

    def test_draft_rejection_is_redacted_and_preserves_handle(self):
        for why in ("composer_not_focused", "draft_changed", "target_changed", "store_unavailable", "private text"):
            self.native.side_effect = [self.ready, self.target, dict(self.submitted, state="draft_unsubmitted", reason=why)]
            response = self.tool("send", self.args)
            self.assertEqual(response["state"], "draft_unsubmitted")
            self.assertFalse(response["return_posted"] or response["retry_safe"] or response["submitted"])
            self.assertTrue((m.JOBS / response["job_id"]).exists())
            self.assertEqual(response["submit_blocker"], why if why != "private text" else "draft_not_confirmed")

    def test_stage_metrics_require_an_actual_post(self):
        metrics = dict(text_post_ms=23, composer_wait_ms=392, composer_busy_samples=0)
        self.native.side_effect = [self.ready, self.target,
                                   dict(self.submitted, **metrics, return_posted=True)]
        first = self.tool("send", self.args)
        self.assertEqual({key: first[key] for key in metrics}, metrics)
        self.native.side_effect = [self.ready, self.target, dict(self.submitted, **metrics, return_posted=False)]
        second = self.tool("send", self.args)
        self.assertFalse(metrics.keys() & second.keys())

    def test_key_post_is_not_submission_proof(self):
        self.native.side_effect = [self.ready, self.target, dict(self.submitted, state="unconfirmed", return_posted=True)]
        receipt = self.tool("send", self.args)
        self.assertTrue(receipt["return_posted"])
        self.assertFalse(receipt["request_matched"] or receipt["verified"] or receipt["retry_safe"])
        self.assertEqual(self.native.call_count, 3)

    def test_target_changed_at_submit(self):
        self.native.side_effect = [self.ready, self.target, dict(state="target_changed")]
        failed = self.tool("send", self.args)
        self.assertEqual(failed["state"], "target_changed")
        self.assertFalse(failed["ok"] or failed["retry_safe"])
        self.assertEqual(self.tool("inbox", {})["jobs"], [])

    def test_verify_exact_multiple(self):
        args = dict(window_title="Example", target_pid=33, expected_texts=["One", "Two"])
        self.native.side_effect = [dict(self.target, matched_indices=[2]),
                                   dict(self.target, observed=True, matched_indices=[1, 2]),
                                   dict(self.target, observed=True, target_pid=34)]
        first = self.tool("verify", args)
        self.assertEqual(first["matched_indices"], [2])
        self.assertTrue(first["ok"])
        self.assertFalse(first["verified"])
        self.assertTrue(self.tool("verify", args)["verified"])
        self.assertFalse(self.tool("verify", args)["ok"])
        self.assertTrue(all(c.args == ("skydive-target", "--visible") for c in self.native.call_args_list))

    def test_inbox_is_redacted_and_recovers_job(self):
        self.native.side_effect = [self.ready, self.target, self.submitted]
        ack = self.tool("send", self.args)
        (m.JOBS / ("0"*32)).write_text("malformed")
        inbox = self.tool("inbox", dict(limit=1))
        self.assertEqual([j["job_id"] for j in inbox["jobs"]], [ack["job_id"]])
        for private in [*self.args.values(), self.submitted["id"]]:
            self.assertNotIn(private, json.dumps(inbox))
        self.assertEqual(self.native.call_count, 3)

    def test_inbox_filters_old_and_linked_receipts(self):
        self.native.side_effect = [self.ready, self.target, self.submitted]
        job = self.tool("send", self.args)["job_id"]
        path = m.JOBS / job
        if os.name != "nt":
            link = m.JOBS / ("f"*32)
            link.symlink_to(path)
            self.assertFalse(self.tool("result", dict(job_id=link.name))["ok"])
            path.chmod(0o644)
            self.assertEqual(self.tool("inbox", {})["jobs"], [])
            path.chmod(0o600)
        past = time.time() - 8 * 86400
        os.utime(path, (past, past))
        self.assertEqual(self.tool("inbox", {})["jobs"], [])
        self.assertEqual(self.native.call_count, 3)

    def test_invalid_extensions(self):
        for fields in [dict(expected_texts=["One"]), dict(expected_texts=["A", "A"]),
                       dict(expected_texts=["ok", "password"]), dict(expected_texts=["ok", 1]),
                       dict(expected_texts=["é", "e\u0301"]), dict(expected_texts="bad"),
                       dict(expected_texts=["A", "B"], expected_text="C"),
                       dict(constraints="x"*161), dict(done_when="two\nlines")]:
            args = dict(window_title="Example", target_pid=33, instruction="Read label", **fields)
            self.assertFalse(self.tool("send", args)["ok"])
        for limit in (0, True, 51):
            self.assertFalse(self.tool("inbox", dict(limit=limit))["ok"])
        for wait in (-1, False, 45001):
            self.assertEqual(self.tool("result", dict(job_id="0"*32, wait_ms=wait))["state"],
                             "invalid_wait_ms")
        self.native.assert_not_called()

    def test_wait_same_job(self):
        self.native.side_effect = [self.ready, self.target, self.submitted,
                                   dict(self.submitted, state="pending"), self.reply,
                                   dict(self.target, observed=True)]
        ack = self.tool("send", self.args)
        query = dict(job_id=ack["job_id"], wait_ms=30000)
        pending = self.tool("result", query)
        self.assertEqual(pending["next_action"], "wait_for_event")
        self.assertFalse(pending["finished"] or pending["retry_safe"])
        self.assertEqual(self.native.call_args.args, ("skydive", "result", "ZK123456", "--wait-ms", "30000"))
        receipt = self.tool("result", query)
        self.assertEqual(receipt["next_action"], "done")
        self.assertTrue(receipt["verified"])
        self.assertEqual([c.args[1] for c in self.native.call_args_list if c.args[0] == "skydive"],
                         ["status", "send", "result", "result"])

    def test_goal_limit_before_dispatch(self):
        self.native.side_effect = [self.ready, self.target]
        args = dict(self.args, instruction="a"*800, constraints="b"*160, done_when="c"*160)
        self.assertEqual(self.tool("run", args)["state"], "instruction_too_long")
        self.assertEqual(self.native.call_count, 2)

    def test_multiple_texts_require_all_after_dispatch(self):
        args = dict(window_title="Example", target_pid=33, instruction="Select one",
                    expected_texts=["One", "Two"])
        self.native.side_effect = [self.ready, self.target, self.reply,
                                   dict(self.target, matched_indices=[1])]
        self.assertFalse(self.tool("send", args)["verified"])
        self.native.side_effect = [self.ready.copy(), dict(self.target, observed=True, matched_indices=[1, 2])]
        self.assertFalse(self.tool("send", args)["ok"])

    def test_task_on_stdin_only(self):
        self.native.side_effect = [self.ready, self.target, self.submitted]
        ack = self.tool("send", dict(self.args, constraints="Use the toolbar", done_when="One change"))
        submit = self.native.call_args_list[-1]
        self.assertEqual(submit.args, ("skydive", "send", "--mcp"))
        self.assertIn("Use the toolbar", submit.kwargs["payload"])
        self.assertIn("One change", submit.kwargs["payload"])
        record = (m.JOBS / ack["job_id"]).read_text()
        for private in ["Use the toolbar", "One change", self.args["instruction"]]:
            self.assertNotIn(private, record)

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
            keys = set(tool["inputSchema"]["properties"])
            if sys.platform == "win32" and tool["name"] == "skydive_stop":
                keys.add("job_id")
            self.assertEqual(keys, schema["properties"].keys())
        self.assertTrue(replies[2]["result"]["isError"])


if __name__ == "__main__":
    unittest.main()
