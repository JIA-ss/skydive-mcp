"""Per-stdio-connection ownership, event delivery and recovery for the Mac bridge."""
from collections import deque
import fcntl
import json
import os
from pathlib import Path
import re
import secrets
import select
import subprocess
import threading
import time

from . import wake

TIMELINE = ("progress_seq", "progress_ms", "progress_state", "native_commands", "native_results",
            "native_reasoning_events", "last_native_event", "seen_markers", "quiet", "native_hint",
            "steer_ready", "steer_revision", "steer_state", "question_confirming", "question_pending")
UNSAFE = re.compile(r"权限|授权|批准|确认|允许|验证码|密码|密钥|令牌|支付|转账|删除|发送|凭据|安全|用量|额度|付费|审批|"
                    r"approve|consent|permission|confirm|password|token|payment|credential|authorize|usage|"
                    r"credits|delete|send |security|uac|allow\b", re.I)


def safe_question(text):
    return bool(text and text.isprintable() and len(text) <= 240 and not UNSAFE.search(text))


def rejected(reason, **extra):
    return dict(ok=False, state=reason, retry_safe=False, next_action="inspect", **extra)


def write_private(path, data):
    temp = path.with_name("." + secrets.token_hex(16))
    with os.fdopen(os.open(temp, os.O_CREAT | os.O_WRONLY | os.O_EXCL, 0o600), "w") as fp:
        json.dump(data, fp)
    os.replace(temp, path)


def saved(root, token):
    path = root / (token + ".status")
    try:
        stat = path.lstat()
        if (not path.is_file() or path.is_symlink() or stat.st_size > 131072 or stat.st_mode & 0o077
                or stat.st_uid != os.getuid() or stat.st_mtime < time.time() - 604800):
            return {}
        data = json.loads(path.read_bytes())
        return data if isinstance(data, dict) and data.get("job_id") == token else {}
    except (OSError, ValueError, RecursionError):
        return {}


def line(proc, timeout=8):
    if not select.select([proc.stdout], [], [], timeout)[0]:
        raise ValueError("helper_timeout")
    return json.loads(proc.stdout.readline(65536))


def close_helper(proc):
    if not proc:
        return
    try:
        proc.stdin.close()
        proc.wait(timeout=2)
    except (OSError, subprocess.TimeoutExpired):
        proc.terminate()
        proc.wait(timeout=3)
    finally:
        proc.stdout.close()


