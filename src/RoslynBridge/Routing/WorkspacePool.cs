// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RoslynBridge.Lsp;
using RoslynBridge.Settings;

namespace RoslynBridge.Routing;

/// <summary>
/// Each workspace has its own services and Roslyn process.
/// Only idle workspaces can close.
/// </summary>
internal sealed partial class WorkspacePool(
    LaunchArguments arguments,
    WorkspaceAccess access,
    RoslynLauncher launcher,
    TimeProvider time,
    ILoggerFactory loggers
) : IAsyncDisposable
{
    internal const int MAXIMUM_OPEN_WORKSPACES = 3;
    internal static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(15);

    private readonly ILogger _logger = loggers.CreateLogger<WorkspacePool>();

    // Held only to read or change the fields below, never across a wait
    private readonly Lock _lock = new();
    private readonly Dictionary<WorkspaceLocation, OpenWorkspace> _open = [];
    private TaskCompletionSource _changed = NewSignal();
    private bool _disposed;

    internal Action? OnWait { get; set; }

    /// <summary>
    /// Loads the launch directory before the first call, as in single-workspace mode.
    /// </summary>
    public async Task PreloadAsync()
    {
        if (access.Resolve(workspace: null).IsError(out _, out var location))
            return;

        try
        {
            await using (var peeked = Peek(location))
            {
                if (!peeked.Services.GetRequiredService<WorkspacePaths>().ContainsProject())
                    return;
            }

            await using var lease = await OpenAsync(location, CancellationToken.None);
            await lease.Services.GetRequiredService<RoslynSession>().StartLoadingAsync();
        }
        catch (InvalidSettingsException exception)
        {
            LogPreloadFailed(_logger, exception.Message);
        }
    }

    /// <summary>
    /// Keeps the workspace open until the lease is disposed. Waits if all slots are in use.
    /// </summary>
    /// <exception cref="InvalidSettingsException">The unopened workspace has invalid settings.</exception>
    public async Task<WorkspaceLease> OpenAsync(
        WorkspaceLocation location,
        CancellationToken cancellationToken
    )
    {
        if (TryLease(location) is { } lease)
            return lease;

        // Invalid settings must fail here, before this call closes another workspace
        var created = new OpenWorkspace(CreateServices(location));
        try
        {
            while (true)
            {
                Task room;
                lock (_lock)
                {
                    ObjectDisposedException.ThrowIf(_disposed, this);
                    if (_open.TryGetValue(location, out var open))
                    {
                        if (open.Closing is null)
                            return Lease(open);

                        room = open.Closing;
                    }
                    else if (_open.Count < MAXIMUM_OPEN_WORKSPACES)
                    {
                        _open.Add(location, created);
                        open = created;
                        created = null;
                        open.IdleTimer = time.CreateTimer(
                            _ => CloseIdle(location, open),
                            state: null,
                            Timeout.InfiniteTimeSpan,
                            Timeout.InfiniteTimeSpan
                        );
                        return Lease(open);
                    }
                    else
                    {
                        room = MakeRoom();
                    }
                }

                OnWait?.Invoke();
                await room.WaitAsync(cancellationToken);
            }
        }
        finally
        {
            if (created is not null)
                await created.Services.DisposeAsync();
        }
    }

    /// <summary>
    /// Leases a workspace without opening it. For a closed workspace, services last only for the lease.
    /// </summary>
    /// <inheritdoc cref="OpenAsync" path="/exception"/>
    public WorkspaceLease Peek(WorkspaceLocation location)
    {
        if (TryLease(location) is { } lease)
            return lease;

        var services = CreateServices(location);
        return new WorkspaceLease(services, services.DisposeAsync);
    }

    public async ValueTask DisposeAsync()
    {
        Task[] closing;
        lock (_lock)
        {
            _disposed = true;
            closing =
            [
                .. _open.Select(entry =>
                    entry.Value.Closing ??= CloseInBackground(entry.Key, entry.Value)
                ),
            ];
            SignalChange();
        }

        await Task.WhenAll(closing);
    }

    private WorkspaceLease? TryLease(WorkspaceLocation location)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _open.TryGetValue(location, out var open) && open.Closing is null
                ? Lease(open)
                : null;
        }
    }

    // Callers hold the lock
    private WorkspaceLease Lease(OpenWorkspace open)
    {
        open.Calls++;
        return new WorkspaceLease(open.Services, () =>
        {
            Release(open);
            return ValueTask.CompletedTask;
        });
    }

    private void Release(OpenWorkspace open)
    {
        lock (_lock)
        {
            open.Calls--;
            open.LastUsed = time.GetTimestamp();
            if (open.Calls > 0 || open.Closing is not null)
                return;

            open.IdleTimer?.Change(IdleTimeout, Timeout.InfiniteTimeSpan);
            SignalChange();
        }
    }

    private void CloseIdle(WorkspaceLocation location, OpenWorkspace open)
    {
        lock (_lock)
        {
            if (open.Calls > 0 || open.Closing is not null)
                return;

            // Keep the load for a retry if the first call timed out.
            if (open.IsLoading)
                open.IdleTimer?.Change(IdleTimeout, Timeout.InfiniteTimeSpan);
            else
                open.Closing = CloseInBackground(location, open);
        }
    }

    // Callers hold the lock.
    // Parallel calls to one new workspace share the room of a single close
    private Task MakeRoom()
    {
        if (_open.Values.FirstOrDefault(static open => open.Closing is not null) is { } closing)
            return closing.Closing!;

        return LeastRecentlyUsed() is var (location, idle)
            ? idle.Closing = CloseInBackground(location, idle)
            : _changed.Task;
    }

    // Callers hold the lock. Evict loading workspaces last to avoid wasting the load.
    private (WorkspaceLocation Location, OpenWorkspace Workspace)? LeastRecentlyUsed() =>
        _open
            .Where(static entry => entry.Value is { Calls: 0, Closing: null })
            .OrderBy(static entry => entry.Value.IsLoading)
            .ThenBy(static entry => entry.Value.LastUsed)
            .Select(static entry => ((WorkspaceLocation, OpenWorkspace)?)(entry.Key, entry.Value))
            .FirstOrDefault();

    private Task CloseInBackground(WorkspaceLocation location, OpenWorkspace open) =>
        Task.Run(() => CloseAsync(location, open), CancellationToken.None);

    // Count the workspace as open until Roslyn exits.
    private async Task CloseAsync(WorkspaceLocation location, OpenWorkspace open)
    {
        try
        {
            open.IdleTimer?.Dispose();
            await open.Services.DisposeAsync();
        }
        catch (Exception exception)
        {
            LogCloseFailed(_logger, location.Root, exception);
        }
        finally
        {
            lock (_lock)
            {
                _open.Remove(location);
                SignalChange();
            }
        }
    }

    // Callers hold the lock
    private void SignalChange()
    {
        _changed.SetResult();
        _changed = NewSignal();
    }

    private static TaskCompletionSource NewSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private ServiceProvider CreateServices(WorkspaceLocation location)
    {
        var launch = arguments with { WorkspaceRoot = location.Root };
        var settings = new SettingsMonitor(() =>
            BridgeOptions.From(launch, ProjectSettingsReader.Read(launch.WorkspaceRoot))
        );
        return new ServiceCollection()
            .AddSingleton(loggers)
            .AddLogging()
            .AddRoslynBridge(settings)
            .AddSingleton(time)
            .AddSingleton(launcher)
            .BuildServiceProvider();
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Did not load the launch directory: {Reason}"
    )]
    private static partial void LogPreloadFailed(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Closing workspace {Root} failed.")]
    private static partial void LogCloseFailed(ILogger logger, string root, Exception exception);

    private sealed class OpenWorkspace(ServiceProvider services)
    {
        public ServiceProvider Services { get; } = services;

        public int Calls { get; set; }

        public long LastUsed { get; set; }

        public ITimer? IdleTimer { get; set; }

        /// <summary>
        /// Null while the workspace accepts calls.
        /// </summary>
        public Task? Closing { get; set; }

        public bool IsLoading => Services.GetRequiredService<RoslynSession>().IsLoading;
    }
}

/// <param name="services">The services of one workspace, valid until the lease is disposed.</param>
internal sealed class WorkspaceLease(IServiceProvider services, Func<ValueTask> release)
    : IAsyncDisposable
{
    public IServiceProvider Services { get; } = services;

    public ValueTask DisposeAsync() => release();
}
