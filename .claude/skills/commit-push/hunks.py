"""Stage part of a file's changes without `git add -p` (interactive mode isn't
available to Claude Code). Run from the repo root.

  python .claude/skills/commit-push/hunks.py list  <file>          # numbered hunks
  python .claude/skills/commit-push/hunks.py stage <file> 1 3 5-8  # stage those hunks

Hunks come from `git diff -U0` (no context lines), so neighbouring changes stay
separate hunks and can go into different commits. Staging uses
`git apply --cached --unidiff-zero`, which touches only the index - the working
file is never changed, so nothing can be lost. Hunk numbers are recomputed from
the current unstaged diff each run: after staging, `list` again before the next
`stage`.
"""
import re
import subprocess
import sys


def diff(path):
    out = subprocess.run(["git", "diff", "-U0", "--", path], capture_output=True, check=True)
    lines = out.stdout.decode("utf-8", "surrogateescape").splitlines(keepends=True)
    header, hunks = [], []
    for line in lines:
        if line.startswith("@@"):
            hunks.append([line])
        elif hunks:
            hunks[-1].append(line)
        else:
            header.append(line)
    return header, hunks


def pick(specs, count):
    chosen = set()
    for s in specs:
        a, _, b = s.partition("-")
        chosen.update(range(int(a), int(b or a) + 1))
    bad = [n for n in chosen if not 1 <= n <= count]
    if bad:
        sys.exit(f"no such hunk(s): {bad} (file has {count})")
    return sorted(chosen)


HEADER = re.compile(r"^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@(.*)$", re.S)


def renumber(chosen):
    """Each hunk's new-file start assumes every earlier hunk is applied. When
    some are skipped, git places pure insertions (-N,0) by that number, so they
    land in the wrong spot - recompute it from the chosen hunks only."""
    out, offset = [], 0
    for h in chosen:
        m = HEADER.match(h[0])
        old, olen, nlen, rest = int(m[1]), int(m[2] or 1), int(m[4] or 1), m[5]
        new = old + offset + (1 if olen == 0 else 0)
        if nlen == 0:
            new -= 1
        out.append(f"@@ -{old}{'' if m[2] is None else ',' + m[2]} +{new}{'' if m[4] is None else ',' + m[4]} @@{rest}" + "".join(h[1:]))
        offset += nlen - olen
    return out


def main():
    if len(sys.argv) < 3 or sys.argv[1] not in ("list", "stage"):
        sys.exit(__doc__)
    cmd, path = sys.argv[1], sys.argv[2]
    header, hunks = diff(path)
    if not hunks:
        sys.exit(f"{path}: no unstaged changes")
    if cmd == "list":
        for i, h in enumerate(hunks, 1):
            body = [l.rstrip("\n") for l in h[1:] if l[:1] in "+-"]
            added = sum(1 for l in body if l.startswith("+"))
            removed = len(body) - added
            first = next((l[1:].strip() for l in body if l[1:].strip()), "")
            print(f"{i:3}  {h[0].split('@@')[1].strip():<18} +{added}/-{removed}  {first[:90]}")
        return
    nums = pick(sys.argv[3:], len(hunks))
    patch = "".join(header) + "".join(renumber([hunks[n - 1] for n in nums]))
    subprocess.run(["git", "apply", "--cached", "--unidiff-zero", "-"], input=patch.encode("utf-8", "surrogateescape"), check=True)
    print(f"staged {len(nums)} hunk(s) of {path}: {nums}")


if __name__ == "__main__":
    main()
