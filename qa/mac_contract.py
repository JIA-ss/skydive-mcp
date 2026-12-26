"""Run the Windows bridge's non-dispatch MCP contract checks against the Mac launcher."""
from pathlib import Path
import subprocess
import sys
from feature_checks import check, Client

launcher = Path(sys.argv[1]).resolve() if len(sys.argv) == 2 else Path(__file__).resolve().parents[1] / "dist/skydive-mcp"
with subprocess.Popen([launcher, "--stdio", "--no-panel-uac"], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                      encoding="utf8") as proc:
    try:
        check(Client(proc), False)
    finally:
        proc.stdin.close()
        proc.wait(timeout=8)
    assert proc.returncode == 0
