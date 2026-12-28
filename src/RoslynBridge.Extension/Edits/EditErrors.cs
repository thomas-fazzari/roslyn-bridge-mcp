// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using Microsoft.CodeAnalysis;

namespace RoslynBridge.Extension;

internal static class EditErrors
{
    // An edit moves lines and a rename changes messages, so either one identifies a known error
    private static readonly Func<BrokenCode, BrokenCode, bool>[] _matches =
    [
        (known, error) => known == error,
        (known, error) =>
            string.Equals(known.Code, error.Code, StringComparison.Ordinal)
            && string.Equals(known.Message, error.Message, StringComparison.Ordinal),
        (known, error) =>
            string.Equals(known.Code, error.Code, StringComparison.Ordinal)
            && known.Position == error.Position,
    ];

    /// <summary>
    /// The errors of <paramref name="after"/>, less one for each error of <paramref name="before"/>.
    /// </summary>
    public static async Task<IReadOnlyList<BrokenCode>> NewErrorsAsync(
        IEnumerable<Document> before,
        Document after,
        CodeOrigin origin,
        CancellationToken cancellationToken
    )
    {
        List<BrokenCode> errors = [.. await ErrorsAsync(after, origin, cancellationToken)];
        if (errors.Count == 0)
            return [];

        var known = new List<BrokenCode>();
        foreach (var document in before)
        {
            List<BrokenCode> previous = [.. await ErrorsAsync(document, origin, cancellationToken)];
            if (
                document.Id != after.Id
                && after.Project.Solution.GetDocument(document.Id) is { } edited
            )
            {
                // Errors that stay in another edited file did not move into this created file
                Subtract(previous, [.. await ErrorsAsync(edited, origin, cancellationToken)]);
            }

            known.AddRange(previous);
        }

        Subtract(errors, known);
        return errors;
    }

    private static void Subtract(List<BrokenCode> errors, List<BrokenCode> known)
    {
        foreach (var matches in _matches)
        {
            known.RemoveAll(old =>
            {
                var index = errors.FindIndex(error => matches(old, error));
                if (index < 0)
                    return false;

                errors.RemoveAt(index);
                return true;
            });
        }
    }

    private static async Task<IReadOnlyList<BrokenCode>> ErrorsAsync(
        Document document,
        CodeOrigin origin,
        CancellationToken cancellationToken
    )
    {
        var model = (await document.GetSemanticModelAsync(cancellationToken))!;
        return
        [
            .. model
                .GetDiagnostics(cancellationToken: cancellationToken)
                .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
                .Select(diagnostic => new BrokenCode(
                    document is SourceGeneratedDocument generated
                        ? generated.HintName
                        : document.FilePath!,
                    origin,
                    diagnostic.Location.GetLineSpan().StartLinePosition.ToLspPosition(),
                    diagnostic.Id,
                    diagnostic.GetMessage(CultureInfo.InvariantCulture)
                )),
        ];
    }
}
