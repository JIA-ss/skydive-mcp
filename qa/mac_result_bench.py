"""Time confirmed receipt reads and write-to-reply latency on a disposable WAL database."""
import argparse
import json
import os
from pathlib import Path
from statistics import median
import subprocess
import sys
import time
from unittest.mock import patch

from test_macos import MacBridge
sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from macos.reader import ResultReader


def measure(old, new, count):
    data = {v: {"read": [], "wait": []} for v in ("baseline", "candidate")}
    fixture = MacBridge()
    try:
        fixture.setUp()
        ticket = fixture.ticket.stem
        fixture.put("active")
        with patch.dict(os.environ, fixture.env):
            def once():
                return json.loads(subprocess.check_output([old, "result", ticket], timeout=8))

            assert once()["request_matched"]
            reader = ResultReader(new, ticket)
            try:
                assert reader.read()["state"] == "pending"
                for i in range(count):
                    order = ["baseline", "candidate"][::1 if i % 2 == 0 else -1]
                    for key in order:
                        label = f"Read {key} {i}"
                        fixture.put("done", f"OK {label} {fixture.tag}")
                        start = time.perf_counter()
                        row = once() if key == "baseline" else reader.read()
                        data[key]["read"].append(1000 * (time.perf_counter() - start))
                        assert row["id"] == ticket and row["request_matched"] and row["text"] == label
            finally:
                reader.close()
            for i in range(count):
                for key in ["baseline", "candidate"][::1 if i % 2 == 0 else -1]:
                    # Re-arm the synthetic binding, then synchronize on its first native lookup.
                    meta = json.loads(fixture.ticket.read_bytes())
                    del meta["row"], meta["submission"]
                    fixture.ticket.write_text(json.dumps(meta))
                    fixture.put("active")
                    binary = old if key == "baseline" else new
                    with subprocess.Popen([binary, "result", ticket, "--wait-ms", "3000"],
                                          stdout=subprocess.PIPE) as proc:
                        end = time.monotonic() + 2
                        while not json.loads(fixture.ticket.read_bytes()).get("row"):
                            if time.monotonic() >= end or proc.poll() is not None:
                                raise RuntimeError("Missing initial binding")
                            time.sleep(.002)
                        time.sleep(.02 + (i * 0.073) % .26)
                        label = f"Wait {key} {i}"
                        start = time.perf_counter()
                        fixture.put("done", f"OK {label} {fixture.tag}")
                        out, _ = proc.communicate(timeout=4)
                        data[key]["wait"].append(1000 * (time.perf_counter() - start))
                        row = json.loads(out)
                        assert row["id"] == ticket and row["request_matched"] and row["text"] == label
    finally:
        fixture.doCleanups()
    return data


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--baseline", required=True, type=Path, help="previous dist/skydive native binary")
    parser.add_argument("--candidate", required=True, type=Path, help="candidate dist/skydive native binary")
    parser.add_argument("--samples", default=16, type=int)
    parser.add_argument("--output", required=True, type=Path)
    args = parser.parse_args()
    samples = measure(args.baseline.resolve(), args.candidate.resolve(), args.samples)
    args.output.write_text(json.dumps(samples, indent=2))
    for version, cases in samples.items():
        for name, ms in cases.items():
            print(f"{version} {name} n={len(ms)} median={median(ms):.2f}ms max={max(ms):.2f}ms")
