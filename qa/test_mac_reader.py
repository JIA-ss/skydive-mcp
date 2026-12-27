"""Read-only observer lifetime and failure tests. No user window actions."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import threading
import time
import unittest
from unittest.mock import patch

if sys.platform != "darwin":
    raise unittest.SkipTest("macOS window observer")

import skydive_mcp as m
from macos.reader import WindowReader
from macos.resident import Connection


# Simulate serialized replies, transport faults, and stale processes without GUI access.
FAKE = '''#!/usr/bin/python3
import sys,json,time
assert sys.argv[1:] == ["--observe"]
for line in sys.stdin:
    q=json.loads(line)
    mode=q["query"]["window_title"]
    serial=q["serial"]
    if mode=="stall":
        time.sleep(2)
    if mode=="eof":
        break
    if mode=="bad-json":
        print("xx",flush=True)
        continue
    if mode=="long":
        print("x"*6000,flush=True)
        continue
    if mode=="wrong-serial":
        serial-=1
    if mode=="boolean-serial":
        serial=True
    result=dict(target_pid=77,target_foreground=False,target_state="matched",
                observed=(mode=="present"),seen_markers=[],matched_indices=[1] if mode=="present" else [])
    if mode=="wrong-pid":
        result["target_pid"]=88
    if mode=="invalid-type":
        result["observed"]="yes"
    if mode=="extra":
        result["text"]="must not escape"
    wire=json.dumps(dict(serial=serial,observation=result))
    print(wire[:4],end="",flush=True)
    print(wire[4:],flush=True)
    if mode=="exit":
        break
'''


class ReaderTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        script = Path(tmp.name) / "fixture"
        script.write_text(FAKE)
        script.chmod(0o700)
        self.path = script
        self.reader = self.create()
        self.args = dict(target_pid=77, window_title="present", expected_text="x")

    def create(self, **kw):
        reader = WindowReader(self.path, **kw)
        self.addCleanup(reader.close)
        return reader

    def test_fresh_observations_and_connection_isolation(self):
        conn = Connection(m, reader=self.reader)
        self.addCleanup(conn.close)
        self.assertTrue(conn.handle("skydive_verify", self.args)["verified"])
        proc = self.reader.process
        self.assertFalse(conn.handle("skydive_verify", dict(self.args, window_title="missing"))["verified"])
        self.assertIs(self.reader.process, proc)
        other = self.create()
        self.assertTrue(other.read(self.args)["observed"])
        self.assertIsNot(proc, other.process)
        conn.close()
        self.assertIsNotNone(proc.poll())
        self.assertIsNone(other.process.poll())

    def test_expire_and_reopen(self):
        reader = self.create(idle_sec=.15)
        reader.read(self.args)
        first = reader.process
        self.assertEqual(first.wait(timeout=3), 0)
        with reader.lock:  # The child exits before the expiry timer finishes reaping it.
            self.assertIsNone(reader.process)
        self.assertTrue(reader.read(self.args)["observed"])
        self.assertIsNot(first, reader.process)

    def test_unexpected_exit_restarts_only_on_next_read(self):
        self.reader.read(dict(self.args, window_title="exit"))
        self.reader.process.wait(timeout=3)
        self.assertFalse(self.reader.read(dict(self.args, window_title="missing"))["observed"])

    def test_never_accept_bad_evidence(self):
        for mode in ("wrong-serial", "boolean-serial", "wrong-pid", "invalid-type", "extra", "eof", "bad-json", "long"):
            with self.subTest(mode=mode):
                reader = self.create()
                with self.assertRaises((ValueError, OSError)):
                    reader.read(dict(self.args, window_title=mode))
                self.assertIsNone(reader.process)

    def test_reader_timeout_reaps_only_the_child(self):
        reader = self.create(timeout=.15)
        with self.assertRaises(OSError):
            reader.read(dict(self.args, window_title="stall"))
        self.assertIsNone(reader.process)
        self.assertIsNone(reader.wire)

    def test_contention_uses_independent_read_and_nothing_else(self):
        conn = Connection(m, reader=self.reader)
        self.addCleanup(conn.close)
        with self.reader.lock, patch.object(m, "target", return_value={"target_state":"target_changed"}) as fallback:
            self.assertEqual(conn.observe(self.args, visible=True)["target_state"], "target_changed")
            fallback.assert_called_once_with(self.args, "--visible")
            self.assertIsNone(self.reader.process)

    def test_native_stream_does_not_allow_activation_or_leak_inputs(self):
        # Invalid PID exits before any lookup of UI text.
        req = dict(serial=4, visible=True, query=dict(self.args, target_pid=2147483647))
        msg = json.dumps(req) + "\n"
        proc = subprocess.run([m.DIST/"skydive-target","--observe"], input=msg,
                              capture_output=True, encoding="utf8", timeout=6, check=True)
        result = json.loads(proc.stdout)
        self.assertEqual(result["serial"],4)
        self.assertNotEqual(result["observation"]["target_state"],"matched")
        self.assertNotIn(self.args["window_title"],proc.stdout)

    def test_final_proof_uses_independent_read(self):
        owner = Connection(m, reader=self.reader)
        self.addCleanup(owner.close)
        from macos.resident import Job
        job = Job(owner, self.args)
        record = dict(self.args, ticket="ZK123456")
        with patch.object(m, "target", return_value={"target_state":"target_changed"}) as fresh:
            reply = m.result(job.job_id, record, dict(id=record["ticket"], request_matched=True, state="result"),job)
            self.assertFalse(reply["verified"])
            fresh.assert_called_once()
            self.assertIsNone(self.reader.process)
