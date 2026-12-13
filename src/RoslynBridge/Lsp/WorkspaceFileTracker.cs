// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using Microsoft.Extensions.Logging;

namespace RoslynBridge.Lsp;

/// <summary>
/// The workspace files that Roslyn last received, and the paths that the file watcher reported since.
/// </summary>
/// <remarks>
/// The connection reads and synchronizes the files under its document lock. Watcher events and creation marks arrive on other threads.
/// </remarks>
internal sealed partial class WorkspaceFileTracker(WorkspacePaths paths, ILogger logger)
    : IDisposable
{
    // On Windows, the 8 KB default overflows on a branch switch or a restore, which forces a full rescan
    private const int WATCHER_BUFFER_BYTES = 64 * 1024;

    private readonly ConcurrentDictionary<WorkspaceFilePath, byte> _pendingFiles = new();
    private readonly ConcurrentDictionary<WorkspaceFilePath, byte> _createdFiles = new();
    private Dictionary<WorkspaceFilePath, FileStamp> _files = [];

    private FileSystemWatcher? _watcher;
    private int _scanRequested;
    private string? _watcherFailure;

    /// <summary>
    /// The first reason the watcher stopped, otherwise null. Every synchronization then scans the workspace.
    /// </summary>
    public string? WatcherFailure => Volatile.Read(ref _watcherFailure);

    public IReadOnlyCollection<WorkspaceFilePath> Files => _files.Keys;

    public bool Contains(WorkspaceFilePath path) => _files.ContainsKey(path);

    public Dictionary<WorkspaceFilePath, FileStamp> CopyStamps() => [with(_files)];

    // A failed start, such as the inotify instance limit, leaves the session running without a watcher
    public void StartWatching()
    {
        try
        {
            _watcher = new FileSystemWatcher(paths.Root)
            {
                IncludeSubdirectories = true,
                InternalBufferSize = WATCHER_BUFFER_BYTES,
                NotifyFilter =
                    NotifyFilters.FileName
                    | NotifyFilters.DirectoryName
                    | NotifyFilters.LastWrite
                    | NotifyFilters.Size,
            };
            _watcher.Created += OnFileChanged;
            _watcher.Changed += OnFileChanged;
            _watcher.Deleted += OnFileChanged;
            _watcher.Renamed += OnFileRenamed;
            _watcher.Error += OnWatcherError;
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception exception)
            when (ToolError.IsIo(exception)
                || exception is ArgumentException or PlatformNotSupportedException
            )
        {
            FailWatching(exception);
        }
    }

    /// <summary>
    /// Records the files that Roslyn has after loading the workspace.
    /// </summary>
    public Result Load(CancellationToken cancellationToken)
    {
        if (Scan(cancellationToken).IsError(out var error, out var files))
            return error;

        _files = files;
        return Result.Success;
    }

    public void Queue(WorkspaceFilePath path)
    {
        if (!paths.IsWatched(path))
            return;

        if (_pendingFiles.Count >= WorkspacePaths.MAXIMUM_FILE_COUNT)
        {
            RequestScan();
            return;
        }

        _pendingFiles[path] = 0;
    }

    public void RequestScan() => Interlocked.Exchange(ref _scanRequested, 1);

    /// <summary>
    /// Marks a file created since the load, which Roslyn may not have attached to its project yet.
    /// </summary>
    public void MarkCreated(WorkspaceFilePath path) => _createdFiles[path] = 0;

    public bool IsCreated(WorkspaceFilePath path) => _createdFiles.ContainsKey(path);

    /// <returns>True when the file was marked as created.</returns>
    public bool ForgetCreated(WorkspaceFilePath path) => _createdFiles.TryRemove(path, out _);

    /// <summary>
    /// Sends the changes since the last synchronization, then records the files Roslyn has.
    /// </summary>
    public async Task<Result> SynchronizeAsync(
        Func<List<FileEvent>, CancellationToken, Task<Result>> send,
        CancellationToken cancellationToken
    )
    {
        var changedPaths = _pendingFiles
            .Keys.Where(path => _pendingFiles.TryRemove(path, out _))
            .ToList();

        var scanRequested =
            Interlocked.Exchange(ref _scanRequested, 0) != 0 || WatcherFailure is not null;
        var rescan = scanRequested || RequiresRescan(changedPaths);
        // A failed or canceled synchronization sends the same changes again on the next call
        Result synchronized;
        try
        {
            synchronized = rescan
                ? await RescanAsync(changedPaths, send, cancellationToken)
                : await SynchronizeChangedPathsAsync(changedPaths, send, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            Requeue(changedPaths, scanRequested);
            throw;
        }

        if (synchronized is ToolError)
            Requeue(changedPaths, scanRequested);

        return synchronized;
    }

    public void Dispose() => _watcher?.Dispose();

    // A change signal remains valid when size and timestamp are preserved
    private static FileEventType? Classify(
        FileStamp? previous,
        FileStamp? current,
        bool signaled
    ) =>
        (previous, current) switch
        {
            (null, null) => null,
            (null, _) => FileEventType.Created,
            (_, null) => FileEventType.Deleted,
            _ when signaled || previous != current => FileEventType.Changed,
            _ => null,
        };

    private void AddChange(
        List<FileEvent> changes,
        WorkspaceFilePath path,
        FileStamp? current,
        bool signaled
    )
    {
        FileStamp? previous = _files.TryGetValue(path, out var stamp) ? stamp : null;
        if (Classify(previous, current, signaled) is { } type)
            changes.Add(new FileEvent(path, type));
    }

    private async Task<Result> RescanAsync(
        List<WorkspaceFilePath> changedPaths,
        Func<List<FileEvent>, CancellationToken, Task<Result>> send,
        CancellationToken cancellationToken
    )
    {
        if (Scan(cancellationToken).IsError(out var error, out var current))
            return error;

        var signaled = changedPaths.ToHashSet();
        var changes = new List<FileEvent>();
        foreach (var (path, stamp) in current)
        {
            AddChange(changes, path, stamp, signaled.Contains(path));
        }

        foreach (var path in _files.Keys.Where(path => !current.ContainsKey(path)))
        {
            AddChange(changes, path, current: null, signaled: false);
        }

        if (await send(changes, cancellationToken) is ToolError sendError)
            return sendError;

        _files = current;
        return Result.Success;
    }

    private async Task<Result> SynchronizeChangedPathsAsync(
        List<WorkspaceFilePath> changedPaths,
        Func<List<FileEvent>, CancellationToken, Task<Result>> send,
        CancellationToken cancellationToken
    )
    {
        if (changedPaths.Count == 0)
            return Result.Success;

        var updates = new Dictionary<WorkspaceFilePath, FileStamp?>();
        var changes = new List<FileEvent>();
        foreach (var path in changedPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = FileStamp.Read(path);
            AddChange(changes, path, current, signaled: true);
            updates.Add(path, current);
        }

        if (await send(changes, cancellationToken) is ToolError error)
            return error;

        foreach (var (path, stamp) in updates)
        {
            if (stamp is { } value)
            {
                _files[path] = value;
            }
            else
            {
                _files.Remove(path);
            }
        }

        return Result.Success;
    }

    private void Requeue(List<WorkspaceFilePath> changedPaths, bool scanRequested)
    {
        if (scanRequested)
            RequestScan();

        foreach (var path in changedPaths)
        {
            _pendingFiles[path] = 0;
        }
    }

    /// <summary>
    /// True for a directory or a deleted directory with known files, as the watcher may not list its files.
    /// </summary>
    private bool RequiresRescan(List<WorkspaceFilePath> changedPaths)
    {
        HashSet<string>? knownDirectories = null;
        return changedPaths.Exists(path =>
            Directory.Exists(path.FullPath)
            || (
                !_files.ContainsKey(path)
                && !File.Exists(path.FullPath)
                && (knownDirectories ??= KnownDirectories()).Contains(path.FullPath)
            )
        );
    }

    private HashSet<string> KnownDirectories()
    {
        var directories = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in _files.Keys)
        {
            // Once a directory is present, its parents are too
            var directory = Path.GetDirectoryName(file.FullPath);
            while (
                directory is not null
                && directory.Length > paths.Root.Length
                && directories.Add(directory)
            )
            {
                directory = Path.GetDirectoryName(directory);
            }
        }

        return directories;
    }

    private Result<Dictionary<WorkspaceFilePath, FileStamp>> Scan(
        CancellationToken cancellationToken
    ) =>
        paths
            .EnumerateWatchedFiles(cancellationToken)
            .Map(found => found.ToDictionary(file => file.Path, file => file.Stamp));

    private void OnFileChanged(object sender, FileSystemEventArgs args) =>
        Queue(paths.Known(args.FullPath));

    private void OnFileRenamed(object sender, RenamedEventArgs args)
    {
        Queue(paths.Known(args.OldFullPath));
        Queue(paths.Known(args.FullPath));
    }

    private void OnWatcherError(object sender, ErrorEventArgs args)
    {
        var exception = args.GetException();
        if (StopsWatching(exception))
        {
            FailWatching(exception);
            return;
        }

        RequestScan();
    }

    // Windows stops on any other error, Linux on a watch limit (IOException). macOS reports dropped events
    // as an IOException, and an unreadable folder as UnauthorizedAccessException, with the watcher running
    private bool StopsWatching(Exception exception) =>
        exception is not InternalBufferOverflowException
        && (
            !Directory.Exists(paths.Root)
            || OperatingSystem.IsWindows()
            || (OperatingSystem.IsLinux() && exception is IOException)
        );

    private void FailWatching(Exception exception)
    {
        Interlocked.Exchange(ref _watcher, value: null)?.Dispose();
        if (
            Interlocked.CompareExchange(ref _watcherFailure, exception.Message, comparand: null)
            is null
        )
        {
            LogWatcherFailed(logger, exception.Message);
        }
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "File watcher failed, every call will scan the workspace: {Reason}"
    )]
    private static partial void LogWatcherFailed(ILogger logger, string reason);
}

internal readonly record struct FileEvent(WorkspaceFilePath Path, FileEventType Type);

// The values of the LSP FileChangeType
internal enum FileEventType
{
    Created = 1,
    Changed = 2,
    Deleted = 3,
}
