// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;

namespace RoslynBridge.Edits;

internal sealed record EditRejected(ToolError Error);

internal readonly union EditOutcome(EditReceipt, EditRejected, EditFailure)
{
    public ToolError? Error =>
        this switch
        {
            EditReceipt => null,
            EditRejected rejected => rejected.Error,
            EditFailure failure => failure,
        };

    public static EditOutcome Failed(
        EditReceipt receipt,
        EditApplicationPhase phase,
        ToolError error
    ) =>
        receipt.Operations.Count == 0
            ? new EditRejected(error)
            : new EditFailure(error, receipt, phase);
}
