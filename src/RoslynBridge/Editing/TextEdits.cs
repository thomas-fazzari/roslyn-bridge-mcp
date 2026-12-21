// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Buffers;
using RoslynBridge.Lsp.Protocol;

namespace RoslynBridge.Editing;

internal static class TextEdits
{
    internal const int MAXIMUM_TEXT_EDIT_COUNT = 10_000;

    // Roslyn's SourceText line breaks, which LSP positions count
    internal static readonly SearchValues<char> LineBreaks = SearchValues.Create(
        "\r\n\u0085\u2028\u2029"
    );

    public static Result<string> Apply(string source, IReadOnlyList<TextEdit> edits)
    {
        if (edits.Count > MAXIMUM_TEXT_EDIT_COUNT)
        {
            return ToolError.InvalidRequest(
                $"The edit exceeds {MAXIMUM_TEXT_EDIT_COUNT} text changes."
            );
        }

        var lines = GetLines(source);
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

    internal static List<LineSpan> GetLines(ReadOnlySpan<char> source)
    {
        var lines = new List<LineSpan>();
        var start = 0;
        while (source[start..].IndexOfAny(LineBreaks) is >= 0 and var length)
        {
            lines.Add(new LineSpan(start, length));
            start += length;
            start += LineBreakLength(source[start..]);
        }

        lines.Add(new LineSpan(start, source.Length - start));
        return lines;
    }

    /// <param name="text">Starts with a line break.</param>
    internal static int LineBreakLength(ReadOnlySpan<char> text) =>
        text is ['\r', '\n', ..] ? 2 : 1;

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

/// <summary>
/// The length excludes the line break.
/// </summary>
internal readonly record struct LineSpan(int Start, int Length);
