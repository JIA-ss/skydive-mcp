"""Time real MCP reads of an isolated, non-activating AppKit window. No desktop task."""
import argparse
from contextlib import contextmanager, ExitStack
from datetime import datetime, timezone
import json
from pathlib import Path
import platform
import plistlib
import select
import statistics
import subprocess
import tempfile
import time
import uuid

from goal_test import Client

ROOT = Path(__file__).resolve().parents[1]
HIDDEN = "Hidden test label"
EXCLUDED = "Excluded test label"


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def build_fixture(root):
    bundle = root / "Probe.app/Contents"
    executable = bundle / "MacOS/Probe"
    executable.parent.mkdir(parents=True)
    (bundle / "Info.plist").write_bytes(plistlib.dumps({
        "CFBundleIdentifier": "local.skydive.read-bench", "CFBundleExecutable": "Probe",
        "CFBundlePackageType": "APPL", "LSUIElement": True,
    }))
    subprocess.run(["xcrun", "swiftc", "-O", ROOT / "qa/MacReadFixture.swift", "-o", executable],
                   check=True, timeout=90)
    return executable


def receive(proc):
    require(select.select([proc.stdout], [], [], 10)[0], "Fixture did not respond")
    value = proc.stdout.readline(256).strip()
    require(value, "Fixture disconnected")
    return value.decode()


@contextmanager
def process(argv, text=False):
    with subprocess.Popen(argv, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                          encoding="utf8" if text else None) as proc:
        try:
            yield proc
        finally:
            proc.stdin.close()
            try:
                proc.wait(timeout=10)
            except subprocess.TimeoutExpired:
                proc.terminate()
                proc.wait(timeout=5)
                raise
        require(proc.returncode == 0, "Child exited with an error")


class Bridge:
    def __init__(self, proc):
        self.client = Client(proc)
        self.client.send(1, "initialize", protocolVersion="2025-11-25", capabilities={})
        self.version = self.client.get(1, 15)["serverInfo"]["version"]
        print('{"jsonrpc":"2.0","method":"notifications/initialized"}', file=proc.stdin, flush=True)
        self.client.send(2, "tools/list")
        tools = self.client.get(2)["tools"]
        require(len(tools) == 14 and any(t["name"] == "skydive_verify" for t in tools), "Unexpected tool list")

    def verify(self, args):
        start = time.perf_counter_ns()
        self.client.call(3, "verify", **args)
        row = self.client.tool(3, timeout=20)
        return round((time.perf_counter_ns() - start) / 1_000_000, 3), row


def check_controls(client, window, count):
    for name, state, expected in [("End of scan", "enabled", True), ("Disabled control", "disabled", True),
                                  ("End of scan", "disabled", False), ("Duplicate control", "enabled", False),
                                  ("Missing control", "enabled", False)]:
        _, row = client.verify(dict(window, expected_control=dict(name=name, state=state)))
        require(row["ok"] and row["verified"] is expected, f"Unexpected control proof for {name}/{state}")
    _, row = client.verify(dict(window, expected_texts=["Label 0", f"Label {count-1}"]))
    require(row["verified"] and row["matched_indices"] == [1, 2], "Missing exact labels")
    for change in (dict(target_pid=1), dict(window_title=window["window_title"] + "x")):
        _, row = client.verify(dict(window, expected_text="Label 0", **change))
        require(row.get("ok") is False, "Wrong target accepted")


def check_markers(launcher, window, fresh, stale):
    args = dict(window, progress_markers=[EXCLUDED, fresh, HIDDEN, stale, "End of scan"])
    proc = subprocess.run([launcher.with_name("skydive-target"), "--visible"],
                          input=json.dumps(args), text=True, capture_output=True, check=True, timeout=15)
    obs = json.loads(proc.stdout)
    require(obs["target_pid"] == window["target_pid"] and obs["target_foreground"] is False,
            "Fixture gained focus or changed owner")
    require(obs["seen_markers"] == [2, 5], "Unexpected marker matches")


def run_size(exe, launchers, n, args):
    title = "MCP read test " + uuid.uuid4().hex
    with ExitStack() as stack:
        clients = {k: Bridge(stack.enter_context(process([v, "--stdio"], text=True))) for k, v in launchers.items()}
        result = {k: dict(version=c.version, samples_ms=[]) for k, c in clients.items()}
        with process([exe, title, str(n)]) as panel:
            require(receive(panel) == "ready", "Bad fixture handshake")
            window = dict(window_title=title, target_pid=panel.pid)
            query = dict(window, expected_texts=["Label 0", f"Label {n-1}", HIDDEN, EXCLUDED])
            for i in range(args.samples + 1):
                for key in list(clients)[::(-1 if i % 2 else 1)]:
                    ms, row = clients[key].verify(query)
                    require(row["ok"] and not row["verified"] and row["matched_indices"] == [1, 2],
                            f"{key}: incorrect partial match or secure-field disclosure")
                    if i:
                        result[key]["samples_ms"].append(ms)
                    else:
                        result[key]["first_query_ms"] = ms
            for client in clients.values():
                check_controls(client, window, n)
            previous = "Original"
            for _ in range(args.mutations):
                panel.stdin.write(b"random\n")
                panel.stdin.flush()
                current = receive(panel)
                require(len(current) == 6 and current.isdigit() and previous != current, "Missing update")
                for key, client in clients.items():
                    _, updated = client.verify(dict(window, expected_text=current))
                    _, stale = client.verify(dict(window, expected_text=previous))
                    require(updated["verified"] and stale["ok"] and not stale["verified"], f"{key}: stale value")
                    if args.check_markers:
                        check_markers(launchers[key], window, current, previous)
                previous = current
        for key, client in clients.items():
            _, row = client.verify(dict(window, expected_text="Label 0"))
            require(row.get("ok") is False, f"{key}: closed window accepted")
            samples = result[key]["samples_ms"]
            result[key].update(median_ms=round(statistics.median(samples), 3),
                               min_ms=min(samples), max_ms=max(samples))
            print(n, key, result[key]["version"], "median ms", result[key]["median_ms"], flush=True)
        return result


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--launcher", type=Path, default=ROOT/"dist/skydive-mcp")
    parser.add_argument("--baseline", type=Path)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--samples", type=int, default=10)
    parser.add_argument("--sizes", type=int, nargs="+", default=[12, 150, 600])
    parser.add_argument("--mutations", type=int, default=3)
    parser.add_argument("--check-markers", action="store_true")
    options = parser.parse_args()
    if (min(options.samples, options.mutations) < 1 or any(n < 2 or n > 1000 for n in options.sizes)
            or len(set(options.sizes)) != len(options.sizes)):
        parser.error("Use positive counts and unique label counts between 2 and 1000.")
    paths = {"launcher": options.launcher.resolve()}
    if options.baseline:
        paths["baseline"] = options.baseline.resolve()
    (ROOT/"dist").mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="skydive read ", dir=ROOT/"dist") as tmp:
        build = build_fixture(Path(tmp))
        results = {n: run_size(build, paths, n, options) for n in options.sizes}
    options.output.write_text(json.dumps(dict(tested_utc=datetime.now(timezone.utc).isoformat(),
        system=platform.mac_ver()[0], mutations=options.mutations, markers=options.check_markers,
        results=results), indent=2) + "\n", encoding="utf8")
