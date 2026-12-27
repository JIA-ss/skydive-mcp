"""Private read-only transports. Reuse the process, never its evidence."""
import json
import socket
import subprocess
import threading
import time


FIELDS = {"target_pid", "target_state", "target_foreground", "observed",
          "matched_indices", "seen_markers", "activation_blocked", "input_idle"}
STATES = {"accessibility_required", "target_unavailable", "target_changed",
          "target_not_unique_or_hidden", "target_not_focused", "matched"}


def validate_observation(obs, query):
    if (not isinstance(obs, dict) or not obs.keys() <= FIELDS
            or not isinstance(obs.get("target_state"), str) or obs["target_state"] not in STATES
            or type(obs.get("target_pid")) is not int
            or type(obs.get("target_foreground")) is not bool or type(obs.get("observed")) is not bool
            or any(type(obs[k]) is not bool for k in ("activation_blocked", "input_idle") if k in obs)):
        raise ValueError("invalid observation")
    pid = obs["target_pid"]
    if obs["target_state"] == "matched":
        if pid <= 0 or query.get("target_pid", pid) != pid:
            raise ValueError("unexpected window owner")
    elif pid or obs["target_foreground"] or obs["observed"]:
        raise ValueError("inconsistent observation")
    for key in ("seen_markers", "matched_indices"):
        values = obs.get(key)
        if (not isinstance(values, list) or any(type(i) is not int or not 1 <= i <= 5 for i in values)
                or sorted(set(values)) != values):
            raise ValueError("invalid observation indices")


class _Reader:
    def __init__(self, path, idle_sec=30, timeout=12):
        self.path = path
        self.idle_sec = idle_sec
        self.timeout = timeout
        self.lock = threading.Lock()
        self.wire = self.process = self.timer = None
        self.closed = False
        self.sequence = 0
        self.last = 0.0

    def _start(self):
        wire, child = socket.socketpair()
        try:
            with child:
                self.process = subprocess.Popen([self.path, self.flag], stdin=child, stdout=child,
                                                stderr=subprocess.DEVNULL)
        except BaseException:
            wire.close()
            raise
        self.wire = wire
        self.last = time.monotonic()
        self._expire_later(self.idle_sec)

    def _expire_later(self, delay):
        self.timer = threading.Timer(delay, self._expire)
        self.timer.daemon = True
        self.timer.start()

    def _expire(self):
        with self.lock:
            if self.timer is not threading.current_thread():
                return
            left = self.idle_sec - (time.monotonic() - self.last)
            if left <= 0:
                self._stop()
            else:
                self._expire_later(left)

    def _stop(self):
        if self.timer:
            self.timer.cancel()
            self.timer = None
        if self.wire:
            self.wire.close()
            self.wire = None
        if self.process:
            try:
                self.process.wait(timeout=.25)
            except subprocess.TimeoutExpired:
                self.process.terminate()
                self.process.wait(timeout=2)
            self.process = None

    def close(self):
        with self.lock:
            self.closed = True
            self._stop()

    def _exchange(self, **body):
        # If another caller is using the pipe, let this caller run an independent read.
        if not self.lock.acquire(blocking=False):
            return None
        try:
            if self.closed:
                raise OSError("reader closed")
            if self.process and self.process.poll() is not None:
                self._stop()
            if not self.process:
                if self.sequence and not self.restart:
                    raise ValueError("bound reader disconnected")
                self._start()
            self.sequence += 1
            deadline = time.monotonic() + self.timeout
            body["serial"] = self.sequence
            self.wire.settimeout(self.timeout)
            self.wire.sendall(json.dumps(body).encode()+b"\n")
            data = bytearray()
            while len(data) < self.limit and not data.endswith(b"\n"):
                self.wire.settimeout(max(0, deadline - time.monotonic()))
                part = self.wire.recv(self.limit-len(data))
                if not part:
                    raise ValueError("reader disconnected")
                data.extend(part)
            if not data.endswith(b"\n"):
                raise ValueError("oversized observation")
            reply = json.loads(data)
            if (not isinstance(reply, dict) or type(reply.get("serial")) is not int
                    or reply["serial"] != self.sequence):
                raise ValueError("wrong observation")
            obs = reply.get("observation")
            self.validate(obs, body)
            self.last = time.monotonic()
            return obs
        except (ValueError, OSError, RecursionError):
            self._stop()
            raise
        finally:
            self.lock.release()


class WindowReader(_Reader):
    flag = "--observe"
    limit = 4096
    restart = True

    def read(self, query, visible=False):
        return self._exchange(query=query, visible=visible)

    def validate(self, obs, body):
        validate_observation(obs, body["query"])


class ResultReader(_Reader):
    flag = "--observe-result"
    limit = 160 * 1024  # A title can contain 64 KiB of JSON-escaped text.
    restart = False

    def __init__(self, path, ticket):
        super().__init__(path)
        self.ticket = ticket

    def read(self):
        return self._exchange(ticket=self.ticket)

    def validate(self, obs, body):
        if obs == {"id": self.ticket, "state": "unconfirmed", "request_matched": False}:
            return
        if (not isinstance(obs, dict) or obs.get("id") != self.ticket
                or obs.get("request_matched") is not True
                or obs.get("state") not in ("pending", "question", "takeover", "result", "failed", "unverified")
                or type(obs.get("active")) is not bool
                or ("text" in obs and not isinstance(obs["text"], str))):
            raise ValueError("invalid result")
