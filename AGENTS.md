# Roslyn Bridge guidelines

This repository contains **Roslyn Bridge MCP**, an MCP server that gives coding agents C# diagnostics, navigation and refactoring through the official Roslyn language server. It ships as a .NET tool that any MCP client can launch.

Some clients load only this file. Read the others when they apply:

- `docs/architecture.md` before you change code in `src`
- `tests/AGENTS.md` before you change tests
- `docs/AGENTS.md` before you change pages in `docs/src`

## Checks

- While you work, run the tests of the code you changed: `mise run test -- --filter-class <test class>`.
- Run `mise run check` once at the end, or `mise run docs:check` when only Markdown changed.
- After a change to the Roslyn session, the tools or workspace edits, also run `mise run test-integration` once. The other tests use a fake Roslyn server.
- Run a passing check again only after a new change. Run `bench:*` tasks only for performance work or on request.

## Code guidelines

- Prefer early returns and small helpers to compound conditions and nested ternaries.
- Before you add or change a type that is one of several outcomes or states, follow the `unions` skill (`.agents/skills/unions/SKILL.md`).
- No comments/docstrings by default -> add one only for what the code or the signature cannot show (a `//` comment must stay within 2 lines).
- Change only what the task needs, with no interim code. Report unrelated problems instead of fixing them.
- With a tool change, update its descriptions and the server instructions in `src`, its page in `docs/src` and `docs/src/llms.txt`.
- Ask before you:
  - change a public contract, because users' agents and scripts depend on it: a tool name, parameter, result line, error code, command-line option or release asset name
  - add a lock or hold one across a Roslyn request, a file walk or another wait, because tool calls run one at a time and the next ones wait for it
  - stage, commit, push, tag, switch branches or change the git state in any other way

## Prose

In comments, docs and pull requests:

- Use short sentences, common words and the present tense, with one term per concept. No semicolons, em dashes, emoji or decorative characters.
- State the specific number, case, command or behavior. Cut filler, inflated words ("robust", "seamless", "leverage") and any sentence that says nothing.
- State the fact, not "not X, but Y".
- Describe the current state. Leave out history, the task and the conversation.
