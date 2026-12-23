"""Writes the release notes from the pull requests merged since the previous release.

Usage: release_notes.py VERSION PREVIOUS_TAG_OR_EMPTY
Needs git history and tags, and GH_TOKEN + GITHUB_REPOSITORY for the gh CLI.
Each pull request becomes one entry: its title in bold and the first plain paragraph of its
description (or its "Release note" section, if it has one). Titles that start with Fix go under "Fixes", the rest under "What's new".
The attribution lines and the project link are never copied.
"""
import json
import os
import re
import subprocess
import sys

version, prev = sys.argv[1], sys.argv[2] if len(sys.argv) > 2 else ""
repo = os.environ["GITHUB_REPOSITORY"]


def run(*args):
    return subprocess.run(args, capture_output=True, text=True, check=True).stdout


rng = [f"{prev}..HEAD"] if prev else ["HEAD"]
numbers = []
for sha in run("git", "log", *rng, "--format=%H").split():
    # Also finds pull requests that were merged into another pull request's branch.
    for pr in json.loads(run("gh", "api", f"repos/{repo}/commits/{sha}/pulls")):
        if pr["number"] not in numbers:
            numbers.append(pr["number"])

SKIP_START = ("http", "**Also", "**Part of", "**This branch", "<!--", "_Requested", "---", "_Generated", "|", "```")


def summary(body):
    body = body or ""
    # A "Release note" section in the description wins over the first paragraph.
    m = re.search(r"^#{1,4}\s*Release notes?\s*\n+(.*?)(?=^#{1,4}\s|^---\s*$|\Z)", body, re.S | re.M | re.I)
    if m:
        return re.sub(r"\s*\n\s*", " ", m[1].strip())
    for block in re.split(r"\n\s*\n", body.replace("\r", "")):
        block = block.strip()
        if not block or block.startswith("#") or block.startswith(SKIP_START) or block.startswith(("- ", "* ")):
            continue
        block = re.sub(r"\[([^\]]+)\]\([^)]*\)", r"\1", block)
        block = re.sub(r"\s*\n\s*", " ", block)
        block = re.sub(r",? as in the approved mockup", "", block)
        return block if len(block) <= 400 else block[:400].rsplit(" ", 1)[0] + "…"
    return ""


new, fixes = [], []
for n in sorted(numbers):
    pr = json.loads(run("gh", "api", f"repos/{repo}/pulls/{n}"))
    if not pr.get("merged_at") or re.match(r"(Release|Merge|Bump)\b", pr["title"]):
        continue
    text = f"- **{pr['title']}** (#{n})"
    s = summary(pr["body"])
    if s:
        text += f"  \n  {s}"
    (fixes if re.match(r"(Fix|Bring back)\b", pr["title"]) else new).append(text)

out = [
    f"Windows installer for Dockhand {version}. Check it against `SHA256SUMS.txt` if you like.",
    "",
    "For research purposes only. The build is unsigned, so Windows SmartScreen will warn on first run.",
    "",
]
if new:
    out += ["## What's new", "", *new, ""]
if fixes:
    out += ["## Fixes", "", *fixes, ""]
if prev:
    out += [f"Full list of changes: https://github.com/{repo}/compare/{prev}...v{version}"]
print("\n".join(out))
