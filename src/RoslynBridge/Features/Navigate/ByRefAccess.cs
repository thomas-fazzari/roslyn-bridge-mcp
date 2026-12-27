// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Workspace;

namespace RoslynBridge.Features.Navigate;

internal static class ByRefAccess
{
    private static readonly string[] _readers = ["Volatile.Read", "Interlocked.Read"];
    private static readonly string[] _writers = ["Volatile.Write"];

    /// <summary>
    /// Roslyn highlights every by-reference argument as a write. A <c>ref</c> argument reads and writes unless the call is a known reader or writer.
    /// </summary>
    public static ByRefUse Of(FileLines? lines, SourcePosition position)
    {
        if (lines?.Contains(position.Line) is not true || position.Character < 1)
            return ByRefUse.None;

        var line = lines[position.Line];
        var before = WithoutQualifier(line[..Math.Min(position.Character - 1, line.Length)])
            .TrimEnd();
        if (EndsWithKeyword(before, "out"))
            return ByRefUse.Write;

        if (!EndsWithKeyword(before, "ref"))
            return ByRefUse.None;

        var call = before[..^"ref".Length].TrimEnd();
        if (!call.EndsWith('('))
            return ByRefUse.ReadWrite;

        call = call[..^1].TrimEnd();
        if (EndsWithAny(call, _readers))
            return ByRefUse.Read;

        return EndsWithAny(call, _writers) ? ByRefUse.Write : ByRefUse.ReadWrite;
    }

    private static bool EndsWithAny(ReadOnlySpan<char> text, string[] names)
    {
        foreach (var name in names)
        {
            if (text.EndsWith(name, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static ReadOnlySpan<char> WithoutQualifier(ReadOnlySpan<char> text)
    {
        text = text.TrimEnd();
        if (!text.EndsWith('.'))
            return text;

        var end = text.Length - 1;
        while (end > 0)
        {
            var current = text[end - 1];
            if (IsNameCharacter(current))
            {
                end--;
            }
            else if (current is ']' or ')')
            {
                var open = SkipBalanced(text, end - 1);
                if (open < 0)
                    break;

                end = open;
            }
            else
            {
                break;
            }
        }

        return text[..end];
    }

    private static int SkipBalanced(ReadOnlySpan<char> text, int close)
    {
        var expected = new Stack<char>();
        for (var index = close; index >= 0; index--)
        {
            switch (text[index])
            {
                case ']':
                    expected.Push('[');
                    break;
                case ')':
                    expected.Push('(');
                    break;
                case '[' or '(':
                    if (expected.Count == 0 || expected.Pop() != text[index])
                        return -1;

                    if (expected.Count == 0)
                        return index;

                    break;
            }
        }

        return -1;
    }

    private static bool EndsWithKeyword(ReadOnlySpan<char> text, string keyword) =>
        text.EndsWith(keyword, StringComparison.Ordinal)
        && (text.Length == keyword.Length || !IsNameCharacter(text[^(keyword.Length + 1)]));

    private static bool IsNameCharacter(char character) =>
        char.IsLetterOrDigit(character) || character is '_' or '.';
}

internal enum ByRefUse
{
    None = 0,
    Read = 1,
    Write = 2,
    ReadWrite = 3,
}
