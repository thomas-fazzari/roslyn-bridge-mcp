---
name: git-workflow
description: Branch, commit and pull request rules of this repository. Load before you create a branch, write a commit message, title a pull request or split a change into stacked pull requests.
---

# Git workflow

"Branches and commits" in `CONTRIBUTING.md` has the rules: branch names, the title-only commit format, the table that picks the type, and what counts as a breaking change.

- Pick the type from the main change. Tests, docs or formatting that come with a code change do not count.
- The `commit-msg` hook rejects a malformed commit but never sees a pull request title. Check that title yourself, because the squash merge makes it the commit message on `master`.

## Stacked pull requests

Split a change into a stack with `gh stack` when it has several steps to review separately, such as a new tool, then its docs. Each branch targets the one below it and follows the same rules.

- `gh stack init <branch>` starts a stack on `master`, and `gh stack add <branch>` adds a branch on top.
- `gh stack submit --auto` pushes the branches and creates draft pull requests with generated titles. Fix the titles and write the descriptions, then run `gh stack submit --open` to mark them ready for review.
- `gh stack rebase` updates the upper branches after a change to a lower one.
- `gh stack sync` fetches, rebases and force-pushes every branch of the stack.
- `gh stack merge --yes --squash` merges the whole stack without a prompt. Run it only when the user asks for the merge.
