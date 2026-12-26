"""Package Windows x64 binary and source release zips from an explicit whitelist."""
from __future__ import annotations

import argparse
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import re
import sys
import tempfile
import time
from typing import Dict, Iterable, List, Optional, Tuple
import zipfile

VERSION_RE = re.compile(r'internal\s+const\s+string\s+Version\s*=\s*"([^"]+)"\s*;')
SEMVER_RE = re.compile(r"^[0-9]+\.[0-9]+\.[0-9]+(?:[-+][0-9A-Za-z.-]+)?$")

BINARY_COMMON_FILES: Tuple[str, ...] = (
    "LICENSE",
    "LICENSE.skydive-cli",
    "THIRD-PARTY.txt",
    "RESIDENT.md",
    "SECURITY.md",
    "skills/skydive/SKILL.md",
)

SOURCE_FILES: Tuple[str, ...] = (
    ".gitattributes",
    ".gitignore",
    "LICENSE",
    "LICENSE.skydive-cli",
    "RESIDENT.md",
    "SECURITY.md",
    "THIRD-PARTY.txt",
    "build.ps1",
    "qa/GoalFixture.cs",
    "qa/LiveFixture.cs",
    "qa/ResidentFixture.cs",
    "qa/Tests.cs",
    "qa/bench_stdio.py",
    "qa/feature_checks.py",
    "qa/goal_test.py",
    "qa/lifetime.py",
    "qa/resident_test.py",
    "qa/test_windows.py",
    "qa/wake_test.py",
    "skills/skydive/SKILL.md",
    "src/Activity.cs",
    "src/Annotations.cs",
    "src/AsyncReceipt.cs",
    "src/Delivery.cs",
    "src/Demo.cs",
    "src/Integrity.cs",
    "src/LiveSession.cs",
    "src/Native.cs",
    "src/Panel.cs",
    "src/Preferences.cs",
    "src/QuickRun.cs",
    "src/Resident.cs",
    "src/Runner.cs",
    "src/Server.cs",
    "src/Sessions.cs",
    "src/SkydiveUI.cs",
    "src/TaskHelper.cs",
    "src/TaskStore.cs",
    "src/Ticket.cs",
    "src/TurnScope.cs",
    "src/Wake.cs",
    "src/Workflow.cs",
)

MIN_ZIP_TIMESTAMP = 315532800  # 1980-01-01T00:00:00Z
RELEASE_DOC_NAME = "RELEASE.md"


def validate_version(version: str) -> str:
    if not SEMVER_RE.fullmatch(version):
        raise ValueError(f"Invalid version string: {version!r}")
    return version


def extract_version(root: Path) -> str:
    resident_cs = root / "src" / "Resident.cs"
    if not resident_cs.is_file() or resident_cs.is_symlink():
        raise FileNotFoundError(f"Missing version source file: {resident_cs}")
    text = resident_cs.read_text(encoding="utf-8")
    matches = VERSION_RE.findall(text)
    if len(matches) != 1:
        raise ValueError(
            f"Expected exactly 1 Resident.Version declaration in {resident_cs}, found {len(matches)}"
        )
    return validate_version(matches[0])


def render_release_md(version: str) -> bytes:
    validate_version(version)
    content = (
        f"## Windows {version}\n"
        "\n"
        f"此包包含 Skydive MCP Windows x64 版本 `{version}` 的桥接交付文件"
        "（二进制包提供 `SkydiveMCP.exe`，源码包提供 `src/`、`qa/` 与 `build.ps1`）。\n"
        "\n"
        "## 说明与文档\n"
        "\n"
        "- 测试结果和适用范围见对应 CI 运行记录和 GitHub Release 说明。\n"
        "- 使用方法、权限说明、安全边界和技能文件见 `RESIDENT.md`、`SECURITY.md` "
        "与 `skills/skydive/SKILL.md`（仓库总览见 `README.md`）。\n"
        "- 源码构建需在 Windows x64 环境（.NET Framework 4.8）执行 `./build.ps1`。\n"
        "- 真实桌面任务会占用前台、共享屏幕并消耗用量；请勿传入凭据或敏感信息。\n"
    )
    return content.encode("utf-8")


