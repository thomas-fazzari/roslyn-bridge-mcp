// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;
using RoslynBridge.Symbols;
using RoslynBridge.Workspace;

namespace RoslynBridge.Features.Navigate;

internal static class NavigationExtensions
{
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
        public SymbolPage ToPage(Paging page)
        {
            var items = related
                .OrderBy(item => item.File?.Text, StringComparer.Ordinal)
                .ThenBy(item => item.Position?.Line)
                .ThenBy(item => item.Position?.Character)
                .ThenBy(item => item.Name, StringComparer.Ordinal)
                .ThenBy(item => item.Through, StringComparer.Ordinal)
                .ToList();
            return new SymbolPage(
                [.. page.Slice(items)],
                items.Count,
                page.NextOffset(items.Count)
            );
        }

        /// <summary>
        /// Call sites are in <paramref name="callSiteFile"/> for callees, otherwise in each item's own file.
        /// </summary>
        public IReadOnlyList<SymbolItem> WithSourceLines(WorkspaceFilePath? callSiteFile)
        {
            var lines = new SourceLines();
            return
            [
                .. related.Select(item =>
                {
                    var ownFile = item.File?.WorkspaceFile;
                    var (file, positions) =
                        item.Calls.Count > 0
                            ? (callSiteFile ?? ownFile, item.Calls)
                            : (ownFile, item.Position is { } position ? [position] : []);
                    return item with { Lines = lines.At(file, positions) };
                }),
            ];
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
}
