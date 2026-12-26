"""Contract and isolation tests for macos.wake.

Uses temporary directories, fake HOME/.t3/bin/t3 scripts, and local Unix sockets.
No live T3 API calls, external messages, desktop access, or user config changes.
"""
from __future__ import annotations

import sys
import unittest
if sys.platform != "darwin":
    raise unittest.SkipTest("macOS wake socket and permission contracts")

import fcntl
import json
import os
from pathlib import Path
import stat
import subprocess
import tempfile
import time
from unittest.mock import patch
import uuid

from macos import wake


def _wait_for(predicate, timeout: float = 6.0) -> None:
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        if predicate():
            return
        time.sleep(0.05)
    raise AssertionError("timed out waiting for predicate")


class WakeContractTests(unittest.TestCase):
    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory(prefix="sdw-t-")
        self.addCleanup(self._tmp.cleanup)
        self.root = Path(self._tmp.name)
        self.home = self.root / "home"
        self.cli_dir = self.home / ".t3" / "bin"
        self.cli_dir.mkdir(parents=True, mode=0o700)
        self.cli = self.cli_dir / "t3"
        self.jobs = self.root / "jobs"
        self.jobs.mkdir(mode=0o700)
        # Keep AF_UNIX socket path well below macOS's 104-byte sun_path limit.
        self._sock_tmp = tempfile.TemporaryDirectory(dir="/tmp", prefix="sdw-")
        self.addCleanup(self._sock_tmp.cleanup)
        self.sock_dir = Path(self._sock_tmp.name)
        self.sock_dir.chmod(0o700)
        self.tid = str(uuid.uuid4())
        self.state_file = self.cli_dir / "state.json"
        self.sent_file = self.cli_dir / "sent.jsonl"
        self._write_fake_cli(self.tid)
        self.set_thread_state()

        self.clean_env = {
            k: v for k, v in os.environ.items()
            if not k.startswith(("T3CODE_", "SKYDIVE_WAKE_"))
        }
        self.clean_env["HOME"] = str(self.home)
        self.host_env = dict(
            self.clean_env,
            T3CODE_CLI_PATH=str(self.cli),
            T3CODE_THREAD_ID=self.tid,
        )

    def _write_fake_cli(self, tid: str, send_exit: int = 0) -> None:
        script = f"""#!/bin/sh
set -eu
dir=$(CDPATH= cd -P "$(dirname "$0")" && pwd)
if [ "$#" -lt 3 ] || [ "$1" != "thread" ] || [ "$3" != "{tid}" ]; then
    exit 2
fi
if [ "$2" = "show" ]; then
    if [ "$#" -ne 6 ] || [ "$4" != "--messages" ] || [ "$5" != "0" ] || [ "$6" != "--json" ]; then
        exit 4
    fi
    cat "$dir/state.json"
    exit 0
fi
if [ "$2" = "send" ]; then
    if [ "$#" -ne 5 ] || [ "$4" != "-" ] || [ "$5" != "--json" ]; then
        exit 6
    fi
    cat >> "$dir/sent.jsonl"
    echo '{{}}'
    exit {send_exit}
fi
exit 7
"""
        self.cli.write_text(script, encoding="utf-8")
        self.cli.chmod(0o755)

    def set_thread_state(
        self,
        status: str = "running",
        run: str = "origin",
        pending: object = 0,
        settled: bool = False,
        archived: bool = False,
        snoozed: bool = False,
        tid: str | None = None,
        active_run: object = "DEFAULT",
    ) -> None:
        thread_id = self.tid if tid is None else tid
        if active_run == "DEFAULT":
            active = run if status == "running" else None
        else:
            active = active_run
        obj = {
            "threadId": thread_id,
            "status": status,
            "latestRunId": run,
            "activeRunId": active,
            "pendingRequestCount": pending,
            "settled": settled,
            "archived": archived,
            "snoozed": snoozed,
        }
        tmp = self.cli_dir / "next.json"
        tmp.write_text(json.dumps({"thread": obj}), encoding="utf-8")
        tmp.replace(self.state_file)

    def make_job(self, job_id: str | None = None, status: dict | None = None) -> str:
        jid = job_id or uuid.uuid4().hex
        p = self.jobs / jid
        p.write_text(json.dumps({"ticket": "ZK123456", "window_title": "private-title", "target_pid": 1}), encoding="utf-8")
        p.chmod(0o600)
        if status is not None:
            self.write_status(jid, status)
        return jid

    def write_status(self, job_id: str, status: dict) -> Path:
        p = self.jobs / (job_id + ".status")
        p.write_text(json.dumps(status), encoding="utf-8")
        p.chmod(0o600)
        return p

    def messages(self) -> list:
        if not self.sent_file.exists():
            return []
        return [line for line in self.sent_file.read_text(encoding="utf-8").splitlines() if line]

    def _run_module(self, code: str, env: dict, expected: int = 0) -> str:
        repo_root = str(Path(__file__).resolve().parents[1])
        proc = subprocess.run(
            [sys.executable, "-B", "-c", code],
            env=env,
            cwd=repo_root,
            capture_output=True,
            text=True,
            timeout=12,
            check=False,
        )
        self.assertEqual(proc.returncode, expected, (proc.stdout, proc.stderr))
        return proc.stdout.strip()

    def test_describe_and_unsupported_environments(self):
        with patch.dict(os.environ, self.clean_env, clear=True):
            self.assertEqual(
                wake.describe(),
                {"wake_t3_available": False, "wake_ticket_supported": True},
            )
            with self.assertRaisesRegex(ValueError, "^wake_unavailable$"):
                wake.bind(None)
            self.assertEqual(wake.prepare(), {"ok": False, "state": "wake_unavailable"})

        bad_cases = [
            {"T3CODE_CLI_PATH": str(self.root / "other-t3"), "T3CODE_THREAD_ID": self.tid},
            {"T3CODE_CLI_PATH": "t3", "T3CODE_THREAD_ID": self.tid},
            {"T3CODE_CLI_PATH": str(self.cli) + "\n", "T3CODE_THREAD_ID": self.tid},
            {"T3CODE_CLI_PATH": str(self.cli), "T3CODE_THREAD_ID": ""},
            {"T3CODE_CLI_PATH": str(self.cli), "T3CODE_THREAD_ID": "00000000-0000-0000-0000-000000000000"},
            {"T3CODE_CLI_PATH": str(self.cli), "T3CODE_THREAD_ID": "not-a-uuid"},
            {"T3CODE_CLI_PATH": str(self.cli), "T3CODE_THREAD_ID": "--help"},
            {"T3CODE_CLI_PATH": str(self.cli), "T3CODE_THREAD_ID": "thread:bad space"},
        ]
        for extra in bad_cases:
            with patch.dict(os.environ, dict(self.clean_env, **extra), clear=True):
                self.assertFalse(wake.describe()["wake_t3_available"], extra)
                with self.assertRaisesRegex(ValueError, "^wake_unavailable$"):
                    wake.bind(None)

        # World-writable CLI must be rejected.
        self.cli.chmod(0o777)
        try:
            with patch.dict(os.environ, self.host_env, clear=True):
                self.assertFalse(wake.describe()["wake_t3_available"])
        finally:
            self.cli.chmod(0o755)

        # Non-executable CLI must be rejected.
        self.cli.chmod(0o644)
        try:
            with patch.dict(os.environ, self.host_env, clear=True):
                self.assertFalse(wake.describe()["wake_t3_available"])
        finally:
            self.cli.chmod(0o755)

        # Non-darwin platform fails closed.
        with patch.object(wake.sys, "platform", "linux"), patch.dict(os.environ, self.host_env, clear=True):
            self.assertEqual(
                wake.describe(),
                {"wake_t3_available": False, "wake_ticket_supported": False},
            )
            with self.assertRaisesRegex(ValueError, "^wake_unavailable$"):
                wake.bind(None)
            self.assertEqual(wake.prepare(), {"ok": False, "state": "wake_unavailable"})
            jid = self.make_job()
            self.assertEqual(
                wake.arm(jid, {"mode": "direct"}, self.jobs),
                {"wake_armed": False, "wake_state": "wake_unavailable"},
            )

    def test_decide_matrix(self):
        base = {
            "threadId": self.tid,
            "latestRunId": "origin",
            "activeRunId": "origin",
            "status": "running",
            "settled": False,
            "archived": False,
            "snoozed": False,
            "pendingRequestCount": 0,
        }
        self.assertEqual(wake.decide(base, self.tid, "origin"), "wait")
        self.assertEqual(wake.decide(dict(base, status="completed", activeRunId=None), self.tid, "origin"), "send")
        self.assertEqual(wake.decide(dict(base, status="idle", activeRunId=None), self.tid, "origin"), "send")

        skip_variants = [
            None,
            dict(base, threadId=str(uuid.uuid4())),
            dict(base, latestRunId="other"),
            dict(base, activeRunId="other"),
            dict(base, status="completed", activeRunId="origin"),
            dict(base, status="waiting", activeRunId=None),
            dict(base, pendingRequestCount=1),
            dict(base, pendingRequestCount=False),  # bool must not equal int 0
            dict(base, pendingRequestCount=True),
            dict(base, settled=True),
            dict(base, archived=True),
            dict(base, snoozed=True),
        ]
        for variant in skip_variants:
            self.assertEqual(wake.decide(variant, self.tid, "origin"), "skip", variant)
        self.assertEqual(wake.decide(base, self.tid, ""), "skip")

    def test_event_and_suppression(self):
        for status in (
            {"finished": True, "state": "verified", "next_action": "done", "verified": True},
            {"finished": False, "reply_state": "question"},
            {"finished": False, "event": "question"},
            {"finished": False, "question_pending": True},
            {"finished": False, "reply_state": "failed"},
            {"finished": False, "state": "failed"},
        ):
            self.assertFalse(wake.is_suppressed(status))
            self.assertTrue(wake.is_event(status), status)

        for status in (
            {"finished": True, "state": "cancelled"},
            {"finished": True, "state": "cancelled_before_send"},
            {"finished": True, "state": "manual_takeover"},
            {"finished": True, "cancellation_requested": True},
            {"finished": True, "event": "takeover"},
            {"finished": True, "reply_state": "takeover"},
            {"finished": True, "next_action": "stop"},
        ):
            self.assertTrue(wake.is_suppressed(status), status)
            self.assertFalse(wake.is_event(status), status)

        self.assertFalse(wake.is_event({"finished": False, "state": "pending"}))

    def test_prefixed_thread_id_support(self):
        tid = "thread:delegated-task:command%3Amcp%3Aabc%3Adelegate-task%3Adef-123"
        self._write_fake_cli(tid)
        self.set_thread_state(tid=tid)
        env = dict(self.host_env, T3CODE_THREAD_ID=tid)
        with patch.dict(os.environ, env, clear=True):
            self.assertTrue(wake.describe()["wake_t3_available"])
            binding = wake.bind(None)
            self.assertEqual(binding["mode"], "direct")
            self.assertEqual(binding["thread_id"], tid)
            self.assertEqual(binding["origin_run_id"], "origin")

    @unittest.skipUnless(sys.platform == "darwin", "macOS AF_UNIX LOCAL_PEERCRED/LOCAL_PEERPID")
    def test_ticket_roundtrip_single_use_and_redaction(self):
        with patch.object(wake, "SOCKET_DIR", self.sock_dir):
            # Dry-run check ticket consumes and cancels cleanly.
            with patch.dict(os.environ, self.host_env, clear=True):
                dry = wake.prepare()
            self.assertTrue(dry["ok"], dry)
            self.assertLessEqual(len(dry["ticket"]), 44)
            json.dumps(dry)
            with patch.dict(os.environ, self.clean_env, clear=True):
                self.assertTrue(wake.check_ticket(dry["ticket"]))
                self.assertFalse(wake.check_ticket(dry["ticket"]))
                for bad in ("", "malformed", "1." + "a" * 32, "0." + "a" * 32):
                    with self.assertRaisesRegex(ValueError, "^wake_ticket_invalid$"):
                        wake.bind(bad)

            # Changed run rejects ticket before dispatch.
            with patch.dict(os.environ, self.host_env, clear=True):
                stale = wake.prepare()
            self.assertTrue(stale["ok"])
            self.set_thread_state(run="changed")
            with patch.dict(os.environ, self.clean_env, clear=True):
                with self.assertRaisesRegex(ValueError, "^wake_ticket_invalid$"):
                    wake.bind(stale["ticket"])

            # Valid ticket -> bind returns opaque dict -> arm hands off job -> delivers once.
            self.set_thread_state(status="running", run="origin")
            with patch.dict(os.environ, self.host_env, clear=True):
                prep = wake.prepare()
            self.assertTrue(prep["ok"], prep)
            ticket = prep["ticket"]
            with patch.dict(os.environ, self.clean_env, clear=True):
                binding = wake.bind(ticket)
                json.dumps(binding)
                self.assertEqual(binding["mode"], "ticket")
                self.assertNotIn("thread_id", binding)
                self.assertNotIn("cli_path", binding)
                self.assertNotIn("origin_run_id", binding)
                # Ticket cannot be bound a second time.
                with self.assertRaisesRegex(ValueError, "^wake_ticket_invalid$"):
                    wake.bind(ticket)

                # Arm before job exists fails.
                missing_jid = uuid.uuid4().hex
                self.assertEqual(
                    wake.arm(missing_jid, binding, self.jobs),
                    {"wake_armed": False, "wake_state": "wake_invalid_job"},
                )

                # Create job with private text and arm it.
                jid = self.make_job(
                    status={
                        "job_id": None,  # overwritten below
                        "finished": False,
                        "state": "accepted",
                        "next_action": "wait_for_event",
                        "verified": False,
                        "reply_text": "private-reply",
                        "instruction": "private-goal",
                    }
                )
                self.write_status(
                    jid,
                    {
                        "job_id": jid,
                        "finished": True,
                        "state": "verified",
                        "next_action": "done",
                        "verified": True,
                        "reply_text": "private-reply",
                        "instruction": "private-goal",
                        "window_title": "private-title",
                    },
                )
                armed = wake.arm(jid, binding, self.jobs)
                self.assertEqual(armed, {"wake_armed": True})
                self.assertEqual(self.messages(), [])
                # No delivery while turn is still running.
                self.assertFalse((self.jobs / (jid + ".wake")).exists())

                # Turn finishes -> receiver sends exactly one redacted message.
                self.set_thread_state(status="completed", run="origin")
                _wait_for(lambda: len(self.messages()) == 1, timeout=6.0)
                msg = self.messages()[0]
                self.assertIn(jid, msg)
                for secret in ("private-reply", "private-goal", "private-title", self.tid, str(self.cli)):
                    self.assertNotIn(secret, msg)
                self.assertTrue((self.jobs / (jid + ".wake")).exists())

                # Socket should be removed after handoff.
                nonce = ticket.split(".")[1]
                _wait_for(lambda: not (self.sock_dir / f"{nonce}.s").exists(), timeout=2.0)

                # Re-arming a delivered job is rejected.
                self.assertEqual(
                    wake.arm(jid, binding, self.jobs),
                    {"wake_armed": False, "wake_state": "wake_already_sent"},
                )

            # Changed run between bind() and arm() rejects delivery.
            self.set_thread_state(status="running", run="origin")
            with patch.dict(os.environ, self.host_env, clear=True):
                prep2 = wake.prepare()
            with patch.dict(os.environ, self.clean_env, clear=True):
                binding2 = wake.bind(prep2["ticket"])
                jid2 = self.make_job(status={"job_id": "x"})
                self.write_status(jid2, {"job_id": jid2, "finished": True, "state": "verified", "verified": True})
                self.set_thread_state(status="running", run="new-run")
                self.assertEqual(
                    wake.arm(jid2, binding2, self.jobs),
                    {"wake_armed": False, "wake_state": "wake_ticket_invalid"},
                )
                self.assertFalse((self.jobs / (jid2 + ".wake")).exists())
                self.assertEqual(len(self.messages()), 1)

            # Wrong server PID in ticket fails peer verification.
            self.set_thread_state(status="running", run="origin")
            with patch.dict(os.environ, self.host_env, clear=True):
                prep3 = wake.prepare()
            real_pid, real_nonce = prep3["ticket"].split(".")
            forged = f"{int(real_pid) + 1}.{real_nonce}"
            with patch.dict(os.environ, self.clean_env, clear=True):
                with self.assertRaisesRegex(ValueError, "^wake_ticket_invalid$"):
                    wake.bind(forged)
                # Real ticket still unconsumed and cleans up via check_ticket.
                self.assertTrue(wake.check_ticket(prep3["ticket"]))

    def test_direct_bind_arm_worker_dedup_and_late_arm(self):
        with patch.dict(os.environ, self.host_env, clear=True):
            binding = wake.bind(None)
            self.assertEqual(json.loads(json.dumps(binding)), binding)
            jid = self.make_job()
            self.write_status(jid, {"job_id": jid, "finished": True, "state": "verified", "verified": True, "reply_text": "secret-data"})

            spawned = []
            with patch.object(wake, "_spawn_worker", side_effect=lambda j, d: (spawned.append((j, d)), True)[1]):
                self.assertEqual(wake.arm(jid, binding, self.jobs), {"wake_armed": True})
                self.assertEqual(spawned, [(jid, self.jobs)])
                bind_file = self.jobs / (jid + ".wake-bind")
                self.assertTrue(bind_file.is_file())
                self.assertEqual(stat.S_IMODE(bind_file.stat().st_mode), 0o600)
                # Second arm while .wake-bind exists is rejected.
                self.assertEqual(
                    wake.arm(jid, binding, self.jobs),
                    {"wake_armed": False, "wake_state": "wake_already_armed"},
                )

            # A second worker contending on the flock exits 0 without touching the file.
            bind_fd = os.open(str(bind_file), os.O_RDONLY)
            try:
                fcntl.flock(bind_fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
                self.assertEqual(wake.worker(jid, self.jobs), 0)
                self.assertTrue(bind_file.exists())
            finally:
                os.close(bind_fd)

            self.set_thread_state(status="idle", run="origin")
            rc = wake.worker(jid, self.jobs)
            self.assertEqual(rc, 0)
            self.assertFalse(bind_file.exists())
            self.assertTrue((self.jobs / (jid + ".wake")).exists())
            self.assertEqual(len(self.messages()), 1)
            self.assertIn(jid, self.messages()[0])
            self.assertNotIn("secret-data", self.messages()[0])

            # Late arm on already delivered job is rejected.
            self.assertEqual(
                wake.arm_existing(jid, self.jobs),
                {"wake_armed": False, "wake_state": "wake_already_sent"},
            )

            # Late arm on a finished un-armed job works.
            self.set_thread_state(status="running", run="origin")
            late = self.make_job()
            self.write_status(late, {"job_id": late, "finished": True, "state": "result", "verified": False})
            with patch.object(wake, "_spawn_worker", return_value=True):
                self.assertEqual(wake.arm_existing(late, self.jobs), {"wake_armed": True})
            self.set_thread_state(status="completed", run="origin")
            self.assertEqual(wake.worker(late, self.jobs), 0)
            self.assertEqual(len(self.messages()), 2)
            self.assertIn(late, self.messages()[1])

    def test_skip_and_suppression_create_no_wake_marker(self):
        cases = [
            ({"finished": True, "state": "verified"}, {"status": "completed", "pending": 1}),
            ({"finished": True, "state": "verified"}, {"status": "completed", "run": "new"}),
            ({"finished": True, "state": "manual_takeover"}, {"status": "completed"}),
            ({"finished": True, "state": "cancelled"}, {"status": "completed"}),
            ({"finished": True, "state": "cancelled_before_send"}, {"status": "completed"}),
            ({"finished": True, "state": "verified", "cancellation_requested": True}, {"status": "completed"}),
            ({"finished": True, "state": "verified", "event": "takeover"}, {"status": "completed"}),
        ]
        for st, end_state in cases:
            self.set_thread_state(status="running", run="origin")
            jid = self.make_job()
            self.write_status(jid, dict(st, job_id=jid))
            with patch.dict(os.environ, self.host_env, clear=True):
                if wake.is_suppressed(st):
                    self.assertEqual(
                        wake.arm_existing(jid, self.jobs),
                        {"wake_armed": False, "wake_state": "wake_suppressed"},
                    )
                    # Even if armed before suppression arrived, worker suppresses delivery.
                    binding = wake.bind(None)
                    self.write_status(jid, {"job_id": jid, "finished": False, "state": "pending"})
                    with patch.object(wake, "_spawn_worker", return_value=True):
                        self.assertEqual(wake.arm(jid, binding, self.jobs), {"wake_armed": True})
                    self.write_status(jid, dict(st, job_id=jid))
                else:
                    with patch.object(wake, "_spawn_worker", return_value=True):
                        self.assertEqual(wake.arm_existing(jid, self.jobs), {"wake_armed": True})
            self.set_thread_state(**end_state)
            with patch.dict(os.environ, self.host_env, clear=True):
                self.assertEqual(wake.worker(jid, self.jobs), 0)
            self.assertFalse((self.jobs / (jid + ".wake")).exists())
            self.assertFalse((self.jobs / (jid + ".wake-bind")).exists())
        self.assertEqual(self.messages(), [])

    def test_recheck_toctou_suppresses_delivery(self):
        jid = self.make_job()
        self.write_status(jid, {"job_id": jid, "finished": True, "state": "verified", "verified": True})
        calls = {"show": 0, "send": 0}

        def fake_cli(_cli, tid, message):
            if message is not None:
                calls["send"] += 1
                return True
            calls["show"] += 1
            if calls["show"] == 2:
                # Cancellation arrives right between the two host status checks.
                self.write_status(jid, {"job_id": jid, "finished": True, "state": "cancelled"})
            return {
                "threadId": tid,
                "latestRunId": "origin",
                "activeRunId": None,
                "status": "completed",
                "settled": False,
                "archived": False,
                "snoozed": False,
                "pendingRequestCount": 0,
            }

        outcome = wake._watch_loop(
            jid, self.jobs, self.cli, self.tid, "origin",
            timeout_sec=5.0, sleep_fn=lambda _: None, cli_fn=fake_cli,
        )
        self.assertEqual(outcome, "skipped")
        self.assertEqual(calls["send"], 0)
        self.assertFalse((self.jobs / (jid + ".wake")).exists())

    def test_ambiguous_send_failure_is_never_retried(self):
        self._write_fake_cli(self.tid, send_exit=1)
        self.set_thread_state(status="running", run="origin")
        jid = self.make_job()
        self.write_status(jid, {"job_id": jid, "finished": True, "state": "verified", "verified": True})
        with patch.dict(os.environ, self.host_env, clear=True):
            with patch.object(wake, "_spawn_worker", return_value=True):
                self.assertEqual(wake.arm_existing(jid, self.jobs), {"wake_armed": True})
        self.set_thread_state(status="completed", run="origin")
        with patch.dict(os.environ, self.host_env, clear=True):
            self.assertEqual(wake.worker(jid, self.jobs), 0)
        # Claim marker exists even though send exited non-zero, blocking retries forever.
        self.assertTrue((self.jobs / (jid + ".wake")).exists())
        self.assertEqual(len(self.messages()), 1)
        self.set_thread_state(status="running", run="origin")
        with patch.dict(os.environ, self.host_env, clear=True):
            self.assertEqual(
                wake.arm_existing(jid, self.jobs),
                {"wake_armed": False, "wake_state": "wake_already_sent"},
            )

    def test_security_and_expiry_guards(self):
        with patch.dict(os.environ, self.host_env, clear=True):
            binding = wake.bind(None)

        # ZERO_ID rejected.
        self.assertEqual(
            wake.arm(wake.ZERO_ID, binding, self.jobs),
            {"wake_armed": False, "wake_state": "wake_invalid_job"},
        )
        with self.assertRaisesRegex(ValueError, "^wake_invalid_job$"):
            wake.build_message(wake.ZERO_ID)

        # Symlink job file rejected.
        real_jid = self.make_job()
        link_jid = uuid.uuid4().hex
        (self.jobs / link_jid).symlink_to(self.jobs / real_jid)
        self.assertEqual(
            wake.arm(link_jid, binding, self.jobs),
            {"wake_armed": False, "wake_state": "wake_invalid_job"},
        )

        # Permissive status file rejected.
        jid = self.make_job()
        st_path = self.write_status(jid, {"job_id": jid, "finished": True, "state": "verified"})
        st_path.chmod(0o644)
        self.assertEqual(
            wake.arm(jid, binding, self.jobs),
            {"wake_armed": False, "wake_state": "wake_status_invalid"},
        )

        # Mismatched job_id inside status rejected.
        self.write_status(jid, {"job_id": uuid.uuid4().hex, "finished": True, "state": "verified"})
        self.assertEqual(
            wake.arm(jid, binding, self.jobs),
            {"wake_armed": False, "wake_state": "wake_status_invalid"},
        )

        # Malformed JSON status rejected.
        st_path.write_text("{bad json", encoding="utf-8")
        st_path.chmod(0o600)
        self.assertEqual(
            wake.arm(jid, binding, self.jobs),
            {"wake_armed": False, "wake_state": "wake_status_invalid"},
        )

        # Symlink status rejected.
        st_path.unlink()
        other = self.root / "other.json"
        other.write_text("{}", encoding="utf-8")
        other.chmod(0o600)
        st_path.symlink_to(other)
        self.assertEqual(
            wake.arm(jid, binding, self.jobs),
            {"wake_armed": False, "wake_state": "wake_status_invalid"},
        )
        st_path.unlink()

        # Expired job rejected at arm() time.
        old = time.time() - 181
        os.utime(self.jobs / jid, (old, old))
        self.assertEqual(
            wake.arm(jid, binding, self.jobs),
            {"wake_armed": False, "wake_state": "wake_job_expired"},
        )

        # Expired binding rejected at arm() time.
        fresh = self.make_job()
        self.assertEqual(
            wake.arm(fresh, dict(binding, created_at=time.time() - 120), self.jobs),
            {"wake_armed": False, "wake_state": "wake_invalid_binding"},
        )

        # Permissive jobs_dir rejected.
        bad_dir = self.root / "public-jobs"
        bad_dir.mkdir()
        bad_dir.chmod(0o755)  # Irrespective of the test runner's umask.
        (bad_dir / fresh).write_text("{}", encoding="utf-8")
        (bad_dir / fresh).chmod(0o600)
        self.assertEqual(
            wake.arm(fresh, binding, bad_dir),
            {"wake_armed": False, "wake_state": "wake_invalid_job"},
        )

        # Watch loop stops on expired job (>240s) without sending.
        very_old = time.time() - 241
        os.utime(self.jobs / fresh, (very_old, very_old))
        self.write_status(fresh, {"job_id": fresh, "finished": True, "state": "verified"})
        self.assertEqual(
            wake._watch_loop(
                fresh, self.jobs, self.cli, self.tid, "origin",
                sleep_fn=lambda _: None,
            ),
            "expired",
        )
        self.assertFalse((self.jobs / (fresh + ".wake")).exists())

    def test_spawn_failure_cleans_up_bind_file(self):
        with patch.dict(os.environ, self.host_env, clear=True):
            binding = wake.bind(None)
            jid = self.make_job()
            with patch.object(wake, "_spawn_worker", return_value=False):
                self.assertEqual(
                    wake.arm(jid, binding, self.jobs),
                    {"wake_armed": False, "wake_state": "wake_start_failed"},
                )
        self.assertFalse((self.jobs / (jid + ".wake-bind")).exists())


if __name__ == "__main__":
    unittest.main()
