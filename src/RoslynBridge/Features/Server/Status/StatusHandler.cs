// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Lsp;
using RoslynBridge.Pipeline;
using RoslynBridge.Settings;
using static RoslynBridge.Lsp.SessionState;

namespace RoslynBridge.Features.Server.Status;

internal sealed class StatusHandler(SettingsMonitor settings, RoslynSession session)
    : IToolHandler<StatusRequest, SessionStatus>
{
    private const int MAXIMUM_MESSAGE_CHARACTERS = 300;
    private const string ELLIPSIS = "...";

    public Task<Result<SessionStatus>> HandleAsync(
        StatusRequest request,
        CancellationToken cancellationToken
    )
    {
        var options = settings.CurrentValue;
        return Task.FromResult<Result<SessionStatus>>(
            new SessionStatus(Phase(session.State), options.WorkspaceRoot, options.ServerPath)
        );
    }

    private static SessionPhase Phase(SessionState state) =>
        state switch
        {
            Stopped or Disposed => StoppedPhase.Instance,
            Launching => LaunchingPhase.Instance,
            Initializing { Connection: var connection } => new InitializingPhase(
                Status(connection),
                connection.Progress?.Text
            ),
            Ready { Connection: var connection } => new LoadedPhase(Status(connection)),
            Failed { Load.Startup: var startup } => EndedPhase(startup),
        };

    private static SessionPhase EndedPhase(Task<Result> startup)
    {
        if (!startup.IsCompleted)
            return LaunchingPhase.Instance;

        if (startup.IsCanceled)
            return StoppedPhase.Instance;

        if (startup.Exception is { } exception)
            return new LoadFailedPhase(Summary(exception.GetBaseException().Message));

        return startup.Result is ToolError error
            ? new LoadFailedPhase(Summary(error.Message))
            : StoppedPhase.Instance;
    }

    private static ConnectionStatus Status(RoslynConnection connection)
    {
        var issues = connection.ProjectIssues;
        return new ConnectionStatus(
            connection.IsAlive,
            Lines(issues, ProjectIssueKind.Error),
            Lines(issues, ProjectIssueKind.Warning),
            connection.Documents.WatcherFailure is { } failure ? Summary(failure) : null
        );
    }

    private static ImmutableArray<string> Lines(
        ImmutableArray<ProjectIssue> issues,
        ProjectIssueKind kind
    ) =>
        [
            .. issues
                .Where(issue => issue.Kind == kind)
                .Select(issue => $"{issue.Project.Text}: {Summary(Message(issue))}")
                .Order(StringComparer.Ordinal),
        ];

    // The line already names the project, so its absolute path in the message adds nothing
    private static string Message(ProjectIssue issue) =>
        issue.Project.WorkspaceFile is { } file
            ? issue.Message.Replace(file.FullPath, issue.Project.Text, StringComparison.Ordinal)
            : issue.Message;

    private static string Summary(string message)
    {
        var line = message.AsSpan().Trim();
        var lineEnd = line.IndexOfAny('\r', '\n');
        if (lineEnd >= 0)
            line = line[..lineEnd].TrimEnd();

        return line.Length <= MAXIMUM_MESSAGE_CHARACTERS
            ? line.ToString()
            : string.Concat(line[..MAXIMUM_MESSAGE_CHARACTERS], ELLIPSIS);
    }
}
