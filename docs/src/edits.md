# Edits

The `edit` tool returns an edit preview whose first line is its proposal ID. Apply that preview with the same action:

```json
{ "action": "rename", "proposalId": "id-from-preview", "apply": true }
```

For `rename`, a `newName` that Roslyn rejects, such as a name with a dot, returns the error `invalid_request`.

A rename includes the uses in inactive `#if` branches, as described in [Inactive and generated code](navigation.md#inactive-and-generated-code).
When the target frameworks of a file need different texts, the bridge writes one that keeps the same declaration in each of them, such as `this.count` where only one framework has a local named `count`. When no such text exists, the rename returns `invalid_request` and writes nothing.

## Code actions

Request the listing with `action=code_actions`, then send its proposal ID and zero-based `actionIndex` to resolve a preview.
Apply the preview with its new proposal ID. Set `endLine` and `endCharacter` when an action needs a selection.
Some Roslyn commands reveal their edits only when executed.

To fix a diagnostic without its position, pass its code as `diagnostic` with `file`, and optionally `line`.
The listing then shows only the fixes for its first occurrence.
Nested actions appear as one entry per choice, titled with their menu path, such as `Introduce parameter for 'x' > into new overload`.
A fix-all action appears once per scope, such as `Fix All: Remove unnecessary usings (Document)`, and fixes every occurrence in that scope.
Entries under `Suppress or configure issues` are hidden, and a final line counts them. Set `all` to list them. Indexes count hidden entries, so they stay the same with `all` and can skip numbers without it.

`apply: true` also works without a preview: on a fresh `rename`, on a code action listing with `actionIndex`, or on a fresh `code_actions` request with `actionIndex`.

## Previews

A preview lists each file operation, followed by its changed excerpts with their one-based start:

```text
proposal 3f2a9c: 1 file, not applied
change src/Calculator.cs
@@ 12:9
- int Add(int a, int b)
+ int Compute(int a, int b)
```

Excerpts keep some unchanged context. A `preview truncated:` line marks changes that exceed the display limit.
The preview response is limited to 32 000 characters. A `truncated:` line marks omitted files or warnings.
These limits apply to the preview only. Applying writes the whole edit.

Proposals expire after five minutes. A reload or a Roslyn restart discards them. A proposal becomes stale when a file it edits changes, or when a project, props, solution or editorconfig file changes.
On `stale_edit`, request a new preview. Changes to other source files keep the proposal valid.
After an applied file creation or rename, the bridge waits for Roslyn to attach the new file to its project, and reloads Roslyn only if that takes too long.

## Code left broken

The diagnostics of a changed file come from one target framework. They leave out the other frameworks, inactive `#if` branches, generated code and the files that use it. A preview and a receipt name the errors that the edit adds there. These lines do not stop the edit. They come before the files of a preview and after the file operations of a receipt:

```text
not updated in inactive code: src/Legacy.cs 12:9
breaks inactive code (!DEBUG): src/Report.cs 16:16 CS0103 The name 'Pad' does not exist in the current context
breaks net8.0: src/Tone.cs 5:36 CS0117 'Backup' does not contain a definition for 'Read'
breaks generated code: Hello.g.cs 5:41 CS0117 'Text' does not contain a definition for 'Prefix'
breaks a use of generated code: src/Orders.cs 9:52 CS1061 'OrderContext' does not contain a definition for 'Order'
```

| Line                                      | Meaning                                                                                                                                                                               |
| ----------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `not updated in inactive code`            | The name is in an inactive branch but binds to nothing there. Read each place and edit it by hand if it is a use. The positions are those before the edit.                            |
| `breaks inactive code`                    | The parentheses give the preprocessor symbols that compile the branch.                                                                                                                |
| `breaks net8.0`                           | This target framework has the error, for example because a `using` alias in an `#if` gives the name another declaration there. An error that several frameworks share is listed once. |
| `breaks generated code`                   | A source generator writes this file. Change the generator or its input, or choose another edit.                                                                                       |
| `breaks a use of generated code`          | The generator no longer writes a member that this file uses. Edit the file by hand.                                                                                                   |
| `inactive and generated code not checked` | The check failed or took more than a third of the request timeout. The line gives the reason.                                                                                         |

Inactive branches in other files are checked when the edit removes or changes a declaration's name, modifiers, type, base list or primary constructor, and the branch writes the declaration's or containing type's name.

An edit that would write conflict markers returns `invalid_request`.

## Receipts

Applying returns a receipt without source excerpts.
The first line says whether the writes finished and whether Roslyn was refreshed. One line per completed operation follows, so a path can appear more than once.
If a later step fails, the response starts with the error and the failed step, followed by the receipt of completed writes.
Inspect both before retrying. After an application failure, the bridge reloads Roslyn on the next request.
Large receipts keep their totals and end with a `truncated:` line when some operations are omitted. An oversized command result is omitted.
A successful receipt ends with the errors and warnings of the changed C# files, in the `diagnostics` format, so checking the edit needs no further call.
The bridge skips the check above 128 changed files or when it fails. Run `diagnostics` on the changed files then.
