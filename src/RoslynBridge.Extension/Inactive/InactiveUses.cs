// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Text;

namespace RoslynBridge.Extension;

/// <param name="Symbol">The searched symbol in the solution of <paramref name="Variant"/>.</param>
internal sealed record VariantSymbol(Variant Variant, ISymbol Symbol);

/// <summary>
/// The uses of a symbol in <c>#if</c> branches that no loaded framework compiles.
/// </summary>
/// <param name="Unbound">Places that hold the name, but where Roslyn finds no symbol.</param>
/// <remarks>
/// A use that does not write the name, such as an operator or a target-typed <c>new()</c>, is not found.
/// </remarks>
internal sealed record InactiveUses(
    IReadOnlyList<VariantSymbol> Variants,
    IReadOnlyList<LspLocation> Unbound
)
{
    /// <param name="newName">For a rename, the name whose inactive uses may conflict with it.</param>
    public static async Task<InactiveUses> FindAsync(
        ISymbol symbol,
        Solution solution,
        string? newName,
        CancellationToken cancellationToken,
        VariantCache? cache = null
    )
    {
        var declaring = solution.GetProject(symbol.ContainingAssembly, cancellationToken);
        string[] written = [.. symbol.WrittenNames];
        if (written.Length == 0)
            return new InactiveUses([], []);

        // A use through a base member can stand in a project that does not see the symbol
        var sites = await InactiveBranches.NamingAsync(
            newName is null ? written : [.. written, newName],
            solution
                .ProjectsThatSee(declaring)
                .Concat(
                    solution.ProjectsThatSee(
                        symbol.BaseMembers,
                        cancellationToken,
                        includeExternal: false
                    )
                )
                .DistinctBy(project => project.Id),
            cancellationToken
        );
        sites = await WithinScopeAsync(symbol, sites, cancellationToken);
        if (sites.Count == 0)
            return new InactiveUses([], []);

        var (compiled, left) = await InactiveBranches.CompileAsync(
            solution,
            sites,
            cache,
            cancellationToken
        );
        var variants = new List<VariantSymbol>();
        var unbound = new List<LspLocation>();
        foreach (var variant in compiled)
        {
            if (
                await SameSymbolAsync(
                    symbol,
                    declaring ?? variant.Sites[0].Documents[0].Project,
                    variant.Solution,
                    cancellationToken
                ) is
                { } same
            )
            {
                variants.Add(new VariantSymbol(variant, same));
            }

            unbound.AddRange(await UnboundAsync(variant, written, cancellationToken));
        }

        foreach (var site in left)
        {
            unbound.AddRange(await LocateAsync(site, written, cancellationToken));
        }

        return new InactiveUses(variants, unbound);
    }

    // Only the declaring member can use a local, and other code can only name a parameter in an argument
    private static async Task<IReadOnlyList<InactiveSites>> WithinScopeAsync(
        ISymbol symbol,
        IReadOnlyList<InactiveSites> sites,
        CancellationToken cancellationToken
    )
    {
        if (
            symbol
                is not (
                    ILocalSymbol
                    or IRangeVariableSymbol
                    or ILabelSymbol
                    or ITypeParameterSymbol
                    or IParameterSymbol
                    {
                        ContainingSymbol: not IMethodSymbol
                        {
                            ContainingType.IsRecord: true,
                            MethodKind: MethodKind.Constructor
                        }
                    }
                    or IMethodSymbol { MethodKind: MethodKind.LocalFunction }
                )
            || ScopeReferences(symbol, cancellationToken) is not [_, ..] scopes
        )
        {
            return sites;
        }

        var kept = new List<InactiveSites>();
        foreach (var site in sites)
        {
            var text = await site.Documents[0].GetTextAsync(cancellationToken);
            List<int> positions =
            [
                .. site.Positions.Where(position =>
                    scopes.Any(scope =>
                        scope.Span.Contains(position)
                        && string.Equals(
                            scope.SyntaxTree.FilePath,
                            site.Documents[0].FilePath,
                            StringComparison.Ordinal
                        )
                    ) || (symbol is IParameterSymbol && IsArgumentName(text, position))
                ),
            ];
            if (positions.Count > 0)
                kept.Add(site with { Positions = positions });
        }

        return kept;
    }

    private static List<SyntaxReference> ScopeReferences(
        ISymbol symbol,
        CancellationToken cancellationToken
    )
    {
        var owner =
            symbol is IParameterSymbol
            && symbol.ContainingSymbol is IMethodSymbol { AssociatedSymbol: { } associated }
                ? associated
                : symbol.ContainingSymbol;

        if (
            owner is IMethodSymbol { MethodKind: MethodKind.Constructor } constructor
            && constructor.DeclaringSyntaxReferences.Any(reference =>
                reference.GetSyntax(cancellationToken) is TypeDeclarationSyntax
            )
        )
        {
            return [.. constructor.ContainingType.DeclaringSyntaxReferences];
        }

        var definition = owner.Definition;
        return definition.Implementation is { } implementation
            ? [.. definition.DeclaringSyntaxReferences, .. implementation.DeclaringSyntaxReferences]
            : [.. definition.DeclaringSyntaxReferences];
    }

    private static bool IsArgumentName(SourceText text, int position)
    {
        var end = WordEnd(text, position);
        while (end < text.Length && char.IsWhiteSpace(text[end]))
        {
            end++;
        }

        return end < text.Length && text[end] == ':';
    }

    private static int WordEnd(SourceText text, int position)
    {
        while (position < text.Length && SyntaxFacts.IsIdentifierPartCharacter(text[position]))
        {
            position++;
        }

        return position;
    }

    /// <summary>
    /// The places of a variant that hold one of <paramref name="names"/> as an identifier that binds to nothing.
    /// </summary>
    public static async Task<IReadOnlyList<LspLocation>> UnboundAsync(
        Variant variant,
        IReadOnlyList<string> names,
        CancellationToken cancellationToken
    )
    {
        var unbound = new List<LspLocation>();
        foreach (var site in variant.Sites)
        {
            foreach (var position in site.Positions)
            {
                var located = await LocateAsync(
                    site with
                    {
                        Positions = [position],
                    },
                    names,
                    cancellationToken
                );
                if (
                    located.Count > 0
                    && await IsUnboundAsync(variant, site, position, cancellationToken)
                )
                {
                    unbound.AddRange(located);
                }
            }
        }

        return unbound;
    }

    /// <summary>
    /// The places that hold one of <paramref name="names"/>.
    /// </summary>
    public static async Task<IReadOnlyList<LspLocation>> LocateAsync(
        InactiveSites site,
        IReadOnlyList<string> names,
        CancellationToken cancellationToken
    )
    {
        var text = await site.Documents[0].GetTextAsync(cancellationToken);
        var locations = new List<LspLocation>();
        foreach (var position in site.Positions)
        {
            var span = TextSpan.FromBounds(position, WordEnd(text, position));
            if (names.Contains(text.ToString(span), StringComparer.Ordinal))
            {
                locations.Add(
                    new LspLocation(
                        site.Documents[0].FilePath!.ToLspUri(),
                        text.Lines.ToLspRange(span)
                    )
                );
            }
        }

        return locations;
    }

    private static async Task<ISymbol?> SameSymbolAsync(
        ISymbol symbol,
        Project project,
        Solution variant,
        CancellationToken cancellationToken
    )
    {
        foreach (var location in symbol.Locations)
        {
            if (
                project.Solution.GetDocument(location.SourceTree) is not { } declaring
                || variant.GetDocument(declaring.Id) is not { } document
            )
            {
                continue;
            }

            var root = (await document.GetSyntaxRootAsync(cancellationToken))!;
            var token = root.FindToken(location.SourceSpan.Start);
            if (token.Span != location.SourceSpan)
                continue;

            var model = (await document.GetSemanticModelAsync(cancellationToken))!;
            var declared = token
                .Parent?.AncestorsAndSelf()
                .Select(node => model.GetDeclaredSymbol(node, cancellationToken))
                .FirstOrDefault(candidate => candidate is not null);
            if (declared?.Kind == symbol.Kind)
                return declared;
        }

        // Another branch can declare the symbol, and code outside the solution keeps its own declaration
        if (symbol is ILocalSymbol or IParameterSymbol or IRangeVariableSymbol or IAliasSymbol)
            return null;

        var compilation = await variant
            .GetProject(project.Id)!
            .GetCompilationAsync(cancellationToken);
        return SymbolFinder
            .FindSimilarSymbols(symbol, compilation!, cancellationToken)
            .FirstOrDefault();
    }

    // A name in a comment or a string is not code, and a name bound to another symbol is not a use
    private static async Task<bool> IsUnboundAsync(
        Variant variant,
        InactiveSites site,
        int position,
        CancellationToken cancellationToken
    )
    {
        foreach (var original in site.Documents)
        {
            var document = variant.Solution.GetDocument(original.Id)!;
            var root = (await document.GetSyntaxRootAsync(cancellationToken))!;
            // A #define in the file can keep the branch inactive
            if (root.FindTrivia(position).IsKind(SyntaxKind.DisabledTextTrivia))
                continue;

            var token = root.FindToken(position, findInsideTrivia: true);
            if (!token.IsKind(SyntaxKind.IdentifierToken) || token.Parent is not { } parent)
                return false;

            var model = (await document.GetSemanticModelAsync(cancellationToken))!;
            var declaration = parent
                is IdentifierNameSyntax
                {
                    Parent: NameEqualsSyntax { Parent: UsingDirectiveSyntax directive },
                }
                ? directive
                : parent;
            if (
                model.GetSymbolInfo(parent, cancellationToken)
                    is not { Symbol: null, CandidateSymbols: [] }
                || model.GetDeclaredSymbol(declaration, cancellationToken) is not null
            )
            {
                return false;
            }
        }

        return true;
    }
}
