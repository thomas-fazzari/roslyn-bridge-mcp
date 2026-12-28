// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;
using RoslynBridge.Features.Navigate;
using RoslynBridge.Pipeline;
using RoslynBridge.Symbols;

namespace RoslynBridge.Features.BulkNavigate;

internal sealed class BulkNavigateHandler(
    IToolHandler<NavigateRequest, ToolResult> navigate,
    SymbolLocator locator
) : IToolHandler<BulkNavigateRequest, ToolResult>
{
    public async Task<Result<ToolResult>> HandleAsync(
        BulkNavigateRequest request,
        CancellationToken cancellationToken
    )
    {
        var queries = request.Queries.Select(query => ToRequest(query, request)).ToList();
        var located = await LocateAllAsync(queries, cancellationToken);

        return await Concurrently.SectionsAsync(
            [.. request.Queries.Select((query, index) => (query.Label(index + 1), located[index]))],
            async (query, token) =>
                query switch
                {
                    ToolError error => error,
                    NavigateRequest navigation => await navigate.HandleAsync(navigation, token),
                },
            cancellationToken
        );
    }

    // A name resolves to its declaration whatever the action, so only the type preference splits the lookups
    // A name that several queries look up alike resolves once, and a failure to resolve it fails them all
    private async Task<Result<NavigateRequest>[]> LocateAllAsync(
        List<Result<NavigateRequest>> queries,
        CancellationToken cancellationToken
    )
    {
        var lookups = queries.Values().Select(Lookup).OfType<NameLookup>().Distinct().ToList();
        var found = await Concurrently.RunAsync(
            lookups,
            (lookup, token) =>
                locator.LocateAsync(
                    lookup.Name,
                    new SymbolLookup(lookup.PrefersTypes, ToDeclaration: false),
                    token
                ),
            cancellationToken
        );
        var locations = lookups.Zip(found).ToDictionary(pair => pair.First, pair => pair.Second);
        return [.. queries.Select(query => Located(query, locations))];
    }

    private static Result<NavigateRequest> Located(
        Result<NavigateRequest> query,
        Dictionary<NameLookup, Result<SourceLocation>> locations
    )
    {
        if (query is not AtSymbolRequest request || Lookup(request) is not { } lookup)
            return query;

        return locations[lookup]
            .Map<NavigateRequest>(found => request with { Target = new ResolvedAt(found) });
    }

    private static Result<NavigateRequest> ToRequest(
        BulkQuery query,
        BulkNavigateRequest request
    ) =>
        query.File is { } file && request.FileErrors.GetValueOrDefault(file) is { } error
            ? error
            : query.ToRequest(request.Context, request.Page);

    // source and members resolve declarations themselves
    private static NameLookup? Lookup(NavigateRequest query) =>
        query is AtSymbolRequest { Target: NamedSymbol name } request
            ? new NameLookup(name, request.Lookup.PrefersTypes)
            : null;

    private sealed record NameLookup(NamedSymbol Name, bool PrefersTypes);
}
