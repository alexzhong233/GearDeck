#!/usr/bin/env python3
"""Standardized local release helper for GearDeck (macOS / Windows / Linux)."""

from __future__ import annotations

import argparse
import datetime as dt
import os
import re
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path


SEMVER_RE = re.compile(r"^\d+\.\d+\.\d+([-.][0-9A-Za-z.-]+)?$")


def resolve_repo_root() -> Path:
    return Path(__file__).resolve().parent.parent


def run_cmd(
    cmd: list[str],
    cwd: Path,
    check: bool = True,
    capture: bool = True,
) -> subprocess.CompletedProcess[str]:
    proc = subprocess.run(
        cmd,
        cwd=cwd,
        text=True,
        encoding="utf-8",
        capture_output=capture,
        check=False,
    )
    if check and proc.returncode != 0:
        detail = (proc.stderr or proc.stdout or "").strip()
        raise RuntimeError(f"Command failed ({' '.join(cmd)}): {detail}")
    return proc


def normalize_version(raw: str) -> tuple[str, str]:
    version = raw.strip().lstrip("vV")
    if not SEMVER_RE.match(version):
        raise ValueError(
            f"Invalid SemVer version '{raw}'. Expected format like 2.6.0 or 2.6.0-beta.1."
        )
    return version, f"v{version}"


def find_section_bounds(lines: list[str], header_pattern: re.Pattern[str]) -> tuple[int, int] | None:
    """Return (header_idx, end_idx_exclusive) for the matching H2 section."""
    next_h2 = re.compile(r"^##\s+")
    start = -1
    for idx, line in enumerate(lines):
        if header_pattern.match(line):
            start = idx
            continue
        if start >= 0 and next_h2.match(line):
            return start, idx
    if start >= 0:
        return start, len(lines)
    return None


def prepare_changelog(
    changelog_path: Path,
    version: str,
    tag: str,
    allow_missing: bool,
) -> tuple[str, str, bool]:
    """
    Validate or promote CHANGELOG.md for the target version.
    Returns (new_content, mode_description, changed).
    """
    if not changelog_path.is_file():
        if allow_missing:
            return "", "missing CHANGELOG.md (allowed; CI fallback)", False
        raise RuntimeError(f"CHANGELOG.md not found at {changelog_path}")

    original = changelog_path.read_text(encoding="utf-8")
    lines = original.splitlines()
    escaped_ver = re.escape(version)
    version_re = re.compile(rf"^##\s+\[?v?{escaped_ver}\]?(?:\s+-.*)?\s*$", re.IGNORECASE)
    ver_bounds = find_section_bounds(lines, version_re)

    if ver_bounds is not None:
        s, e = ver_bounds
        body = "\n".join(lines[s + 1 : e]).strip()
        if body:
            return original, f"existing CHANGELOG section [{tag}]", False
        if not allow_missing:
            raise RuntimeError(
                f"CHANGELOG section [{tag}] exists but is empty. Fill in highlights or pass --allow-missing-changelog."
            )
        return original, f"empty CHANGELOG section [{tag}] (allowed; CI fallback)", False

    unreleased_re = re.compile(r"^##\s+\[?Unreleased\]?\s*$", re.IGNORECASE)
    unrel_bounds = find_section_bounds(lines, unreleased_re)
    if unrel_bounds is not None:
        s, e = unrel_bounds
        unrel_body = "\n".join(lines[s + 1 : e]).strip()
        if unrel_body:
            today = dt.date.today().isoformat()
            promoted_block = [
                lines[s],
                "",
                f"## [{tag}] - {today}",
                "",
                *unrel_body.splitlines(),
                "",
            ]
            new_lines = lines[:s] + promoted_block + lines[e:]
            new_text = "\n".join(new_lines).rstrip() + "\n"
            return new_text, f"promoted [Unreleased] -> [{tag}] - {today}", True

    if allow_missing:
        return original, f"no [{tag}] entry (allowed; CI fallback)", False

    raise RuntimeError(
        f"CHANGELOG.md has no [{tag}] section and ## [Unreleased] is empty.\n"
        f"Add release highlights under ## [Unreleased] in CHANGELOG.md, or pass --allow-missing-changelog."
    )


