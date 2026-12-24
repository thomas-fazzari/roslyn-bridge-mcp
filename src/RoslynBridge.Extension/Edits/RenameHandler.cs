// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Extensions;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Rename;
using Microsoft.CodeAnalysis.Text;

namespace RoslynBridge.Extension;

/// <summary>
/// Completes the edit of textDocument/rename, which leaves out inactive code and writes conflict markers
/// where the frameworks of a file need different texts.
/// </summary>
internal sealed class RenameHandler
    : IExtensionDocumentMessageHandler<RenameRequest, RenameResponse>
{
    private const string ATTRIBUTE_NAME = "System.Attribute";

    public async Task<RenameResponse> ExecuteAsync(
        RenameRequest message,
        ExtensionDocumentMessageContext context,
        CancellationToken cancellationToken
    )
    {
        if (
            context.Solution.GetDocument(context.TextDocument.Id) is not { } document
            || await document.GetPositionAsync(
                new PositionRequest(message.Line, message.Character),
                cancellationToken
            )
                is not { } position
            || await RenamedSymbolAsync(document, position, cancellationToken) is not { } symbol
        )
        {
            return RenameResponse.NotFound;
        }

        var solution = document.Project.Solution;
        var newName = FinalName(symbol, message.NewName);
        var inactive = await InactiveUses.FindAsync(symbol, solution, newName, cancellationToken);
        var twins = await TwinsAsync(symbol, solution, cancellationToken);
        if (!message.Conflict && inactive.Variants.Count == 0 && twins.Count == 0)
            return new RenameResponse(Found: true, null, inactive.Unbound, []);

        List<(Solution Solution, ISymbol Symbol)> renames =
        [
            (solution, symbol),
            .. twins.Select(twin => (solution, twin)),
            .. inactive.Variants.Select(found => (found.Variant.Solution, found.Symbol)),
        ];
        var changes = new List<FileChanges>();
        foreach (var rename in renames)
        {
            changes.AddRange(
                await ChangesAsync(rename.Solution, rename.Symbol, newName, cancellationToken)
            );
        }

        var files = changes
            .GroupBy(change => change.Path, StringComparer.Ordinal)
            .ToDictionary(
                file => file.Key,
                file =>
                    FileEdits.Merge(
                        file.First().Original,
                        [.. file.Select(change => change.Changes)]
                    ),
                StringComparer.Ordinal
            );
        var conflicts = new List<LspLocation>();
        foreach (var before in renames.Select(rename => rename.Solution).Distinct())
        {
            conflicts.AddRange(await ConflictsAsync(before, files, cancellationToken));
        }

        return new RenameResponse(
            Found: true,
            [.. files.Select(file => file.Value.ToRenamedFile(file.Key))],
            inactive.Unbound,
            [.. conflicts.Distinct()]
        );
    }

    private static async Task<ISymbol?> RenamedSymbolAsync(
        Document document,
        int position,
        CancellationToken cancellationToken
    )
    {
        var root = (await document.GetSyntaxRootAsync(cancellationToken))!;
        var token = root.FindToken(position, findInsideTrivia: true);
        if (!token.IsKind(SyntaxKind.IdentifierToken) && position > 0)
            token = root.FindToken(position - 1, findInsideTrivia: true);

        if (token.Parent is not { } name)
            return null;

        // The finder sees an alias as its target, but Roslyn renames the alias
        var model = (await document.GetSemanticModelAsync(cancellationToken))!;
        var alias = model.GetAliasInfo(name, cancellationToken)
            ?? name.AncestorsAndSelf()
                .Take(3)
                .Select(node => model.GetDeclaredSymbol(node, cancellationToken))
                .OfType<IAliasSymbol>()
                .FirstOrDefault(declared =>
                    string.Equals(declared.Name, token.ValueText, StringComparison.Ordinal)
                );
        if (alias is not null)
            return alias;

        var symbol = await SymbolFinder.FindSymbolAtPositionAsync(
            document,
            position,
            cancellationToken
        );
        return
            symbol
                is IMethodSymbol
                {
                    MethodKind: MethodKind.Constructor
                        or MethodKind.StaticConstructor
                        or MethodKind.Destructor,
                }
            ? symbol.ContainingType
            : symbol;
    }

    // Roslyn keeps the suffix of an attribute that the new name leaves out
    private static string FinalName(ISymbol symbol, string newName) =>
        symbol is INamedTypeSymbol type
        && type.Name.EndsWith(SymbolExtensions.ATTRIBUTE_SUFFIX, StringComparison.Ordinal)
        && !newName.EndsWith(SymbolExtensions.ATTRIBUTE_SUFFIX, StringComparison.Ordinal)
        && type.Supertypes.Any(supertype =>
            string.Equals(supertype.ToDisplayString(), ATTRIBUTE_NAME, StringComparison.Ordinal)
        )
            ? newName + SymbolExtensions.ATTRIBUTE_SUFFIX
            : newName;

    // Frameworks can declare one member in different branches, which Roslyn renames one at a time
    private static async Task<IReadOnlyList<ISymbol>> TwinsAsync(
        ISymbol symbol,
        Solution solution,
        CancellationToken cancellationToken
    )
    {
        if (
            symbol is not (INamedTypeSymbol or { ContainingSymbol: INamedTypeSymbol })
            || solution.GetProject(symbol.ContainingAssembly, cancellationToken) is not { } project
        )
        {
            return [];
        }

        var known = new HashSet<DeclarationKey?> { symbol.DeclarationKey };
        var twins = new List<ISymbol>();
        foreach (var framework in solution.FrameworksOf(project))
        {
            var compilation = await framework.GetCompilationAsync(cancellationToken);
            twins.AddRange(
                SymbolFinder
                    .FindSimilarSymbols(symbol, compilation!, cancellationToken)
                    .Where(twin =>
                        twin.DeclarationKey is not null && known.Add(twin.DeclarationKey)
                    )
            );
        }

        return twins;
    }

    private static async Task<IReadOnlyList<FileChanges>> ChangesAsync(
        Solution solution,
        ISymbol symbol,
        string newName,
        CancellationToken cancellationToken
    )
    {
        var renamed = await Renamer.RenameSymbolAsync(
            solution,
            symbol,
            default,
            newName,
            cancellationToken
        );
        var changes = new List<FileChanges>();
        foreach (
            var id in renamed
                .GetChanges(solution)
                .GetProjectChanges()
                .SelectMany(project => project.GetChangedDocuments())
        )
        {
            var before = solution.GetDocument(id)!;
            if (before.FilePath is not { } path)
                continue;

            var after = renamed.GetDocument(id)!;
            changes.Add(
                new FileChanges(
                    path,
                    await before.GetTextAsync(cancellationToken),
                    [.. await after.GetTextChangesAsync(before, cancellationToken)]
                )
            );
        }

        return changes;
    }

    /// <summary>
    /// The contested changes after which a framework binds the name to another symbol than before.
    /// </summary>
    private static async Task<IReadOnlyList<LspLocation>> ConflictsAsync(
        Solution before,
        Dictionary<string, FileEdits> files,
        CancellationToken cancellationToken
    )
    {
        var conflicts = new List<LspLocation>();
        var after = before.WithTexts(
            files.ToDictionary(
                file => file.Key,
                file => (SourceText?)file.Value.Original.WithChanges(file.Value.Changes),
                StringComparer.Ordinal
            )
        );
        foreach (var (path, edits) in files.Where(file => file.Value.Contested.Count > 0))
        {
            foreach (var document in before.DocumentsAt(path))
            {
                foreach (var change in edits.Contested)
                {
                    var target = await DeclarationAtAsync(
                        document,
                        change.Span.End,
                        cancellationToken
                    );
                    if (target is not { } key)
                        continue;

                    var bound = await DeclarationAtAsync(
                        after.GetDocument(document.Id)!,
                        edits.Map(change.Span.Start) + change.NewText!.Length,
                        cancellationToken
                    );
                    var moved = files.TryGetValue(key.Path, out var declaring)
                        ? declaring.Map(key.Start)
                        : key.Start;
                    if (bound != new DeclarationKey(key.Path, moved))
                    {
                        conflicts.Add(
                            new LspLocation(
                                path.ToLspUri(),
                                edits.Original.Lines.ToLspRange(change.Span)
                            )
                        );
                    }
                }
            }
        }

        return conflicts;
    }

    /// <summary>
    /// The declaration of the symbol that the identifier ending at <paramref name="end"/> binds to.
    /// </summary>
    private static async Task<DeclarationKey?> DeclarationAtAsync(
        Document document,
        int end,
        CancellationToken cancellationToken
    )
    {
        var root = (await document.GetSyntaxRootAsync(cancellationToken))!;
        var token = root.FindToken(end - 1, findInsideTrivia: true);
        if (!token.IsKind(SyntaxKind.IdentifierToken) || token.Parent is not { } name)
            return null;

        var model = (await document.GetSemanticModelAsync(cancellationToken))!;
        var symbol = model.GetSymbolInfo(name, cancellationToken).Symbol
            ?? model.GetDeclaredSymbol(name, cancellationToken);
        return symbol?.OriginalDefinition.DeclarationKey;
    }

    private sealed record FileChanges(
        string Path,
        SourceText Original,
        IReadOnlyList<TextChange> Changes
    );
}
