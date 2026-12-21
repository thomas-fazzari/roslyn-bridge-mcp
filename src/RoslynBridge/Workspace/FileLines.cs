// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Editing;

namespace RoslynBridge.Workspace;

/// <summary>
/// The untrimmed lines of a source text, addressed by one-based line number.
/// </summary>
internal sealed class FileLines(string source)
{
    private readonly List<LineSpan> _lines = TextEdits.GetLines(source);

    public int Count => _lines.Count;

    public ReadOnlySpan<char> this[int line] =>
        source.AsSpan(_lines[line - 1].Start, _lines[line - 1].Length);

    public bool Contains(int line) => line >= 1 && line <= _lines.Count;
}
