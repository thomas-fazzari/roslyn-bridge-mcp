// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace RoslynBridge.Extension;

/// <summary>
/// The names of the types and members that a project declares before an edit and not after it,
/// or with other modifiers, types, base lists or primary constructors.
/// </summary>
/// <param name="Removed">Names whose declaration signature disappeared, used for unbound inactive-code warnings.</param>
/// <param name="Parameters">The lost names that other code can only write in a named argument.</param>
internal sealed record LostDeclarations(
    Project Project,
    IReadOnlyCollection<string> Names,
    IReadOnlyCollection<string> Removed,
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
            var (names, removed, parameters) = await LostNamesAsync(file, kept, cancellationToken);
            if (names.Count + parameters.Count > 0)
                lost.Add(new LostDeclarations(file.First().Project, names, removed, parameters));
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
        IReadOnlySet<string> Removed,
        IReadOnlySet<string> Parameters
    )> LostNamesAsync(
        IEnumerable<Document> documents,
        IReadOnlySet<string> kept,
        CancellationToken cancellationToken
    )
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var removed = new HashSet<string>(StringComparer.Ordinal);
        var parameters = new HashSet<string>(StringComparer.Ordinal);
        foreach (var document in documents)
        {
            foreach (var declaration in await DeclarationsAsync(document, cancellationToken))
            {
                var signature = Signature(declaration);
                var container = declaration.Ancestors().FirstOrDefault(node => node.IsDeclaration);
                if (
                    kept.Contains(WithDetails(signature, declaration))
                    || (container is not null && !kept.Contains(Signature(container)))
                )
                {
                    continue;
                }

                var signatureKept = kept.Contains(signature);
                var isArgumentName =
                    declaration is ParameterSyntax && container is not RecordDeclarationSyntax;
                string[] written = [.. Written(declaration)];
                (isArgumentName ? parameters : names).UnionWith(written);
                if (!signatureKept && !isArgumentName)
                    removed.UnionWith(written);

                // Modifiers, type changes, or unnamed members (indexers, operators) affect uses of the type
                if (
                    container is not null
                    && !isArgumentName
                    && (signatureKept || DeclaredName(declaration) is null)
                )
                {
                    names.UnionWith(Written(container));
                }
            }
        }

        return (names, removed, parameters);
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
                signatures.Add(WithDetails(signature, declaration));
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
                        or IndexerDeclarationSyntax
                        or BaseParameterListSyntax
            )
            .Where(node =>
                node.IsDeclaration || node is EnumMemberDeclarationSyntax or ParameterSyntax
            );

    private static string WithDetails(string signature, SyntaxNode declaration)
    {
        var modifiers = declaration
            .FirstAncestorOrSelf<MemberDeclarationSyntax>()!
            .Modifiers.Select(modifier => modifier.Text)
            .Order(StringComparer.Ordinal);
        return $"{signature} {string.Join(' ', modifiers)} | {DeclaredType(declaration)} | {BaseTypes(declaration)} | {ParameterDetails(declaration)}";
    }

    private static string ParameterDetails(SyntaxNode declaration) =>
        declaration switch
        {
            BaseMethodDeclarationSyntax method => TypesWithModifiers(method.ParameterList),
            DelegateDeclarationSyntax type => TypesWithModifiers(type.ParameterList),
            IndexerDeclarationSyntax indexer => TypesWithModifiers(indexer.ParameterList),
            TypeDeclarationSyntax { ParameterList: { } parameters } => TypesWithModifiers(
                parameters
            ),
            ParameterSyntax parameter => string.Join(
                ' ',
                parameter.Modifiers.Select(modifier => modifier.Text)
            ),
            _ => "",
        };

    private static string DeclaredType(SyntaxNode declaration) =>
        declaration switch
        {
            MethodDeclarationSyntax method => method.ReturnType.ToString(),
            DelegateDeclarationSyntax type => type.ReturnType.ToString(),
            OperatorDeclarationSyntax op => op.ReturnType.ToString(),
            ConversionOperatorDeclarationSyntax op => op.Type.ToString(),
            PropertyDeclarationSyntax property => property.Type.ToString(),
            IndexerDeclarationSyntax indexer => indexer.Type.ToString(),
            EventDeclarationSyntax member => member.Type.ToString(),
            VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax variable } =>
                variable.Type.ToString(),
            ParameterSyntax { Type: { } type } => type.ToString(),
            _ => "",
        };

    private static string BaseTypes(SyntaxNode declaration) =>
        declaration is BaseTypeDeclarationSyntax { BaseList: { } bases }
            ? string.Join(
                ',',
                bases
                    .Types.Select(baseType => baseType.Type.ToString())
                    .Order(StringComparer.Ordinal)
            )
            : "";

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
                        DestructorDeclarationSyntax => "~",
                        MethodDeclarationSyntax method => ExplicitPrefix(
                            method.ExplicitInterfaceSpecifier
                        )
                            + DeclaredName(method)
                            + Arity(method.TypeParameterList)
                            + Types(method.ParameterList),
                        OperatorDeclarationSyntax op =>
                            $"{ExplicitPrefix(op.ExplicitInterfaceSpecifier)}operator {op.CheckedKeyword.Text}{op.OperatorToken.Text}{Types(op.ParameterList)}",
                        ConversionOperatorDeclarationSyntax op =>
                            $"{ExplicitPrefix(op.ExplicitInterfaceSpecifier)}{op.ImplicitOrExplicitKeyword.Text} operator {op.CheckedKeyword.Text}{op.Type}{Types(op.ParameterList)}",
                        IndexerDeclarationSyntax indexer =>
                            $"{ExplicitPrefix(indexer.ExplicitInterfaceSpecifier)}this{Types(indexer.ParameterList)}",
                        PropertyDeclarationSyntax property => ExplicitPrefix(
                            property.ExplicitInterfaceSpecifier
                        ) + DeclaredName(property),
                        EventDeclarationSyntax member => ExplicitPrefix(
                            member.ExplicitInterfaceSpecifier
                        ) + DeclaredName(member),
                        TypeDeclarationSyntax type => DeclaredName(type)
                            + Arity(type.TypeParameterList),
                        DelegateDeclarationSyntax type => DeclaredName(type)
                            + Arity(type.TypeParameterList),
                        _ => DeclaredName(node),
                    }
                )
                .OfType<string>()
        );

    private static string ExplicitPrefix(ExplicitInterfaceSpecifierSyntax? specifier) =>
        specifier is null ? "" : $"{specifier.Name}.";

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

    private static string Types(BaseParameterListSyntax parameters) =>
        $"({string.Join(',', parameters.Parameters.Select(parameter => parameter.Type))})";

    private static string TypesWithModifiers(BaseParameterListSyntax parameters) =>
        $"({string.Join(',', parameters.Parameters.Select(ParameterType))})";

    private static string ParameterType(ParameterSyntax parameter)
    {
        var modifiers = string.Join(' ', parameter.Modifiers.Select(modifier => modifier.Text));
        return modifiers.Length == 0 ? $"{parameter.Type}" : $"{modifiers} {parameter.Type}";
    }
}
