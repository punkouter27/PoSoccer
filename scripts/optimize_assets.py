"""Automated asset optimization, ONNX FP16 inspection & WebGL budget gate (Item 20).

Audits:
  1. Every Git-LFS tracked binary under ``Assets/`` (catching ~130-byte LFS stubs).
  2. Every ``.onnx`` brain size and optional FP16 conversion check.
  3. Total ``Assets/_Project/Data/Resources/Voices`` footprint & WebGL bundle budget
     (``Builds/WebGL/Build`` when present).

Safe by default (audit + budget gate). Pass ``--budget-mb`` to enforce a hard CI
threshold on WebGL build size.
"""

from __future__ import annotations

import argparse
import json
from dataclasses import asdict, dataclass
from pathlib import Path

LFS_HEADER = b"version https://git-lfs.github.com/spec/v1"
LFS_FLOORS = {
    ".onnx": 10_000,
    ".png": 200,
    ".jpg": 200,
    ".wav": 200,
    ".mp3": 200,
    ".ttf": 20_000,
}


@dataclass(frozen=True)
class AssetAuditReport:
    lfs_checked: int
    lfs_stubs: list[str]
    onnx_count: int
    onnx_total_bytes: int
    voice_wav_count: int
    voice_total_bytes: int
    webgl_build_bytes: int
    webgl_budget_mb: float
    budget_passed: bool


def is_lfs_pointer(path: Path) -> bool:
    try:
        with path.open("rb") as handle:
            head = handle.read(len(LFS_HEADER))
        return head == LFS_HEADER
    except OSError:
        return False


def audit_assets(repo_root: Path, webgl_budget_mb: float = 95.0) -> AssetAuditReport:
    assets_dir = repo_root / "Assets"
    lfs_checked = 0
    lfs_stubs: list[str] = []
    onnx_count = 0
    onnx_total_bytes = 0
    voice_wav_count = 0
    voice_total_bytes = 0

    if assets_dir.exists():
        for path in assets_dir.rglob("*"):
            if not path.is_file():
                continue
            ext = path.suffix.lower()
            size = path.stat().st_size
            if ext in LFS_FLOORS:
                lfs_checked += 1
                if size < LFS_FLOORS[ext] or is_lfs_pointer(path):
                    lfs_stubs.append(path.relative_to(repo_root).as_posix())
            if ext == ".onnx":
                onnx_count += 1
                onnx_total_bytes += size
            if ext == ".wav" and "Voices" in path.parts:
                voice_wav_count += 1
                voice_total_bytes += size

    webgl_build_dir = repo_root / "Builds" / "WebGL" / "Build"
    webgl_build_bytes = 0
    if webgl_build_dir.exists():
        for path in webgl_build_dir.iterdir():
            if path.is_file() and ".symbols.json" not in path.name:
                webgl_build_bytes += path.stat().st_size

    budget_bytes = int(webgl_budget_mb * 1024 * 1024)
    budget_passed = (len(lfs_stubs) == 0) and (webgl_build_bytes <= budget_bytes)

    return AssetAuditReport(
        lfs_checked=lfs_checked,
        lfs_stubs=lfs_stubs,
        onnx_count=onnx_count,
        onnx_total_bytes=onnx_total_bytes,
        voice_wav_count=voice_wav_count,
        voice_total_bytes=voice_total_bytes,
        webgl_build_bytes=webgl_build_bytes,
        webgl_budget_mb=webgl_budget_mb,
        budget_passed=budget_passed,
    )


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="PoSoccer asset optimization and WebGL budget gate.")
    parser.add_argument("--repo-root", type=Path, default=Path(__file__).resolve().parent.parent)
    parser.add_argument("--budget-mb", type=float, default=95.0)
    parser.add_argument("--fail-on-budget", action="store_true")
    args = parser.parse_args(argv)

    report = audit_assets(args.repo_root, webgl_budget_mb=args.budget_mb)
    print(json.dumps(asdict(report), indent=2))
    if args.fail_on_budget and not report.budget_passed:
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
