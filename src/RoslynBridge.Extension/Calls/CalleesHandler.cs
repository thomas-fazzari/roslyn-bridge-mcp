// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Extensions;

namespace RoslynBridge.Extension;

/// <summary>
/// Finds callees as callHierarchy/outgoingCalls does, plus the calls that the compiler inserts without call syntax.
/// </summary>
/// <remarks>
/// <para>Like that handler, it lists the members declared in source, with their call sites in the requested declaration.</para>
/// <para>A property, field or event is listed as well, so that the caller can count the accesses.</para>
/// <para>Methods outside the workspace are counted, not listed. The implicit call to the constructor of object is not counted.</para>
/// </remarks>
internal sealed class CalleesHandler
    : IExtensionDocumentMessageHandler<PositionRequest, SearchResponse<FoundCallees>>
{
    private static readonly SearchResponse<FoundCallees> _notFound = new(Found: null);

    public CalleesHandler() => CallWalker.EnsureSupported();

    public async Task<SearchResponse<FoundCallees>> ExecuteAsync(
        PositionRequest message,
        ExtensionDocumentMessageContext context,
        CancellationToken cancellationToken
    )
    {
        var target = await CallableTarget.FindAsync(message, context, cancellationToken);
        if (target is not (var symbol, var solution))
            return _notFound;

        var walker = new CallWalker(CallScope.AllCalls);
        var walked = false;
        string? walkedUri = null;
        foreach (var reference in (symbol.Implementation ?? symbol).DeclaringSyntaxReferences)
        {
            var declaration = await reference.GetSyntaxAsync(cancellationToken);
            if (
                !IsCallableDeclaration(declaration)
                || solution.GetDocument(reference.SyntaxTree) is not { } source
                || await source.GetSemanticModelAsync(cancellationToken) is not { } model
            )
            {
                continue;
            }

            walked = true;
            walkedUri ??=
                source is not SourceGeneratedDocument && source.FilePath is { } path
                    ? path.ToLspUri()
                    : null;

            foreach (var operation in OperationRoots(model, declaration, cancellationToken))
            {
                walker.Visit(operation);
            }
        }

        if (!walked)
            return _notFound;

        return new SearchResponse<FoundCallees>(
            await CallsAsync(walker.Calls, walkedUri, solution, cancellationToken)
        );
    }

    private static async Task<FoundCallees> CallsAsync(
        IReadOnlyList<CallSite> sites,
        string? uri,
        Solution solution,
        CancellationToken cancellationToken
    )
    {
        var calls = new List<OutgoingCall>();
        var callees = sites
            .Where(site => IsDeclaredInSource(site.Callee))
            .GroupBy(site => site.Callee, SymbolEqualityComparer.Default);
        foreach (var callee in callees)
        {
            var declared = CallItems.DeclaringSymbol(callee.Key!);
            // The URI of a generated document needs its generator's identity, which Roslyn keeps internal
            var item = CallItems.IsOnlyGenerated(declared, solution)
                ? CallItems.CreateUnlocated(callee.Key!)
                : await CallItems.CreateAsync(
                    callee.Key!,
                    declared,
                    solution,
                    near: null,
                    cancellationToken
                );
            if (item is null)
                continue;

            calls.Add(
                new OutgoingCall(
                    item,
                    [
                        .. callee
                            .DistinctBy(site => site.Site.SourceSpan)
                            .Select(site => site.Site.ToLspRange()),
                    ]
                )
            );
        }

        return new FoundCallees(calls, ExternalCount(sites, cancellationToken), uri);
    }

    private static int ExternalCount(
        IReadOnlyList<CallSite> sites,
        CancellationToken cancellationToken
    ) =>
        sites
            .Where(site =>
                IsExternalMethod(site.Callee)
                && !IsImplicitObjectConstructorCall(site, cancellationToken)
            )
            .Select(site => site.Callee)
            .Distinct(SymbolEqualityComparer.Default)
            .Count();

    private static bool IsExternalMethod(ISymbol callee) =>
        callee is IMethodSymbol { ContainingType.IsAnonymousType: false }
        && !IsDeclaredInSource(callee);

    // The compiler reports the call at the declaration of a class ctor without a base initializer
    private static bool IsImplicitObjectConstructorCall(
        CallSite call,
        CancellationToken cancellationToken
    ) =>
        call.Callee
            is IMethodSymbol
            {
                MethodKind: MethodKind.Constructor,
                ContainingType.SpecialType: SpecialType.System_Object,
            }
        && call.Site.SourceTree?.GetRoot(cancellationToken)
            .FindNode(call.Site.SourceSpan, getInnermostNodeForTie: true)
            is ConstructorDeclarationSyntax;

    // Non-callable declarations, such as a type with a primary ctor, stay with callHierarchy
    private static bool IsCallableDeclaration(SyntaxNode declaration) =>
        declaration
            is BaseMethodDeclarationSyntax
                or AccessorDeclarationSyntax
                or LocalFunctionStatementSyntax
                or BasePropertyDeclarationSyntax;

    // The roots that outgoingCalls walks: the body, and also the attributes, parameter defaults and initializers
    private static IEnumerable<IOperation> OperationRoots(
        SemanticModel model,
        SyntaxNode declaration,
        CancellationToken cancellationToken
    )
    {
        var seen = new HashSet<SyntaxNode>();
        foreach (var node in declaration.DescendantNodesAndSelf())
        {
            if (model.GetOperation(node, cancellationToken) is not { } operation)
                continue;

            while (operation.Parent is { } parent)
            {
                operation = parent;
            }

            if (seen.Add(operation.Syntax))
                yield return operation;
        }
    }

    // An anonymous type declares its properties in source, but nothing names them
    private static bool IsDeclaredInSource(ISymbol callee) =>
        callee.ContainingType is not { IsAnonymousType: true }
        && !CallItems.DeclaringSymbol(callee).DeclaringSyntaxReferences.IsEmpty;
}
