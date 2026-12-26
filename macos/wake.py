"""macOS T3 Code wake-up helper for Skydive MCP. Python 3.9+ stdlib only.

Only the host environment can select a destination. An MCP request cannot
choose a thread, executable, message text, or an answer to a pending question.

Public API:
  describe() -> dict
  prepare() -> dict
  bind(ticket: str | None = None) -> dict   (raises ValueError(stable_code))
  arm(job_id: str, binding: dict, jobs_dir: Path) -> dict
  worker(job_id: str, jobs_dir: Path) -> int
  check_ticket(ticket: str) -> bool
  arm_existing(job_id: str, jobs_dir: Path) -> dict
"""
from __future__ import annotations

import base64
import errno
import fcntl
import hmac
import json
import math
import os
from pathlib import Path
import re
import secrets
import select
import socket
import stat
import struct
import subprocess
import sys
import time
import threading
from typing import Any, Callable, Dict, Optional, Tuple

JOB_RE = re.compile(r"^[0-9a-f]{32}$")
HEX32_RE = re.compile(r"^[0-9a-f]{32}$")
TICKET_RE = re.compile(r"^([1-9][0-9]{0,10})\.([0-9a-f]{32})$")
UUID_RE = re.compile(
    r"^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$"
)
PREFIXED_THREAD_RE = re.compile(r"^thread:[A-Za-z0-9._:%-]{1,248}$")
ZERO_ID = "0" * 32
NIL_UUID = "00000000-0000-0000-0000-000000000000"

MAX_TICKET_LEN = 44
MAX_RUN_ID_LEN = 256
MAX_JSON_BYTES = 1_048_576
MAX_STATUS_BYTES = 65_536
MAX_BIND_BYTES = 8_192
MAX_IPC_LINE = 4_096
MAX_UNIX_PATH_BYTES = 103

CLI_TIMEOUT_SEC = 6.0
TICKET_TTL_SEC = 60.0
DIRECT_BIND_TTL_SEC = 60.0
CLAIM_TTL_SEC = 60.0
READY_TIMEOUT_SEC = 3.5
IPC_TIMEOUT_SEC = 1.5
WATCH_TIMEOUT_SEC = 180.0
MAX_JOB_AGE_ARM_SEC = 180.0
MAX_JOB_AGE_WATCH_SEC = 240.0

POLL_MISSING_SEC = 0.30
POLL_PENDING_SEC = 0.45
POLL_WAIT_TURN_SEC = 1.50

_SOL_LOCAL = 0
_LOCAL_PEERCRED = getattr(socket, "LOCAL_PEERCRED", 1)
_LOCAL_PEERPID = getattr(socket, "LOCAL_PEERPID", 2)

# Short per-user directory so AF_UNIX sun_path stays well under macOS's 104-byte limit.
SOCKET_DIR = Path("/tmp") / f"sdw-{os.getuid()}" if hasattr(os, "getuid") else Path("/tmp/sdw")

_SUPPRESSED_STATES = frozenset(("cancelled", "cancelled_before_send", "manual_takeover"))
_SEND_STATES = frozenset(("completed", "idle"))
_CONTROL_RE = re.compile(r"[\x00-\x1f\x7f]")


def _platform_supported() -> bool:
    return sys.platform == "darwin"


def expected_cli() -> Path:
    return Path.home() / ".t3" / "bin" / "t3"


def _valid_thread_id(value: Any) -> Optional[str]:
    if not isinstance(value, str) or not value or _CONTROL_RE.search(value):
        return None
    if UUID_RE.match(value):
        return None if value.lower() == NIL_UUID else value
    if PREFIXED_THREAD_RE.match(value):
        return value
    return None


def _valid_run_id(value: Any) -> bool:
    return (
        isinstance(value, str)
        and 0 < len(value) <= MAX_RUN_ID_LEN
        and not _CONTROL_RE.search(value)
        and not value.startswith("-")
        and not any(ch.isspace() for ch in value)
    )


def _valid_job_id(value: Any) -> bool:
    return isinstance(value, str) and bool(JOB_RE.match(value))


def _valid_ticket(value: Any) -> Optional[Tuple[int, str]]:
    if not isinstance(value, str) or len(value) > MAX_TICKET_LEN:
        return None
    m = TICKET_RE.match(value)
    if not m:
        return None
    pid = int(m.group(1))
    if pid <= 0 or pid > 2_147_483_647:
        return None
    return pid, m.group(2)


