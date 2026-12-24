// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace RoslynBridge.Extension;

/// <summary>
/// The names of the types and members that a project declares before an edit and not after it,
/// or with other modifiers.
/// </summary>
/// <param name="Parameters">The lost names that other code can only write in a named argument.</param>
internal sealed record LostDeclarations(
    Project Project,
    IReadOnlyCollection<string> Names,
    IReadOnlyCollection<string> Parameters
)
{
    /// <returns>One entry per project. A lost type stands for its members.</returns>
    public static async Task<IReadOnlyList<LostDeclarations>> FindAsync(
        Solution solution,
        IReadOnlyDictionary<string, SourceText?> texts,
        CancellationToken cancellationToken
    )
    {
        var after = solution.WithTexts(texts);
        var kept = await SignaturesAsync(
            texts.Keys.SelectMany(after.DocumentsAt),
            cancellationToken
        );
        var lost = new List<LostDeclarations>();
        foreach (
            var file in texts
                .Keys.SelectMany(solution.DocumentsAt)
                .GroupBy(
                    document => document.Project.FilePath ?? document.Project.Name,
                    StringComparer.Ordinal
                )
        )
        {
            var (names, parameters) = await LostNamesAsync(file, kept, cancellationToken);
            if (names.Count + parameters.Count > 0)
                lost.Add(new LostDeclarations(file.First().Project, names, parameters));
        }

        return lost;
    }

    public static async Task<IReadOnlyCollection<string>> NamesAsync(
        IEnumerable<Document> before,
        IEnumerable<Document> after,
        CancellationToken cancellationToken
    ) =>
        (
            await LostNamesAsync(
                before,
                await SignaturesAsync(after, cancellationToken),
                cancellationToken
            )
        ).Names;

    private static async Task<(
        IReadOnlySet<string> Names,
        IReadOnlySet<string> Parameters
    )> LostNamesAsync(
        IEnumerable<Document> documents,
        IReadOnlySet<string> kept,
        CancellationToken cancellationToken
    )
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var parameters = new HashSet<string>(StringComparer.Ordinal);
        foreach (var document in documents)
        {
            foreach (var declaration in await DeclarationsAsync(document, cancellationToken))
            {
                var signature = Signature(declaration);
                var container = declaration.Ancestors().FirstOrDefault(node => node.IsDeclaration);
                if (
                    kept.Contains(WithModifiers(signature, declaration))
                    || (container is not null && !kept.Contains(Signature(container)))
                )
                {
                    continue;
                }

                var isArgumentName =
                    declaration is ParameterSyntax && container is not RecordDeclarationSyntax;
                (isArgumentName ? parameters : names).UnionWith(Written(declaration));
                // A new modifier such as required also changes how code creates the type
                if (container is not null && kept.Contains(signature) && !isArgumentName)
                    names.UnionWith(Written(container));
            }
        }

        return (names, parameters);
    }

    private static IEnumerable<string> Written(SyntaxNode declaration) =>
        SymbolExtensions.WrittenAs(DeclaredName(declaration) ?? "");

    private static async Task<IReadOnlySet<string>> SignaturesAsync(
        IEnumerable<Document> documents,
        CancellationToken cancellationToken
    )
    {
        var signatures = new HashSet<string>(StringComparer.Ordinal);
        foreach (var document in documents)
        {
            foreach (var declaration in await DeclarationsAsync(document, cancellationToken))
            {
                var signature = Signature(declaration);
                signatures.Add(signature);
                signatures.Add(WithModifiers(signature, declaration));
            }
        }

        return signatures;
    }

    private static async Task<IEnumerable<SyntaxNode>> DeclarationsAsync(
        Document document,
        CancellationToken cancellationToken
    ) =>
        (await document.GetSyntaxRootAsync(cancellationToken))!
            .DescendantNodes(node =>
                node.HoldsDeclarations
                || node
                    is EnumDeclarationSyntax
                        or BaseMethodDeclarationSyntax
                        or DelegateDeclarationSyntax
                        or ParameterListSyntax
            )
            .Where(node =>
                node.IsDeclaration || node is EnumMemberDeclarationSyntax or ParameterSyntax
            );

    private static string WithModifiers(string signature, SyntaxNode declaration)
    {
        var modifiers = declaration
            .FirstAncestorOrSelf<MemberDeclarationSyntax>()!
            .Modifiers.Select(modifier => modifier.Text)
            .Order(StringComparer.Ordinal);
        return $"{signature} {string.Join(' ', modifiers)}";
    }

    private static string Signature(SyntaxNode declaration) =>
        string.Join(
            '.',
            declaration
                .AncestorsAndSelf()
                .Select(node =>
                    node switch
                    {
                        BaseNamespaceDeclarationSyntax space => space.Name.ToString(),
                        ConstructorDeclarationSyntax constructor => Types(
                            constructor.ParameterList
                        ),
                        MethodDeclarationSyntax method => DeclaredName(method)
                            + Arity(method.TypeParameterList)
                            + Types(method.ParameterList),
                        TypeDeclarationSyntax type => DeclaredName(type)
                            + Arity(type.TypeParameterList),
                        DelegateDeclarationSyntax type => DeclaredName(type)
                            + Arity(type.TypeParameterList),
                        _ => DeclaredName(node),
                    }
                )
                .OfType<string>()
        );

    private static string? DeclaredName(SyntaxNode node) =>
        node switch
        {
            BaseTypeDeclarationSyntax type => type.Identifier.ValueText,
            DelegateDeclarationSyntax type => type.Identifier.ValueText,
            ConstructorDeclarationSyntax constructor => constructor.Identifier.ValueText,
            MethodDeclarationSyntax method => method.Identifier.ValueText,
            PropertyDeclarationSyntax property => property.Identifier.ValueText,
            EventDeclarationSyntax member => member.Identifier.ValueText,
            EnumMemberDeclarationSyntax member => member.Identifier.ValueText,
            ParameterSyntax parameter => parameter.Identifier.ValueText,
            VariableDeclaratorSyntax variable => variable.Identifier.ValueText,
            _ => null,
        };

    private static string Arity(TypeParameterListSyntax? parameters) =>
        parameters is null ? "" : $"<{parameters.Parameters.Count}>";

    private static string Types(ParameterListSyntax parameters) =>
        $"({string.Join(',', parameters.Parameters.Select(parameter => parameter.Type))})";
}
