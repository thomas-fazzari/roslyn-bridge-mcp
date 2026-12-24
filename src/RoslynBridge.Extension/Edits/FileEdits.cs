// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace RoslynBridge.Extension;

/// <summary>
/// The changes of one file, each on whole words, in position order and without overlap.
/// </summary>
/// <param name="Contested">The changes where the frameworks of the file need different texts.</param>
internal sealed record FileEdits(
    SourceText Original,
    IReadOnlyList<TextChange> Changes,
    IReadOnlyList<TextChange> Contested
)
{
    /// <summary>
    /// Merges the changes of each framework of a file. The longest text wins where they differ,
    /// since a framework only adds a qualifier such as <c>this.</c> to the new name.
    /// </summary>
    public static FileEdits Merge(
        SourceText original,
        IReadOnlyList<IReadOnlyList<TextChange>> alternatives
    )
    {
        var source = original.ToString();
        var contested = new List<TextChange>();
        var merged = new List<TextChange>();
        foreach (var span in ChangedWords(source, alternatives.SelectMany(changes => changes)))
        {
            var texts = alternatives
                .Select(changes => changes.Where(change => span.Contains(change.Span)).ToList())
                .Where(changes => changes.Count > 0)
                .Select(changes => TextWithin(source, span, changes))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            var change = new TextChange(span, texts.MaxBy(text => text.Length)!);
            merged.Add(change);
            if (texts.Count > 1)
                contested.Add(change);
        }

        return new FileEdits(original, merged, contested);
    }

    /// <summary>
    /// Maps a position outside the changes, or at the start of one, to the changed text.
    /// </summary>
    public int Map(int position) =>
        position
        + Changes
            .TakeWhile(change => change.Span.Start < position)
            .Sum(change => change.NewText!.Length - change.Span.Length);

    public RenamedFile ToRenamedFile(string path) =>
        new(
            path.ToLspUri(),
            [
                .. Changes.Select(change => new RenameEdit(
                    Original.Lines.ToLspRange(change.Span),
                    change.NewText!
                )),
            ]
        );

    // Roslyn trims the common start and end of a change, so a rename of foo to food inserts a d
    private static List<TextSpan> ChangedWords(string source, IEnumerable<TextChange> changes)
    {
        var words = new List<TextSpan>();
        foreach (var span in changes.Select(change => WholeWords(source, change.Span)).Order())
        {
            if (words.Count > 0 && words[^1].IntersectsWith(span))
            {
                words[^1] = TextSpan.FromBounds(words[^1].Start, Math.Max(words[^1].End, span.End));
            }
            else
            {
                words.Add(span);
            }
        }

        return words;
    }

    private static TextSpan WholeWords(string source, TextSpan span)
    {
        var (start, end) = (span.Start, span.End);
        while (start > 0 && SyntaxFacts.IsIdentifierPartCharacter(source[start - 1]))
        {
            start--;
        }

        while (end < source.Length && SyntaxFacts.IsIdentifierPartCharacter(source[end]))
        {
            end++;
        }

        return TextSpan.FromBounds(start, end);
    }

    private static string TextWithin(
        string source,
        TextSpan span,
        IReadOnlyList<TextChange> changes
    )
    {
        var text = new StringBuilder();
        var position = span.Start;
        foreach (var change in changes.OrderBy(change => change.Span))
        {
            text.Append(source, position, change.Span.Start - position).Append(change.NewText);
            position = change.Span.End;
        }

        return text.Append(source, position, span.End - position).ToString();
    }
}
