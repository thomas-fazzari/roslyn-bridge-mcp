# Usage

Ask your agent to use the `roslyn` Model Context Protocol (MCP) server.

Example usage:

```text
Use Roslyn to report diagnostics for src/Calculator.cs, find its implementations,
and preview a rename. Do not apply changes.
```

The bridge reads saved files and loads the project independently of your editor.
Available fixes and refactorings depend on the installed Roslyn version and project.

The [agent reference](llms.txt) gives this reference in plain text, with JSON examples.

## Tools

| Tool                                 | Arguments                                                                                                                                                                                                                                                                                        | Result                                                                        |
| ------------------------------------ | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ | ----------------------------------------------------------------------------- |
| [`diagnostics`](diagnostics.md)      | `file` path or glob, `severity`, `ids`, `summary`, `limit`, `offset`                                                                                                                                                                                                                             | Errors, warnings and suggestions                                              |
| [`navigate`](navigation.md)          | `action` (`definition`, `type_definition`, `implementation`, `references`, `reads`, `writes`, `callers`, `callees`, `supertypes`, `subtypes`, `hover`, `expression`, `source`, `members`, `impact`), and `symbol` or `file`, `line`, `character`, plus `context`, `inherited`, `limit`, `offset` | Locations, related symbols, hover text, expression facts, source or members   |
| [`bulk_navigate`](navigation.md)     | `queries` (1 to 16 items, each with the `action`, `inherited` and the `symbol` or `file`, `line`, `character` of `navigate`), `context`, `limit`, `offset`                                                                                                                                       | One section per query                                                         |
| [`symbols`](symbols.md)              | `file` or `query`, or `unused` with an optional `file` path or glob, and `limit`, `offset`                                                                                                                                                                                                       | Document, workspace or unused symbols                                         |
| [`edit`](edits.md)                   | `action` (`rename`, `rename_file`, `code_actions`), `symbol` or `file`, `line`, `character`, `endLine`, `endCharacter`, `newName`, `diagnostic`, `actionIndex`, `proposalId`, `apply`, `all`, `limit`                                                                                            | Edit previews, then applied changes                                           |
| [`lsp`](session.md)                  | `action` (`status`, `capabilities`, `reload`, `request`), `method`, `parameters`, `apply`                                                                                                                                                                                                        | Session state, a fresh session or a raw Language Server Protocol (LSP) result |

`diagnostics`, `navigate`, `bulk_navigate` and `symbols` are read-only. `edit` and `lsp` can write files.

## Arguments

Each tool takes flat arguments:

```json
{
  "action": "definition",
  "file": "src/Calculator.cs",
  "line": 12,
  "character": 9
}
```

An unknown or missing argument returns the error `invalid_request`. For an unknown argument, the message lists the valid names.
An array argument, such as `queries` of `bulk_navigate`, may also be sent as a JSON string.

### Symbol names

`navigate` and `edit` accept a `symbol` name instead of a position, for example `Calculator.Add`.
The name matches the end of the fully qualified name. A parameter list selects an overload, as in `Calculator.Add(int, int)`.

Generic arguments are optional unless a generic and a non-generic type share the name. A parameter type also matches its nullable form.

A constructor needs its parameter list. An ambiguous name returns the error `ambiguous_symbol` with up to 20 candidates, one per line.
Send any candidate symbol back unchanged. When candidates share a name, send the symbol with the candidate's file.
When they also share the file, as an explicit interface implementation and the public member of the same name, send the candidate's file, line and character.
An unknown name returns the error `symbol_not_found`. When symbols with a similar name exist, it lists up to 10 of them as candidates, which you can also send back unchanged.

| Unknown name                                                  | Error                                                                                                                  |
| ------------------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------- |
| Container of a qualified name not found, as in `Nope.Missing` | Says that no type matches the container, and names up to 10 types with a similar name. Each type is named once.        |
| Container found, as in `Calculator.Missing`                   | Says that the type has no such member, and lists its members with a similar name. Without any, it points to `members`. |

