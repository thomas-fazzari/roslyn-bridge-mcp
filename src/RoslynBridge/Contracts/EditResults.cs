// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using static RoslynBridge.Contracts.ResultText;

namespace RoslynBridge.Contracts;

internal closed record FileOperation(string Path)
{
    public string Name =>
        this switch
        {
            FileChanged => "change",
            FileCreated => "create",
            FileRenamed => "rename",
            FileDeleted => "delete",
        };
}

internal sealed record FileChanged(string Path) : FileOperation(Path);

internal sealed record FileCreated(string Path) : FileOperation(Path);

internal sealed record FileRenamed(string OldPath, string Path) : FileOperation(Path);

internal sealed record FileDeleted(string Path) : FileOperation(Path);

/// <summary>
/// Text before and after an edit from one-based starts, with some unchanged context.
/// </summary>
internal sealed record TextChange(
    SourcePosition BeforeStart,
    string Before,
    SourcePosition AfterStart,
    string After
);

internal sealed record FilePreview(
    FileOperation Operation,
    IReadOnlyList<TextChange> Changes,
    bool Truncated
);

/// <param name="Result">What Roslyn returned for the command, if anything.</param>
internal sealed record CommandExecuted(JsonElement? Result);

internal sealed record CommandNotExecuted
{
    private CommandNotExecuted() { }

    public static CommandNotExecuted Instance { get; } = new();
}

internal readonly union CommandRun(CommandExecuted, CommandNotExecuted);

internal sealed record WrittenEdit(
    IReadOnlyList<FileOperation> Operations,
    CommandRun? Command = null
)
{
    public int FileCount =>
        Operations.Select(operation => operation.Path).Distinct(StringComparer.Ordinal).Count();

    public WrittenEdit Merge(WrittenEdit command) =>
        command with
        {
            Operations = [.. Operations, .. command.Operations],
        };

    internal void Write(StringBuilder text, string status, string refresh, int budget)
    {
        text.Append(status)
            .Append(": ")
            .Append(Count(FileCount, "file", "files"))
            .Append(", ")
            .Append(Count(Operations.Count, "operation", "operations"))
            .Append(", ")
            .Append(refresh)
            .Append('\n');

        AppendCounted(text, [.. Operations.Select(OperationLine)], "operations", budget);

        if (Command is not { } command)
            return;

        text.Append(
            command switch
            {
                CommandExecuted => "command executed",
                CommandNotExecuted => "command not executed",
            }
        );
        if (command is CommandExecuted { Result: { } value })
        {
            var commandResult = Json(value);
            text.Append(
                text.Length + commandResult.Length + 10 <= budget
                    ? $", result {commandResult}"
                    : ", result omitted: too large to show"
            );
        }

        text.Append('\n');
    }
}

internal sealed record EditReceipt(WrittenEdit Written) : ToolResult
{
    public DiagnosticReport? Diagnostics { get; init; }

    public IReadOnlyList<string> Warnings { get; init; } = [];

    // The client must learn which files changed, so the receipt drops trailing operations instead of failing
    public override bool MustDeliver => true;

    internal override void Write(StringBuilder text, int budget)
    {
        Written.Write(text, "applied", "Roslyn synchronized", budget);
        AppendWarnings(text, Warnings, budget);
        Diagnostics?.Write(text, budget);
    }
}

/// <param name="Command">The command a code action runs when applied.</param>
internal sealed record ProposalPreview(
    string ProposalId,
    IReadOnlyList<FilePreview> Files,
    JsonElement? Command
) : ToolResult
{
    public IReadOnlyList<string> Warnings { get; init; } = [];

    public bool Truncated => Files.Any(file => file.Truncated);

    internal override void Write(StringBuilder text, int budget)
    {
        text.Append("proposal ")
            .Append(ProposalId)
            .Append(": ")
            .Append(Count(Files.Count, "file", "files"))
            .Append(", not applied\n");
        AppendWarnings(text, Warnings, budget / 2);
        var shown = AppendWithin(text, Files.Select(FileBlock), budget);
        if (
            Command is { } command
            && AppendWithin(text, [$"command {Json(command)}\n"], budget) == 0
        )
        {
            text.Append("command omitted: too large to show\n");
        }

        if (shown < Files.Count)
        {
            text.Append(
                CultureInfo.InvariantCulture,
                $"truncated: {shown} of {Files.Count} files shown\n"
            );
        }

        if (Truncated)
            text.Append("preview truncated: some changes are not shown in full\n");
    }

    private static string FileBlock(FilePreview file)
    {
        var text = new StringBuilder(OperationLine(file.Operation));
        foreach (var change in file.Changes)
        {
            var from = Position(change.BeforeStart);
            var to = Position(change.AfterStart);
            text.Append("@@ ").Append(from);
            if (!string.Equals(from, to, StringComparison.Ordinal))
                text.Append(" -> ").Append(to);

            text.Append('\n');
            AppendHunkLines(text, '-', change.Before);
            AppendHunkLines(text, '+', change.After);
        }

        return text.ToString();
    }

    private static void AppendHunkLines(StringBuilder text, char prefix, string excerpt)
    {
        if (excerpt.Length == 0)
            return;

        foreach (var line in excerpt.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'))
        {
            text.Append(prefix).Append(' ').Append(line).Append('\n');
        }
    }
}
