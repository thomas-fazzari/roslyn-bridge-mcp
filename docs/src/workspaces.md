# Several workspaces

By default, the bridge serves one workspace: its launch directory or the path you pass to `--workspace`. If your client starts one process outside your projects, use `--allow-workspace` to let the agent choose a workspace on each call.

## Setup

In your client configuration, pass `--allow-workspace` with the absolute path of the folder that holds your projects. For example, in the `~/.gemini/config/mcp_config.json` file of Antigravity:

```json
{
  "mcpServers": {
    "roslyn": {
      "command": "/Users/me/.dotnet/tools/roslyn-bridge-mcp",
      "args": ["--allow-workspace", "/Users/me/Dev"]
    }
  }
}
```

## Allowed folders

`--allow-workspace` takes the absolute path of an existing folder. Repeat it to allow several folders. A workspace can be an allowed folder or any subfolder. The bridge follows symbolic links and `..` before it checks the path.

Loading a .NET project can run its build code. Allow only folders whose projects you trust.

## Calls

For each tool, set `workspace` to the absolute path of the folder containing the solution or project:

```json
{
  "action": "definition",
  "symbol": "Calculator.Add",
  "workspace": "/Users/me/Dev/calculator"
}
```

Omit `workspace` to use the launch directory when allowed. Otherwise the bridge returns `invalid_request` and lists the allowed folders. A path outside them returns the same error.

Each workspace has its own Roslyn process, [`.roslyn-bridge.json`](settings.md) and edit proposals. A proposal applies only in its own workspace. Command-line options such as `--exclude` and `--request-timeout` apply to every workspace.

An invalid `.roslyn-bridge.json` affects only that workspace. Its calls return `invalid_settings`. The bridge keeps serving the others.

## Memory

A Roslyn process can use several gigabytes on a large solution. The bridge keeps at most 3 workspaces open. A call to a fourth workspace closes the least recently used idle workspace. If all 3 are busy, the call waits. A workspace also closes after 15 minutes without a call.

The next call reloads the workspace. Its earlier proposals are lost.
