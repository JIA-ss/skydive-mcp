"""Exercise the shipped Mac stdio launcher and native result reader against synthetic data."""
import json
import os
from pathlib import Path
import sqlite3
import subprocess
import sys
import tempfile
import time
import unittest
from unittest.mock import patch

DIST = Path(__file__).resolve().parents[1] / "dist"


@unittest.skipUnless(sys.platform == "darwin", "macOS Swift binaries")
class MacBridge(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory(prefix="MCP test ")
        self.addCleanup(temp.cleanup)
        root = Path(temp.name)
        self.env = dict(os.environ, HOME=str(root), CFFIXED_USER_HOME=str(root))
        support = root / "Library/Application Support"
        self.jobs = support / "SkydiveMCP/jobs"
        self.tickets = support / "SkydiveAXCLI/tickets-v1"
        self.database = support / "com.openai.sky.dive/Tasks" / ("a"*64) / "primary.sqlite3"
        for directory in (self.jobs, self.database.parent):
            directory.mkdir(parents=True, exist_ok=True)
            directory.chmod(0o700)
        self.db = sqlite3.connect(self.database, isolation_level=None)
        self.addCleanup(self.db.close)
        self.db.executescript("PRAGMA journal_mode=WAL; PRAGMA user_version=4;"
                              "CREATE TABLE tasks(id INTEGER PRIMARY KEY,record BLOB NOT NULL)")
        # The CLI's prepare verb saves only a local ticket, without opening the composer.
        prepared = subprocess.run([DIST / "skydive", "prepare", "Fixture"], env=self.env,
                                  capture_output=True, encoding="utf8", check=True, timeout=8)
        data = json.loads(prepared.stdout)
        self.task = data["request"]
        self.ticket = self.tickets / (data["id"] + ".json")
        self.tag = json.loads(self.ticket.read_text())["tag"]
        self.job = "a"*32
        job = self.jobs / self.job
        job.write_text(json.dumps(dict(ticket=data["id"], window_title="Fixture", target_pid=42)))
        job.chmod(0o600)

    def put(self, state, title=None):
        row = dict(id=1, request=self.task, source="typed", state=state, title=title, submission_id="local",
                   created=1024.0, hidden=False)
        self.db.execute("INSERT OR REPLACE INTO tasks VALUES (1,?)", (json.dumps(row).encode(),))

    def call(self, tool, **args):
        req = dict(jsonrpc="2.0", id=1, method="tools/call",
                   params=dict(name="skydive_" + tool, arguments=args))
        process = subprocess.run([DIST / "skydive-mcp", "--stdio"], cwd=self.jobs, env=self.env,
                                 input=json.dumps(req) + "\n", encoding="utf8", capture_output=True,
                                 check=True, timeout=10)
        return json.loads(process.stdout)["result"]["structuredContent"]

    def test_handoff_requires_latest_completed_ticket_and_empty_queue(self):
        def eligible():
            native = subprocess.run([DIST/"skydive", "result", self.ticket.stem], env=self.env,
                                    check=True, timeout=5, capture_output=True)
            return json.loads(native.stdout).get("latest_completed") is True
        self.put("done", "OK Done " + self.tag)
        self.assertFalse(eligible())  # no queue evidence
        self.db.execute("CREATE TABLE pending(sequence INTEGER)")
        self.assertTrue(eligible())
        self.db.execute("INSERT INTO pending VALUES (1)")
        self.assertFalse(eligible())
        self.db.execute("DELETE FROM pending")
        self.db.execute("INSERT INTO tasks VALUES (2,x'00')")
        self.assertFalse(eligible())

    def test_minimal_path_launcher(self):
        self.put("active")
        self.env["PATH"] = "/nonexistent"
        self.assertEqual(self.call("result", job_id=self.job)["state"], "pending")

    def test_native_wait_and_reconnect(self):
        self.put("active")
        start = time.monotonic()
        pending = self.call("result", job_id=self.job, wait_ms=350)
        self.assertEqual(pending["state"], "pending", pending)
        self.assertGreaterEqual(time.monotonic() - start, 0.35)
        self.assertFalse(pending["retry_safe"])
        self.assertEqual(json.loads(self.ticket.read_text())["submission"], "local")
        self.put("done", "OK Hello " + self.tag)
        recovered = self.call("inbox")["jobs"]
        self.assertEqual([item["job_id"] for item in recovered], [self.job])
        final = self.call("result", job_id=self.job, wait_ms=45000)
        self.assertEqual(final["reply_text"], "Hello")
        self.assertTrue(final["finished"] and final["request_matched"])
        self.assertFalse(final["verified"])

    def test_result_arrives_during_native_wait(self):
        self.put("active")
        ticket = self.ticket.stem
        with subprocess.Popen([DIST / "skydive", "result", ticket, "--wait-ms", "5000"],
                              env=self.env, stdout=subprocess.PIPE, encoding="utf8") as proc:
            # Wait until the native reader has bound this row before completing it.
            deadline = time.monotonic() + 3
            while not json.loads(self.ticket.read_text()).get("row"):
                self.assertIsNone(proc.poll())
                self.assertLess(time.monotonic(), deadline)
                time.sleep(0.02)
            self.put("done", "OK New label " + self.tag)
            output, _ = proc.communicate(timeout=4)
            self.assertEqual(proc.returncode, 0)
            self.assertEqual(json.loads(output)["text"], "New label")

    def test_result_observer_requires_bound_ticket_and_fresh_store(self):
        from macos.reader import ResultReader
        self.put("active")
        with patch.dict(os.environ, self.env):
            reader = ResultReader(DIST / "skydive", self.ticket.stem)
            self.addCleanup(reader.close)
            before = self.ticket.read_bytes()
            with self.assertRaises(ValueError):
                reader.read()
            self.assertEqual(before, self.ticket.read_bytes())
            reader.close()
            reader = ResultReader(DIST / "skydive", self.ticket.stem)
            self.addCleanup(reader.close)
            self.assertEqual(self.call("result", job_id=self.job)["state"], "pending")
            bound = self.ticket.read_bytes()
            self.assertEqual(reader.read()["state"], "pending")
            proc = reader.process
            self.put("active", "ASK Which row? " + self.tag)
            self.assertEqual(reader.read()["text"], "Which row?")
            self.put("user_takeover")
            self.assertEqual(reader.read()["state"], "takeover")
            self.put("done", "OK Completed " + self.tag)
            self.assertEqual(reader.read()["text"], "Completed")
            self.assertIs(reader.process, proc)
            self.assertEqual(self.ticket.read_bytes(), bound)
            self.db.execute("PRAGMA user_version=5")
            self.assertEqual(reader.read(), dict(id=self.ticket.stem, state="unconfirmed", request_matched=False))
            self.db.execute("PRAGMA user_version=4")
            self.assertEqual(reader.read()["text"], "Completed")
            reader.close()
            self.assertIsNotNone(proc.poll())

    def test_observer_rejects_rebound_submission_even_if_new_row_matches(self):
        from macos.reader import ResultReader
        self.put("active")
        self.call("result", job_id=self.job)
        with patch.dict(os.environ, self.env):
            reader = ResultReader(DIST / "skydive", self.ticket.stem)
            self.addCleanup(reader.close)
            self.assertEqual(reader.read()["state"], "pending")
            updated = dict(json.loads(self.ticket.read_bytes()), submission="other")
            self.ticket.write_text(json.dumps(updated))
            self.db.execute("UPDATE tasks SET record=cast(json_set(cast(record AS TEXT),'$.submission_id','other') AS blob)")
            with self.assertRaises(ValueError):
                reader.read()

    def test_native_failure_and_unmatched_title(self):
        self.put("done", "OK untrusted unrelated title")
        result = self.call("result", job_id=self.job)
        self.assertEqual(result["state"], "unverified", result)
        self.assertNotIn("reply_text", result)
        self.put("failed")
        failure = self.call("result", job_id=self.job)
        self.assertEqual(failure["state"], "failed")
        self.assertFalse(failure["verified"] or failure["retry_safe"])
        self.assertEqual(failure["next_action"], "inspect")

    def test_native_question_takeover_and_counts(self):
        self.db.executescript("CREATE TABLE history_items(kind TEXT,created REAL,record BLOB);"
                              "CREATE TABLE file_task_refs(task_id INTEGER);INSERT INTO file_task_refs VALUES(1);")
        for task_id in (1, 3):
            for event in ("command", "command_result", "reasoning"):
                self.db.execute("INSERT INTO history_items VALUES(?,1024.5,?)",
                                (event, json.dumps(dict(task_ids=[task_id])).encode()))
        self.put("done", "ASK Which card? " + self.tag)
        ask = self.call("result", job_id=self.job)
        self.assertEqual(ask["next_action"], "ask_user")
        self.assertEqual(ask["reply_text"], "Which card?")
        self.assertEqual([ask[k] for k in ("native_commands", "native_results", "native_reasoning_events",
                                          "native_file_count")], [1]*4)
        self.assertEqual(ask["first_command_after_creation_ms"], 500)
        self.put("done", "ASK Confirm payment? " + self.tag)
        self.assertNotIn("reply_text", self.call("result", job_id=self.job))
        self.put("user_takeover")
        self.assertEqual(self.call("result", job_id=self.job)["next_action"], "stop")

    def test_native_invalid_input_before_dispatch(self):
        for command in ("send", "run"):
            process = subprocess.run([DIST / "skydive", command, "--mcp"], env=self.env,
                                     input="{}", encoding="utf8", capture_output=True, timeout=5)
            self.assertEqual(process.returncode, 1)
            self.assertEqual(json.loads(process.stdout), {"error": "invalid_mcp_request"})
