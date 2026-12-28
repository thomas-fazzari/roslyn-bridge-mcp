// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Extensions;
using Microsoft.CodeAnalysis.FindSymbols;

namespace RoslynBridge.Extension;

/// <summary>
/// Finds callers as callHierarchy/incomingCalls does, plus the calls through base and interface members
/// and the calls that the compiler inserts without call syntax.
/// </summary>
/// <remarks>
/// The incomingCalls handler keeps only direct calls, so it misses every call made through an interface.
/// </remarks>
internal sealed class CallersHandler
    : IExtensionDocumentMessageHandler<PositionRequest, SearchResponse<FoundCallers>>
{
    private static readonly SearchResponse<FoundCallers> _notFound = new(Found: null);

    public CallersHandler() => CallWalker.EnsureSupported();

    public async Task<SearchResponse<FoundCallers>> ExecuteAsync(
        PositionRequest message,
        ExtensionDocumentMessageContext context,
        CancellationToken cancellationToken
    )
    {
        var target = await CallableTarget.FindAsync(message, context, cancellationToken);
        if (target is not (var symbol, var solution))
            return _notFound;

        // Each target framework of a project has its own tree and calling symbol for the same file
        var seen = new HashSet<SourceSite>();
        var found = new Callers();
        await AddCallersAsync(symbol, solution, seen, found, cancellationToken);
        foreach (var call in await ImplicitCallers.FindAsync(symbol, solution, cancellationToken))
        {
            found.Add(
                call.Caller,
                call.Through?.MemberName,
                Unseen([call.Site], solution, seen, cancellationToken),
                solution
            );
        }

        var inactive = await InactiveUses.FindAsync(
            symbol,
            solution,
            newName: null,
            cancellationToken
        );
        foreach (var (variant, same) in inactive.Variants)
        {
            await AddCallersAsync(same, variant.Solution, seen, found, cancellationToken);
        }

        var calls = new List<IncomingCall>();
        foreach (var caller in found.InOrder)
        {
            var declared = CallItems.DeclaringSymbol(caller.Symbol);
            var sites = caller.Sites.OrderBy(site => site.SourceSpan.Start).ToList();
            if (
                await CallItems.CreateAsync(
                    declared,
                    declared,
                    caller.Solution,
                    sites[0].SourceTree,
                    cancellationToken
                )
                is not { } item
            )
            {
                continue;
            }

            calls.Add(
                new IncomingCall(item, [.. sites.Select(site => site.ToLspRange())], caller.Through)
            );
        }

        return new SearchResponse<FoundCallers>(
            new FoundCallers(calls, found.Generated, inactive.Unbound)
        );
    }

    private static async Task AddCallersAsync(
        ISymbol symbol,
        Solution solution,
        HashSet<SourceSite> seen,
        Callers found,
        CancellationToken cancellationToken
    )
    {
        var callers = await SymbolFinder.FindCallersAsync(symbol, solution, cancellationToken);
        // Direct callers come first, so a call site listed under several members stays direct
        foreach (var caller in callers)
        {
            var locations = caller.IsDirect
                ? caller.Locations
                : await ReachingAsync(
                    caller.Locations,
                    symbol.ContainingType,
                    solution,
                    cancellationToken
                );
            found.Generated += locations.Count(location =>
                location.IsVisibleSourceLocation(cancellationToken)
                && solution.GetDocument(location.SourceTree)
                    is SourceGeneratedDocument { IsRazor: false, FilePath: { } path }
                && seen.Add(new SourceSite(path, location.SourceSpan))
            );
            found.Add(
                caller.CallingSymbol,
                caller.IsDirect ? null : caller.CalledSymbol.MemberName,
                Unseen(locations, solution, seen, cancellationToken),
                solution
            );
        }
    }

    private static List<Location> Unseen(
        IEnumerable<Location> locations,
        Solution solution,
        HashSet<SourceSite> seen,
        CancellationToken cancellationToken
    ) =>
        [
            .. locations.Where(location =>
                location.IsVisibleSourceLocation(cancellationToken)
                && solution.GetDocument(location.SourceTree)
                    is { FilePath: { } path }
                        and not SourceGeneratedDocument
                && seen.Add(new SourceSite(path, location.SourceSpan))
            ),
        ];

    // A call through a base or interface member reaches the member only on a receiver that can hold its type
    private static async Task<List<Location>> ReachingAsync(
        IEnumerable<Location> locations,
        INamedTypeSymbol target,
        Solution solution,
        CancellationToken cancellationToken
    )
    {
        var reaching = new List<Location>();
        foreach (var location in locations)
        {
            if (await ReceiverFilter.MayHoldAsync(location, target, solution, cancellationToken))
                reaching.Add(location);
        }

        return reaching;
    }

    private sealed record Caller(
        ISymbol Symbol,
        string? Through,
        List<Location> Sites,
        Solution Solution
    );

    private readonly record struct CallerKey(DeclarationKey? Declaration, string? Through);

    // The calls of one member, direct or through the same base or interface member
    private sealed class Callers
    {
        private readonly Dictionary<CallerKey, Caller> _byKey = [];
        private readonly List<Caller> _inOrder = [];

        public IReadOnlyList<Caller> InOrder => _inOrder;

        public int Generated { get; set; }

        public void Add(ISymbol symbol, string? through, List<Location> sites, Solution solution)
        {
            if (sites.Count == 0)
                return;

            var key = new CallerKey(CallItems.DeclaringSymbol(symbol).DeclarationKey, through);
            if (_byKey.TryGetValue(key, out var existing))
            {
                existing.Sites.AddRange(sites);
                return;
            }

            var caller = new Caller(symbol, through, sites, solution);
            _byKey.Add(key, caller);
            _inOrder.Add(caller);
        }
    }
}