def update_props_text(props_path: Path, version: str) -> tuple[str, str]:
    text = props_path.read_text(encoding="utf-8")
    pattern = re.compile(r"(<Version\b[^>]*>)([^<]+)(</Version>)")
    match = pattern.search(text)
    if not match:
        raise RuntimeError(f"Could not find <Version> element in {props_path}")
    old_ver = match.group(2).strip()
    new_text = pattern.sub(rf"\g<1>{version}\g<3>", text, count=1)
    return new_text, old_ver


def run_static_gate(repo_root: Path) -> None:
    """Verify staged/unstaged additions have no personal paths, usernames, or banned deps."""
    diff_proc = run_cmd(
        ["git", "diff", "--", ".", ":!docs/images/*", ":!.agents/*"],
        cwd=repo_root,
        check=True,
    )
    banned_tokens = [
        "/" + "Users/",
        "C:" + "\\\\",
        "D:" + "\\\\",
        "Use" + "WindowsForms",
        "System\\." + "Drawing",
        "Stuck" + "Rects3",
        "--" + "preview",
    ]
    banned_re = re.compile("|".join(banned_tokens))
    hits: list[str] = []
    for line in diff_proc.stdout.splitlines():
        if line.startswith("+") and not line.startswith("+++"):
            if banned_re.search(line):
                hits.append(line[:140])

    untracked_proc = run_cmd(
        ["git", "ls-files", "--others", "--exclude-standard", "--", ".", ":!docs/images/*", ":!.agents/*"],
        cwd=repo_root,
        check=True,
    )
    for rel_path in untracked_proc.stdout.splitlines():
        candidate = repo_root / rel_path
        if not candidate.is_file():
            continue
        try:
            content = candidate.read_text(encoding="utf-8")
        except UnicodeDecodeError:
            continue
        for idx, line in enumerate(content.splitlines(), start=1):
            if banned_re.search(line):
                hits.append(f"{rel_path}:{idx}: {line[:120]}")

    if hits:
        sample = "\n".join(hits[:10])
        raise RuntimeError(f"Static security gate failed with banned patterns:\n{sample}")


def resolve_dotnet() -> str:
    found = shutil.which("dotnet")
    if found:
        return found
    home_dotnet = Path.home() / ".dotnet" / ("dotnet.exe" if sys.platform == "win32" else "dotnet")
    if home_dotnet.is_file():
        return str(home_dotnet)
    raise RuntimeError("dotnet CLI not found on PATH or ~/.dotnet/")


def check_git_preconditions(repo_root: Path, tag: str, dry_run: bool) -> None:
    branch = run_cmd(["git", "rev-parse", "--abbrev-ref", "HEAD"], cwd=repo_root).stdout.strip()
    if branch != "main":
        msg = f"Current branch is '{branch}', expected 'main'."
        if dry_run:
            print(f"[warn] {msg}")
        else:
            raise RuntimeError(msg)

    local_tag = run_cmd(
        ["git", "rev-parse", "-q", "--verify", f"refs/tags/{tag}"],
        cwd=repo_root,
        check=False,
    )
    if local_tag.returncode == 0:
        msg = f"Local tag '{tag}' already exists."
        if dry_run:
            print(f"[warn] {msg}")
        else:
            raise RuntimeError(msg)

    remote_tag = run_cmd(
        ["git", "ls-remote", "--tags", "origin", f"refs/tags/{tag}"],
        cwd=repo_root,
        check=False,
    )
    if remote_tag.returncode == 0 and remote_tag.stdout.strip():
        msg = f"Remote tag '{tag}' already exists on origin."
        if dry_run:
            print(f"[warn] {msg}")
        else:
            raise RuntimeError(msg)

    status_proc = run_cmd(["git", "status", "--porcelain"], cwd=repo_root)
    allowed_dirty = {"CHANGELOG.md", "Directory.Build.props"}
    disallowed: list[str] = []
    for line in status_proc.stdout.splitlines():
        if not line.strip():
            continue
        path_part = line[3:].strip().strip('"')
        if path_part not in allowed_dirty:
            disallowed.append(line)
    if disallowed:
        joined = "\n".join(disallowed)
        msg = f"Working tree contains uncommitted files outside release metadata:\n{joined}"
        if dry_run:
            print(f"[warn] {msg}")
        else:
            raise RuntimeError(msg)


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="Prepare, verify, commit, and tag a GearDeck release."
    )
    parser.add_argument("version", help="Target SemVer version (e.g. 2.6.0 or v2.6.0)")
    parser.add_argument("--dry-run", action="store_true", help="Preview checks without writing/committing/tagging")
    parser.add_argument("--push", action="store_true", help="Push main branch and release tag to origin")
    parser.add_argument(
        "--allow-missing-changelog",
        action="store_true",
        help="Allow releasing without a matching CHANGELOG.md section (uses CI fallback)",
    )
    parser.add_argument("--skip-tests", action="store_true", help="Skip dotnet build and unit tests")
    return parser.parse_args(argv)


