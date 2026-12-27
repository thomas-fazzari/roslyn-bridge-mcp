# Navigation

`navigate` runs one action on a symbol or a position. `bulk_navigate` runs up to 16 `navigate` queries in one call.

## Results

| Action                                                          | Result                                                                                                                                                                                                                                                                                                                      |
| --------------------------------------------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `definition`, `type_definition`, `implementation`, `references` | One line per file with its positions. `references` and `implementation` leave out source-generated code and count the omitted occurrences.                                                                                                                                                                                  |
| `reads`, `writes`                                               | The references that read or write a field, property, local, parameter or event, in the format of `references`. An empty result reads `no reads` or `no writes`.                                                                                                                                                             |
| `callers`, `callees`, `supertypes`, `subtypes`                  | One line per symbol: its declaration, its kind and its name. A caller that goes through a base or interface member names it on a `through` line. Calls that the compiler inserts, such as the `Dispose` of a `foreach`, count as calls. An empty result reads `no callers`, `no callees`, `no supertypes` or `no subtypes`. |
| `hover`                                                         | Plain text.                                                                                                                                                                                                                                                                                                                 |
| `expression`                                                    | One line per fact that the compiler gives about the expression or declared name at the position, as described in [Expression facts](#expression-facts).                                                                                                                                                                     |
| `source`                                                        | The saved text of each declaration, documentation comment included, after a `file:first-last kind name` header. A partial type returns every part.                                                                                                                                                                          |
| `members`                                                       | The type, then the members it declares grouped by file, with names relative to the type.                                                                                                                                                                                                                                    |
| `impact`                                                        | Sections headed by `## action`. A member gets its references, callers and implementations. A type gets its references and subtypes.                                                                                                                                                                                         |
| `bulk_navigate`                                                 | One section per query in request order, headed `## number action target`.                                                                                                                                                                                                                                                   |

With `inherited`, `members` follows the base classes in the workspace, nearest first, each under an `inherited from` line. A base class lists every member except private ones, constructors and finalizers. A `private protected` member counts as private. A member that a nearer type redeclares, such as an override, appears once. Base types outside the workspace, such as `System.Object`, are not listed. `inherited` with another action returns `invalid_request`.

Locations:

```text
src/Calculator.cs 12:9 40:17
```

Workspace files use relative paths. External and generated locations, and files behind a symbolic link, keep their absolute URI.
Location links use the target selection start. Use the `lsp` tool with `action=request` for full LSP ranges and metadata.

Reads and writes:

| Code                                                        | Counted as     |
| ----------------------------------------------------------- | -------------- |
| `x += 1`, `x++`, `out x`                                    | Write          |
| `Volatile.Read(ref x)`, `Interlocked.Read(ref x)`           | Read           |
| `Volatile.Write(ref x, 1)`                                  | Write          |
| Any other `ref x`, such as `Interlocked.Exchange(ref x, 0)` | Read and write |
| The declaration and its initializer                         | Neither        |

`limit` and `offset` apply to the filtered list. A `ref` argument to a method that only reads is still listed as a write unless the method is `Volatile.Read` or `Interlocked.Read`.

Related symbols with call sites:

```text
src/Consumer.cs:7:26 method MyApp.Consumer.Run(IGreeter)
  calls 7:59
```

Everything after the kind is a symbol name that `navigate` and `edit` accept unchanged, unless the line has no position.
In every result, a constructor has the kind `constructor`. An explicit constructor is named like `MyApp.Box.Box(int)`. A primary constructor has no declaration of its own, so its line names the type.
After `no callers`, a line says that reflection or code outside the workspace may still call the member.
When the Roslyn extension gives no answer, a last line says that compiler-inserted calls are not included.

## Options

| Option or case                 | Behavior                                                                                                                                                                                                                        |
| ------------------------------ | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `context`                      | Shows each position on its own line with its trimmed source line. For `callers`, call sites are in the caller's file. For `callees`, they are in the file of the method's body.                                                 |
| `callees`                      | Lists calls only, with the compiler-inserted ones, and counts the property, field and constant accesses and the methods outside the workspace it leaves out. When the body is in another file, a `call sites in` line names it. |
| Position on a usage            | `callers`, `callees`, `supertypes`, `subtypes` and `impact` start from the declaration the usage refers to.                                                                                                                     |
| `file` and `line` alone        | `source` and `members` use the innermost declaration around that line.                                                                                                                                                          |
| `impact` not fitting           | The largest sections are named with their sizes on a final `omitted to fit:` line. Request those alone.                                                                                                                         |
| `bulk_navigate`                | Runs its queries concurrently. Each takes the `action`, `symbol`, `file`, `line`, `character` and `inherited` of `navigate`, and `context`, `limit` and `offset` apply to every query.                                          |
| A failed `bulk_navigate` query | Shows its error line in its own section, and the others still run. If the call times out, finished sections stay and the rest report `timeout`.                                                                                 |

## Inactive and generated code

An `#if` branch that no loaded target framework compiles is inactive, such as the `#else` of `#if DEBUG`.
`references`, `reads`, `writes`, `callers`, `impact`, [unused code](symbols.md) and `rename` also search these branches. The bridge compiles the files whose inactive code holds the name again, with the preprocessor symbols that activate the branch.

Some occurrences bind to no declaration, for example because the branch needs a package that the project does not reference. A final line lists them, and none of them is a certain use:

```text
src/Report.cs 5:38 8:40
unresolved in inactive code: src/Legacy.cs 12:9
```

Uses in source-generated code are counted once per target framework, without positions. A symbol that only generated code calls gets this line instead of `no callers`:

```text
generated code: 2 more omitted. Use lsp request to list them.
```

Limits:

- At most 8 combinations of preprocessor symbols are compiled per symbol or edit. The occurrences in the other branches are unresolved.
- A use that does not write the name is not found, such as an operator or `new()` with a type taken from its target.
- Razor files, comments and strings are not searched.
- `implementation`, `callees`, `supertypes` and `subtypes` leave out inactive code.
- A caller declared in an inactive branch has a name that `navigate` does not find. Read it at its position.
- When the Roslyn extension gives no answer, inactive code is not searched.

## Expression facts

`navigate` with `expression` tells what the compiler knows about the expression or the declared name at a position.
`hover` describes a symbol. `expression` describes one use of it: the type, the conversion, the constant and the overload the compiler chose.
Give a position, or a `symbol` to read its declaration. A position on a member name reports its whole member access, on a callee its call, and on a created type its creation.

```text
expression Formatter.Format(42)
kind InvocationExpression
type string
nullability NotAnnotated/NotNull
src/Formatter.cs:12:19 method MyApp.Formatter.Format(int)
  doc Formats an Int32 value.
```

A fact that the compiler does not give has no line.

| Line                | Meaning                                                                                                                                                                                    |
| ------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| `expression`        | The text of the expression, with white space collapsed and cut at 200 characters.                                                                                                          |
| `kind`              | The Roslyn syntax kind.                                                                                                                                                                    |
| `type`, `converted` | The type, and the type after the conversion when it differs. A trailing `?` marks a nullable annotation.                                                                                   |
| `nullability`       | The annotation and the flow state, as in `Annotated/MaybeNull`. The flow state is `None` on a declaration without an initializer. Absent when nullable analysis is off.                    |
| `conversion`        | The words of the conversion, such as `implicit numeric`, `implicit reference` or `implicit user-defined op_Implicit`. Absent for identity.                                                 |
| `constant`          | The value as a C# literal, or `null`.                                                                                                                                                      |
| Symbol line         | The symbol the expression binds to, in the format of `callers`. A symbol from metadata or generated code keeps Roslyn's name and has no position.                                          |
| `instantiation`     | The constructed generic or the extension method as the code calls it. It follows the symbol line.                                                                                          |
| `doc`               | The summary of the documentation comment, cut at 400 characters. It follows the symbol line.                                                                                               |
| `no symbol: REASON` | The expression binds to no symbol. REASON is the Roslyn candidate reason, such as `OverloadResolutionFailure`. One indented symbol line per candidate follows, in file and position order. |
| `declaration`       | Replaces the `expression` line on the name that a declaration introduces. `type` is the declared type, or the return type of a method. A constant local or field has a `constant` line.    |

The symbol line of a `variable`, a local or parameter, has its bare name, which `navigate` does not accept.
A position that touches a symbol but has no expression and no declared name returns `no expression`. Move the position onto the name.
A position that touches no symbol returns the error `symbol_not_found`, as for other actions.
`context`, `limit` and `offset` do not apply.
`expression` needs the Roslyn extension of the bridge. Without it, or when it fails, the call returns the error `lsp_error`. The other actions keep working.
