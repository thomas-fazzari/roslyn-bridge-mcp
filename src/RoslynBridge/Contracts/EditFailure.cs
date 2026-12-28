// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace RoslynBridge.Contracts;

/// <summary>
/// A workspace change that stopped after it wrote files.
/// </summary>
internal sealed record EditFailure : ToolError
{
    public EditFailure(ToolError cause, WrittenEdit written, EditStep step, bool applied)
        : base(cause.Code, cause.Message)
    {
        Cause = cause;
        Written = written;
        Step = step;
        Applied = applied;
    }

    public ToolError Cause { get; }

    public WrittenEdit Written { get; init; }

    public EditStep Step { get; }

    public bool Applied { get; }
}
