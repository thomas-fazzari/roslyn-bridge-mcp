// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Lsp.Protocol;

namespace RoslynBridge.Edits;

/// <summary>
/// The markers that Roslyn writes in a file whose target frameworks need different texts.
/// </summary>
internal static class ConflictMarkers
{
    private const string MARKER = "<<<<<<< ";

    extension(string text)
    {
        public bool HasMoreConflictMarkers(string original) =>
            text.AsSpan().Count(MARKER) > original.AsSpan().Count(MARKER);
    }

    extension(WorkspaceEdit edit)
    {
        public bool HasConflictMarkers =>
            edit
                .Operations.SelectMany(operation =>
                    operation is TextDocumentEdit document ? document.Edits : []
                )
                .Any(change => change.NewText.Contains(MARKER, StringComparison.Ordinal));
    }
}
