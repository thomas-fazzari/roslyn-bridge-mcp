# Session

The `lsp` tool reports the state of the Roslyn session, reloads it and sends raw Language Server Protocol (LSP) requests.

## Status

`lsp` with `action=status` returns `running`, `loading` and `workspace` lines, and a `server` line when the `--server` option is set.
While Roslyn loads the workspace and reports progress, a `progress:` line follows `loading:`, such as `progress: Loading Calculator.slnx 40%`.
The line has no percentage when Roslyn reports none. The error `loading` repeats the progress in its message.

When the last load failed, a `load failed:` line follows `loading:` with the reason, such as `load failed: Roslyn exited during initialization.` The next call that needs Roslyn starts a new load.

When Roslyn reports a problem while it loads a project, or the bridge cannot watch the workspace files, `status` adds a line for each. A project that is not loaded may give wrong or incomplete results:

```text
project not loaded: src/Broken/Broken.csproj: The imported project was not found.
project warning: src/App/App.csproj: Package Foo is deprecated.
watcher failed (full rescan before each call): The inotify watch limit was reached.
```

With a failed watcher, results stay current and calls are slower. `reload` clears the project lines and tries the watcher again.
Use `reload` if results remain stale after an external change.

## Raw requests

`action=request` sends `method` with `parameters` to Roslyn. `capabilities` returns what the Roslyn server supports. Both return JSON.
Raw requests keep zero-based LSP positions and absolute file URIs:

```json
{
  "action": "request",
  "method": "textDocument/hover",
  "parameters": {
    "textDocument": { "uri": "file:///absolute/workspace/src/Calculator.cs" },
    "position": { "line": 11, "character": 8 }
  }
}
```

Raw requests reserve lifecycle and document synchronization methods for the bridge.
Unknown methods and `workspace/executeCommand` require `apply: true` because they may write files.
