// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace RoslynBridge.Contracts;

internal sealed record WriteStep(FileOperation Operation);

internal sealed record CleanupStep(string Path);

internal sealed record CommandStep
{
    private CommandStep() { }

    public static CommandStep Instance { get; } = new();
}

internal sealed record SynchronizeStep
{
    private SynchronizeStep() { }

    public static SynchronizeStep Instance { get; } = new();
}

internal readonly union EditStep(WriteStep, CleanupStep, CommandStep, SynchronizeStep);
