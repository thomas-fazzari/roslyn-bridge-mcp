// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;

namespace RoslynBridge.Edits;

internal sealed record EditRejected(ToolError Error);

internal readonly union EditOutcome(WrittenEdit, EditRejected, EditFailure)
{
    public ToolError? Error =>
        this switch
        {
            WrittenEdit => null,
            EditRejected rejected => rejected.Error,
            EditFailure failure => failure,
        };

    public static EditOutcome Failed(
        ToolError error,
        WrittenEdit written,
        EditStep step,
        bool applied
    ) =>
        written.Operations.Count == 0
            ? new EditRejected(error)
            : new EditFailure(error, written, step, applied);
}