def validate_arcname(arcname: str) -> str:
    if "\\" in arcname or arcname.startswith("/"):
        raise ValueError(f"Archive entry must be a relative POSIX path: {arcname!r}")
    pure = PurePosixPath(arcname)
    if pure.is_absolute() or ".." in pure.parts or "." in pure.parts or not pure.parts:
        raise ValueError(f"Unsafe archive entry path: {arcname!r}")
    normalized = pure.as_posix()
    if normalized != arcname:
        raise ValueError(f"Non-canonical archive entry path: {arcname!r}")
    return normalized


def ensure_repo_file(root: Path, relpath: str) -> Path:
    validate_arcname(relpath)
    root_resolved = root.resolve()
    current = root
    for part in PurePosixPath(relpath).parts:
        current = current / part
        if current.is_symlink():
            raise ValueError(f"Refusing symlink in packaged path: {current}")
    if not current.is_file():
        raise FileNotFoundError(f"Missing required file: {current}")
    resolved = current.resolve()
    try:
        resolved.relative_to(root_resolved)
    except ValueError as exc:
        raise ValueError(f"Packaged file escapes repository root: {current}") from exc
    return current


def ensure_regular_file(path: Path) -> Path:
    if path.is_symlink():
        raise ValueError(f"Refusing symlink executable: {path}")
    if not path.is_file():
        raise FileNotFoundError(f"Missing required executable: {path}")
    return path


def zip_date_time(mtime: Optional[float] = None) -> Tuple[int, int, int, int, int, int]:
    epoch_override = os.environ.get("SOURCE_DATE_EPOCH")
    if epoch_override is not None and epoch_override.strip() != "":
        ts = float(int(epoch_override.strip()))
    elif mtime is not None:
        ts = mtime
    else:
        ts = time.time()
    tm = time.gmtime(max(ts, MIN_ZIP_TIMESTAMP))
    return (tm.tm_year, tm.tm_mon, tm.tm_mday, tm.tm_hour, tm.tm_min, tm.tm_sec)


def make_zip_info(arcname: str, executable: bool, mtime: Optional[float] = None) -> zipfile.ZipInfo:
    info = zipfile.ZipInfo(filename=validate_arcname(arcname), date_time=zip_date_time(mtime))
    info.compress_type = zipfile.ZIP_DEFLATED
    info.create_system = 3  # Unix permissions metadata
    mode = 0o100755 if executable else 0o100644
    info.external_attr = mode << 16
    return info


def verify_archive(archive_path: Path, expected_names: Iterable[str]) -> Dict[str, object]:
    expected = list(expected_names)
    expected_set = set(expected)
    if len(expected) != len(expected_set):
        raise ValueError(f"Duplicate entries in expected whitelist for {archive_path.name}")
    with zipfile.ZipFile(archive_path, "r") as zf:
        bad_member = zf.testzip()
        if bad_member is not None:
            raise ValueError(f"Corrupt zip entry {bad_member!r} in {archive_path.name}")
        names = zf.namelist()
        if len(names) != len(set(names)):
            raise ValueError(f"Duplicate zip entries found in {archive_path.name}")
        for name in names:
            validate_arcname(name)
        actual_set = set(names)
        if actual_set != expected_set:
            missing = sorted(expected_set - actual_set)
            extra = sorted(actual_set - expected_set)
            raise ValueError(
                f"Archive layout mismatch in {archive_path.name}: missing={missing}, extra={extra}"
            )
    data = archive_path.read_bytes()
    return {
        "name": archive_path.name,
        "path": str(archive_path),
        "bytes": len(data),
        "sha256": hashlib.sha256(data).hexdigest(),
        "entries": len(expected),
    }


