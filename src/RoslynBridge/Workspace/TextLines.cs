// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Buffers;

namespace RoslynBridge.Workspace;

internal static class TextLines
{
    // Roslyn's SourceText line breaks, which its positions count. LSP names only \n, \r\n and \r
    internal static readonly SearchValues<char> LineBreaks = SearchValues.Create(
        "\r\n\u0085\u2028\u2029"
    );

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
}

/// <summary>
/// The length excludes the line break.
/// </summary>
internal readonly record struct LineSpan(int Start, int Length);
