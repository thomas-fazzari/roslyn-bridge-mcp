// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FindSymbols;

namespace RoslynBridge.Extension;

/// <param name="Caller">The member that holds the call, as the callers finder of Roslyn names it.</param>
/// <param name="Site">The token that the call is reported at.</param>
/// <param name="Through">The base or interface member the call goes through, or null for a direct call.</param>
internal readonly record struct ImplicitCaller(ISymbol Caller, Location Site, ISymbol? Through);

/// <summary>
/// Finds the calls of a member that the compiler inserts without call syntax, which Roslyn's finders miss.
/// </summary>
/// <remarks>
/// <para>A scan binds only the syntax that can hide such a call, in the projects that can see the member or its bases.</para>
/// <para>A call of an implicit user-defined conversion is not found, since that needs the binding of all code.</para>
/// </remarks>
internal static class ImplicitCallers
{
    public static async Task<IReadOnlyList<ImplicitCaller>> FindAsync(
        ISymbol symbol,
        Solution solution,
        CancellationToken cancellationToken
    )
    {
        var target = CallWalker.Normalize(symbol);
        var scans = ImplicitScans.For(target);
        if (scans == ImplicitScan.None)
            return [];

        const ImplicitScan LOOP_SCANS = ImplicitScan.ForEach | ImplicitScan.AwaitForEach;
        List<INamedTypeSymbol>? derivedEnumerators = null;
        if (
            (scans & LOOP_SCANS) != ImplicitScan.None
            && symbol.ContainingType is { TypeKind: TypeKind.Class, IsEnumerator: false } owner
        )
        {
            derivedEnumerators =
            [
                .. (
                    await SymbolFinder.FindDerivedClassesAsync(
                        owner,
                        solution,
                        cancellationToken: cancellationToken
                    )
                ).Where(derived => derived.IsEnumerator),
            ];
            if (derivedEnumerators.Count == 0)
                scans &= ~LOOP_SCANS;
        }

        if (scans == ImplicitScan.None)
            return [];

        List<ISymbol> baseTargets =
        [
            .. symbol
                .Definition.BaseMembers.Select(CallWalker.Normalize)
                .Distinct(SymbolEqualityComparer.Default),
        ];
        var callers = new List<ImplicitCaller>();
        foreach (
            var project in solution.ProjectsThatSee(baseTargets.Prepend(target), cancellationToken)
        )
        {
            foreach (var document in project.Documents)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await ScanAsync(
                    document,
                    scans,
                    symbol,
                    target,
                    baseTargets,
                    derivedEnumerators,
                    callers,
                    cancellationToken
                );
            }
        }

        return callers;
    }

    private static async Task ScanAsync(
        Document document,
        ImplicitScan scans,
        ISymbol symbol,
        ISymbol target,
        IReadOnlyList<ISymbol> baseTargets,
        IReadOnlyList<INamedTypeSymbol>? derivedEnumerators,
        List<ImplicitCaller> callers,
        CancellationToken cancellationToken
    )
    {
        if (!scans.MayOccurIn(await document.GetTextAsync(cancellationToken)))
            return;

        var root = await document.GetSyntaxRootAsync(cancellationToken);
        if (root is null)
            return;

        // A candidate inside a walked one is walked with it
        SemanticModel? model = null;
        var walked = 0;
        foreach (var node in root.DescendantNodes().Where(node => scans.IsCandidate(node)))
        {
            if (node.SpanStart < walked)
                continue;

            model ??= await document.GetSemanticModelAsync(cancellationToken);
            if (model is null)
                return;

            if (OperationOf(model, node, cancellationToken) is not { } operation)
                continue;

            walked = node.Span.End;
            var walker = new CallWalker(CallScope.MissedByFindCallers);
            walker.Visit(operation);
            foreach (var call in walker.Calls)
            {
                if (!Matches(call.Callee, target, baseTargets, out var through))
                    continue;

                if (
                    through is not null
                    && !await CanReachAsync(
                        call.Receiver,
                        symbol.ContainingType,
                        derivedEnumerators,
                        model.Compilation,
                        document.Project.Solution,
                        cancellationToken
                    )
                )
                {
                    continue;
                }

                var caller = EnclosingMember(model, call.Site.SourceSpan.Start, cancellationToken);
                if (caller is not null)
                    callers.Add(new ImplicitCaller(caller, call.Site, through));
            }
        }
    }

    private static async Task<bool> CanReachAsync(
        ITypeSymbol? receiver,
        INamedTypeSymbol target,
        IReadOnlyList<INamedTypeSymbol>? derivedEnumerators,
        Compilation compilation,
        Solution solution,
        CancellationToken cancellationToken
    )
    {
        if (derivedEnumerators is not null && receiver is INamedTypeSymbol { IsEnumerator: true })
        {
            foreach (var derived in derivedEnumerators)
            {
                if (
                    await ReceiverFilter.MayHoldAsync(
                        receiver,
                        derived,
                        compilation,
                        solution,
                        cancellationToken
                    )
                )
                {
                    return true;
                }
            }

            return false;
        }

        return await ReceiverFilter.MayHoldAsync(
            receiver,
            target,
            compilation,
            solution,
            cancellationToken
        );
    }

    private static bool Matches(
        ISymbol callee,
        ISymbol target,
        IReadOnlyList<ISymbol> baseTargets,
        out ISymbol? through
    )
    {
        if (callee.IsSameMember(target))
        {
            through = null;
            return true;
        }

        foreach (var candidate in baseTargets)
        {
            if (callee.IsSameMember(candidate))
            {
                through = candidate;
                return true;
            }
        }

        through = null;
        return false;
    }

    // The implicit operations of a node, such as the handler creation of an interpolated string, wrap its explicit one
    private static IOperation? OperationOf(
        SemanticModel model,
        SyntaxNode node,
        CancellationToken cancellationToken
    )
    {
        var operation = model.GetOperation(node, cancellationToken);
        while (operation?.Parent is { } parent && parent.Syntax == operation.Syntax)
        {
            operation = parent;
        }

        return operation;
    }

    // The member that the callers finder names: lambdas belong to their member, and accessors to their property
    private static ISymbol? EnclosingMember(
        SemanticModel model,
        int position,
        CancellationToken cancellationToken
    )
    {
        for (
            var symbol = model.GetEnclosingSymbol(position, cancellationToken);
            symbol is not null;
            symbol = symbol.ContainingSymbol
        )
        {
            switch (symbol)
            {
                case IMethodSymbol { MethodKind: MethodKind.AnonymousFunction }:
                    continue;
                case IMethodSymbol { AssociatedSymbol: { } owner }:
                    return owner;
                case IMethodSymbol or IPropertySymbol or IFieldSymbol:
                    return symbol;
            }
        }

        return null;
    }
}
