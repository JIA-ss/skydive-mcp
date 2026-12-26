"""Non-dispatch MCP timing checks shared by both release builds."""
import argparse
import json
import os
from pathlib import Path
import statistics
import subprocess
import time

from goal_test import Client


def elapsed(start):
    return round((time.perf_counter_ns() - start) / 1_000_000, 3)


def sample(launcher, warm):
    start = time.perf_counter_ns()
    with subprocess.Popen([launcher, "--stdio", "--no-panel-uac"], stdin=subprocess.PIPE,
                          stdout=subprocess.PIPE, encoding="utf8") as process:
        try:
            client = Client(process)
            client.send(1, "initialize", protocolVersion="2025-11-25", capabilities={})
            version = client.get(1, 15)["serverInfo"]["version"]
            init = elapsed(start)
            print(json.dumps(dict(jsonrpc="2.0", method="notifications/initialized")),
                  file=process.stdin, flush=True)
            client.send(2, "tools/list")
            tools = client.get(2)["tools"]
            if len(tools) != 14 or len({t["name"] for t in tools}) != 14:
                raise RuntimeError("Incomplete MCP discovery")
            ready = elapsed(start)
            timings, states = [], []
            for i in range(warm + 1):
                before = time.perf_counter_ns()
                client.call(3+i, "status")
                response = client.tool(3+i, 20)
                timings.append(elapsed(before))
                if response.get("bridge_version") != version or not response.get("ok"):
                    raise RuntimeError("Invalid MCP status")
                states.append(response["state"])
                if i == 0:
                    first = elapsed(start)
        finally:
            process.stdin.close()
            process.wait(timeout=15)
        if process.returncode:
            raise RuntimeError("MCP host failed at shutdown")
    return dict(version=version, initialize_ms=init, through_discovery_ms=ready,
                through_first_status_ms=first, first_status_ms=timings[0],
                warm_status_ms=timings[1:], status_states=states)


def run(launcher, samples, warm, output):
    rows = [sample(launcher, warm) for _ in range(samples)]
    summary = {}
    for key in ("initialize_ms", "through_discovery_ms", "through_first_status_ms", "first_status_ms", "warm_status_ms"):
        values = [v for row in rows for v in row[key]] if key == "warm_status_ms" else [row[key] for row in rows]
        summary[key] = dict(n=len(values), median=round(statistics.median(values), 3),
                            min=min(values), max=max(values))
    report = dict(os=os.name, version=rows[0]["version"], samples=rows, summary=summary)
    output.write_text(json.dumps(report, indent=2)+"\n", encoding="utf8")
    print(json.dumps(dict(version=report["version"], summary=summary)))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--launcher", type=Path, required=True)
    parser.add_argument("--samples", type=int, default=7)
    parser.add_argument("--warm", type=int, default=3)
    parser.add_argument("--output", type=Path, required=True)
    opts = parser.parse_args()
    if opts.samples < 1 or opts.warm < 1:
        parser.error("At least one fresh process and one warm query required")
    run(opts.launcher.resolve(), opts.samples, opts.warm, opts.output)