def _validate_cli_path(raw: Any) -> Optional[Path]:
    if not isinstance(raw, str) or not raw or _CONTROL_RE.search(raw):
        return None
    if not os.path.isabs(raw):
        return None
    expected = expected_cli()
    if os.path.normpath(raw) != os.path.normpath(str(expected)):
        return None
    try:
        st = expected.stat()
    except OSError:
        return None
    if not stat.S_ISREG(st.st_mode):
        return None
    if hasattr(os, "getuid") and st.st_uid not in (os.getuid(), 0):
        return None
    if st.st_mode & 0o002:
        return None
    if not os.access(expected, os.X_OK):
        return None
    return expected


def _env_target() -> Optional[Tuple[Path, str]]:
    if not _platform_supported():
        return None
    cli = _validate_cli_path(os.environ.get("T3CODE_CLI_PATH"))
    tid = _valid_thread_id(os.environ.get("T3CODE_THREAD_ID"))
    if cli is None or tid is None:
        return None
    return cli, tid


def _check_private_dir(path: Path) -> bool:
    try:
        if not path.is_absolute():
            return False
        st = os.lstat(path)
    except OSError:
        return False
    return (
        stat.S_ISDIR(st.st_mode)
        and st.st_uid == os.getuid()
        and (st.st_mode & 0o077) == 0
    )


def _ensure_socket_dir() -> Path:
    sock_dir = SOCKET_DIR
    try:
        sock_dir.mkdir(mode=0o700, parents=True, exist_ok=True)
    except OSError as exc:
        raise ValueError("wake_unavailable") from exc
    if not _check_private_dir(sock_dir):
        raise ValueError("wake_unavailable")
    return sock_dir


def _check_private_file_fd(fd: int, max_bytes: int) -> bool:
    try:
        st = os.fstat(fd)
    except OSError:
        return False
    return (
        stat.S_ISREG(st.st_mode)
        and st.st_uid == os.getuid()
        and (st.st_mode & 0o077) == 0
        and st.st_nlink == 1
        and st.st_size <= max_bytes
    )


def _check_private_file(path: Path, max_bytes: int = MAX_STATUS_BYTES) -> bool:
    try:
        st = os.lstat(path)
    except OSError:
        return False
    return (
        stat.S_ISREG(st.st_mode)
        and st.st_uid == os.getuid()
        and (st.st_mode & 0o077) == 0
        and st.st_nlink == 1
        and st.st_size <= max_bytes
    )


def _read_private_json(path: Path, max_bytes: int) -> Optional[Dict[str, Any]]:
    fd = -1
    try:
        fd = os.open(str(path), os.O_RDONLY | os.O_NOFOLLOW)
        if not _check_private_file_fd(fd, max_bytes):
            return None
        chunks = []
        total = 0
        while True:
            data = os.read(fd, 8192)
            if not data:
                break
            total += len(data)
            if total > max_bytes:
                return None
            chunks.append(data)
        obj = json.loads(b"".join(chunks).decode("utf-8"))
        return obj if isinstance(obj, dict) else None
    except (OSError, ValueError, UnicodeDecodeError):
        return None
    finally:
        if fd >= 0:
            os.close(fd)


def _job_age_sec(jobs_dir: Path, job_id: str, status: Optional[Dict[str, Any]] = None) -> Optional[float]:
    try:
        st = os.lstat(jobs_dir / job_id)
    except OSError:
        return None
    created = float(st.st_mtime)
    if isinstance(status, dict):
        raw_created = status.get("created_at")
        if isinstance(raw_created, (int, float)) and not isinstance(raw_created, bool):
            if math.isfinite(raw_created) and raw_created > 0:
                created = min(created, float(raw_created))
    return time.time() - created


def _read_status(jobs_dir: Path, job_id: str) -> Tuple[str, Optional[Dict[str, Any]]]:
    """Return ('missing', None), ('ok', dict), or ('invalid', None)."""
    path = jobs_dir / (job_id + ".status")
    try:
        os.lstat(path)
    except FileNotFoundError:
        return "missing", None
    except OSError:
        return "invalid", None
    data = _read_private_json(path, MAX_STATUS_BYTES)
    if data is None:
        return "invalid", None
    if "job_id" in data and data.get("job_id") != job_id:
        return "invalid", None
    return "ok", data


