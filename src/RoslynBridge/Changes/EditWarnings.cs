// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Lsp.Protocol;
using RoslynBridge.Symbols;

namespace RoslynBridge.Changes;

/// <summary>
/// The result lines for code that an edit leaves out.
/// </summary>
internal static class EditWarnings
{
    public static IEnumerable<string> Unbound(
        IReadOnlyList<LspLocation> locations,
        WorkspacePaths paths
    ) => locations.InactiveFiles(paths).Select(file => $"not updated in inactive code: {file}");
}
