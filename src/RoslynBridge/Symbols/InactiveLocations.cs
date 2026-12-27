// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;
using RoslynBridge.Lsp.Protocol;

namespace RoslynBridge.Symbols;

internal static class InactiveLocations
{
    extension(IReadOnlyList<LspLocation> locations)
    {
        /// <summary>
        /// One text per file, its path and positions, such as <c>Lib/Core.cs 16:45 20:39</c>.
        /// </summary>
        public IReadOnlyList<string> InactiveFiles(WorkspacePaths paths) =>
            [
                .. locations
                    .GroupBy(
                        location =>
                            paths.TryGetWorkspaceFile(location.Uri!)?.RelativePath ?? location.Uri!,
                        location => location.Range!.Value.Start,
                        StringComparer.Ordinal
                    )
                    .OrderBy(file => file.Key, StringComparer.Ordinal)
                    .Select(file =>
                        $"{file.Key} {string.Join(' ', file.Distinct().Order().Select(position => ResultText.Position(position.OneBased)))}"
                    ),
            ];
    }
}
