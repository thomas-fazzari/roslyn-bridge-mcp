// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;
using RoslynBridge.Lsp.Protocol;
using RoslynBridge.Symbols;
using RoslynBridge.Workspace;

namespace RoslynBridge.Features.Navigate;

internal static class NavigationExtensions
{
    extension(LspLocation[] locations)
    {
        /// <summary>
        /// With <paramref name="skipGenerated"/>, source-generated locations are only counted.
        /// </summary>
        public Result<Locations> ToLocations(
            WorkspacePaths paths,
            Paging page,
            bool skipGenerated,
            SourceLocation? exclude = null
        ) =>
            locations
                .FindLocations(paths, skipGenerated)
                .Map(found =>
                    (
                        exclude is { } excluded
                            ? found with
                            {
                                Positions = [.. found.Positions.Where(other => other != excluded)],
                            }
                            : found
                    ).Page(page)
                );
    }

    extension(FoundLocations found)
    {
        public Locations Page(Paging page)
        {
            var files = page.Slice(found.Positions)
                .GroupBy(location => location.File)
                .Select(group => new FileLocations(
                    group.Key,
                    [.. group.Select(location => location.Position)]
                ))
                .ToList();
            return new Locations(
                files,
                found.Positions.Count,
                page.NextOffset(found.Positions.Count),
                found.Generated
            );
        }
    }

    extension(IReadOnlyList<SymbolItem> related)
    {
        public RelatedSymbols ToRelatedSymbols(Paging page)
        {
            var items = related
                .OrderBy(item => item.File?.Text, StringComparer.Ordinal)
                .ThenBy(item => item.Position?.Line)
                .ThenBy(item => item.Position?.Character)
                .ThenBy(item => item.Name, StringComparer.Ordinal)
                .ThenBy(item => item.Through, StringComparer.Ordinal)
                .ToList();
            return new RelatedSymbols(
                [.. page.Slice(items)],
                items.Count,
                page.NextOffset(items.Count)
            );
        }
    }

    extension(Locations locations)
    {
        public Locations WithSourceLines()
        {
            var lines = new SourceLines();
            return locations with
            {
                Files =
                [
                    .. locations.Files.Select(file =>
                        file with
                        {
                            Lines = lines.At(file.File.WorkspaceFile, file.Positions),
                        }
                    ),
                ],
            };
        }
    }

    extension(RelatedSymbols symbols)
    {
        /// <summary>
        /// Call sites are in <paramref name="callSiteFile"/> for callees, otherwise in each item's own file.
        /// </summary>
        public RelatedSymbols WithSourceLines(bool isCallees, WorkspaceFilePath? callSiteFile)
        {
            var lines = new SourceLines();
            return symbols with
            {
                Items =
                [
                    .. symbols.Items.Select(item =>
                    {
                        var ownFile = item.File?.WorkspaceFile;
                        var (file, positions) =
                            item.Calls.Count > 0
                                ? (isCallees ? callSiteFile : ownFile, item.Calls)
                                : (ownFile, item.Position is { } position ? [position] : []);
                        return item with { Lines = lines.At(file, positions) };
                    }),
                ],
            };
        }
    }
}
