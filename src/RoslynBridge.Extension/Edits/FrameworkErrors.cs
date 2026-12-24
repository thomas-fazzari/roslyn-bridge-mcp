// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace RoslynBridge.Extension;

/// <summary>
/// The errors that an edit adds in some target frameworks of a changed file. The diagnostics of a file
/// come from one framework, and another one can give the same name another declaration.
/// </summary>
internal static class FrameworkErrors
{
    private const string PREFIX = "framework ";

    public static async Task<IReadOnlyList<BrokenCode>> FindAsync(
        Solution solution,
        IReadOnlyDictionary<string, SourceText?> texts,
        IReadOnlyList<LostDeclarations> lost,
        CancellationToken cancellationToken
    )
    {
        var errors = new List<BrokenCode>();
        var names = lost.SelectMany(declarations => declarations.Names)
            .ToHashSet(StringComparer.Ordinal);
        var after = solution.WithTexts(texts);
        List<Document> changed = [.. texts.Keys.SelectMany(solution.DocumentsAt)];
        foreach (var path in texts.Keys)
        {
            List<Document> before = [.. solution.DocumentsAt(path)];
            List<Document> documents = [.. after.DocumentsAt(path)];
            if (documents.Count < 2)
                continue;

            var root = (await documents[0].GetSyntaxRootAsync(cancellationToken))!;
            var isConditional =
                root.GetFirstDirective(node => node is IfDirectiveTriviaSyntax) is not null;
            if (!isConditional && !await IsContestedAsync(before, names, cancellationToken))
                continue;

            foreach (var document in documents)
            {
                errors.AddRange(
                    await EditErrors.NewErrorsAsync(
                        (before.Count == 0 ? changed : before).Where(other =>
                            other.Project.Id == document.Project.Id
                        ),
                        document,
                        PREFIX + FrameworkOf(document.Project),
                        cancellationToken
                    )
                );
            }
        }

        return errors;
    }

    /// <summary>
    /// Whether a place that holds one of <paramref name="names"/> has another declaration in each framework.
    /// </summary>
    private static async Task<bool> IsContestedAsync(
        IReadOnlyList<Document> documents,
        HashSet<string> names,
        CancellationToken cancellationToken
    )
    {
        if (names.Count == 0)
            return false;

        var bound = new Dictionary<int, DeclarationKey?>();
        foreach (var document in documents)
        {
            var root = (await document.GetSyntaxRootAsync(cancellationToken))!;
            var model = (await document.GetSemanticModelAsync(cancellationToken))!;
            foreach (var token in root.DescendantTokens())
            {
                if (
                    token.IsKind(SyntaxKind.IdentifierToken)
                    && names.Contains(token.ValueText)
                    && model.GetSymbolInfo(token.Parent!, cancellationToken).Symbol is { } symbol
                    && !bound.TryAdd(token.SpanStart, symbol.OriginalDefinition.DeclarationKey)
                    && bound[token.SpanStart] != symbol.OriginalDefinition.DeclarationKey
                )
                {
                    return true;
                }
            }
        }

        return false;
    }

    // Roslyn names the project of a framework App(net10.0)
    private static string FrameworkOf(Project project) =>
        project.Name.LastIndexOf('(') is >= 0 and var start && project.Name.EndsWith(')')
            ? project.Name[(start + 1)..^1]
            : project.Name;
}
