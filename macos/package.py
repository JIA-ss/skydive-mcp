"""Build a relocatable runtime directory for the current Mac architecture."""
import hashlib
from pathlib import Path
import platform
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
DIST = ROOT / "dist"
name = "skydive-mcp-1.13.9-macos-" + platform.machine()
with tempfile.TemporaryDirectory(dir=DIST) as temporary:
    stage = Path(temporary) / name
    for relative in ("README.md", "README.zh-CN.md", "docs/reference.md", "docs/reference.zh-CN.md", "SECURITY.md", "RESIDENT.md", "THIRD-PARTY.txt", "LICENSE",
                     "LICENSE.skydive-cli", "README.windows-upstream.md", "vendor/skydive-cli/LICENSE",
                     "skydive_mcp.py", "macos/__init__.py", "macos/schema.py",
                     "macos/resident.py", "macos/reader.py", "macos/wake.py", "skills/skydive/SKILL.md",
                     "dist/skydive-mcp", "dist/skydive", "dist/skydive-extras", "dist/skydive-target"):
        output = stage / relative
        output.parent.mkdir(exist_ok=True, parents=True)
        shutil.copy2(ROOT / relative, output)
    artwork = stage / "docs/readme"
    artwork.mkdir(parents=True, exist_ok=True)
    for asset in (ROOT/"docs/readme").glob("*.svg"):
        if asset.is_symlink():
            raise ValueError("README graphics must be regular files")
        shutil.copy2(asset, artwork / asset.name)
    app = "dist/SkydiveTest.app/Contents/"
    for relative in ("Info.plist", "MacOS/SkydiveTest", "_CodeSignature/CodeResources"):
        output = stage / app / relative
        output.parent.mkdir(exist_ok=True, parents=True)
        shutil.copy2(ROOT / app / relative, output)
    for binary in ("skydive", "skydive-extras", "skydive-target", "SkydiveTest.app"):
        subprocess.run(["/usr/bin/codesign", "--verify", "--strict", stage/"dist"/binary], check=True)
    archive = DIST / (name + ".zip")
    subprocess.run(["/usr/bin/ditto", "-c", "-k", "--norsrc", "--keepParent", stage, archive], check=True)
    unpack = Path(temporary) / "unpacked"
    subprocess.run(["/usr/bin/ditto", "-x", "-k", archive, unpack], check=True)
    subprocess.run(["/usr/bin/codesign", "--verify", "--strict", unpack/name/"dist/SkydiveTest.app"], check=True)
    digest = hashlib.sha256(archive.read_bytes()).hexdigest()
    archive.with_suffix(".zip.sha256").write_text(f"{digest}  {archive.name}\n")
    print(archive)