def main(argv: list[str] | None = None) -> int:
    args = parse_args(argv)
    repo_root = resolve_repo_root()
    version, tag = normalize_version(args.version)

    print(f"[release] Target: {tag} (version={version}, dry_run={args.dry_run})")
    check_git_preconditions(repo_root, tag, args.dry_run)

    changelog_path = repo_root / "CHANGELOG.md"
    new_changelog, changelog_mode, changelog_changed = prepare_changelog(
        changelog_path, version, tag, args.allow_missing_changelog
    )
    print(f"[release] Changelog: {changelog_mode}")

    props_path = repo_root / "Directory.Build.props"
    new_props, old_ver = update_props_text(props_path, version)
    print(f"[release] Directory.Build.props: {old_ver} -> {version}")

    run_static_gate(repo_root)
    print("[release] Static security gate: PASS")

    if not args.skip_tests:
        dotnet = resolve_dotnet()
        print(f"[release] Running Release build & unit tests using {dotnet} ...")
        run_cmd(
            [
                dotnet,
                "build",
                "src/GearDeck.Desktop/GearDeck.Desktop.csproj",
                "-c",
                "Release",
                f"-p:Version={version}",
                "/p:NuGetAudit=false",
            ],
            cwd=repo_root,
            capture=False,
        )
        run_cmd(
            [
                dotnet,
                "test",
                "tests/GearDeck.Tests/GearDeck.Tests.csproj",
                "-c",
                "Release",
                "--no-restore",
                "/p:NuGetAudit=false",
            ],
            cwd=repo_root,
            capture=False,
        )
        print("[release] Build & tests: PASS")

    with tempfile.TemporaryDirectory() as tmpdir:
        tmp = Path(tmpdir)
        preview_changelog = tmp / "CHANGELOG.md"
        if new_changelog:
            preview_changelog.write_text(new_changelog, encoding="utf-8")
        notes_out = tmp / "release-notes.md"
        summary_out = tmp / "release-summary.txt"
        run_cmd(
            [
                sys.executable,
                str(repo_root / "scripts" / "extract-release-notes.py"),
                "--tag",
                tag,
                "--changelog",
                str(preview_changelog if new_changelog else changelog_path),
                "--template",
                str(repo_root / ".github" / "release-template.md"),
                "--output",
                str(notes_out),
                "--summary-output",
                str(summary_out),
            ],
            cwd=repo_root,
        )
        print("[release] Release summary preview:")
        print(f"  {summary_out.read_text(encoding='utf-8').strip()}")

    if args.dry_run:
        print(f"[release] Dry-run complete for {tag}. No files modified and no tag created.")
        return 0

    if changelog_changed:
        changelog_path.write_text(new_changelog, encoding="utf-8")
    props_path.write_text(new_props, encoding="utf-8")

    run_cmd(["git", "add", "Directory.Build.props", "CHANGELOG.md"], cwd=repo_root)
    staged_diff = run_cmd(["git", "diff", "--cached", "--quiet"], cwd=repo_root, check=False)
    if staged_diff.returncode != 0:
        run_cmd(["git", "commit", "-m", f"Release {tag}"], cwd=repo_root, capture=False)

    run_cmd(["git", "tag", "-a", tag, "-m", f"Release {tag}"], cwd=repo_root, capture=False)
    print(f"[release] Created annotated tag {tag}.")

    if args.push:
        run_cmd(["git", "push", "origin", "main"], cwd=repo_root, capture=False)
        run_cmd(["git", "push", "origin", tag], cwd=repo_root, capture=False)
        print(f"[release] Pushed main and {tag} to origin.")
    else:
        print(f"[release] Next step: git push origin main && git push origin {tag}")

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
