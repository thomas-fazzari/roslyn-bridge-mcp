// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;
using RoslynBridge.Lsp;
using RoslynBridge.Lsp.Protocol;
using RoslynBridge.Pipeline;
using RoslynBridge.Symbols;
using RoslynBridge.Workspace;

namespace RoslynBridge.Features.Navigate;

internal sealed partial class NavigateHandler
{
    private const int READ_HIGHLIGHT = 2;
    private const int WRITE_HIGHLIGHT = 3;

    private async Task<Result<FoundReferences>> ReferencesAsync(
        DocumentPosition position,
        CancellationToken cancellationToken
    )
    {
        var lookup = await session.Connection.Extension.FindReferencesAsync(
            position,
            cancellationToken
        );
        return lookup switch
        {
            ExtensionReferences found => ReadReferences(found),
            UseLspRequest => await RequestReferencesAsync(position, cancellationToken),
            ToolError error => error,
        };
    }

    private Result<FoundReferences> ReadReferences(ExtensionReferences references)
    {
        var reading = references.Locations.FindLocations(paths, skipGenerated: true);
        if (reading.IsError(out var readError, out var read))
            return readError;

        var writing = references.Written.FindLocations(paths, skipGenerated: true);
        return writing.Map(written => new FoundReferences(
            read with
            {
                Generated = references.Generated,
            },
            [.. written.Positions],
            references.Unbound.InactiveFiles(paths)
        ));
    }

    private async Task<Result<FoundReferences>> RequestReferencesAsync(
        DocumentPosition position,
        CancellationToken cancellationToken
    )
    {
        // definition already gives the declaration, which would read as one more usage
        var response = await session.Connection.ReferencesAsync(
            position,
            includeDeclaration: false,
            cancellationToken
        );
        return response
            .Bind(result => result.FindLocations(paths, skipGenerated: true))
            .Map(locations => new FoundReferences(locations, Written: null, Unresolved: []));
    }

    private async Task<Result<ToolResult>> AccessAsync(
        AtSymbolRequest request,
        DocumentPosition position,
        AccessFilter access,
        CancellationToken cancellationToken
    )
    {
        var lookup = await ReferencesAsync(position, cancellationToken);
        if (lookup.IsError(out var lookupError, out var found))
            return lookupError;

        HashSet<SourceLocation> accessed;
        if (found.Written is { } written)
        {
            accessed = Accessed(found.Locations.Positions, written, access);
        }
        else
        {
            var highlighted = await HighlightedAsync(
                found.Locations.Positions,
                access,
                cancellationToken
            );
            if (highlighted.IsError(out var error, out var highlights))
                return error;

            accessed = highlights;
        }

        var matching = found.Locations with
        {
            Positions = [.. found.Locations.Positions.Where(accessed.Contains)],
        };
        var locations = matching.Page(request.Page) with
        {
            Access = access,
            Unresolved = found.Unresolved,
        };
        return request.Context ? locations.WithSourceLines() : locations;
    }

    private static HashSet<SourceLocation> Accessed(
        IReadOnlyList<SourceLocation> references,
        HashSet<SourceLocation> written,
        AccessFilter access
    )
    {
        var lines = new SourceLines();
        return
        [
            .. references.Where(reference =>
                reference.File.WorkspaceFile is { } file
                && Accesses(
                    access,
                    written.Contains(reference)
                        ? ByRefAccess.Of(lines.Of(file), reference.Position)
                        : ValueUse.Read
                )
            ),
        ];
    }

    private async Task<Result<HashSet<SourceLocation>>> HighlightedAsync(
        IReadOnlyList<SourceLocation> references,
        AccessFilter access,
        CancellationToken cancellationToken
    )
    {
        var firsts = references
            .Where(reference => reference.File.WorkspaceFile is not null)
            .GroupBy(reference => reference.File)
            .Select(group => group.First())
            .ToList();
        var results = await Concurrently.RunAsync(
            firsts,
            (first, token) => HighlightsAsync(first, access, token),
            cancellationToken
        );
        return results.All().Map(highlights => highlights.SelectMany(found => found).ToHashSet());
    }

    private async Task<Result<List<SourceLocation>>> HighlightsAsync(
        SourceLocation reference,
        AccessFilter access,
        CancellationToken cancellationToken
    )
    {
        var positioned = await locator.DocumentPositionAsync(reference, cancellationToken);
        if (positioned.IsError(out var error, out var target))
            return error;

        var response = await session.Connection.DocumentHighlightsAsync(target, cancellationToken);
        if (response.IsError(out var requestError, out var highlights))
            return requestError;

        var lines = SourceLines.TryReadLines(reference.File.WorkspaceFile);
        var reads = StartsOf(highlights, READ_HIGHLIGHT);
        var written = StartsOf(highlights, WRITE_HIGHLIGHT);
        return reads
            .Where(_ => Accesses(access, ValueUse.Read))
            .Concat(written.Where(start => Accesses(access, ByRefAccess.Of(lines, start))))
            .Select(start => reference with { Position = start })
            .ToList();
    }

    private static IEnumerable<SourcePosition> StartsOf(LspHighlight[] highlights, int kind) =>
        highlights
            .Where(highlight => highlight.Kind == kind)
            .Select(highlight => highlight.Range.Start.OneBased);

    /// <summary>
    /// Roslyn counts an argument passed by reference as a write, so its text decides whether it also reads.
    /// </summary>
    private static bool Accesses(AccessFilter access, ValueUse use) =>
        access switch
        {
            AccessFilter.Reads => use is ValueUse.Read or ValueUse.ReadWrite,
            AccessFilter.Writes => use is ValueUse.Write or ValueUse.ReadWrite,
        };

    /// <param name="Written">The written references, or null when documentHighlight must tell them apart.</param>
    private sealed record FoundReferences(
        FoundLocations Locations,
        HashSet<SourceLocation>? Written,
        IReadOnlyList<string> Unresolved
    );
}
