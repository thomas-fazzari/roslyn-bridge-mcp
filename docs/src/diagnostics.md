# Diagnostics

Omit `file` to scan C# files or use a glob such as `src/**/*.cs`. Braces list alternatives, so `src/{Calculator,Program}.cs` checks two files in one call. Only `.cs` and `.csx` files are analyzed.

`severity` defaults to `warning`, which reports errors and warnings. A [settings file](settings.md) can change that default for the project. Set it to `information` or `hint` to include analyzer suggestions.

Each file with diagnostics is followed by one indented line per diagnostic, then a totals line:

```text
src/Problems.cs
  5:19 error CS0246 The type or namespace name 'List<>' could not be found
4 files checked, 1 diagnostic in 1 file, 3 below the severity
```

`ids` lists diagnostic codes, such as `["CS0246", "IDE0005"]`. Codes match without regard to case, and `ids` applies before `severity`.
The report lists and counts only matching diagnostics, and its totals line ends with `filtered by ids`. A filtered result without matches does not mean the workspace is clean.

`summary` returns one line per code instead of one line per diagnostic. It lists the code, its count, its severity, one example location and its message.
Lines are sorted by count, then by code. `limit` and `offset` count code lines, and the totals line still counts diagnostics:

```text
CS0246 x12 error src/Problems.cs:5:19 The type or namespace name 'List<>' could not be found
IDE0005 x3 hint src/Program.cs:1:1 Using directive is unnecessary.
4 files checked, 15 diagnostics in 2 files
```

A line starting with `incomplete:` lists files not attached to a project, for example a file outside every project.
These files get no semantic diagnostics. A newly created file gets a few seconds to join its project first.

`limit` defaults to 50 and accepts 1 to 250. After a `truncated:` line, omitted files are not necessarily clean.
