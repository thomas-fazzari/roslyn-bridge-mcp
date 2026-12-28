# Roslyn Bridge

Roslyn Bridge is an MCP server in .NET 11 that gives coding agents C# diagnostics, navigation and refactoring through the Roslyn language server. It ships as a .NET tool.

Read `docs/architecture.md` before you change `src`, `tests/AGENTS.md` before you change tests, and `docs/AGENTS.md` before you change `docs/src`.

## Checks

- While you work, run only the tests of the code you changed: `mise run test -- --filter-class <test class>`.
- At the end, run `mise run check` once, or `mise run docs:check` for a Markdown-only change.
- After a change to the Roslyn session, the tools or workspace edits, also run `mise run test-integration` once. The other tests use a fake Roslyn server.

## Code guidelines

- Model outcomes and states with the `unions` skill (`.agents/skills/unions/SKILL.md`).
- Write no comments, and delete those that break this rule in the code you change. If our own code needs one, rename, extract or change a type instead. Only these stay, within 2 lines for a `//` comment:
  - license headers
  - surprising behavior forced by a dependency, platform or protocol, with a link to its documentation, specification or issue, never to source code
  - suppressions of a faulty or style-only lint rule
- When a tool changes, update its descriptions and the server instructions in `src`, its page in `docs/src` and `docs/src/llms.txt`.
- Ask before you:
  - change a public contract: a tool name, parameter, result line, error code, command-line option or release asset name
  - add a lock or hold one across a Roslyn request, a file walk or another wait
  - change the git state

## Prose

Use short sentences, common words and one term per concept.

State the specific fact in the present tense, without history, filler, semicolons or em dashes.
