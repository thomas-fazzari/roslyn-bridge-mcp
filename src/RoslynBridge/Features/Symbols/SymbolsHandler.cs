// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;
using RoslynBridge.Lsp;
using RoslynBridge.Pipeline;

namespace RoslynBridge.Features.Symbols;

internal sealed class SymbolsHandler(RoslynSession session, WorkspacePaths paths)
    : IToolHandler<SymbolsRequest, SymbolList>
{
    public async Task<Result<SymbolList>> HandleAsync(
        SymbolsRequest request,
        CancellationToken cancellationToken
    ) =>
        request.Source switch
        {
            DocumentSymbols document => await ListAsync(
                document.File,
                request.Page,
                cancellationToken
            ),
            WorkspaceSearch search => await SearchAsync(
                search.Query,
                request.Page,
                cancellationToken
            ),
        };

    private async Task<Result<SymbolList>> ListAsync(
        string path,
        Paging page,
        CancellationToken cancellationToken
    )
    {
        if (paths.Resolve(path).IsError(out var pathError, out var file))
            return pathError;

        var opened = await session.Connection.Documents.OpenAsync(file, cancellationToken);
        return opened.IsError(out var openError, out var uri)
            ? openError
            : (await session.Connection.DocumentSymbolsAsync(uri, cancellationToken)).Map(symbols =>
                SymbolList.From(symbols, paths, page)
            );
    }

    private async Task<Result<SymbolList>> SearchAsync(
        string query,
        Paging page,
        CancellationToken cancellationToken
    )
    {
        var response = await session.Connection.WorkspaceSymbolsAsync(query, cancellationToken);
        // Roslyn returns fuzzy matches in file order, so exact and prefix matches come first
        return response
            .Map(found =>
                found
                    .OrderBy(symbol => MatchRank(symbol.Name, query))
                    .ThenBy(symbol => symbol.Location?.Uri, StringComparer.Ordinal)
                    .ThenBy(symbol => symbol.Location?.Range?.Start)
                    .ToArray()
            )
            .Map(found => SymbolList.From(found, paths, page));
    }

    private static int MatchRank(string name, string query)
    {
        if (string.Equals(name, query, StringComparison.Ordinal))
            return 0;

        if (string.Equals(name, query, StringComparison.OrdinalIgnoreCase))
            return 1;

        return name.StartsWith(query, StringComparison.OrdinalIgnoreCase) ? 2 : 3;
    }
}
