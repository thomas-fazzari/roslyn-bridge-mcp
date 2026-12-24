// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Lsp.Protocol;
using RoslynBridge.Workspace;

namespace RoslynBridge.Edits;

internal static class TextEdits
{
    internal const int MAXIMUM_TEXT_EDIT_COUNT = 10_000;

    public static Result<string> Apply(string source, IReadOnlyList<TextEdit> edits)
    {
        if (edits.Count > MAXIMUM_TEXT_EDIT_COUNT)
        {
            return ToolError.InvalidRequest(
                $"The edit exceeds {MAXIMUM_TEXT_EDIT_COUNT} text changes."
            );
        }

        var lines = TextLines.GetLines(source);
        var parseResult = edits.Select((edit, index) => Parse(edit, index, lines)).All();
        if (parseResult.IsError(out var error, out var parsed))
            return error;

        var changes = parsed
            .OrderBy(change => change.Start)
            .ThenBy(change => change.End)
            .ThenBy(change => change.Index);
        var result = new StringBuilder(source.Length);
        var offset = 0;
        foreach (var change in changes)
        {
            if (change.Start < offset || change.End < change.Start)
                return ToolError.InvalidLspData("Text edit ranges overlap or run backwards.");

            result.Append(source, offset, change.Start - offset).Append(change.Text);
            offset = change.End;
            if (result.Length > WorkspaceEditService.MAXIMUM_FILE_BYTES)
                return ToolError.InvalidRequest("The edited document exceeds the size limit.");
        }

        result.Append(source, offset, source.Length - offset);
        return result.ToString();
    }

    private static Result<Change> Parse(TextEdit edit, int index, List<LineSpan> lines) =>
        GetOffset(edit.Range.Start, lines) is not { } start
        || GetOffset(edit.Range.End, lines) is not { } end
            ? ToolError.InvalidLspData("The text edit position is outside the document.")
            : new Change(start, end, edit.NewText, index);

    /// <summary>
    /// Null for a position outside the document.
    /// </summary>
    private static int? GetOffset(LspPosition position, List<LineSpan> lines)
    {
        var (line, character) = (position.Line, position.Character);
        return line < 0 || line >= lines.Count || character < 0 || character > lines[line].Length
            ? null
            : lines[line].Start + character;
    }

    private sealed record Change(int Start, int End, string Text, int Index);
}
