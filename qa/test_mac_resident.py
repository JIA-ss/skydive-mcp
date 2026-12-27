"""Connection and native boundary tests using synthetic, in-process desktop state."""
import json
import os
from pathlib import Path
import queue
import sys
import tempfile
import threading
import time
from types import SimpleNamespace
import unittest
from unittest.mock import patch

if sys.platform != "darwin":
    raise unittest.SkipTest("macOS resident runtime")

import skydive_mcp as m
from macos.resident import Connection, Job, saved


class Resident(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        for item in (patch.object(m, "JOBS", Path(temp.name) / "jobs"), patch.object(m, "native", self.native)):
            item.start()
            self.addCleanup(item.stop)
        self.conn = Connection(m)
        self.addCleanup(self.conn.close)
        self.state = "result"
        self.text = "Hello"
        self.high = 3
        self.actions = []
        self.payloads = []
        self.visible = set()
        self.args = dict(window_title="First", target_pid=33, instruction="Select one",
                         expected_text="Finished")
        self.ready = threading.Event()

    def native(self, binary, *args, payload=None, **kw):
        if binary == "skydive-target":
            target = json.loads(payload)
            present = target.get("window_title") in self.visible
            return dict(target_state="matched", target_pid=target.get("target_pid", 33),
                        target_foreground=True, observed=present, seen_markers=[1],
                        matched_indices=[1] if present else [], input_idle=True)
        if args == ("status",):
            return dict(ready=True, result_store=True, state="idle", session_schema=True)
        if args == ("--mcp-control",):
            data = json.loads(payload)
            self.actions.append(data)
            if data["operation"] == "stop":
                self.state = "failed"
                return dict(state="cancellation_requested")
            self.high += 1
            self.state = "result"
            return dict(state="merged", high=self.high)
        if args[0] == "send":
            data = json.loads(payload)
            self.payloads.append(data)
            ticket = "ZK%06d" % (100000+len(self.payloads))
            path = m.JOBS / data["job_id"]
            path.write_text(json.dumps(dict(data["target"], ticket=ticket)))
            path.chmod(0o600)
            self.ready.set()
        else:
            ticket = args[1]
        if self.state == "result":
            self.visible.add(self.payloads[-1]["target"]["window_title"])
        reply = dict(state=self.state, id=ticket, request_matched=self.state not in ("unconfirmed", "draft_unsubmitted"), text=self.text,
                     native_commands=1, native_results=1)
        if self.state == "failed" and self.actions:
            reply["confirmed_stopped"] = True
        if self.state in ("question", "pending"):
            reply.update(active=True, epoch=17, high=self.high, row=3)
        return reply

    def call(self, name, **args):
        return m.rpc(dict(method="tools/call", params=dict(name="skydive_"+name, arguments=args)),
                     self.conn.handle)["structuredContent"]

    def until(self, job_id, key):
        end = time.monotonic() + 5
        seq = 0
        while time.monotonic() < end:
            result = self.call("result", job_id=job_id, after_progress=seq, wait_ms=600, include_timeline=True)
            if result.get(key):
                return result
            if result.get("finished"):
                break
            seq = result["progress_seq"]
        self.fail(str(result))

    def test_stop_is_serviced_while_native_reads_hang(self):
        self.state = "pending"
        job = self.call("send", **dict(self.args, wait_ms=0))["job_id"]
        self.assertTrue(self.ready.wait(3))
        hung, release, replies = threading.Semaphore(0), threading.Event(), queue.Queue()
        self.addCleanup(release.set)

        def native(binary, *args, **kw):
            if args == ("status",) or binary == "skydive-extras":
                hung.release()
                release.wait(10)
                return dict(state="idle", ready=True, result_store=True, input_idle=True)
            return self.native(binary, *args, **kw)

        source, sink = os.pipe()
        with os.fdopen(source, "rb") as stdin, os.fdopen(sink, "w") as wire, \
                patch.object(m, "native", native), patch.object(m.sys, "stdin", SimpleNamespace(buffer=stdin)), \
                patch.object(m, "print", lambda text, flush: replies.put(json.loads(text)), create=True), \
                patch("macos.resident.Connection", return_value=self.conn):
            server = threading.Thread(target=m.serve, args=(set(),))
            server.start()
            for number, tool in enumerate(("skydive_status", "skydive_preferences", "skydive_stop"), 1):
                if tool == "skydive_stop":
                    self.assertTrue(hung.acquire(timeout=3) and hung.acquire(timeout=3))
                print(json.dumps(dict(jsonrpc="2.0", id=number, method="tools/call",
                                      params=dict(name=tool, arguments={}))), file=wire, flush=True)
            try:
                first = replies.get(timeout=3)
            finally:
                release.set()
                wire.close()
                server.join(10)
        self.assertFalse(server.is_alive())
        self.assertEqual(first["id"], 3)
        self.assertEqual(first["result"]["structuredContent"]["state"], "cancellation_requested")
        self.assertTrue((m.JOBS / (job + ".cancel")).is_file())
        # Closing stdin must not drop reads that were already accepted.
        self.assertEqual({replies.get_nowait()["id"] for _ in range(2)}, {1, 2})

    def test_return_and_match_timestamps_are_distinct(self):
        job = Job(self.conn, self.args)
        # Supply timestamps in the native clock domain. Worker age must not replace them.
        job.origin_ns -= 200_000_000
        reply = dict(id="ZK123456", state="submitted", request_matched=True,
                     return_posted=True, return_uptime_ns=job.origin_ns+5_000_000,
                     matched_uptime_ns=job.origin_ns+190_000_000)
        row = m.result(job.job_id, dict(ticket=reply["id"]), reply, job)
        self.assertEqual((row["dispatch_ms"], row["matched_ms"]), (5, 190))
        invalid = dict(reply, return_uptime_ns=job.origin_ns-1, matched_uptime_ns=None)
        row = m.result(job.job_id, dict(ticket=reply["id"]), invalid, job)
        self.assertNotIn("dispatch_ms", row)
        self.assertNotIn("matched_ms", row)

    def test_one_focus_sample_for_steer_and_markers(self):
        job = Job(self.conn, dict(self.args, session_mode="live", progress_markers=["Working"]))
        job.observe_native(dict(state="pending", active=True, epoch=17, high=3, row=3))
        def update():
            row = dict(request_matched=True, finished=False)
            job.live(row, job.sample_target(row))
            return row
        with patch.object(m, "target", side_effect=[m.BridgeError("timeout"),
                dict(target_state="matched", target_pid=33, target_foreground=False, seen_markers=[1]),
                dict(target_state="matched", target_pid=33, target_foreground=True, seen_markers=[1])]) as target:
            self.assertFalse(update()["steer_ready"])
            self.assertFalse(update()["steer_ready"])
            self.assertFalse(job.markers)
            self.assertTrue(update()["steer_ready"])
            self.assertEqual(job.markers, {1})
            self.assertEqual(target.call_count, 3)
            self.assertEqual(set(target.call_args.args[0]), {"target_pid", "window_title", "progress_markers"})

    def test_chain_waits_for_same_verified_session_before_switch(self):
        for changed in (False, True):
            self.payloads.clear()
            self.visible.clear()
            self.conn.last = None
            busy = True
            def native(binary, *argv, **kw):
                nonlocal busy
                if argv == ("status",) and len(self.payloads) == 1 and busy:
                    busy = False
                    return dict(state="working", ready=False, draft=False, result_store=True)
                reply = self.native(binary, *argv, **kw)
                if argv[:1] == ("result",):
                    reply["latest_completed"] = not changed
                return reply
            with patch.object(m, "native", native):
                steps = [self.args, dict(self.args, window_title="Second", target_pid=44)]
                row = self.call("chain", steps=steps)
            self.assertEqual(len(self.payloads), 1 if changed else 2)
            self.assertEqual(row["verified"], not changed)
            if changed:
                self.assertEqual(row["step_state"], "handoff_changed")
            else:
                self.assertGreaterEqual(row["handoff_wait_ms"], 100)

    def test_handoff_rejects_draft_and_honors_cancel_without_polling(self):
        job = Job(self.conn, self.args)
        job.previous_step = ("a"*32, {})
        status = dict(state="idle", ready=False, draft=True, result_store=True)
        with patch.object(m, "native") as native:
            with self.assertRaisesRegex(m.BridgeError, "handoff_not_ready"):
                job.handoff_status(status)
            job.cancelled.set()
            with self.assertRaisesRegex(m.BridgeError, "cancelled"):
                job.handoff_status(dict(status, state="active", draft=False))
            native.assert_not_called()

    def test_chain_and_durable_receipts(self):
        steps = [dict(self.args, task_note="Review blue label"), dict(self.args, window_title="Second",
                                                                   target_pid=44, task_note="Next")]
        chain = self.call("chain", steps=steps)
        self.assertTrue(chain["verified"], chain)
        self.assertEqual(len(chain["steps"]), 2)
        self.assertIn("Review blue label", self.payloads[1]["task"])
        for item, step in zip(chain["steps"], steps):
            job_id = item["job_id"]
            receipt = self.call("result", job_id=job_id, include_timeline=True)
            self.assertTrue(receipt["finished"] and receipt["verified"] and receipt["timeline"])
            self.assertEqual(self.call("notes", job_id=job_id)["task_note"], step["task_note"])
            raw = (m.JOBS / (job_id + ".status")).read_text()
            self.assertNotIn("Select one", raw)
            self.assertNotIn("Hello", raw)
        self.assertEqual(len(self.call("inbox")["jobs"]), 2)

    def test_manual_submission_is_read_back_without_a_second_send(self):
        self.state = "draft_unsubmitted"
        first = self.call("send", **self.args)
        self.assertEqual(first["state"], "draft_unsubmitted")
        self.assertFalse(first["return_posted"])
        self.state = "unconfirmed"
        self.assertFalse(self.call("result", job_id=first["job_id"])["submitted"])
        self.state = "result"
        for reader in (self.conn, Connection(m)):
            receipt = reader.handle("skydive_result", dict(job_id=first["job_id"]))
            self.assertTrue(receipt["request_matched"] and receipt["late_submission"])
            self.assertFalse(receipt["return_posted"] or receipt["retry_safe"] or receipt["steer_ready"])
        self.state = "failed"
        failed = self.call("result", job_id=first["job_id"])
        self.assertEqual(failed["event"], "failed")
        self.assertFalse(failed["ok"] or failed["return_posted"])
        self.assertEqual(len(self.payloads), 1)

    def test_late_native_record_keeps_original_handle(self):
        self.state = "unconfirmed"
        ack = self.call("send", **self.args, wait_ms=0)
        self.assertTrue(self.ready.wait(2))
        pending = self.call("result", job_id=ack["job_id"], wait_ms=180)
        self.assertEqual(pending["state"], "confirming")
        self.assertFalse(pending["finished"] or pending["submitted"] or pending["retry_safe"])
        self.state = "result"
        receipt = self.until(ack["job_id"], "finished")
        self.assertTrue(receipt["verified"] and receipt["submitted"])
        self.assertEqual(len(self.payloads), 1)

    def test_chain_stops_after_first_failure(self):
        self.state = "failed"
        result = self.call("chain", steps=[self.args, dict(self.args, window_title="Second")])
        self.assertEqual(result["state"], "chain_stopped")
        self.assertEqual(len(self.payloads), 1)

    def test_question_confirmation_and_live_revision(self):
        self.state, self.text = "question", "Which label?"
        ack = self.call("send", **self.args, session_mode="live", progress_markers=["Working"])
        job_id = ack["job_id"]
        ask = self.until(job_id, "question_pending")
        self.assertEqual(ask["seen_markers"], [1])
        self.assertTrue(ask["steer_ready"])
        change = dict(job_id=job_id, window_title="First", target_pid=33, revision=0, instruction="Blue")
        self.assertEqual(self.call("steer", **change)["state"], "question_changed")
        self.assertEqual(self.call("steer", **dict(change, revision=1))["state"], "stale_revision")
        self.assertFalse(self.actions)
        result = self.call("steer", **change, question_id=ask["question_id"])
        self.assertTrue(result["steer_accepted"], result)
        receipt = self.until(job_id, "finished")
        self.assertTrue(receipt["verified"])
        self.assertEqual(receipt["steer_state"], "merged")
        self.assertEqual(receipt["event"], "verified")
        self.assertEqual(self.actions[0]["question"], "Which label?")
        self.assertIn("立即结束本次等待", self.actions[0]["instruction"])
        self.assertIn("ASK", self.actions[0]["instruction"])
        self.assertEqual(len(self.actions), 1)
        self.assertNotIn("Which label", json.dumps(receipt["timeline"]))

    def test_warmup_withholds_goal(self):
        self.state = "pending"
        ack = self.call("send", **self.args, session_mode="warmup")
        self.until(ack["job_id"], "steer_ready")
        self.assertNotIn("Select one", self.payloads[0]["task"])
        self.call("steer", job_id=ack["job_id"], window_title="First", target_pid=33,
                  revision=0, instruction="Blue")
        self.assertIn("Select one", self.actions[0]["instruction"])
        self.assertIn("立即结束本次等待", self.actions[0]["instruction"])
        self.assertNotIn("ASK", self.actions[0]["instruction"])
        self.assertNotIn("安静等待", self.actions[0]["instruction"])
        self.assertTrue(self.until(ack["job_id"], "finished")["verified"])

    def test_bound_monitor_rejects_replaced_target_and_ticket(self):
        job = Job(self.conn, self.args)
        job.record = dict(window_title="First", target_pid=33, ticket="ZK123456")
        for key, value in (("target_pid", 44), ("window_title", "Second"), ("ticket", "ZK123457")):
            with self.assertRaisesRegex(m.BridgeError, "reply_mismatch"):
                job.read_bound(dict(job.record, **{key: value}))

    def test_monitor_unavailable_falls_back_only_before_first_pull(self):
        from macos.reader import ResultReader
        job = Job(self.conn, self.args)
        job.data.update(request_matched=True)
        self.conn.result_factory = lambda _, ticket: ResultReader(m.JOBS / "missing", ticket)
        self.assertIsNone(job.read_bound(dict(ticket="ZK123456")))
        self.assertTrue(job.reader_failed)
        self.assertIsNone(job.result_reader)

    def test_monitor_error_cannot_silently_rebind(self):
        from macos.reader import ResultReader
        job = Job(self.conn, self.args)
        job.data.update(request_matched=True)
        self.conn.result_factory = ResultReader
        job.result_reader = ResultReader(m.DIST / "skydive", "ZK123456")
        job.result_reader.sequence = 1
        with self.assertRaisesRegex(m.BridgeError, "reply_mismatch"):
            job.read_bound(dict(ticket="ZK123456"))
        self.assertFalse(job.reader_failed)

    def test_unconfirmed_sample_keeps_the_existing_reader(self):
        job = Job(self.conn, self.args)
        job.data.update(request_matched=False)
        record = dict(ticket="ZK123456")
        class BoundOnly:
            def read(self):
                return dict(state="pending", id=record["ticket"])
        job.result_reader = BoundOnly()
        self.assertEqual(job.read_bound(record)["state"], "pending")

    def test_pause_requires_stop_proof_from_the_bound_session(self):
        m.check_directory()
        job = Job(self.conn, self.args)
        job.cancel()
        paused = dict(finished=True, request_matched=True, reply_state="unverified", native_hint="paused")
        job.live(paused)
        self.assertNotIn("confirmed_stopped", paused)
        job.stop_observed = True
        for override in (dict(finished=False), dict(request_matched=False), dict(reply_state="takeover"),
                         dict(native_hint="permission_denied")):
            row = dict(paused, **override)
            job.live(row)
            self.assertNotIn("confirmed_stopped", row)
        job.live(paused)
        self.assertTrue(paused["confirmed_stopped"])

    def test_busy_stop_and_ownership(self):
        self.state = "pending"
        ack = self.call("send", **self.args, wait_ms=0)
        self.assertTrue(self.ready.wait(2))
        self.assertEqual(self.call("send", **self.args)["state"], "busy")
        self.assertEqual(self.call("end_task")["state"], "busy")
        other = Connection(m)
        self.assertEqual(other.handle("skydive_stop", {})["state"], "idle")
        self.assertFalse(other.handle("skydive_status", {})["can_request"])
        self.assertEqual(other.handle("skydive_send", self.args)["state"], "busy")
        self.assertFalse(self.actions)
        self.assertEqual(self.call("stop")["state"], "cancellation_requested")
        end = self.until(ack["job_id"], "finished")
        self.assertEqual(end["state"], "cancelled")
        self.assertFalse(other.occupied())
        self.assertEqual([a["operation"] for a in self.actions], ["stop"])
        self.assertEqual(len(self.payloads), 1)

    def test_draft_review_and_export(self):
        response = self.call("run", **self.args, draft_only=True, save_receipt=True)
        self.assertEqual(response["state"], "review_required")
        self.assertFalse(response["verified"])
        exported = Path(response["receipt_path"]).read_text()
        self.assertNotIn("Select one", exported)
        self.assertNotIn("Hello", exported)
        self.assertIn("禁止保存", self.payloads[0]["task"])

    def test_continuation_requires_verified_same_connection(self):
        first = self.call("send", **self.args, task_note="Blue")
        second = dict(self.args, window_title="Next", context_job_id=first["job_id"])
        self.assertTrue(first["can_handoff"])
        self.assertTrue(self.call("send", **second)["verified"])
        self.assertIn("Blue", self.payloads[-1]["task"])
        self.assertEqual(self.call("send", **second)["state"], "continuation_unavailable")

    def test_interrupt_is_not_verification(self):
        self.state = "takeover"
        result = self.call("send", **self.args)
        self.assertFalse(result["verified"])
        self.assertEqual(result["next_action"], "stop")

    def test_timeline_is_bounded(self):
        m.check_directory()
        job = Job(self.conn, self.args)
        for index in range(55):
            job.publish(dict(native_commands=index))
        status = saved(m.JOBS, job.job_id)
        self.assertTrue(status["timeline_truncated"])
        self.assertEqual(len(status["timeline"]), 48)
