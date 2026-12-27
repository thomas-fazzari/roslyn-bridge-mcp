// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using Microsoft.Extensions.Logging;
using RoslynBridge.Lsp.Protocol;
using RoslynBridge.Settings;

namespace RoslynBridge.Lsp;

/// <summary>
/// One Roslyn process and the state the bridge keeps for it.
/// A restart creates a new connection.
/// </summary>
[DebuggerDisplay("alive = {IsAlive}")]
internal sealed partial class RoslynConnection : IAsyncDisposable
{
    private readonly BridgeOptions _launched;
    private readonly WorkspacePaths _paths;
    private readonly ClientCallbacks _callbacks;
    private readonly RoslynRpc _rpc;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;

    public RoslynConnection(
        IRoslynServer server,
        BridgeOptions launched,
        WorkspacePaths paths,
        TimeProvider time,
        ILogger logger
    )
    {
        _launched = launched;
        _paths = paths;
        _time = time;
        _logger = logger;
        _callbacks = new ClientCallbacks(paths, logger);
        _rpc = new RoslynRpc(server, launched.RequestTimeout, _callbacks, time, logger);
        Documents = new RoslynDocuments(_rpc, paths, _callbacks, logger);
        Extension = new RoslynExtension(_rpc, logger);
    }

    public RoslynDocuments Documents { get; }

    public RoslynExtension Extension { get; }

    /// <summary>
    /// What Roslyn advertised, or null before it answered.
    /// </summary>
    public JsonElement? Capabilities { get; private set; }

    public bool IsAlive => _rpc.IsAlive;

    public LoadProgress? Progress => _callbacks.Progress;

    public ImmutableArray<ProjectIssue> ProjectIssues => _callbacks.ProjectIssues;

    public void RequireRestart() => _rpc.RequireRestart();

    public Task<Result> StartAsync(CancellationToken cancellationToken)
    {
        // Roslyn's callbacks belong to no tool call, so the listeners must not capture the load activity
        var activity = Activity.Current;
        Activity.Current = null;
        try
        {
            _rpc.Start();
            Documents.StartWatching();
        }
        finally
        {
            Activity.Current = activity;
        }

        return InitializeAsync(cancellationToken);
    }

    /// <inheritdoc cref="RoslynRpc.RequestAsync"/>
    public Task<Result<T?>> RequestAsync<T>(
        string method,
        JsonNode? parameters,
        CancellationToken cancellationToken
    ) => _rpc.RequestAsync<T>(method, parameters, cancellationToken);

    /// <summary>
    /// Routes the workspace/applyEdit requests of the command to <paramref name="onEdit"/>.
    /// </summary>
    public Task<Result<JsonElement?>> ExecuteCommandAsync(
        LspCommand command,
        WorkspaceEditHandler onEdit,
        CancellationToken cancellationToken
    ) =>
        // Roslyn sends these requests over the connection that runs the command
        _callbacks.RoutingEditsAsync(onEdit, () =>
            _rpc.RequestAsync<JsonElement?>(
                LspMethods.WORKSPACE_EXECUTE_COMMAND,
                command.Raw.ToNode(),
                cancellationToken
            )
        );

    public async ValueTask DisposeAsync()
    {
        Documents.StopWatching();
        await _rpc.DisposeAsync();
        Documents.Dispose();
    }

    private async Task<Result> InitializeAsync(CancellationToken cancellationToken)
    {
        if (Documents.LoadFiles(cancellationToken).IsError(out var scanError, out var fileCount))
            return scanError;

        var initialized = await _rpc.InitializeAsync(
            ClientCapabilities.Create(_paths),
            cancellationToken
        );
        if (initialized.IsError(out var error, out var answer))
            return error;

        Capabilities = answer?.Capabilities;

        if (
            await _rpc.NotifyAsync(LspMethods.INITIALIZED, new JsonObject(), cancellationToken)
            is ToolError notifyError
        )
        {
            return notifyError;
        }

        if (await OpenConfiguredProjectsAsync(cancellationToken) is ToolError openError)
            return openError;

        if (
            await _rpc.WaitForLoadAsync(_callbacks.Initialized, cancellationToken)
            is ToolError loadError
        )
        {
            return loadError;
        }

        Documents.RequestScan();

        if (await Extension.ActivateAsync(cancellationToken) is ToolError activationError)
            return activationError;

        LogWorkspaceLoaded(_logger, fileCount);
        return Result.Success;
    }

    private async Task<Result> OpenConfiguredProjectsAsync(CancellationToken cancellationToken)
    {
        if (_launched.Solution is { } solution)
        {
            return await _rpc.NotifyAsync(
                LspMethods.SOLUTION_OPEN,
                new JsonObject { ["solution"] = WorkspacePaths.FileUri(solution) },
                cancellationToken
            );
        }

        return _launched.Projects.Count > 0
            ? await _rpc.NotifyAsync(
                LspMethods.PROJECT_OPEN,
                new JsonObject
                {
                    ["projects"] = new JsonArray([
                        .. _launched.Projects.Select(project =>
                            (JsonNode)WorkspacePaths.FileUri(project)
                        ),
                    ]),
                },
                cancellationToken
            )
            : Result.Success;
    }

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Roslyn loaded the workspace, with {FileCount} watched files."
    )]
    private static partial void LogWorkspaceLoaded(ILogger logger, int fileCount);
}