### Files and positions

Paths are relative to the workspace. Input coordinates start at 1, with characters counted as UTF-16 code units.
Only raw requests keep zero-based LSP positions.

A position that touches no symbol, such as the space or punctuation beside a name, returns the error `symbol_not_found` instead of an empty result.
When a symbol lies near it on the line, the message names that symbol and its position. This applies to `navigate`, `bulk_navigate` and the `rename` of `edit`.

When no file has the given path, a `file` may be a file name or a path suffix, such as `Calculator.cs` or `Math/Calculator.cs`.
It must match whole path segments and name exactly one workspace file. The response then starts with a `resolved file: path` line.
When several files match, the error `ambiguous_file` lists up to 20 of them. In `bulk_navigate`, it fills the section of each query that names the file, and the other queries run.
This applies to `file` of `navigate`, `bulk_navigate`, `symbols` and `edit`, and to `file` of `diagnostics` and of `symbols` with `unused` when it has no glob characters. It does not apply to `newName`.

## Results

Results are compact text lines, with positions written `line:character`. Failed calls start with `error CODE: message` and set `isError`.
Raw requests and `capabilities` return JSON.

A final `truncated:` line gives the total and the next offset when `limit` omitted results:

```text
truncated: 300 locations in total, next offset: 50. Raise limit or narrow the query.
```

Send the next offset as `offset` to read the next page. `offset` skips that many results and never changes the totals.
`navigate`, `bulk_navigate`, `symbols` and `diagnostics` accept it, and a negative offset returns `invalid_request`.
An offset past the last result returns a line that gives the total.
Pages do not overlap because results keep a fixed order. Locations, related symbols and members are in file and position order, with inherited members after the type's own.
Workspace symbols are ordered by how well the name matches, then by file and position. Diagnostics are in file, line and character order.

## Errors

| Code               | When                                                                                                      | What to do                                                        |
| ------------------ | --------------------------------------------------------------------------------------------------------- | ----------------------------------------------------------------- |
| `invalid_request`  | An argument is missing, unknown, out of range, or names an expired proposal.                              | Fix the argument the message names, then call again.              |
| `invalid_settings` | `reload` finds `.roslyn-bridge.json` invalid.                                                             | Fix the faults in the message, then reload again.                 |
| `stale_edit`       | A file the proposal edits, or a project, props, solution or editorconfig file, changes after the preview. | Request a new preview.                                            |
| `loading`          | Roslyn does not finish loading the workspace before the startup timeout.                                  | Retry the same call, because the load continues.                  |
| `timeout`          | The call does not finish before the request timeout.                                                      | Narrow the query, or raise `requestTimeout`.                      |
| `cancelled`        | The client cancels the call while the bridge applies an edit.                                             | Read the receipt, because some files may already be written.      |
| `lsp_error`        | Roslyn fails the request, or returns data the bridge cannot read.                                         | Call again. If it fails again, run `lsp` with `action=reload`.    |
| `io_error`         | The bridge cannot read or write a file, or cannot start the Roslyn server.                                | Check the permissions and the path in the message.                |
| `result_too_large` | The result exceeds 32 000 characters.                                                                     | Lower `limit` or narrow the query.                                |
| `internal_error`   | An applied edit fails with an unexpected error.                                                           | Check the files in the receipt. Report the message as a bug.      |
| `symbol_not_found` | No declaration matches `symbol`, or the position touches no symbol.                                       | Send a candidate from the message back, or search with `symbols`. |
| `ambiguous_symbol` | `symbol` matches several declarations.                                                                    | Send one of the listed candidates back unchanged.                 |
| `ambiguous_file`   | `file` matches several workspace files.                                                                   | Send more of the path.                                            |

## Limits

Edits must stay inside the workspace. The bridge rejects symbolic links below its root.
Each file replacement is atomic, but a failed operation across several files can leave partial changes.

Diagnostics scans cover at most 1000 files. An edit can affect up to 256 files, with 8 MiB per file and 64 MiB in total.