def write_zip_atomic(
    output_path: Path,
    file_entries: List[Tuple[Path, str, bool]],
    extra_entries: List[Tuple[str, bytes]],
) -> Dict[str, object]:
    output_path.parent.mkdir(parents=True, exist_ok=True)
    expected_names = [arcname for _, arcname, _ in file_entries] + [name for name, _ in extra_entries]
    if len(expected_names) != len(set(expected_names)):
        raise ValueError(f"Duplicate archive entry requested for {output_path.name}")
    fd, tmp_name = tempfile.mkstemp(prefix=f".{output_path.name}.", suffix=".tmp", dir=str(output_path.parent))
    tmp_path = Path(tmp_name)
    try:
        os.close(fd)
        with zipfile.ZipFile(tmp_path, "w", compression=zipfile.ZIP_DEFLATED) as zf:
            for src_path, arcname, is_exec in file_entries:
                stat = src_path.stat()
                info = make_zip_info(arcname, executable=is_exec, mtime=stat.st_mtime)
                zf.writestr(info, src_path.read_bytes(), compress_type=zipfile.ZIP_DEFLATED)
            for arcname, payload in extra_entries:
                info = make_zip_info(arcname, executable=False, mtime=None)
                zf.writestr(info, payload, compress_type=zipfile.ZIP_DEFLATED)
        info_summary = verify_archive(tmp_path, expected_names)
        os.replace(tmp_path, output_path)
    except BaseException:
        if tmp_path.exists():
            tmp_path.unlink()
        raise
    info_summary["name"] = output_path.name
    info_summary["path"] = str(output_path)
    return info_summary


def package_windows(
    root: Path,
    output_dir: Path,
    exe_path: Optional[Path] = None,
    version_override: Optional[str] = None,
) -> Dict[str, object]:
    root = root.resolve()
    version = validate_version(version_override) if version_override else extract_version(root)
    executable = ensure_regular_file(exe_path if exe_path is not None else root / "dist" / "SkydiveMCP.exe")
    release_md = render_release_md(version)

    bin_entries: List[Tuple[Path, str, bool]] = [(executable, "SkydiveMCP.exe", True)]
    for relpath in BINARY_COMMON_FILES:
        bin_entries.append((ensure_repo_file(root, relpath), relpath, False))

    src_entries: List[Tuple[Path, str, bool]] = [
        (ensure_repo_file(root, relpath), relpath, False) for relpath in SOURCE_FILES
    ]

    bin_zip = output_dir / f"skydive-mcp-{version}-windows-x64.zip"
    src_zip = output_dir / f"skydive-mcp-{version}-windows-src.zip"

    bin_summary = write_zip_atomic(bin_zip, bin_entries, [(RELEASE_DOC_NAME, release_md)])
    src_summary = write_zip_atomic(src_zip, src_entries, [(RELEASE_DOC_NAME, release_md)])

    return {
        "version": version,
        "archives": [bin_summary, src_summary],
    }


def main(argv: Optional[List[str]] = None) -> int:
    default_root = Path(__file__).resolve().parents[1]
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=default_root, help="Repository root directory")
    parser.add_argument("--exe", type=Path, default=None, help="Path to built SkydiveMCP.exe")
    parser.add_argument("--output-dir", type=Path, default=None, help="Directory for output zip files")
    parser.add_argument(
        "--version",
        default=None,
        help="Optional explicit version override (defaults to src/Resident.cs)",
    )
    args = parser.parse_args(argv)
    output_dir = args.output_dir if args.output_dir is not None else args.root / "dist"
    result = package_windows(
        root=args.root,
        output_dir=output_dir,
        exe_path=args.exe,
        version_override=args.version,
    )
    print(json.dumps(result, ensure_ascii=False, indent=2))
    return 0


if __name__ == "__main__":
    sys.exit(main())
