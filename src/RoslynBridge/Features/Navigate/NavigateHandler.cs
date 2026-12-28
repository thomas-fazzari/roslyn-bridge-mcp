// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;
using RoslynBridge.Lsp;
using RoslynBridge.Lsp.Protocol;
using RoslynBridge.Pipeline;
using RoslynBridge.Symbols;

namespace RoslynBridge.Features.Navigate;

internal sealed partial class NavigateHandler(
    RoslynSession session,
    WorkspacePaths paths,
    SymbolResolver resolver,
    SymbolLocator locator
) : IToolHandler<NavigateRequest, ToolResult>
{
    public async Task<Result<ToolResult>> HandleAsync(
        NavigateRequest request,
        CancellationToken cancellationToken
    ) =>
        request switch
        {
            SourceRequest source => (await SourceAsync(source, cancellationToken)).AsToolResult(),
            MembersRequest members => (
                await MembersAsync(members, cancellationToken)
            ).AsToolResult(),
            AtSymbolRequest atSymbol => await AtSymbolAsync(atSymbol, cancellationToken),
        };

    private async Task<Result<ToolResult>> AtSymbolAsync(
        AtSymbolRequest request,
        CancellationToken cancellationToken
    ) =>
        request.Action switch
        {
            SymbolAction.Impact => await ImpactAsync(request, cancellationToken),
            SymbolAction.Callers => await AtPositionAsync(
                request,
                (position, token) => CallersAsync(request, position, token),
                cancellationToken
            ),
            SymbolAction.Callees => await AtPositionAsync(
                request,
                (position, token) => CalleesAsync(request, position, token),
                cancellationToken
            ),
            SymbolAction.Supertypes => await AtPositionAsync(
                request,
                (position, token) => TypesAsync(request, position, TypeDirection.Supertypes, token),
                cancellationToken
            ),
            SymbolAction.Subtypes => await AtPositionAsync(
                request,
                (position, token) => TypesAsync(request, position, TypeDirection.Subtypes, token),
                cancellationToken
            ),
            SymbolAction.References => await AtPositionAsync(
                request,
                (position, token) => UsagesAsync(request, position, token),
                cancellationToken
            ),
            SymbolAction.Reads => await AtPositionAsync(
                request,
                (position, token) => AccessAsync(request, position, AccessFilter.Reads, token),
                cancellationToken
            ),
            SymbolAction.Writes => await AtPositionAsync(
                request,
                (position, token) => AccessAsync(request, position, AccessFilter.Writes, token),
                cancellationToken
            ),
            SymbolAction.Hover => await AtPositionAsync(
                request,
                async (position, token) =>
                    (await session.Connection.HoverAsync(position, token)).Map<ToolResult>(
                        text => new HoverText(text)
                    ),
                cancellationToken
            ),
            SymbolAction.Expression => await AtPositionAsync(
                request,
                ExpressionAsync,
                cancellationToken
            ),
            SymbolAction.Definition => await AtPositionAsync(
                request,
                async (position, token) =>
                    DeclarationLocations(
                        request,
                        await session.Connection.DefinitionAsync(position, token)
                    ),
                cancellationToken
            ),
            SymbolAction.TypeDefinition => await AtPositionAsync(
                request,
                async (position, token) =>
                    DeclarationLocations(
                        request,
                        await session.Connection.TypeDefinitionAsync(position, token)
                    ),
                cancellationToken
            ),
            SymbolAction.Implementation => await AtPositionAsync(
                request,
                async (position, token) =>
                    DeclarationLocations(
                        request,
                        await session.Connection.ImplementationAsync(position, token)
                    ),
                cancellationToken
            ),
        };

    private async Task<Result<ToolResult>> AtPositionAsync(
        AtSymbolRequest request,
        Func<DocumentPosition, CancellationToken, Task<Result<ToolResult>>> navigate,
        CancellationToken cancellationToken
    )
    {
        var positioned = await locator.PositionAsync(
            request.Target,
            request.Lookup,
            cancellationToken
        );
        if (positioned.IsError(out var error, out var position))
            return error;

        var result = await navigate(position, cancellationToken);
        return
            result is ToolResult { IsEmpty: true }
            && await locator.MissingSymbolAsync(position, cancellationToken) is { } missing
            ? missing
            : result;
    }

    private async Task<Result<ToolResult>> UsagesAsync(
        AtSymbolRequest request,
        DocumentPosition position,
        CancellationToken cancellationToken
    )
    {
        var lookup = await ReferencesAsync(position, cancellationToken);
        if (lookup.IsError(out var error, out var found))
            return error;

        var references = found.Locations.Page(request.Page) with { Unresolved = found.Unresolved };
        return request.Context ? references.WithSourceLines() : references;
    }

    private Result<ToolResult> DeclarationLocations(
        AtSymbolRequest request,
        Result<LspLocation[]> response,
        SourceLocation? exclude = null
    )
    {
        if (response.IsError(out var error, out var result))
            return error;

        // A generated partial, such as a regex generator's, lists its type a second time
        var search = result.FindLocations(
            paths,
            skipGenerated: request.Action is SymbolAction.Implementation
        );
        if (search.IsError(out var searchError, out var found))
            return searchError;

        if (exclude is { } excluded)
        {
            found = found with
            {
                Positions = [.. found.Positions.Where(other => other != excluded)],
            };
        }

        var locations = found.Page(request.Page);
        return request.Context ? locations.WithSourceLines() : locations;
    }
}