def _run_cli(cli: Path, thread_id: str, message: Optional[str] = None) -> Any:
    """Invoke pinned T3 CLI without shell.

    message=None returns parsed thread dict (or None).
    message=str returns bool indicating exit code 0 (never retried).
    """
    if message is None:
        argv = [str(cli), "thread", "show", thread_id, "--messages", "0", "--json"]
        stdin_arg: Any = subprocess.DEVNULL
        input_arg: Optional[str] = None
    else:
        argv = [str(cli), "thread", "send", thread_id, "-", "--json"]
        stdin_arg = None
        input_arg = message + "\n"
    try:
        proc = subprocess.run(
            argv,
            cwd=str(cli.parent),
            stdin=stdin_arg,
            input=input_arg,
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            timeout=CLI_TIMEOUT_SEC,
            shell=False,
            check=False,
        )
    except (OSError, subprocess.TimeoutExpired):
        return None if message is None else False
    if proc.returncode != 0:
        return None if message is None else False
    if message is not None:
        return True
    if proc.stdout is None or len(proc.stdout) > MAX_JSON_BYTES:
        return None
    try:
        payload = json.loads(proc.stdout)
    except ValueError:
        return None
    if not isinstance(payload, dict):
        return None
    thread = payload.get("thread")
    return thread if isinstance(thread, dict) else None


def decide(thread: Optional[Dict[str, Any]], thread_id: str, origin_run_id: str) -> str:
    """Return 'wait', 'send', or 'skip' matching src/Wake.cs Decide()."""
    if not isinstance(thread, dict) or not _valid_run_id(origin_run_id):
        return "skip"
    if thread.get("threadId") != thread_id or thread.get("latestRunId") != origin_run_id:
        return "skip"
    if (
        thread.get("settled") is not False
        or thread.get("archived") is not False
        or thread.get("snoozed") is not False
    ):
        return "skip"
    pending = thread.get("pendingRequestCount")
    if type(pending) is not int or pending != 0:
        return "skip"
    status = thread.get("status")
    active_run = thread.get("activeRunId")
    if status == "running" and active_run == origin_run_id:
        return "wait"
    if status in _SEND_STATES and active_run is None:
        return "send"
    return "skip"


def is_suppressed(status: Optional[Dict[str, Any]]) -> bool:
    if not isinstance(status, dict):
        return False
    state = status.get("state")
    return (
        state in _SUPPRESSED_STATES
        or status.get("cancellation_requested") is True
        or status.get("event") == "takeover"
        or status.get("reply_state") == "takeover"
        or status.get("next_action") == "stop"
    )


def is_event(status: Optional[Dict[str, Any]]) -> bool:
    if not isinstance(status, dict) or is_suppressed(status):
        return False
    return (
        status.get("finished") is True
        or status.get("reply_state") == "question"
        or status.get("event") == "question"
        or status.get("question_pending") is True
        or status.get("reply_state") == "failed"
        or status.get("state") == "failed"
    )


def build_message(job_id: str) -> str:
    """Minimal redacted notification containing only job_id."""
    if not _valid_job_id(job_id) or job_id == ZERO_ID:
        raise ValueError("wake_invalid_job")
    return (
        f"Skydive MCP event for job {job_id}. "
        "Read skydive_result for this job only. "
        "Report the outcome or relay its question. "
        "Do not repeat or resume any desktop action."
    )


def _claim_wake_once(jobs_dir: Path, job_id: str) -> bool:
    path = jobs_dir / (job_id + ".wake")
    flags = os.O_WRONLY | os.O_CREAT | os.O_EXCL
    if hasattr(os, "O_NOFOLLOW"):
        flags |= os.O_NOFOLLOW
    try:
        fd = os.open(str(path), flags, 0o600)
    except OSError as exc:
        if exc.errno in (errno.EEXIST, errno.ELOOP):
            return False
        raise
    os.close(fd)
    return True


def _deliver_once(
    job_id: str,
    jobs_dir: Path,
    thread_id: str,
    origin_run_id: str,
    inspect: Callable[[], Optional[Dict[str, Any]]],
    send: Callable[[str], bool],
) -> bool:
    if not _valid_job_id(job_id) or job_id == ZERO_ID:
        return False
    wake_path = jobs_dir / (job_id + ".wake")
    if os.path.lexists(wake_path):
        return False
    if decide(inspect(), thread_id, origin_run_id) != "send":
        return False
    # Claim exactly once before delivery. An ambiguous CLI response cannot
    # be retried, even on a new connection or after process termination.
    if not _claim_wake_once(jobs_dir, job_id):
        return False
    send(build_message(job_id))
    return True


