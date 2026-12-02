---
name: commit-push
description: Commit the uncommitted changes as many small, focused commits (split inside files when needed), on one branch per independent topic, push, then merge into main only after the user confirms.
disable-model-invocation: true
argument-hint: "[optional branch name]"
---

# /commit-push

Run this end to end. Explain each grouping and message choice briefly (this
project's rule: teach, don't just do).

The goal is history a person can read: each commit is one idea they can
understand, review, or revert on its own. A single giant commit is a failure
of this skill, not a shortcut - even when the changes all live in one file.

## 1. Look before touching anything
- `git status --porcelain -uall`, `git diff --stat`, and read the diffs.
- Note the current branch.

## 2. Leave out what doesn't belong in git
- Never commit: `*.bak*` files, one-off `_fix_*.py` / patch scripts,
  `graphify-out/`, `checknow-debug.txt`, `.env` or anything with secrets,
  `bin/`, `obj/`.
- A file you didn't create and can't place (a user's own script, launcher,
  notes): leave it out and say so; don't guess.
- If a new kind of junk file appears, propose a `.gitignore` entry and
  commit that first as `chore: ignore ...`. Never delete files.

## 3. Plan the commits BEFORE staging anything
Write the plan out for the user: a numbered list of commits, each with its
files (and hunks, for split files) and its one-line message.

- **One idea per commit.** A bug fix, a feature, a refactor, a migration, a
  UI tweak, tests - each its own commit. A fix that spans interface +
  implementation + page still goes together (that's one idea).
- **Size check.** If a commit would change more than ~300 lines, or its
  message needs an "and" / a bullet list to describe it, split it further.
  A bigger commit needs a stated reason (e.g. a generated migration).
- **Split inside a file when it holds several ideas.** `git add -p` is
  interactive and doesn't work here - use the helper instead:
  ```
  python .claude/skills/commit-push/hunks.py list  <file>        # numbered hunks
  python .claude/skills/commit-push/hunks.py stage <file> 2 5-9  # stage just those
  ```
  It only touches the index, never the working file. Hunk numbers change
  after each stage - run `list` again before the next `stage`.
  If one hunk truly mixes two ideas, keep it with the idea it mostly
  serves and say which commit carries the leftover.
- **Order so every commit builds**: models/interfaces before the code that
  uses them, a method before its callers, migrations with the model change
  they belong to, tests after the code they test.

## 4. Branches: one per independent topic
- Group the planned commits into topics (e.g. "reprint labels",
  "distributor archive", "cover image fix").
- Topics that don't depend on each other get their own branch off `main`:
  `fixes/<YYYY-MM-DD>-<short-topic>` (or `$ARGUMENTS` for the first one if
  given). That way each can be reviewed or merged on its own.
- A topic that needs another topic's code branches from that topic's branch
  (stacked) and is merged after it.
- If everything really is one topic, one branch is fine - say why.
- If already on a feature branch with nothing else in flight, keep using it.
- Switching branches with uncommitted work: commit (or stage+commit) the
  current topic's changes first; untracked/modified files for other topics
  carry over safely as long as they don't touch the same files.

## 5. Commit
- Message format: `type(area): summary` (types: feat, fix, chore, docs,
  refactor, style, test), then a short body explaining WHY, not just what.
- End every message with the attribution trailer from the current session's
  instructions, if one is given.
- After staging, check `git diff --cached --stat` matches the plan before
  committing.

## 6. Verify every commit builds
- Final state: `dotnet build` (if the running app locks files, use
  `-o "$TEMP/cp-verify"`) and `dotnet test ComicPos.Tests`.
- Each intermediate commit: check it out in a temporary worktree and build
  it there, so the working copy is never disturbed:
  ```
  git worktree add "$TEMP/cp-wt" <commit> && (cd "$TEMP/cp-wt" && dotnet build ComicPos.slnx -v q)
  git worktree remove --force "$TEMP/cp-wt"
  ```
  If one fails, fix the grouping/order (move the missing piece earlier) -
  commits not yet pushed may be redone. Don't push broken commits.

## 7. Push
- `git push -u origin <branch>` for each branch.

## 8. Merge - ASK FIRST
- Show each branch's commits (`git log --oneline main..<branch>`) and ask:
  "Merge these into main and push main?" Wait for a clear yes. The user may
  pick some branches and not others.
- On yes, per branch in dependency order: `git switch main`,
  `git pull --ff-only`, `git merge --no-ff <branch>`, `dotnet build`,
  `git push`.
- If the merge conflicts: stop, show the conflicting files, and ask how to
  resolve. Never pick a side silently.
- After a successful merge, offer (don't do) deleting the branches locally
  and on origin.

## Never
- Force-push, `--no-verify`, rewrite pushed history, or merge without the
  user's yes in this run. (Unpushed local commits may be reworked to fix
  their grouping.)
