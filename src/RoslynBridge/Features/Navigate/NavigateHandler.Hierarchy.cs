// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;
using RoslynBridge.Lsp;
using RoslynBridge.Lsp.Protocol;
using RoslynBridge.Symbols;

namespace RoslynBridge.Features.Navigate;

internal sealed partial class NavigateHandler
{
    private async Task<Result<ToolResult>> CallersAsync(
        AtSymbolRequest request,
        DocumentPosition position,
        CancellationToken cancellationToken
    ) =>
        await session.Connection.Extension.FindCallersAsync(position, cancellationToken) switch
        {
            ExtensionCallers found => (
                await PageAsync(
                    request,
                    found.Calls.ToRelatedItems(paths),
                    callSiteFile: null,
                    cancellationToken
                )
            ).Map<ToolResult>(page => new CallerSymbols(
                page,
                found.Generated,
                found.Unbound.InactiveFiles(paths),
                CompilerCallsMissing: false
            )),
            UseLspRequest => await RequestCallersAsync(request, position, cancellationToken),
            ToolError error => error,
        };

    private async Task<Result<ToolResult>> RequestCallersAsync(
        AtSymbolRequest request,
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

        if (items.Length == 0)
            return new NoHierarchy();

        var expansion = await ExpandAsync(items, item =>
            session.Connection.IncomingCallsAsync(item, cancellationToken)
        );
        if (expansion.IsError(out var expandError, out var calls))
            return expandError;

        var paging = await PageAsync(
            request,
            calls.ToRelatedItems(paths),
            callSiteFile: null,
            cancellationToken
        );
        return paging.Map<ToolResult>(page => new CallerSymbols(
            page,
            Generated: 0,
            Unresolved: [],
            CanHideCalls(items)
        ));
    }

    private async Task<Result<ToolResult>> CalleesAsync(
        AtSymbolRequest request,
        DocumentPosition position,
        CancellationToken cancellationToken
    ) =>
        await session.Connection.Extension.FindCalleesAsync(position, cancellationToken) switch
        {
            ExtensionCallees found => await CalleesInAsync(
                request,
                position,
                found,
                compilerCallsMissing: false,
                cancellationToken
            ),
            UseLspRequest => await RequestCalleesAsync(request, position, cancellationToken),
            ToolError error => error,
        };

    private async Task<Result<ToolResult>> RequestCalleesAsync(
        AtSymbolRequest request,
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

        if (items.Length == 0)
            return new NoHierarchy();

        var expansion = await ExpandAsync(items, item =>
            session.Connection.OutgoingCallsAsync(item, cancellationToken)
        );
        if (expansion.IsError(out var expandError, out var calls))
            return expandError;

        return await CalleesInAsync(
            request,
            position,
            new ExtensionCallees(calls, External: 0, items[0].Symbol.Uri ?? position.Uri),
            CanHideCalls(items),
            cancellationToken
        );
    }

    // Outgoing calls also list property, field and constant accesses. They are not invocable
    private async Task<Result<ToolResult>> CalleesInAsync(
        AtSymbolRequest request,
        DocumentPosition position,
        ExtensionCallees found,
        bool compilerCallsMissing,
        CancellationToken cancellationToken
    )
    {
        LspOutgoingCall[] invocable =
        [
            .. found.Calls.Where(call => LspSymbolKinds.IsInvocable(call.To.Kind)),
        ];
        var related = invocable.ToRelatedItems(paths);

        // Outgoing call sites are in the walked declaration's file, not in the callee's file
        var callSiteFile = found.Uri is { } uri ? paths.TryGetWorkspaceFile(uri) : null;
        if (callSiteFile is null)
            related = [.. related.Select(item => item with { Calls = [] })];

        var paging = await PageAsync(request, related, callSiteFile, cancellationToken);
        var requestedFile = paths.TryGetWorkspaceFile(position.Uri);
        return paging.Map<ToolResult>(page => new CalleeSymbols(
            page,
            Accesses: found.Calls.Length - invocable.Length,
            found.External,
            string.Equals(callSiteFile?.FullPath, requestedFile?.FullPath, StringComparison.Ordinal)
                ? null
                : callSiteFile?.RelativePath,
            compilerCallsMissing
        ));
    }

    private async Task<Result<ToolResult>> TypesAsync(
        AtSymbolRequest request,
        DocumentPosition position,
        TypeDirection direction,
        CancellationToken cancellationToken
    )
    {
        var preparation = await session.Connection.PrepareTypeHierarchyAsync(
            position,
            cancellationToken
        );
        if (preparation.IsError(out var error, out var items))
            return error;

        if (items.Length == 0)
            return new NoHierarchy();

        var expansion = await ExpandAsync(items, item =>
            direction switch
            {
                TypeDirection.Supertypes => session.Connection.SupertypesAsync(
                    item,
                    cancellationToken
                ),
                TypeDirection.Subtypes => session.Connection.SubtypesAsync(item, cancellationToken),
            }
        );
        if (expansion.IsError(out var expandError, out var types))
            return expandError;

        var paging = await PageAsync(
            request,
            types.ToRelatedItems(paths),
            callSiteFile: null,
            cancellationToken
        );
        return paging.Map<ToolResult>(page => new RelatedTypes(page, direction));
    }

    private static async Task<Result<T[]>> ExpandAsync<T>(
        HierarchyItem[] items,
        Func<HierarchyItem, Task<Result<T[]>>> expand
    )
    {
        var related = new List<T>();
        foreach (var item in items)
        {
            var expansion = await expand(item);
            if (expansion.IsError(out var error, out var expanded))
                return error;

            related.AddRange(expanded);
        }

        return related.ToArray();
    }

    private async Task<Result<SymbolPage>> PageAsync(
        AtSymbolRequest request,
        List<SymbolItem> related,
        WorkspaceFilePath? callSiteFile,
        CancellationToken cancellationToken
    )
    {
        var page = related.ToPage(request.Page);
        var naming = await resolver.NameAsync(page.Items, cancellationToken);
        return naming.Map(items =>
            page with
            {
                Items = request.Context ? items.WithSourceLines(callSiteFile) : items,
            }
        );
    }

    private static bool CanHideCalls(HierarchyItem[] items) =>
        items.Any(item => LspSymbolKinds.CanHideCalls(item.Symbol.Kind));
}