def _watch_loop(
    job_id: str,
    jobs_dir: Path,
    cli: Path,
    thread_id: str,
    origin_run_id: str,
    *,
    timeout_sec: float = WATCH_TIMEOUT_SEC,
    sleep_fn: Callable[[float], None] = time.sleep,
    clock_fn: Callable[[], float] = time.monotonic,
    cli_fn: Optional[Callable[[Path, str, Optional[str]], Any]] = None,
) -> str:
    """Poll status and thread state until delivery, suppression, skip, or timeout."""
    if not _valid_job_id(job_id) or job_id == ZERO_ID or not _valid_run_id(origin_run_id):
        return "invalid"
    if not _check_private_dir(jobs_dir):
        return "invalid"
    invoke = cli_fn or _run_cli
    deadline = clock_fn() + timeout_sec
    while clock_fn() < deadline:
        if os.path.lexists(jobs_dir / (job_id + ".wake")):
            return "already_sent"
        st_kind, status = _read_status(jobs_dir, job_id)
        if st_kind == "invalid":
            return "invalid"
        age = _job_age_sec(jobs_dir, job_id, status)
        if age is None:
            return "invalid"
        if age > MAX_JOB_AGE_WATCH_SEC:
            return "expired"
        if st_kind == "missing":
            sleep_fn(POLL_MISSING_SEC)
            continue
        if is_suppressed(status):
            return "suppressed"
        if not is_event(status):
            sleep_fn(POLL_PENDING_SEC)
            continue
        action = decide(invoke(cli, thread_id, None), thread_id, origin_run_id)
        if action == "skip":
            return "skipped"
        if action == "wait":
            sleep_fn(POLL_WAIT_TURN_SEC)
            continue

        def _recheck() -> Optional[Dict[str, Any]]:
            # A stop, takeover, or resolved question may have arrived during
            # the two host status checks.
            current = invoke(cli, thread_id, None)
            kind, fresh = _read_status(jobs_dir, job_id)
            if kind != "ok" or not is_event(fresh):
                return None
            return current

        delivered = _deliver_once(
            job_id,
            jobs_dir,
            thread_id,
            origin_run_id,
            _recheck,
            lambda text: bool(invoke(cli, thread_id, text)),
        )
        return "sent" if delivered else "skipped"
    return "timeout"


def _verify_peer(conn: socket.socket, expected_pid: Optional[int] = None) -> bool:
    if sys.platform != "darwin":
        return False
    try:
        cred = conn.getsockopt(_SOL_LOCAL, _LOCAL_PEERCRED, 76)
        if len(cred) < 8:
            return False
        version, uid = struct.unpack_from("=II", cred, 0)
        if version != 0 or uid != os.getuid():
            return False
        if expected_pid is not None:
            pid_raw = conn.getsockopt(_SOL_LOCAL, _LOCAL_PEERPID, 4)
            if len(pid_raw) < 4:
                return False
            peer_pid = struct.unpack("=i", pid_raw)[0]
            if peer_pid != expected_pid:
                return False
        return True
    except OSError:
        return False


def _recv_line(sock: socket.socket, limit: int = MAX_IPC_LINE) -> Optional[str]:
    buf = bytearray()
    while len(buf) < limit:
        try:
            chunk = sock.recv(min(512, limit - len(buf)))
        except OSError:
            return None
        if not chunk:
            break
        nl = chunk.find(b"\n")
        if nl >= 0:
            buf.extend(chunk[:nl])
            try:
                return buf.decode("ascii")
            except UnicodeDecodeError:
                return None
        buf.extend(chunk)
    return None


def _send_line(sock: socket.socket, text: str) -> bool:
    try:
        sock.sendall((text + "\n").encode("ascii"))
        return True
    except OSError:
        return False


def _ipc_exchange(ticket: str, line: str, timeout: float = IPC_TIMEOUT_SEC) -> Tuple[bool, str]:
    parsed = _valid_ticket(ticket)
    if parsed is None:
        return False, "wake_ticket_invalid"
    pid, nonce = parsed
    sock_dir = SOCKET_DIR
    if not _check_private_dir(sock_dir):
        return False, "wake_ticket_invalid"
    sock_path = sock_dir / f"{nonce}.s"
    if len(str(sock_path).encode("utf-8")) > MAX_UNIX_PATH_BYTES:
        return False, "wake_ticket_invalid"
    try:
        st = os.lstat(sock_path)
    except OSError:
        return False, "wake_ticket_invalid"
    if not stat.S_ISSOCK(st.st_mode) or st.st_uid != os.getuid() or (st.st_mode & 0o077) != 0:
        return False, "wake_ticket_invalid"
    sock = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
    try:
        sock.settimeout(timeout)
        sock.connect(str(sock_path))
        if not _verify_peer(sock, expected_pid=pid):
            return False, "wake_ticket_invalid"
        if not _send_line(sock, line):
            return False, "wake_ticket_invalid"
        reply = _recv_line(sock)
        if not reply:
            return False, "wake_ticket_invalid"
        if reply == "OK":
            return True, "ok"
        if reply.startswith("ERR "):
            code = reply[4:].strip()
            if re.match(r"^[a-z0-9_]{1,64}$", code):
                return False, code
        return False, "wake_ticket_invalid"
    except OSError:
        return False, "wake_ticket_invalid"
    finally:
        sock.close()


