# Architecture

Roslyn Bridge MCP is a .NET tool that serves C# tools over the Model Context Protocol (MCP). It starts the official Roslyn language server, keeps it in sync with the workspace files and turns tool calls into Language Server Protocol (LSP) requests.

## Design rules

- The bridge must be standalone and usable from any MCP client.
- The tools use the official [MCP SDK](https://csharp.sdk.modelcontextprotocol.io/), and the Roslyn connection uses [StreamJsonRpc](https://microsoft.github.io/vs-streamjsonrpc/).
- Standard output is reserved for MCP messages. Logs go to standard error.
- The bridge runs in invariant globalization mode, so behavior does not depend on the machine's culture.
- A Roslyn change is applied only when each file still matches the version used to compute it.

## A tool call

```mermaid
flowchart LR
    client[MCP client] -->|tool call| tool[Feature tool]
    tool --> pipeline[ToolPipeline]
    pipeline --> handler[Feature handler]
    handler --> symbols[Symbols]
    handler --> workspace[Workspace]
    handler --> edits[Edits]
    edits --> files[(Workspace files)]
    handler & symbols & workspace & edits --> lsp[Lsp]
    files -.->|file watcher| lsp
    lsp <-->|LSP over stdio| roslyn[Roslyn language server]
    extension[RoslynBridge.Extension] -.->|loaded into| roslyn
```

## Layout

- `Features` has one folder per tool, with its tool class, requests, handlers and results.
- `Pipeline` has the steps that every call goes through: validation, the gate, the timeout, file resolution and the response.
- `Contracts` has the requests that tools receive and the results that they return.
- `Model` has the small types that every folder uses, such as positions, paths and `ToolError`.
- `Symbols`, `Workspace` and `Edits` contain the code that several features share.
- `Lsp` runs Roslyn and its session. `Lsp/Protocol` contains the LSP records and the parsing of answers.
- With `--allow-workspace`, `Routing` runs each call with the chosen workspace's services.
- `Hosting` contains the entry point and the `setup` command.

In the extension, `References`, `Calls`, `Expression`, `Unused` and `Edits` each contain the handlers of one question. `Inactive` searches inactive code for them, and `Roslyn` has the extensions of Roslyn types. The unit tests use the folder names of `src/RoslynBridge`.

## Rules

- A shared folder never depends on a feature, and the shared folders form no cycle.
- A tool never uses another tool. `bulk_navigate` calls the handler of `navigate`.
- Only the raw `request` action of `lsp` handles JSON. The other code uses the typed methods of `RoslynConnection`.
- `Result` and `Result<T>` carry a `ToolError` for expected failures. Bugs and cancellations throw. Cancellation after a write returns an `EditFailure` with the receipt.
- Use a named union when the outcome determines the next step. `ExtensionLookup<T>` tells the caller when to fall back to LSP. `EditOutcome` separates a rejection from a failure that requires recovery. The `unions` skill (`.agents/skills/unions/SKILL.md`) has the rules for outcomes, states and `switch` expressions.

## Calls and edits

- Each workspace runs one tool call at a time. Before a request, the session sends Roslyn the files that changed on disk. When the file watcher fails, it scans the whole workspace instead.
- `lsp status` answers from state kept for the Roslyn process, without a Roslyn request. That state includes the project load errors and warnings that Roslyn logs.
- An edit is computed against a snapshot of the workspace. The bridge refuses it when a file it touches or a project file changed since.
- A failure after a write makes Roslyn reload the workspace from disk.
- A proposal belongs to one Roslyn process. A reload or a restart makes it unknown.

## Several workspaces

- Without `--allow-workspace`, the bridge uses one workspace and skips `Routing`.
- `WorkspacePool` uses `AddRoslynBridge` to build a service provider per workspace. Settings, the gate, the session, the watcher and proposals are singletons within that provider. The rest of the code sees only its own workspace.
- `WorkspaceRouter` adds `workspace` to each tool schema. Its MCP SDK filter removes the argument and passes the workspace's service provider to the call.
- `WorkspaceAccess` resolves all symbolic links before checking the path against the allowed directories.
- Each call keeps its workspace open with a lease. If the pool is full and all workspaces are busy, calls to other workspaces wait.

## Roslyn extension

`src/RoslynBridge.Extension` runs inside the Roslyn process and calls internal Roslyn members through reflection. It answers `references`, `reads` and `writes` without the 500 ms batching delay of the LSP handler, `callers` through interface and base members, `callers` and `callees` with the calls that the compiler inserts without call syntax, `expression` with the compiler facts at a position, and `symbols` with `unused`. LSP cannot answer the last two.

The finders of Roslyn miss some inserted calls, such as the `Dispose` of a `foreach` or the methods of a query expression. `callers` finds them by walking the operations of the syntax that can hide such a call, in the projects that can see the member or its bases. It does nothing for an ordinary member. `callees` walks the whole declaration.

Roslyn keeps a `#if` branch that no loaded framework compiles as plain text. `InactiveBranches` finds the branches that hold a name and compiles their projects again with the preprocessor symbols that activate them, in at most 8 variants of the solution. `references`, `callers`, `unused` and `rename` search the symbol in each variant.

The edit of `textDocument/rename` has no inactive code, and it has conflict markers where the frameworks of a file need different texts. The rename handler renames the symbol in each framework and variant, keeps the longest text of each place and checks that the name still binds to the same declaration. Before a preview or a write, `CheckEditHandler` compares the errors of inactive code, generated code and the other target frameworks with and without the edit. When the rename handler fails, the edit of the LSP request stays. When the check fails, a result line says so. The bridge refuses an edit that adds a conflict marker.

When Roslyn returns an error or an invalid answer for the handler of `references`, `callers` or `callees`, the bridge logs a warning, disables only that handler until Roslyn restarts and uses the LSP request. `reads` and `writes` share the `references` handler. A request that Roslyn cancels disables no handler and still uses the LSP request. `unused` and `expression` have no fallback. They return `lsp_error`, and the next call tries the handler again.

`RoslynServerVersion` in `Directory.Packages.props` sets the server that `setup` installs, that the CI tests against and that the extension compiles against. A new version must pass `mise run test-integration` on every platform the CI covers, since Roslyn changes its path handling between versions.
