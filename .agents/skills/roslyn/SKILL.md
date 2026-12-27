---
name: roslyn
description: Use the roslyn MCP server for any C# task, before grep or reading whole files. Covers navigation, diagnostics, renames and code fixes.
---

# Roslyn MCP

Follow the usage rules that the server ships.

Result formats and limits are in `docs/src/llms.txt`. Search it for the tool or error you need instead of reading it whole.

## In this repository

- `roslyn` is the installed release. Use it to work on the code.
- `roslyn-dev` is a snapshot of the current checkout. Use it to try a tool change as a client: run `mise run dev-tool`, then ask the user to reconnect `roslyn-dev`.
- To check several files, use braces: `src/RoslynBridge/Features/{Navigate/NavigateTool,Symbols/SymbolsTool}.cs`.
- Omit optional arguments you do not set. Never send `null`.