def _validate_job_for_arm(jobs_dir: Path, job_id: str) -> Optional[str]:
    if not _valid_job_id(job_id) or job_id == ZERO_ID:
        return "wake_invalid_job"
    if not _check_private_dir(jobs_dir):
        return "wake_invalid_job"
    if not _check_private_file(jobs_dir / job_id, MAX_BIND_BYTES):
        return "wake_invalid_job"
    if os.path.lexists(jobs_dir / (job_id + ".wake")):
        return "wake_already_sent"
    st_kind, status = _read_status(jobs_dir, job_id)
    if st_kind == "invalid":
        return "wake_status_invalid"
    age = _job_age_sec(jobs_dir, job_id, status)
    if age is None:
        return "wake_invalid_job"
    if age > MAX_JOB_AGE_ARM_SEC:
        return "wake_job_expired"
    if st_kind == "ok" and is_suppressed(status):
        return "wake_suppressed"
    return None


def _main_script_path() -> Path:
    return Path(__file__).resolve().parent.parent / "skydive_mcp.py"


def _spawn_worker(job_id: str, jobs_dir: Path) -> bool:
    script = _main_script_path()
    if not script.is_file():
        return False
    try:
        proc = subprocess.Popen(
            [sys.executable, "-I", "-B", str(script), "--wake-worker", job_id],
            cwd=str(jobs_dir),
            stdin=subprocess.DEVNULL,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
            start_new_session=True,
            close_fds=True,
        )
        threading.Thread(target=proc.wait, daemon=True).start()
        return True
    except OSError:
        return False


def _spawn_receiver(payload: Dict[str, Any], cwd: Path) -> Tuple[Optional[int], bool]:
    """Spawn detached receiver passing binding only via stdin pipe (never argv)."""
    proc: Optional[subprocess.Popen] = None
    try:
        proc = subprocess.Popen(
            [sys.executable, "-I", "-B", str(Path(__file__).resolve()), "--receive"],
            cwd=str(cwd),
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.DEVNULL,
            start_new_session=True,
            close_fds=True,
        )
        raw = (json.dumps(payload) + "\n").encode("utf-8")
        assert proc.stdin is not None and proc.stdout is not None
        proc.stdin.write(raw)
        proc.stdin.flush()
        proc.stdin.close()
        deadline = time.monotonic() + READY_TIMEOUT_SEC
        buf = bytearray()
        while time.monotonic() < deadline and len(buf) < 64:
            remaining = max(0.0, deadline - time.monotonic())
            readable, _, _ = select.select([proc.stdout], [], [], remaining)
            if not readable:
                break
            chunk = os.read(proc.stdout.fileno(), 64)
            if not chunk:
                break
            buf.extend(chunk)
            if b"\n" in buf:
                break
        proc.stdout.close()
        if buf.split(b"\n", 1)[0] == b"READY":
            threading.Thread(target=proc.wait, daemon=True).start()
            return proc.pid, True
    except OSError:
        pass
    if proc is not None:
        try:
            if proc.stdin and not proc.stdin.closed:
                proc.stdin.close()
        except OSError:
            pass
        try:
            if proc.stdout and not proc.stdout.closed:
                proc.stdout.close()
        except OSError:
            pass
        try:
            proc.terminate()
        except OSError:
            pass
    return None, False


