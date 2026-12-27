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
        request.Action switch
        {
            NavigationAction.Source => (
                await SourceAsync(request, cancellationToken)
            ).AsToolResult(),
            NavigationAction.Members => (
                await MembersAsync(request, cancellationToken)
            ).AsToolResult(),
            NavigationAction.Impact => await ImpactAsync(request, cancellationToken),
            NavigationAction.Callers
            or NavigationAction.Callees
            or NavigationAction.Supertypes
            or NavigationAction.Subtypes => await AtPositionAsync(
                request,
                (position, token) => HierarchyAsync(request, position, token),
                cancellationToken
            ),
            NavigationAction.Reads or NavigationAction.Writes or NavigationAction.References =>
                await AtPositionAsync(
                    request,
                    (position, token) => UsagesAsync(request, position, token),
                    cancellationToken
                ),
            NavigationAction.Hover => await AtPositionAsync(
                request,
                async (position, token) =>
                    (await session.Connection.HoverAsync(position, token)).Map<ToolResult>(
                        text => new HoverText(text)
                    ),
                cancellationToken
            ),
            NavigationAction.Expression => await AtPositionAsync(
                request,
                ExpressionAsync,
                cancellationToken
            ),
            NavigationAction.Definition => await AtPositionAsync(
                request,
                async (position, token) =>
                    DeclarationLocations(
                        request,
                        await session.Connection.DefinitionAsync(position, token)
                    ),
                cancellationToken
            ),
            NavigationAction.TypeDefinition => await AtPositionAsync(
                request,
                async (position, token) =>
                    DeclarationLocations(
                        request,
                        await session.Connection.TypeDefinitionAsync(position, token)
                    ),
                cancellationToken
            ),
            NavigationAction.Implementation => await AtPositionAsync(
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
        NavigateRequest request,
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
        NavigateRequest request,
        DocumentPosition position,
        CancellationToken cancellationToken
    )
    {
        var lookup = await ReferencesAsync(position, cancellationToken);
        if (lookup.IsError(out var error, out var found))
            return error;

        if (request.IsAccess)
            return await AccessAsync(request, found, cancellationToken);

        var references = found.Locations.Page(request.Page) with { Unresolved = found.Unresolved };
        return request.Context ? references.WithSourceLines() : references;
    }

    private Result<ToolResult> DeclarationLocations(
        NavigateRequest request,
        Result<LspLocation[]> response
    )
    {
        if (response.IsError(out var error, out var result))
            return error;

        // A generated partial, such as a regex generator's, lists its type a second time
        return result.ToLocations(
            paths,
            request.Page,
            skipGenerated: request.Action is NavigationAction.Implementation
        ) switch
        {
            ToolError locationsError => locationsError,
            Locations locations when request.Context => locations.WithSourceLines(),
            Locations locations => locations,
        };
    }

    private async Task<Result<ToolResult>> HierarchyAsync(
        NavigateRequest request,
        DocumentPosition position,
        CancellationToken cancellationToken
    )
    {
        var expansion = request.Action is NavigationAction.Callers or NavigationAction.Callees
            ? await CallsAsync(request.Action, position, cancellationToken)
            : await ExpandTypesAsync(request.Action, position, cancellationToken);
        if (expansion.IsError(out var hierarchyError, out var hierarchy))
            return hierarchyError;

        var symbols = hierarchy.Related.ToRelatedSymbols(request.Page);
        var named = await resolver.NameAsync(symbols.Items, cancellationToken);
        if (named.IsError(out var namesError, out var items))
            return namesError;

        var requestedFile = paths.TryGetWorkspaceFile(position.Uri);
        var callSiteFile = CallSiteFile(request.Action, hierarchy, requestedFile);
        var reportedCallSiteFile =
            callSiteFile is not null
            && !string.Equals(
                callSiteFile.FullPath,
                requestedFile?.FullPath,
                StringComparison.Ordinal
            )
                ? callSiteFile.RelativePath
                : null;
        var result = symbols with
        {
            Items = items,
            Accesses = hierarchy.Accesses,
            External = hierarchy.External,
            Generated = hierarchy.Generated,
            Unresolved = hierarchy.Unresolved,
            Hierarchy = hierarchy.Prepared ? request.Action.ToLspAction() : null,
            CompilerCallsMissing = hierarchy.CompilerCallsMissing,
            CallSiteFile = reportedCallSiteFile,
        };
        if (!request.Context)
            return result;

        // Outgoing call sites are in the walked declaration's file, not in the callee's file
        return result.WithSourceLines(request.Action is NavigationAction.Callees, callSiteFile);
    }

    private async Task<Result<Hierarchy>> CallsAsync(
        NavigationAction action,
        DocumentPosition position,
        CancellationToken cancellationToken
    )
    {
        var extension = session.Connection.Extension;
        var lookup =
            action is NavigationAction.Callers
                ? await extension.FindCallersAsync(position, cancellationToken)
                : await extension.FindCalleesAsync(position, cancellationToken);
        return lookup switch
        {
            ExtensionCalls found => RelatedCalls(action, found.Calls)
                .Map(hierarchy =>
                    hierarchy with
                    {
                        External = found.External,
                        Generated = found.Generated,
                        Unresolved = found.Unbound.InactiveFiles(paths),
                        CallSiteUri = found.Uri,
                        HasCallSiteUri = action is NavigationAction.Callees,
                    }
                ),
            UseLspRequest => await ExpandCallsAsync(action, position, cancellationToken),
            ToolError error => error,
        };
    }

    private async Task<Result<Hierarchy>> ExpandTypesAsync(
        NavigationAction action,
        DocumentPosition position,
        CancellationToken cancellationToken
    )
    {
        var preparation = await session.Connection.PrepareTypeHierarchyAsync(
            position,
            cancellationToken
        );
        if (preparation.IsError(out var error, out var items))
            return error;

        var related = new List<SymbolItem>();
        foreach (var item in items)
        {
            var types =
                action is NavigationAction.Supertypes
                    ? await session.Connection.SupertypesAsync(item, cancellationToken)
                    : await session.Connection.SubtypesAsync(item, cancellationToken);
            if (types.IsError(out var typesError, out var expanded))
                return typesError;

            related.AddRange(expanded.ToRelatedItems(paths));
        }

        return new Hierarchy(related, Accesses: 0, Prepared: items.Length > 0);
    }

    private async Task<Result<Hierarchy>> ExpandCallsAsync(
        NavigationAction action,
        DocumentPosition position,
        CancellationToken cancellationToken
    )
    {
        var preparation = await session.Connection.PrepareCallHierarchyAsync(
            position,
            cancellationToken
        );
        if (preparation.IsError(out var error, out var items))
            return error;

        var related = new List<SymbolItem>();
        var accesses = 0;
        foreach (var item in items)
        {
            var expansion =
                action is NavigationAction.Callers
                    ? await session.Connection.IncomingCallsAsync(item, cancellationToken)
                    : await session.Connection.OutgoingCallsAsync(item, cancellationToken);
            if (expansion.IsError(out var expandError, out var expanded))
                return expandError;

            if (RelatedCalls(action, expanded).IsError(out var callError, out var calls))
                return callError;

            related.AddRange(calls.Related);
            accesses += calls.Accesses;
        }

        return new Hierarchy(
            related,
            accesses,
            Prepared: items.Length > 0,
            CompilerCallsMissing: items.Any(item => LspSymbolKinds.CanHideCalls(item.Symbol.Kind))
        )
        {
            CallSiteUri =
                action is NavigationAction.Callees ? items.FirstOrDefault()?.Symbol.Uri : null,
        };
    }

    private WorkspaceFilePath? CallSiteFile(
        NavigationAction action,
        Hierarchy hierarchy,
        WorkspaceFilePath? requestedFile
    )
    {
        if (action is not NavigationAction.Callees)
            return null;

        if (hierarchy.CallSiteUri is { } uri)
            return paths.TryGetWorkspaceFile(uri);

        return hierarchy.HasCallSiteUri ? null : requestedFile;
    }

    // Outgoing calls also list property, field and constant accesses, which hide the calls
    private Result<Hierarchy> RelatedCalls(NavigationAction action, LspCall[] calls)
    {
        var invocable =
            action is NavigationAction.Callees
                ? [.. calls.Where(call => LspSymbolKinds.IsInvocable(call.To?.Kind))]
                : calls;
        return invocable
            .ToRelatedItems(paths)
            .Map(related => new Hierarchy(
                related,
                calls.Length - invocable.Length,
                Prepared: true
            ));
    }

    /// <param name="Prepared">False when Roslyn found no symbol to expand.</param>
    /// <param name="CompilerCallsMissing">True when the calls come from callHierarchy for a member that can have compiler-inserted calls.</param>
    private readonly record struct Hierarchy(
        List<SymbolItem> Related,
        int Accesses,
        bool Prepared,
        bool CompilerCallsMissing = false
    )
    {
        public int External { get; init; }

        public int Generated { get; init; }

        public IReadOnlyList<string> Unresolved { get; init; } = [];

        public string? CallSiteUri { get; init; }

        public bool HasCallSiteUri { get; init; }
    }
}