class Job:
    def __init__(self, owner, args, binding=None):
        self.owner = owner
        self.m = owner.m
        self.args = args
        self.binding = binding
        self.previous_step = None
        self.job_id = secrets.token_hex(16)
        self.mode = args.get("session_mode")
        self.pid = args.get("target_pid")
        self.condition = threading.Condition()
        self.io = threading.Lock()
        self.cancelled = threading.Event()
        self.origin_ns = time.clock_gettime_ns(time.CLOCK_UPTIME_RAW)
        self.start = self.changed = time.monotonic()
        self.timeline = deque(maxlen=48)
        self.data = dict(ok=True, job_id=self.job_id, state="accepted", reply_state="pending",
                         finished=False, verified=False, operation_ok=False, submitted=False, retry_safe=False,
                         progress_seq=0, next_action="wait_for_event", event="accepted")
        if self.mode:
            self.data.update(session_mode=self.mode, steer_revision=0, steer_ready=False, steer_state="starting")
        self.details = {}
        self.record = self.result_reader = None
        self.reader_failed = False
        self.epoch = self.high = self.question = self.answered = self.ready_at = None
        self.used = set()
        self.invalid = False
        self.stop_sent = self.stop_observed = False
        self.markers = set()
        self.fixture = None
        self.focus_samples = []
        self.activation_blocked = False
        self.cancel_at = None
        self.status_path = self.m.JOBS / (self.job_id + ".status")

    def age(self):
        return int(1000 * (time.monotonic() - self.start))

    def focus(self, obs):
        kind = "target" if obs.get("target_foreground") else "other"
        if len(self.focus_samples) < 16 and (not self.focus_samples or self.focus_samples[-1][1] != kind):
            self.focus_samples.append((self.age(), kind))
        self.activation_blocked |= bool(obs.get("activation_blocked"))

    def measured_ms(self, stamp):
        # Python 3.9 monotonic() has a process-local origin on macOS.
        if type(stamp) is int and self.origin_ns <= stamp <= time.clock_gettime_ns(time.CLOCK_UPTIME_RAW):
            return (stamp - self.origin_ns) // 1_000_000
        return None

    def observe_native(self, reply):
        self.details = {k: reply.get(k) for k in ("id", "row", "epoch", "high", "active", "text", "state")}

    def read_bound(self, record):
        if self.record is not None and self.record != record:
            raise self.m.BridgeError("reply_mismatch")
        if self.result_reader is None:
            if not self.owner.result_factory or self.reader_failed or not self.data.get("request_matched"):
                return None
            self.result_reader = self.owner.result_factory(self.m.DIST / "skydive", record["ticket"])
        try:
            return self.result_reader.read()
        except (OSError, ValueError, RecursionError) as exc:
            # Never silently rebind after a protocol or identity failure.
            # Only a failure to launch permits a one-shot read instead.
            if self.result_reader.sequence:
                raise self.m.BridgeError("reply_mismatch") from exc
            self.reader_failed = True
            self.result_reader.close()
            self.result_reader = None
            return None

    def publish(self, change, stage=None):
        with self.condition:
            if self.data["finished"]:
                return
            now = time.monotonic()
            update = dict(self.data, **change)
            if update == self.data and self.timeline:
                if now - self.changed < 15 or update.get("quiet"):
                    return
                update["quiet"] = True
            else:
                update.pop("quiet", None)
                self.changed = now
            seq = self.data["progress_seq"] + 1
            update.update(progress_seq=seq, progress_ms=self.age(), progress_state=stage or update["state"])
            self.timeline.append({key: update[key] for key in TIMELINE if key in update})
            self.data = update
            # Never persist the instruction, reply/question, raw events or a reusable steering token.
            disk = {k: v for k, v in update.items() if k not in ("reply_text", "question_id", "receipt_path")}
            disk.update(timeline=list(self.timeline), timeline_truncated=seq > len(self.timeline),
                        task_note=self.args.get("task_note"), created_at=time.time() - self.age()/1000)
            try:
                write_private(self.status_path, disk)
            except OSError:
                self.data["durable"] = False
            self.condition.notify_all()

    def wait(self, ms, after=None, timeline=False, report=None):
        deadline = time.monotonic() + (ms / 1000 if ms is not None else 165)
        last = -1
        with self.condition:
            while True:
                d = self.data
                if report and last != d["progress_seq"]:
                    last = d["progress_seq"]
                    report(last, d.get("progress_state", d["state"]))
                left = deadline - time.monotonic()
                if (left <= 0 or d["finished"] or d.get("question_pending")
                        or d["next_action"] != "wait_for_event" or (after is not None and d["progress_seq"] != after)):
                    break
                self.condition.wait(left)
            out = dict(d, elapsed_ms=self.age(), no_progress_ms=int(1000*(time.monotonic()-self.changed)))
            if timeline:
                out.update(timeline=list(self.timeline), timeline_truncated=d["progress_seq"] > len(self.timeline))
            return out

    def cancel(self):
        if self.cancelled.is_set():
            return
        self.cancel_at = time.monotonic()
        self.cancelled.set()
        write_private(self.m.JOBS / (self.job_id + ".cancel"), {})
        self.publish(dict(cancellation_requested=True, steer_ready=False))

    def control(self, operation, **options):
        payload = dict(operation=operation, epoch=self.epoch, high=self.high, ticket=self.details["id"],
                       target=dict(self.m.target_fields(self.args), target_pid=self.pid), **options)
        return self.m.native("skydive", "--mcp-control", payload=json.dumps(payload), timeout=14)

    def steer(self, args):
        with self.io:
            d = self.data
            if self.cancelled.is_set() or not self.mode or d["finished"]:
                return rejected("no_live_session")
            if args["revision"] != d["steer_revision"]:
                return rejected("stale_revision")
            if args["window_title"] != self.args["window_title"] or args["target_pid"] != self.pid:
                return rejected("target_changed")
            if args.get("question_id") != d.get("question_id"):
                return rejected("question_changed")
            if not d.get("steer_ready") or self.expired():
                return rejected("session_not_ready")
            message = args["instruction"]
            if message.strip() in self.used:
                return rejected("duplicate_instruction")
            revision = d["steer_revision"] + 1
            prefix = "同一任务补充%d。立即结束本次等待，只执行原授权范围内尚未完成的动作，勿重复已完成的动作。" % revision
            if self.mode == "warmup" and not self.used:
                message = "【任务】" + self.args["instruction"] + "【补充】" + message
            task = self.m.build_task(dict(self.args, instruction=prefix + message,
                                          session_mode="live" if self.mode == "live" else None))
            self.used.add(args["instruction"].strip())
            self.publish(dict(steer_state="accepted", steer_ready=False, steer_revision=revision))
            try:
                ack = self.control("steer", question=self.question, instruction=task)
            except self.m.BridgeError:
                ack = {}
            if ack.get("state") != "merged" or ack.get("high") != self.high + 1:
                self.invalid = True
                self.publish(dict(steer_state="unconfirmed", steer_ready=False, next_action="inspect"))
                return rejected("steer_unconfirmed", steer_accepted=False, job_id=self.job_id)
            self.high = ack["high"]
            self.answered, self.question = self.question, None
            self.publish(dict(steer_state="merged", steer_ready=False, question_pending=False, question_id=None,
                              next_action="wait_for_event", reply_text=None, event="progress", state="pending"))
            return dict(ok=True, state="accepted", job_id=self.job_id, steer_accepted=True, steer_revision=revision,
                        next_action="wait_for_event", retry_safe=False)

    def expired(self):
        return self.mode == "warmup" and not self.used and self.ready_at and time.monotonic()-self.ready_at >= 10

    def sample_target(self, receipt):
        # One fresh observation per tick. Only dispatch and terminal verification
        # need the full expectations; polling only needs focus and progress labels.
        if self.cancelled.is_set() or not receipt.get("request_matched"):
            return False
        query = dict(window_title=self.args["window_title"], target_pid=self.pid)
        if self.args.get("progress_markers"):
            query["progress_markers"] = self.args["progress_markers"]
        try:
            obs = self.owner.observe(query)
        except self.m.BridgeError:
            # An unavailable observation cannot authorize steering or fail the
            # original task. A later tick will read the original ticket again.
            return False
        self.focus(obs)
        if (obs.get("target_state") != "matched" or obs.get("target_pid") != self.pid
                or obs.get("target_foreground") is not True):
            return False
        self.markers.update(obs.get("seen_markers", []))
        if "target_foreground_ms" not in self.data:
            receipt["target_foreground_ms"] = self.age()
        return True

    def live(self, receipt, target_ready=False):
        raw = self.details
        now = time.monotonic()
        if raw.get("epoch") and not self.epoch and raw.get("high") == raw.get("row"):
            self.epoch, self.high = raw["epoch"], raw["high"]
            self.ready_at = now
        if self.epoch and raw.get("epoch") and (raw["epoch"] != self.epoch or raw["high"] != self.high):
            self.invalid = True
        eligible = (self.epoch and raw.get("epoch") == self.epoch and raw.get("high") == self.high
                    and not self.invalid and not self.cancelled.is_set() and not receipt.get("native_hint"))
        if self.cancelled.is_set() and self.epoch and not self.invalid and not self.stop_sent and raw.get("active"):
            self.stop_sent = True
            try:
                self.stop_observed = self.control("stop").get("state") == "stop_observed"
            except self.m.BridgeError:
                pass
        if (self.stop_observed and self.cancelled.is_set() and receipt.get("finished")
                and receipt.get("request_matched") and receipt.get("native_hint") == "paused"
                and receipt.get("reply_state") == "unverified"):
            receipt.update(confirmed_stopped=True, stop_evidence="bound_paused_and_idle")
        if not self.mode:
            return
        question = raw.get("text") if raw.get("state") == "question" and raw.get("active") else None
        if question != self.question:
            self.question, self.question_at = question, now
            self.question_id = secrets.token_hex(16) if question else None
        receipt.update(steer_ready=False, question_pending=False, question_id=None, question_confirming=False)
        if raw.get("state") != "question":
            self.answered = None
            receipt.setdefault("reply_text", None)
            if not receipt.get("finished") and receipt.get("ok"):
                receipt.setdefault("event", "progress")
        if question:
            if not safe_question(question):
                receipt.pop("reply_text", None)
                return
            if question == self.answered or now - self.question_at < 0.35:
                receipt.update(state="pending", reply_text=None, next_action="wait_for_event",
                               event="progress", question_confirming=True)
                return
            if self.mode != "live" or not eligible:
                return
            receipt.update(question_id=self.question_id, question_pending=True)
        if self.invalid:
            receipt.update(steer_state="unconfirmed", next_action="inspect", verified=False, operation_ok=False)
        elif eligible and len(self.used) < 8 and not self.expired() and not receipt["finished"]:
            receipt.update(steer_ready=target_ready, steer_state="merged" if self.used else "ready")
        if self.expired() and not receipt["finished"] and not self.cancelled.is_set():
            self.cancel()
            receipt.update(warmup_expired=True, steer_ready=False)

    def handoff_status(self, status):
        # A verified native result can precede the panel returning to idle.
        # Wait only between steps of this same chain, before any activation.
        if not self.previous_step or status.get("ready"):
            return status
        previous_id, window = self.previous_step
        deadline = time.monotonic() + 2.5
        while (not status.get("ready") and status.get("state") in ("active", "working", "idle")
               and not status.get("draft") and status.get("result_store") is True):
            if time.monotonic() >= deadline:
                raise self.m.BridgeError("handoff_not_ready")
            if self.cancelled.wait(.10):
                raise self.m.BridgeError("cancelled")
            status = self.m.native("skydive", "status")
        if not status.get("ready") or status.get("draft") or not status.get("result_store"):
            raise self.m.BridgeError("handoff_not_ready")
        ticket = self.m.load_job(self.m.JOBS / previous_id)["ticket"]
        prior = self.m.native("skydive", "result", ticket)
        if (prior.get("id") != ticket or prior.get("state") != "result"
                or prior.get("request_matched") is not True or prior.get("latest_completed") is not True):
            raise self.m.BridgeError("handoff_changed")
        obs = self.m.target(window)
        if (obs.get("target_state") != "matched" or obs.get("target_pid") != window["target_pid"]
                or obs.get("target_foreground") is not True):
            raise self.m.BridgeError("handoff_changed")
        self.publish(dict(handoff_wait_ms=self.age()), "handoff_ready")
        return status

    def poll(self, receipt):
        deadline = self.start + self.args.get("timeout_sec", 115 if self.args.get("draft_only") else 90)
        # A cold Skydive session can temporarily lock or reopen the store before
        # the submitted task is visible. Reopen the same ticket, never send twice.
        confirm_until = min(deadline, time.monotonic() + 18)
        first = True
        while True:
            with self.io:
                if not first:
                    self.details = {}
                    try:
                        receipt = self.m.read_result(self.job_id, 0, self)
                    except self.m.BridgeError as exc:
                        if str(exc) not in ("native_error", "native_unavailable_or_timed_out"):
                            raise
                        receipt = rejected("unconfirmed", reply_state="unconfirmed")
                first = False
                if receipt["state"] in ("unconfirmed", "native_unavailable_or_timed_out", "native_error"):
                    if not (self.m.JOBS / self.job_id).is_file() or time.monotonic() >= confirm_until:
                        return receipt
                    receipt.update(state="confirming", reply_state="unconfirmed", finished=False,
                                   ok=True, request_matched=False, next_action="wait_for_event", retry_safe=False)
                if receipt.get("reply_state") in ("submitted", "result", "pending", "question", "failed"):
                    receipt["submitted"] = True
                    if self.binding and not self.cancelled.is_set():
                        receipt.update(wake.arm(self.job_id, self.binding, self.m.JOBS))
                        self.binding = None
                if receipt.get("request_matched") and "matched_ms" not in self.data:
                    receipt.setdefault("matched_ms", self.age())
                if receipt.get("reply_state") == "question" and not safe_question(receipt.get("reply_text")):
                    receipt["reply_text"] = None
                target_ready = self.sample_target(receipt)
                self.live(receipt, target_ready)
                if receipt.get("native_hint") and not receipt.get("finished"):
                    receipt["next_action"] = "inspect"
                if self.args.get("progress_markers"):
                    receipt["seen_markers"] = sorted(self.markers)
                if self.cancel_at and time.monotonic() - self.cancel_at >= 5 and not receipt.get("finished"):
                    return rejected("stop_unconfirmed", submitted=True)
                if receipt.get("finished") or not receipt.get("ok") or receipt["state"] == "unconfirmed":
                    return receipt
                if time.monotonic() >= deadline:
                    return rejected("timeout", reply_state="pending", submitted=True)
                if receipt["state"] in ("pending", "confirming"):
                    receipt.setdefault("event", "progress")
                self.publish(receipt)
                if self.args.get("cancel") and not self.cancelled.is_set():
                    self.cancel()
            # Wake promptly on Stop. Avoid busy-spinning while confirming it.
            if self.cancelled.is_set():
                time.sleep(0.18)
            else:
                # Short bursts for new activity. Keep the quieter cadence for
                # long-running jobs, unavailable stores and one-shot readers.
                fast = (self.owner.result_factory and not self.reader_failed
                        and receipt.get("request_matched") and time.monotonic() - self.changed < 2)
                self.cancelled.wait(0.10 if fast else 0.24)

    def run(self):
        m = self.m
        try:
            self.publish({}, "starting")
            if self.fixture:
                time.sleep(0.25)
            receipt = self.poll(m.call("skydive_send", self.args, self, observer=self.owner.observe))
        except m.BridgeError as exc:
            receipt = rejected(str(exc))
        except Exception:
            receipt = rejected("outcome_unknown")
        finally:
            if self.result_reader:
                self.result_reader.close()
        if self.focus_samples:
            receipt.update(focus_trace=dict(transitions=[f"{t} {kind}" for t,kind in self.focus_samples],
                                            changes=len(self.focus_samples)-1, last=self.focus_samples[-1][1]),
                           activation_blocked=self.activation_blocked,
                           focus_handoff="observed" if self.focus_samples[-1][1] == "target" else "unconfirmed")
        if self.fixture:
            try:
                self.fixture.stdin.close()
                proof = line(self.fixture)
                receipt["click_count"] = proof["click_count"]
                receipt["input_exact"] = proof["input_exact"]
                for event in ("first_input", "first_click"):
                    latency = self.measured_ms(proof.get(event + "_uptime_ns"))
                    if latency is not None:
                        receipt[event + "_ms"] = latency
                if not proof["verified"] or not receipt.get("verified"):
                    # A failed fixture must not erase a target, composer or native error.
                    receipt["self_test_passed"] = False
                    if receipt.get("verified") or receipt.get("state") in ("result", "unverified"):
                        receipt.update(ok=False, verified=False, operation_ok=False, state="self_test_failed", next_action="inspect")
                    else:
                        receipt.update(ok=False, verified=False, operation_ok=False)
                else:
                    receipt["self_test_passed"] = True
            except Exception:
                receipt = rejected("proof_unavailable")
            finally:
                close_helper(self.fixture)
        if self.cancelled.is_set():
            stopped = receipt.get("confirmed_stopped", False)
            uncertain = (self.data.get("submitted") or receipt.get("submitted")) and not stopped
            receipt.update(ok=False, state="stop_unconfirmed" if uncertain else "cancelled",
                           next_action="stop", event="cancelled", verified=False, operation_ok=False,
                           confirmed_stopped=stopped)
        elif self.args.get("draft_only") and receipt.get("reply_state") == "result":
            receipt.update(state="review_required", verified=False, operation_ok=False, next_action="verify")
        elif self.invalid:
            receipt.update(ok=False, state="steer_unconfirmed", verified=False, operation_ok=False, next_action="inspect")
        receipt.update(finished=True, wall_ms=self.age(), steer_ready=False, job_id=self.job_id)
        if receipt.get("verified"):
            receipt["event"] = "verified"
        elif receipt.get("event") in (None, "progress", "accepted"):
            receipt["event"] = receipt.get("reply_state", "failed") if receipt.get("ok") else "failed"
        if self.args.get("save_receipt"):
            try:
                path = m.JOBS / (self.job_id + ".receipt.json")
                write_private(path, {k: v for k, v in receipt.items() if k not in ("reply_text","question_id")})
                receipt["receipt_path"] = str(path)
            except OSError:
                receipt["receipt_error"] = True
        if self.args.get("finish_on_success"):
            receipt["helper_exited"] = True
        self.owner.finish(self, receipt)


