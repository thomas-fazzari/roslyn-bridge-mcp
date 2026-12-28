// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace RoslynBridge.Features.Server.Status;

internal sealed record StoppedPhase
{
    private StoppedPhase() { }

    public static StoppedPhase Instance { get; } = new();
}

internal sealed record LaunchingPhase
{
    private LaunchingPhase() { }

    public static LaunchingPhase Instance { get; } = new();
}

internal sealed record InitializingPhase(ConnectionStatus Connection, string? Progress);

internal sealed record LoadedPhase(ConnectionStatus Connection);

internal sealed record LoadFailedPhase(string Message);

internal readonly union SessionPhase(
    StoppedPhase,
    LaunchingPhase,
    InitializingPhase,
    LoadedPhase,
    LoadFailedPhase
);

/// <param name="ProjectErrors">One "PATH: MESSAGE" entry per project.</param>
/// <param name="ProjectWarnings">One "PATH: MESSAGE" entry per project.</param>
/// <param name="WatcherFailure">Null while the file watcher works.</param>
internal sealed record ConnectionStatus(
    bool IsAlive,
    ImmutableArray<string> ProjectErrors,
    ImmutableArray<string> ProjectWarnings,
    string? WatcherFailure
);
