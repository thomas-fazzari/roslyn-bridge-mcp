# Settings

A project can keep its bridge settings in a file at the workspace root. The file is read at startup and again by `lsp` with `action=reload`. Commit it so that every client and every teammate uses the same settings.

Use the file for project settings and command-line arguments for machine settings. The file cannot set `--workspace`, `--allow-workspace`, `--server` or `--dotnet-root`, because a cloned repository must not choose which program runs or which folders open.

## File

The file is `.roslyn-bridge.json`. The bridge looks only in the workspace root. It accepts comments and trailing commas.

```json
{
  "exclude": ["samples", "vendor"],
  "startupTimeout": 300,
  "requestTimeout": 90,
  "solution": "src/App.slnx",
  "diagnostics": { "severity": "information" }
}
```

| Key                    | Value                                       | Argument            | Default                      |
| ---------------------- | ------------------------------------------- | ------------------- | ---------------------------- |
| `exclude`              | Folder names                                | `--exclude`         | `[]`, only the built-in list |
| `startupTimeout`       | Seconds, 1 to 600                           | `--startup-timeout` | `120`                        |
| `requestTimeout`       | Seconds, 1 to 600                           | `--request-timeout` | `60`                         |
| `solution`             | Path of a `.sln`, `.slnx` or `.slnf` file   | None                | Not set, Roslyn finds it     |
| `projects`             | Paths of `.csproj` files                    | None                | Not set, Roslyn finds them   |
| `diagnostics.severity` | `error`, `warning`, `information` or `hint` | None                | `"warning"`                  |

## Precedence

An argument wins over the file, and the file wins over the default.

`exclude` is the exception. The folders of the file and of every `--exclude` argument add to the built-in list. The bridge then ignores these folders when it resolves a file name, watches files, checks edits and scans for diagnostics. Roslyn still loads the projects it finds there, unless `solution` or `projects` limit the load.

A `severity` in a `diagnostics` call always wins.

## Choosing what Roslyn loads

Without `solution` and `projects`, Roslyn loads every solution and project it finds at the workspace root.

`solution` loads only that solution. `projects` loads only those projects. A file that sets both is invalid. Paths are relative to the workspace root and must stay inside it.

## Invalid settings

Unless you use [`--allow-workspace`](workspaces.md), an invalid file stops the bridge at startup. It exits with code 1 and prints each error to standard error so the MCP client can show why startup failed.

Faults are an unreadable or malformed file, an unknown key, a value of the wrong type or out of range, an `exclude` entry that is not a folder name, a path with the wrong extension, a path that does not exist or leaves the workspace, and `solution` set together with `projects`. An unknown key or a malformed file is reported alone, before the other checks.

```text
.roslyn-bridge.json is invalid:
- startupTimeout must be from 1 to 600 seconds
- solution 'src/Missing.slnx' does not exist
```

`lsp` with `action=reload` reads the file again. When the file has become invalid, the call returns the error `invalid_settings` with the faults, and the bridge keeps the settings it already had.

## Telemetry

The bridge can send traces, metrics and logs over the OpenTelemetry Protocol (OTLP). It sends nothing unless `ROSLYN_BRIDGE_TELEMETRY` is `1` or `true` in the environment that the MCP client gives it. An OpenTelemetry endpoint inherited from the client is not enough. `OTEL_SDK_DISABLED=true` turns the export off.

Telemetry depends on the machine, so `.roslyn-bridge.json` cannot turn it on. Set the variables in the `env` entry of the server in the client configuration:

```json
{
  "env": {
    "ROSLYN_BRIDGE_TELEMETRY": "1",
    "OTEL_EXPORTER_OTLP_ENDPOINT": "http://localhost:4318",
    "OTEL_EXPORTER_OTLP_PROTOCOL": "http/protobuf"
  }
}
```

The standard `OTEL_` variables configure the export: endpoint, protocol, headers and resource attributes. Without them, the bridge sends to `http://localhost:4317` over gRPC. A collector that listens on port 4318 needs `OTEL_EXPORTER_OTLP_PROTOCOL=http/protobuf`. The service name is `roslyn-bridge-mcp` unless `OTEL_SERVICE_NAME` sets another.

The data names each tool, action, Roslyn request and error code, with durations, result sizes and wait times. Apart from `action`, it contains no tool arguments, and it contains no source text. Logs start at the information level, and warnings can name a file. The names of metrics, spans and attributes are experimental and may change in any release.
