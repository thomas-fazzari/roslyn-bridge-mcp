// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;

namespace RoslynBridge.Features.Server.Status;

/// <param name="Server">Null when the bridge finds the server itself.</param>
internal sealed record SessionStatus(SessionPhase Phase, string Workspace, string? Server)
    : ToolResult
{
    private const int MAXIMUM_ISSUE_LINES = 10;
    private const string PROJECT_ERROR_LABEL = "project not loaded";
    private const string PROJECT_WARNING_LABEL = "project warning";

    internal override void Write(StringBuilder text, int budget)
    {
        var connection = Phase switch
        {
            InitializingPhase { Connection: var current } => current,
            LoadedPhase { Connection: var current } => current,
            StoppedPhase or LaunchingPhase or LoadFailedPhase => null,
        };
        text.Append("running: ")
            .Append(connection is { IsAlive: true } ? "true" : "false")
            .Append("\nloading: ")
            .Append(Phase is LaunchingPhase or InitializingPhase ? "true" : "false")
            .Append('\n');
        if (Phase is InitializingPhase { Progress: { } progress })
            text.Append("progress: ").Append(progress).Append('\n');

        if (Phase is LoadFailedPhase { Message: var message })
            text.Append("load failed: ").Append(message).Append('\n');

        text.Append("workspace: ").Append(Workspace).Append('\n');
        if (Server is { } server)
            text.Append("server: ").Append(server).Append('\n');

        if (connection is null)
            return;

        AppendIssues(text, PROJECT_ERROR_LABEL, connection.ProjectErrors);
        AppendIssues(text, PROJECT_WARNING_LABEL, connection.ProjectWarnings);
        if (connection.WatcherFailure is { } failure)
        {
            text.Append("watcher failed (full rescan before each call): ")
                .Append(failure)
                .Append('\n');
        }
    }

    private static void AppendIssues(StringBuilder text, string label, ImmutableArray<string> lines)
    {
        foreach (var line in lines.Take(MAXIMUM_ISSUE_LINES))
        {
            text.Append(label).Append(": ").Append(line).Append('\n');
        }

        if (lines.Length > MAXIMUM_ISSUE_LINES)
        {
            text.Append("truncated: ")
                .Append(lines.Length - MAXIMUM_ISSUE_LINES)
                .Append(" more ")
                .Append(label)
                .Append(" lines not shown\n");
        }
    }
}
