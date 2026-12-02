#!/usr/bin/env python3
"""Extract version release highlights from CHANGELOG.md with git fallback."""

from __future__ import annotations

import argparse
import re
import subprocess
import sys
from pathlib import Path


DEFAULT_FALLBACK_HIGHLIGHTS = "- 例行构建、问题修复与稳定性优化。"


def normalize_tag(raw_tag: str) -> tuple[str, str]:
    """Normalize a version or tag string into (vX.Y.Z, X.Y.Z)."""
    cleaned = raw_tag.strip().lstrip("vV")
    if not cleaned:
        raise ValueError("Tag/version must not be empty.")
    return f"v{cleaned}", cleaned


def extract_changelog_section(changelog_path: Path, version: str) -> str:
    """Return stripped body text for ## [vX.Y.Z] from CHANGELOG.md, or empty string."""
    if not changelog_path.is_file():
        return ""

    text = changelog_path.read_text(encoding="utf-8")
    escaped_ver = re.escape(version)
    header_re = re.compile(
        rf"^##\s+\[?v?{escaped_ver}\]?(?:\s+-.*)?\s*$",
        re.IGNORECASE,
    )
    next_header_re = re.compile(r"^##\s+")

    lines = text.splitlines()
    capturing = False
    collected: list[str] = []

    for line in lines:
        if not capturing:
            if header_re.match(line):
                capturing = True
            continue
        if next_header_re.match(line):
            break
        collected.append(line)

    return "\n".join(collected).strip()


def _run_git(args: list[str], cwd: Path) -> str | None:
    try:
        proc = subprocess.run(
            ["git", *args],
            cwd=cwd,
            capture_output=True,
            text=True,
            encoding="utf-8",
            check=False,
        )
    except OSError:
        return None
    if proc.returncode != 0:
        return None
    return proc.stdout.strip()


def extract_git_fallback_highlights(tag: str, repo_root: Path) -> str:
    """Collect recent non-merge commit subjects as fallback release bullets."""
    tag_exists = _run_git(["rev-parse", "-q", "--verify", f"refs/tags/{tag}"], repo_root) is not None
    target_ref = tag if tag_exists else "HEAD"
    prev_probe = f"{tag}^" if tag_exists else "HEAD"

    prev_tag = _run_git(
        ["describe", "--tags", "--match", "v*", "--abbrev=0", prev_probe],
        repo_root,
    )
    rev_range = f"{prev_tag}..{target_ref}" if prev_tag else target_ref

    log_args = ["log", rev_range, "--no-merges", "--pretty=format:- %s"]
    if not prev_tag:
        log_args.extend(["-n", "15"])

    commits = _run_git(log_args, repo_root)
    if not commits:
        return ""

    lines = [line.strip() for line in commits.splitlines() if line.strip()]
    return "\n".join(lines[:25])


def build_plain_summary(highlights: str, max_len: int = 240) -> str:
    """Convert Markdown bullets into a concise single-line summary for latest.json."""
    items: list[str] = []
    for raw_line in highlights.splitlines():
        line = raw_line.strip()
        if not line or line.startswith("###"):
            continue
        line = re.sub(r"^[-*+]\s+", "", line)
        line = re.sub(r"\*\*([^*]+)\*\*", r"\1", line)
        line = re.sub(r"`([^`]+)`", r"\1", line)
        line = re.sub(r"\s+", " ", line).strip()
        if line:
            items.append(line)

    joined = "；".join(items)
    if len(joined) > max_len:
        joined = joined[: max_len - 1].rstrip("；，。、 ") + "…"
    return joined


def render_release_notes(template_path: Path, tag: str, highlights: str) -> str:
    """Render the final release notes Markdown from template."""
    if not template_path.is_file():
        raise FileNotFoundError(f"Release template not found: {template_path}")
    template = template_path.read_text(encoding="utf-8")
    rendered = template.replace("{{TAG}}", tag).replace("{{HIGHLIGHTS}}", highlights.strip())
    return rendered.rstrip() + "\n"


def write_github_outputs(path: Path, source: str, use_auto_notes: bool) -> None:
    """Append step outputs to GITHUB_OUTPUT when requested."""
    auto_str = "true" if use_auto_notes else "false"
    with path.open("a", encoding="utf-8") as fh:
        fh.write(f"source={source}\n")
        fh.write(f"use_auto_notes={auto_str}\n")


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="Extract GearDeck release notes from CHANGELOG.md with fallback."
    )
    parser.add_argument("--tag", required=True, help="Release tag or version (e.g. v2.5.0 or 2.5.0)")
    parser.add_argument("--changelog", default="CHANGELOG.md", help="Path to CHANGELOG.md")
    parser.add_argument(
        "--template",
        default=".github/release-template.md",
        help="Path to release notes Markdown template",
    )
    parser.add_argument("--output", help="Optional output file path for rendered release notes")
    parser.add_argument("--summary-output", help="Optional output file path for concise plain summary")
    parser.add_argument("--github-output", help="Optional GITHUB_OUTPUT path to append metadata")
    parser.add_argument(
        "--strict",
        action="store_true",
        help="Fail with non-zero exit code if CHANGELOG.md lacks the requested version section",
    )
    return parser.parse_args(argv)


def main(argv: list[str] | None = None) -> int:
    args = parse_args(argv)
    tag, version = normalize_tag(args.tag)
    changelog_path = Path(args.changelog)
    template_path = Path(args.template)
    repo_root = changelog_path.resolve().parent

    highlights = extract_changelog_section(changelog_path, version)
    if highlights:
        source = "changelog"
        use_auto_notes = False
    elif args.strict:
        print(
            f"ERROR: CHANGELOG.md ({changelog_path}) does not contain a non-empty section for {tag}.",
            file=sys.stderr,
        )
        return 1
    else:
        highlights = extract_git_fallback_highlights(tag, repo_root)
        if highlights:
            source = "git-fallback"
        else:
            highlights = DEFAULT_FALLBACK_HIGHLIGHTS
            source = "default"
        use_auto_notes = True

    rendered = render_release_notes(template_path, tag, highlights)
    if args.output:
        out_path = Path(args.output)
        out_path.parent.mkdir(parents=True, exist_ok=True)
        out_path.write_text(rendered, encoding="utf-8")
    else:
        sys.stdout.write(rendered)

    if args.summary_output:
        sum_path = Path(args.summary_output)
        sum_path.parent.mkdir(parents=True, exist_ok=True)
        sum_path.write_text(build_plain_summary(highlights), encoding="utf-8")

    if args.github_output:
        write_github_outputs(Path(args.github_output), source, use_auto_notes)

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
