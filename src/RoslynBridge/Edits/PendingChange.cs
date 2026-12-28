// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;
using RoslynBridge.Lsp.Protocol;

namespace RoslynBridge.Edits;

[DebuggerDisplay("{Action}, {Snapshot.Files.Count} files")]
internal closed record PendingChange(LspAction Action, WorkspaceSnapshot Snapshot);

/// <param name="Unbound">Places in inactive code that the edit leaves out.</param>
internal sealed record ProposedEdit(
    LspAction Action,
    WorkspaceSnapshot Snapshot,
    WorkspaceEdit Edit,
    LspCommand? Command = null,
    IReadOnlyList<LspLocation>? Unbound = null
) : PendingChange(Action, Snapshot);

internal sealed record ActionChoices(
    LspAction Action,
    WorkspaceSnapshot Snapshot,
    IReadOnlyList<LspCodeAction> Actions
) : PendingChange(Action, Snapshot);