def _serve_receiver(
    nonce: str,
    sock_path: Path,
    cli: Path,
    thread_id: str,
    origin_run_id: str,
    *,
    ready_cb: Optional[Callable[[], None]] = None,
    cli_fn: Optional[Callable[[Path, str, Optional[str]], Any]] = None,
    sleep_fn: Callable[[float], None] = time.sleep,
    clock_fn: Callable[[], float] = time.monotonic,
    ticket_ttl_sec: float = TICKET_TTL_SEC,
    claim_ttl_sec: float = CLAIM_TTL_SEC,
    watch_timeout_sec: float = WATCH_TIMEOUT_SEC,
) -> int:
    invoke = cli_fn or _run_cli
    if not HEX32_RE.match(nonce) or not _valid_run_id(origin_run_id):
        return 4
    if not _check_private_dir(sock_path.parent) or sock_path.name != f"{nonce}.s":
        return 4
    if len(str(sock_path).encode("utf-8")) > MAX_UNIX_PATH_BYTES:
        return 4
    old_umask = os.umask(0o077)
    server = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
    bound = False
    handoff: Optional[Tuple[str, Path]] = None
    try:
        server.bind(str(sock_path))
        bound = True
        os.chmod(sock_path, 0o600)
        server.listen(4)
        if ready_cb is not None:
            ready_cb()
        deadline = clock_fn() + ticket_ttl_sec
        claim_token: Optional[str] = None
        while clock_fn() < deadline:
            remaining = max(0.05, min(0.5, deadline - clock_fn()))
            server.settimeout(remaining)
            try:
                conn, _ = server.accept()
            except socket.timeout:
                continue
            except OSError:
                break
            try:
                conn.settimeout(IPC_TIMEOUT_SEC)
                if not _verify_peer(conn):
                    continue
                line = _recv_line(conn)
                if not line:
                    continue
                parts = line.split(" ")
                if claim_token is None:
                    if len(parts) != 3 or parts[0] != "CHECK" or parts[1] != nonce or not HEX32_RE.match(parts[2]):
                        _send_line(conn, "ERR wake_ticket_invalid")
                        continue
                    # Claim immediately before calling CLI so concurrent checks cannot race.
                    claim_token = parts[2]
                    if decide(invoke(cli, thread_id, None), thread_id, origin_run_id) != "wait":
                        _send_line(conn, "ERR wake_ticket_invalid")
                        return 4
                    deadline = clock_fn() + claim_ttl_sec
                    _send_line(conn, "OK")
                else:
                    if parts[0] == "CANCEL" and len(parts) == 2 and hmac.compare_digest(parts[1], claim_token):
                        _send_line(conn, "OK")
                        return 0
                    if parts[0] != "ARM" or len(parts) != 4 or not hmac.compare_digest(parts[1], claim_token):
                        _send_line(conn, "ERR wake_ticket_invalid")
                        continue
                    job_id = parts[2]
                    if job_id == ZERO_ID:
                        _send_line(conn, "OK")
                        return 0
                    try:
                        decoded = base64.urlsafe_b64decode(parts[3].encode("ascii")).decode("utf-8")
                    except (ValueError, UnicodeDecodeError):
                        _send_line(conn, "ERR wake_invalid_job")
                        return 4
                    jobs_dir = Path(decoded)
                    err = _validate_job_for_arm(jobs_dir, job_id)
                    if err is not None:
                        _send_line(conn, "ERR " + err)
                        return 4
                    if decide(invoke(cli, thread_id, None), thread_id, origin_run_id) != "wait":
                        _send_line(conn, "ERR wake_ticket_invalid")
                        return 4
                    if not _send_line(conn, "OK"):
                        return 5
                    handoff = (job_id, jobs_dir)
                    break
            finally:
                conn.close()
    finally:
        server.close()
        os.umask(old_umask)
        if bound:
            try:
                sock_path.unlink()
            except OSError:
                pass
    if handoff is not None:
        _watch_loop(
            handoff[0],
            handoff[1],
            cli,
            thread_id,
            origin_run_id,
            timeout_sec=watch_timeout_sec,
            sleep_fn=sleep_fn,
            clock_fn=clock_fn,
            cli_fn=cli_fn,
        )
    return 0


def _receiver_main() -> int:
    os.umask(0o077)
    raw = sys.stdin.buffer.readline(MAX_BIND_BYTES + 1)
    if not raw or len(raw) > MAX_BIND_BYTES:
        return 4
    try:
        payload = json.loads(raw.decode("utf-8"))
    except (ValueError, UnicodeDecodeError):
        return 4
    if not isinstance(payload, dict):
        return 4
    nonce = payload.get("nonce")
    sock_raw = payload.get("sock_path")
    cli_raw = payload.get("cli_path")
    tid = _valid_thread_id(payload.get("thread_id"))
    origin = payload.get("origin_run_id")
    cli = _validate_cli_path(cli_raw)
    if not isinstance(nonce, str) or not HEX32_RE.match(nonce):
        return 4
    if not isinstance(sock_raw, str) or not os.path.isabs(sock_raw):
        return 4
    if cli is None or tid is None or not _valid_run_id(origin):
        return 4
    assert isinstance(origin, str)

    def _signal_ready() -> None:
        sys.stdout.buffer.write(b"READY\n")
        sys.stdout.buffer.flush()
        devnull = os.open(os.devnull, os.O_RDWR)
        try:
            for fd in (0, 1, 2):
                os.dup2(devnull, fd)
        finally:
            os.close(devnull)

    return _serve_receiver(nonce, Path(sock_raw), cli, tid, origin, ready_cb=_signal_ready)


def _fresh_timestamp(raw: Any, ttl_sec: float) -> bool:
    if not isinstance(raw, (int, float)) or isinstance(raw, bool) or not math.isfinite(raw):
        return False
    age = time.time() - float(raw)
    return -5.0 <= age <= ttl_sec


def describe() -> Dict[str, Any]:
    """Return non-sensitive wake capability fields for skydive_status."""
    return {
        "wake_t3_available": _env_target() is not None,
        "wake_ticket_supported": _platform_supported(),
    }


