// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;
using RoslynBridge.Lsp;
using RoslynBridge.Lsp.Protocol;
using RoslynBridge.Pipeline;

namespace RoslynBridge.Features.Navigate;

internal sealed partial class NavigateHandler
{
    private async Task<Result<ToolResult>> ImpactAsync(
        NavigateRequest request,
        CancellationToken cancellationToken
    )
    {
        var located = await locator.LocateAsync(request.Target, request.Lookup, cancellationToken);
        if (located.IsError(out var error, out var location))
            return error;

        var positioned = await locator.DocumentPositionAsync(location, cancellationToken);
        if (positioned.IsError(out var positionError, out var documentPosition))
            return positionError;

        var targeted = await TargetsTypeAsync(documentPosition, cancellationToken);
        if (targeted.IsError(out var typeError, out var targetsType))
            return typeError;

        // A type has no callers, and its implementations are its subtypes
        NavigationAction[] actions = targetsType
            ? [NavigationAction.References, NavigationAction.Subtypes]
            :
            [
                NavigationAction.References,
                NavigationAction.Callers,
                NavigationAction.Implementation,
            ];

        return await Concurrently.SectionsAsync(
            [.. actions.Select(action => (action.ToLspAction().Name, action))],
            (action, token) => ImpactSectionAsync(request, action, location, token),
            cancellationToken
        );
    }

    private Task<Result<ToolResult>> ImpactSectionAsync(
        NavigateRequest request,
        NavigationAction action,
        SourceLocation location,
        CancellationToken cancellationToken
    )
    {
        var sectionRequest = request with { Action = action, Target = new ResolvedAt(location) };
        if (action is not NavigationAction.Implementation)
            return HandleAsync(sectionRequest, cancellationToken);

        // Roslyn lists a member that nothing overrides as its own implementation
        return AtPositionAsync(
            sectionRequest,
            async (position, token) =>
                DeclarationLocations(
                    sectionRequest,
                    await session.Connection.ImplementationAsync(position, token),
                    exclude: location
                ),
            cancellationToken
        );
    }

    // For a member, Roslyn prepares the hierarchy of its containing type, whose name lies elsewhere
    private async Task<Result<bool>> TargetsTypeAsync(
        DocumentPosition target,
        CancellationToken cancellationToken
    )
    {
        var response = await session.Connection.PrepareTypeHierarchyAsync(
            target,
            cancellationToken
        );
        if (response.IsError(out var error, out var items))
            return error;

        var file = paths.TryGetWorkspaceFile(target.Uri);

        // Roslyn can write the URI it received in another form, such as file:///c%3A/ for file:///C:/
        return items.Any(item =>
            item.Symbol.Uri is { } uri
            && paths.TryGetWorkspaceFile(uri) is { } itemFile
            && itemFile == file
            && item.Symbol.SelectionRange is { } range
            && range.Contains(target.Position)
        );
    }
}
