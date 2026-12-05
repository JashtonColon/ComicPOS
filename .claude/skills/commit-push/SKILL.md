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

## 8. Merge - no need to ask
- The user asked for this (2026-12-05): merge every branch pushed in this run
  without asking. Per branch in dependency order: `git switch main`,
  `git pull --ff-only`, `git merge --no-ff <branch>`, `dotnet build`. Then
  `git push` main.
- If the merge conflicts, resolve it yourself - the user asked for this to
  be automatic too (2026-12-05). Every branch was cut from the working copy
  this run already built and tested, so the right result is that version:
  save each shared file before restoring it for the merges, resolve to it
  (usually "keep both sides"), and confirm afterwards that each such file on
  main is byte-identical to the saved one (ignoring CRLF/LF), then build and
  test. Say in the report which conflict it was and how it was resolved.
  Stop and ask only when it can't match the tested version (e.g. a conflict
  with someone else's commit pulled from origin). If a build or the tests
  fail after a merge, stop before pushing main and report.
- After a successful merge, offer (don't do) deleting the branches locally
  and on origin.

## 9. Tag a release
Pushing a `v*` tag builds the Windows release and publishes it to the store
(`.github/workflows/release.yml`, notes from `docs/release-notes.md`).
- Update `docs/release-notes.md` first: replace its "What's new" list with
  this release's user-visible changes in plain words, and fix any install
  or usage step the changes made wrong. Commit it on main as
  `docs(release-notes): ...` and push.
- Next version: `git tag --sort=-v:refname | head -1`, bump the last number
  (v1.0.5 -> v1.0.6) unless the user names another.
- Tag only once the notes are really in: in ONE command chained with `&&`
  from editing the notes to pushing the tag, so any failed step stops the
  tag, and check that `git log -1 --format=%s` on main is the
  `docs(release-notes)` commit before tagging. (2026-12-05: a failed notes
  edit sat on its own line, the tag ran anyway, and v1.0.9 went out with
  v1.0.8's notes.) If a tag ever does go out with wrong notes, don't move it:
  fix the file on main and run `gh release edit vX.Y.Z --notes-file
  docs/release-notes.md` once the release workflow has finished.
- `git tag -a vX.Y.Z -m "Comic POS vX.Y.Z"` on main, then
  `git push origin vX.Y.Z`. Report the release link
  (`https://github.com/JashtonColon/ComicPOS/releases/tag/vX.Y.Z`) and check
  the workflow started (`gh run list --limit 1`).
- Skip the tag if nothing user-visible changed (docs/tests/chore only), and
  say so.

## Never
- Force-push, `--no-verify`, rewrite pushed history, move or delete a pushed
  tag. (Unpushed local commits may be reworked to fix their grouping.)