def bind(ticket: Optional[str] = None) -> Dict[str, Any]:
    """Validate and bind the originating T3 turn before dispatching a job.

    Raises ValueError(stable_code) on any error. Never returns raw content.
    Direct bindings (ticket=None) hold host target metadata for arm() only and
    must never be returned to an MCP client. Ticket bindings contain only the
    opaque ticket reference and single-use claim token.
    """
    if not _platform_supported():
        raise ValueError("wake_unavailable")
    if ticket is not None:
        if _valid_ticket(ticket) is None:
            raise ValueError("wake_ticket_invalid")
        claim = secrets.token_hex(16)
        ok, code = _ipc_exchange(ticket, f"CHECK {ticket.split('.')[1]} {claim}")
        if not ok:
            raise ValueError("wake_ticket_invalid" if code == "wake_ticket_invalid" else code)
        return {
            "mode": "ticket",
            "ticket": ticket,
            "claim": claim,
            "created_at": time.time(),
        }
    target = _env_target()
    if target is None:
        raise ValueError("wake_unavailable")
    cli, thread_id = target
    thread = _run_cli(cli, thread_id, None)
    run_id = thread.get("activeRunId") if isinstance(thread, dict) else None
    if not _valid_run_id(run_id) or decide(thread, thread_id, run_id) != "wait":
        raise ValueError("wake_binding_failed")
    return {
        "mode": "direct",
        "cli_path": str(cli),
        "thread_id": thread_id,
        "origin_run_id": run_id,
        "created_at": time.time(),
    }


def prepare() -> Dict[str, Any]:
    """Prepare a single-use cross-process wake ticket in the originating T3 shell."""
    try:
        binding = bind(None)
        sock_dir = _ensure_socket_dir()
    except ValueError as exc:
        return {"ok": False, "state": str(exc)}
    nonce = secrets.token_hex(16)
    sock_path = sock_dir / f"{nonce}.s"
    if len(str(sock_path).encode("utf-8")) > MAX_UNIX_PATH_BYTES:
        return {"ok": False, "state": "wake_unavailable"}
    payload = {
        "nonce": nonce,
        "sock_path": str(sock_path),
        "cli_path": binding["cli_path"],
        "thread_id": binding["thread_id"],
        "origin_run_id": binding["origin_run_id"],
    }
    pid, ready = _spawn_receiver(payload, sock_dir)
    if not ready or pid is None:
        return {"ok": False, "state": "wake_start_failed"}
    ticket = f"{pid}.{nonce}"
    if len(ticket) > MAX_TICKET_LEN:
        return {"ok": False, "state": "wake_start_failed"}
    return {"ok": True, "ticket": ticket, "expires_in_sec": int(TICKET_TTL_SEC)}


def check_ticket(ticket: str) -> bool:
    """Consume and cancel a prepared ticket without sending any message."""
    try:
        binding = bind(ticket)
    except ValueError:
        return False
    ok, _ = _ipc_exchange(binding["ticket"], f"CANCEL {binding['claim']}")
    return ok


def arm(job_id: str, binding: Dict[str, Any], jobs_dir: Path) -> Dict[str, Any]:
    """Arm wake delivery once the job receipt exists in jobs_dir.

    Returns caller-safe status fields only. Never raises on wake errors.
    """
    if not _platform_supported():
        return {"wake_armed": False, "wake_state": "wake_unavailable"}
    if not isinstance(binding, dict):
        return {"wake_armed": False, "wake_state": "wake_invalid_binding"}
    if not isinstance(jobs_dir, (Path, str)):
        return {"wake_armed": False, "wake_state": "wake_invalid_job"}
    jobs_path = Path(jobs_dir)
    err = _validate_job_for_arm(jobs_path, job_id)
    if err is not None:
        return {"wake_armed": False, "wake_state": err}

    mode = binding.get("mode")
    if mode == "ticket":
        ticket = binding.get("ticket")
        claim = binding.get("claim")
        if (
            _valid_ticket(ticket) is None
            or not isinstance(claim, str)
            or not HEX32_RE.match(claim)
            or not _fresh_timestamp(binding.get("created_at"), CLAIM_TTL_SEC)
        ):
            return {"wake_armed": False, "wake_state": "wake_invalid_binding"}
        dir_b64 = base64.urlsafe_b64encode(str(jobs_path.resolve()).encode("utf-8")).decode("ascii")
        ok, code = _ipc_exchange(ticket, f"ARM {claim} {job_id} {dir_b64}")
        if not ok:
            return {"wake_armed": False, "wake_state": code}
        return {"wake_armed": True}

    if mode == "direct":
        cli = _validate_cli_path(binding.get("cli_path"))
        tid = _valid_thread_id(binding.get("thread_id"))
        origin = binding.get("origin_run_id")
        if (
            cli is None
            or tid is None
            or not _valid_run_id(origin)
            or not _fresh_timestamp(binding.get("created_at"), DIRECT_BIND_TTL_SEC)
        ):
            return {"wake_armed": False, "wake_state": "wake_invalid_binding"}
        bind_path = jobs_path / (job_id + ".wake-bind")
        data = json.dumps(
            {
                "mode": "direct",
                "cli_path": str(cli),
                "thread_id": tid,
                "origin_run_id": origin,
                "created_at": time.time(),
            }
        ).encode("utf-8")
        flags = os.O_WRONLY | os.O_CREAT | os.O_EXCL
        if hasattr(os, "O_NOFOLLOW"):
            flags |= os.O_NOFOLLOW
        try:
            fd = os.open(str(bind_path), flags, 0o600)
        except OSError as exc:
            if exc.errno in (errno.EEXIST, errno.ELOOP):
                return {"wake_armed": False, "wake_state": "wake_already_armed"}
            return {"wake_armed": False, "wake_state": "wake_start_failed"}
        try:
            os.write(fd, data)
        except OSError:
            os.close(fd)
            try:
                bind_path.unlink()
            except OSError:
                pass
            return {"wake_armed": False, "wake_state": "wake_start_failed"}
        os.close(fd)
        if not _spawn_worker(job_id, jobs_path):
            try:
                bind_path.unlink()
            except OSError:
                pass
            return {"wake_armed": False, "wake_state": "wake_start_failed"}
        return {"wake_armed": True}

    return {"wake_armed": False, "wake_state": "wake_invalid_binding"}