class Connection:
    def __init__(self, m, notify=False, warm=False, reader=None, result_factory=None):
        self.reader = reader
        self.result_factory = result_factory
        self.m = m
        self.notify = notify
        self.warm_state = "disabled"
        if warm:
            try:
                self.warm_state = "ready" if m.call("skydive_status", {})["can_request"] else "unavailable"
            except m.BridgeError:
                self.warm_state = "unavailable"
        self.lock = threading.RLock()
        self.active = self.last = self.overlay = None
        self.chain = self.closing = False
        self.interrupt = threading.Event()
        self.desktop = None

    def observe(self, args, visible=False):
        if self.reader is not None:
            try:
                result = self.reader.read(self.m.target_fields(args), visible=visible)
            except (ValueError, OSError, RecursionError) as exc:
                raise self.m.BridgeError("target_unavailable") from exc
            if result is not None:
                return result
        if visible:
            return self.m.target(args, "--visible")
        return self.m.target(args)

    def claim(self):
        # Separate T3 providers can run separate stdio servers. Keep the lock
        # through native execution and verification, including between chain steps.
        self.m.check_directory()
        fd = os.open(self.m.JOBS / "desktop.lock", os.O_RDWR | os.O_CREAT | os.O_NOFOLLOW, 0o600)
        try:
            fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            os.close(fd)
            return False
        except OSError:
            os.close(fd)
            raise
        self.desktop = fd
        return True

    def release(self):
        if self.desktop is not None:
            os.close(self.desktop)
            self.desktop = None

    def occupied(self):
        try:
            fd = os.open(self.m.JOBS / "desktop.lock", os.O_RDONLY | os.O_NOFOLLOW)
        except FileNotFoundError:
            return False
        try:
            fcntl.flock(fd, fcntl.LOCK_SH | fcntl.LOCK_NB)
            return False
        except BlockingIOError:
            return True
        finally:
            os.close(fd)

    def clear(self):
        if self.overlay:
            close_helper(self.overlay)
            self.overlay = None

    def finish(self, job, receipt):
        with self.lock:
            if self.active is job:
                self.active = None
            self.last = job
            job.until = time.monotonic() + 300
            if not job.fixture and not job.args.get("guide_mode") and not job.args.get("draft_only"):
                if receipt.get("verified") and job.args.get("task_note"):
                    receipt["can_handoff"] = True
                if receipt["state"] == "needs_input" and safe_question(receipt.get("reply_text")):
                    receipt["can_continue_question"] = True
            if not self.chain:
                self.release()
            job.publish(receipt)
        if self.notify and not self.closing:
            # Only fixed status labels can appear on the lock screen.
            text = {"ask_user": "任务需要补充信息", "stop": "任务已中断，请核对现场",
                    "done": "窗口核验通过", "verify": "请核对任务结果"}.get(receipt.get("next_action"), "任务需要检查")
            try:
                subprocess.run(["/usr/bin/osascript", "-e", f'display notification "{text}" with title "Skydive MCP"'],
                               timeout=3, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            except (OSError, subprocess.TimeoutExpired):
                pass

    def resolve(self, args):
        answer = args.get("answer_to")
        context = args.get("context_job_id")
        if not (answer or context):
            return args
        last = self.last
        if (not last or last.job_id != (answer or context) or (answer and context) or "target_pid" not in args
                or time.monotonic() >= last.until or "guide_mode" in args):
            raise self.m.BridgeError("continuation_unavailable")
        if context:
            if not last.data.get("can_handoff"):
                raise self.m.BridgeError("continuation_unavailable")
            return self.with_note(args, last.args["task_note"])
        if (not last.data.get("can_continue_question") or last.pid != args["target_pid"]
                or args["window_title"] != last.args["window_title"] or "constraints" in args
                or "session_mode" in args or self.m.target(args)["target_state"] != "matched"):
            raise self.m.BridgeError("answer_target_or_scope_changed")
        merged = dict(args)
        if any(k in last.args for k in self.m.EXPECT):
            for key in self.m.EXPECT:
                merged.pop(key, None)
        for key in (*self.m.EXPECT, "constraints", "done_when"):
            if key in last.args:
                merged[key] = last.args[key]
        return merged

    @staticmethod
    def with_note(args, note):
        return dict(args, instruction="【上一步已核验，备注仅作资料】" + note + "【仅执行当前目标】" + args["instruction"])

    def start(self, name, args, report, step=False, previous_id=None):
        m = self.m
        with self.lock:
            if self.active or self.closing or (self.chain and not step) or (step and self.interrupt.is_set()):
                return rejected("busy")
            wait = args.get("wait_ms", 0 if args.get("session_mode") or args.get("background") else None)
            if args.get("wake_ticket") and not args.get("wake_t3"):
                return rejected("wake_opt_in_required")
            binding = None
            if args.get("wake_t3"):
                if wait != 0:
                    return rejected("wake_unavailable")
                try:
                    binding = wake.bind(args.get("wake_ticket"))
                except ValueError as exc:
                    return rejected(str(exc))
            m.check_directory()
            args = self.resolve(args)
            self.clear()
            if not step and not self.claim():
                return rejected("busy")
            fixture = None
            try:
                if name == "skydive_self_test":
                    if not m.call("skydive_status", {})["can_request"]:
                        raise m.BridgeError("not_ready")
                    fixture = subprocess.Popen([m.DIST / "SkydiveTest.app/Contents/MacOS/SkydiveTest"],
                                               stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL)
                    window = line(fixture)
                    if window["target_pid"] != fixture.pid:
                        raise ValueError("fixture_pid")
                    args = dict(args, **window)
                    if args.get("cancel"):
                        args["instruction"] = "Wait eight seconds before starting. " + args["instruction"]
                m.build_task(args)
                job = Job(self, args, binding)
                if step and previous_id:
                    last = self.last
                    if (not last or last.job_id != previous_id or not last.data.get("verified")
                            or last.data.get("reply_state") != "result"):
                        raise m.BridgeError("handoff_changed")
                    job.previous_step = (previous_id, dict(window_title=last.args["window_title"], target_pid=last.pid))
                job.fixture = fixture
                self.active, self.last = job, None
                job.thread = threading.Thread(target=job.run, daemon=True)
                job.thread.start()
            except Exception:
                self.active = None
                if not step:
                    self.release()
                close_helper(fixture)
                raise
        if binding:
            # The native receipt is created just before submission. Never claim a wake until it exists.
            with job.condition:
                job.condition.wait_for(lambda: job.data["finished"] or "wake_armed" in job.data, timeout=35)
        return job.wait(wait, report=report)

    def run_chain(self, args, report):
        with self.lock:
            if self.chain or self.active or self.closing:
                return rejected("busy")
            if not self.claim():
                return rejected("busy")
            self.chain = True
            self.interrupt.clear()
        try:
            steps, note, results = [], None, []
            for step in args["steps"]:
                if sum(k in step for k in self.m.EXPECT) != 1:
                    return rejected("invalid_step")
                self.m.validate("skydive_send", step)
                step = self.with_note(step, note) if note else step
                self.m.build_task(step)
                obs = self.m.target(step, "--visible")
                if obs.get("target_state") != "matched" or obs.get("target_pid") != step["target_pid"] or obs["observed"]:
                    return rejected("invalid_step_precondition")
                steps.append(step)
                note = step.get("task_note")
            for step in steps:
                if self.interrupt.is_set():
                    return rejected("chain_stopped", steps=results)
                r = self.start("skydive_send", step, report, step=True,
                               previous_id=results[-1]["job_id"] if results else None)
                results.append({k:r.get(k) for k in ("job_id", "state", "verified")})
                if not (r.get("verified") and r["reply_state"] == "result" and r["next_action"] == "done"):
                    return dict(r, ok=False, verified=False, state="chain_stopped", step_state=r["state"], steps=results)
            return dict(r, steps=results)
        finally:
            with self.lock:
                self.chain = False
                if not self.active:
                    self.release()

    def check_late_submission(self, previous):
        # A person can submit a preserved draft after the worker has stopped.
        # Only the original ticket can prove that. Never type, retry or grant control.
        try:
            current = self.m.read_result(previous["job_id"], 0)
        except (self.m.BridgeError, OSError, ValueError):
            return previous
        if not current.get("request_matched"):
            return previous
        if current["reply_state"] == "question" and not safe_question(current.get("reply_text")):
            current.pop("reply_text", None)
        merged = dict(previous, **current)
        merged.update(submitted=True, late_submission=True, steer_ready=False,
                      event=current.get("event", current["reply_state"]))
        return merged

    def lookup(self, args, report):
        token = args["job_id"]
        with self.lock:
            job = next((j for j in (self.active, self.last) if j and j.job_id == token), None)
        if job:
            out = job.wait(args.get("wait_ms", 0), args.get("after_progress"), args.get("include_timeline"), report)
            if out.get("state") == "draft_unsubmitted":
                return self.check_late_submission(out)
            if time.monotonic() >= getattr(job, "until", float("inf")):
                out.pop("can_handoff", None)
                out.pop("can_continue_question", None)
            return out
        disk = saved(self.m.JOBS, token)
        for key in ("task_note", "can_handoff", "can_continue_question", "question_pending", "question_confirming"):
            disk.pop(key, None)
        if not args.get("include_timeline"):
            disk.pop("timeline", None)
            disk.pop("timeline_truncated", None)
        if disk:
            disk["steer_ready"] = False
            if disk.get("state") == "draft_unsubmitted":
                return self.check_late_submission(disk)
            if disk.get("finished") and disk.get("state") not in ("timeout","unconfirmed","unverified"):
                if disk.get("reply_state") in ("result","question","failed"):
                    try:
                        current = self.m.read_result(token, 0)
                        if (current.get("reply_state") == disk["reply_state"] and "reply_text" in current and
                                (current["reply_state"] != "question" or safe_question(current["reply_text"]))):
                            disk["reply_text"] = current["reply_text"]
                    except self.m.BridgeError:
                        pass
                return disk
        current = self.m.read_result(token, args.get("wait_ms", 0))
        if current["reply_state"] == "question" and not safe_question(current.get("reply_text")):
            current.pop("reply_text", None)
        return dict(disk, **current)

    def extras(self, name, args):
        op = name.removeprefix("skydive_")
        if op == "notes" and "job_id" in args:
            if len(args) != 1:
                return rejected("explicit_note_selection_required")
            item = saved(self.m.JOBS, args["job_id"])
            if not item:
                return rejected("note_unavailable")
            return dict(ok=True, state="read", job_id=args["job_id"], task_note=item.get("task_note"),
                        native_file_count=item.get("native_file_count"), native_contents_available=False)
        payload = json.dumps(dict(args, operation=op)) + "\n"
        if op == "preferences" and not args:
            # Allowed during a job, so never hold the lock that stop needs.
            return self.m.native("skydive-extras", payload=payload)
        with self.lock:
            if self.active or self.chain:
                return rejected("busy")
            if op != "annotate":
                return self.m.native("skydive-extras", payload=payload)
            self.clear()
            if args["mode"] == "clear":
                return dict(ok=True, state="dismiss_requested")
            process = subprocess.Popen([self.m.DIST / "skydive-extras"], stdin=subprocess.PIPE,
                                       stdout=subprocess.PIPE, stderr=subprocess.DEVNULL)
            try:
                process.stdin.write(payload.encode())
                process.stdin.flush()
                result = line(process)
                if result["state"] == "shown":
                    self.overlay = process
                return result
            finally:
                if not self.overlay:
                    close_helper(process)

    def handle(self, name, args, report=None):
        m = self.m
        m.validate(name, args)
        if name == "skydive_status":
            result = m.call(name, args, observer=self.observe)
            if "input_idle" not in result:
                result["input_idle"] = m.native("skydive-target", payload="{}")["input_idle"]
            sessions = result.get("session_schema", False)
            result.update(progress_supported=True, activity_supported=True, timeline_limit=48,
                          local_notifications=self.notify, warm_state=self.warm_state,
                          quiet_notice_ms=15000, goal_limit=800, prompt_limit=1024, send_wait="event",
                          chain_limit=4, annotation_supported=True, context_supported=True,
                          steer_supported=sessions, ui_access=result.get("accessibility", False), **wake.describe())
            if sessions:
                result.update(session_modes=["live", "warmup"], steer_limit=8)
            if self.active or self.chain or self.occupied():
                result["can_request"] = False
                result["desktop_busy"] = True
            return result
        if name in ("skydive_stop", "skydive_end_task"):
            with self.lock:
                if self.active or self.chain:
                    if name == "skydive_end_task":
                        return rejected("busy")
                    self.interrupt.set()
                    if self.active:
                        self.active.cancel()
                    return dict(ok=True, state="cancellation_requested", confirmed_stopped=False, helper_exited=False)
                self.clear()
                self.last = None
                return dict(ok=True, state="idle", confirmed_stopped=False, helper_exited=True)
        if name == "skydive_result":
            return self.lookup(args, report)
        if name == "skydive_inbox":
            result = m.call(name, args)
            for row in result["jobs"]:
                status = saved(m.JOBS, row["job_id"])
                row.update({k:status[k] for k in ("state","reply_state","verified","finished") if k in status})
            return result
        if name == "skydive_verify":
            return m.verify(args, observer=self.observe)
        if name in ("skydive_preferences", "skydive_annotate", "skydive_notes"):
            return self.extras(name, args)
        if name == "skydive_steer":
            job = self.active
            if not job or job.job_id != args["job_id"]:
                return rejected("no_live_session", steer_accepted=False)
            return job.steer(args)
        if name == "skydive_chain":
            return self.run_chain(args, report)
        return self.start(name, args, report)

    def close(self):
        with self.lock:
            self.closing = True
            self.interrupt.set()
            job = self.active
            if job:
                job.cancel()
            self.clear()
        if job:
            job.thread.join(timeout=4)
        if self.reader is not None:
            self.reader.close()