def arm_existing(job_id: str, jobs_dir: Path) -> Dict[str, Any]:
    """Bind the current shell turn and arm an existing job (mirrors --arm-t3)."""
    try:
        err = _validate_job_for_arm(Path(jobs_dir), job_id)
        if err is not None:
            return {"wake_armed": False, "wake_state": err}
        binding = bind(None)
    except ValueError as exc:
        return {"wake_armed": False, "wake_state": str(exc)}
    return arm(job_id, binding, jobs_dir)


def worker(
    job_id: str,
    jobs_dir: Path,
    *,
    timeout_sec: float = WATCH_TIMEOUT_SEC,
    sleep_fn: Callable[[float], None] = time.sleep,
    clock_fn: Callable[[], float] = time.monotonic,
    cli_fn: Optional[Callable[[Path, str, Optional[str]], Any]] = None,
) -> int:
    """Run detached direct-mode watcher for job_id using jobs_dir / (job_id+'.wake-bind')."""
    if not _platform_supported():
        return 4
    if not _valid_job_id(job_id) or job_id == ZERO_ID:
        return 6
    jobs_path = Path(jobs_dir)
    if not _check_private_dir(jobs_path):
        return 6
    bind_path = jobs_path / (job_id + ".wake-bind")
    flags = os.O_RDONLY
    if hasattr(os, "O_NOFOLLOW"):
        flags |= os.O_NOFOLLOW
    fd = -1
    locked = False
    try:
        try:
            fd = os.open(str(bind_path), flags)
        except OSError:
            return 4
        if not _check_private_file_fd(fd, MAX_BIND_BYTES):
            return 4
        try:
            fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
            locked = True
        except OSError:
            return 0
        raw = os.read(fd, MAX_BIND_BYTES + 1)
        if len(raw) > MAX_BIND_BYTES:
            return 4
        binding = json.loads(raw.decode("utf-8"))
        if not isinstance(binding, dict) or binding.get("mode") != "direct":
            return 4
        cli = _validate_cli_path(binding.get("cli_path"))
        tid = _valid_thread_id(binding.get("thread_id"))
        origin = binding.get("origin_run_id")
        if cli is None or tid is None or not _valid_run_id(origin):
            return 4
        if not _fresh_timestamp(binding.get("created_at"), MAX_JOB_AGE_ARM_SEC):
            return 4
        assert isinstance(origin, str)
        _watch_loop(
            job_id,
            jobs_path,
            cli,
            tid,
            origin,
            timeout_sec=timeout_sec,
            sleep_fn=sleep_fn,
            clock_fn=clock_fn,
            cli_fn=cli_fn,
        )
        return 0
    except (OSError, ValueError, UnicodeDecodeError):
        return 6
    finally:
        if locked:
            try:
                bind_path.unlink()
            except OSError:
                pass
        if fd >= 0:
            os.close(fd)


if __name__ == "__main__":
    if sys.argv[1:] == ["--receive"]:
        raise SystemExit(_receiver_main())
    raise SystemExit("usage: wake.py --receive")
