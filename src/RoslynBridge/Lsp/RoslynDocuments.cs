// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using Microsoft.Extensions.Logging;
using RoslynBridge.Lsp.Protocol;
using RoslynBridge.Telemetry;

namespace RoslynBridge.Lsp;

/// <summary>
/// The open documents and the workspace files, as Roslyn last received them.
/// </summary>
/// <remarks>
/// Calls may run concurrently.
/// </remarks>
[DebuggerDisplay("open documents = {_documents.Count}")]
internal sealed partial class RoslynDocuments(
    RoslynRpc rpc,
    WorkspacePaths paths,
    ClientCallbacks callbacks,
    ILogger logger
) : IDisposable
{
    internal const int MAXIMUM_OPEN_DOCUMENTS = 1000;
    private const int MAXIMUM_DOCUMENT_CHARACTERS = 1024 * 1024;
    private const int DOCUMENT_READ_BUFFER_CHARACTERS = 4096;
    private const int INITIAL_DOCUMENT_VERSION = 1;
    private static readonly ToolError _oversizedDocument = ToolError.InvalidRequest(
        "The file exceeds the one million UTF-16 code unit limit."
    );

    // Held for document state and its notifications, never across a Roslyn request or wait
    private readonly SemaphoreSlim _documentLock = new(1, 1);

    private readonly Dictionary<WorkspaceFilePath, OpenDocument> _documents = [];
    private readonly LinkedList<WorkspaceFilePath> _openedOrder = [];
    private readonly WorkspaceFileTracker _workspaceFiles = new(paths, logger);

    /// <summary>
    /// Why the file watcher stopped, otherwise null. Each synchronization then scans the workspace.
    /// </summary>
    public string? WatcherFailure => _workspaceFiles.WatcherFailure;

    public void StartWatching() => _workspaceFiles.StartWatching();

    public void StopWatching() => _workspaceFiles.Dispose();

    /// <summary>
    /// Records the baseline files before Roslyn loads the workspace.
    /// </summary>
    /// <returns>The number of files.</returns>
    public Result<int> LoadFiles(CancellationToken cancellationToken) =>
        _workspaceFiles.Load(cancellationToken) is ToolError error
            ? error
            : _workspaceFiles.Files.Count;

    public void RequestScan() => _workspaceFiles.RequestScan();

    /// <inheritdoc cref="WorkspaceFileTracker.IsCreated"/>
    public bool IsCreated(WorkspaceFilePath file) => _workspaceFiles.IsCreated(file);

    /// <inheritdoc cref="WorkspaceFileTracker.ForgetCreated"/>
    public bool ForgetCreated(WorkspaceFilePath file) => _workspaceFiles.ForgetCreated(file);

    public async Task<Dictionary<WorkspaceFilePath, int>> CopyVersionsAsync(
        CancellationToken cancellationToken
    )
    {
        using var held = await LockDocumentsAsync(cancellationToken);
        return _documents.ToDictionary(
            document => document.Key,
            document => document.Value.Version
        );
    }

    /// <returns>The document URI.</returns>
    public async Task<Result<string>> OpenAsync(
        WorkspaceFilePath file,
        CancellationToken cancellationToken
    )
    {
        using var held = await LockDocumentsAsync(cancellationToken);
        return await OpenCoreAsync(file, paths.Listings(), cancellationToken);
    }

    /// <summary>
    /// Opens the documents one at a time, so their versions stay in order.
    /// </summary>
    public async Task<Result<List<string>>> OpenAllAsync(
        IReadOnlyCollection<WorkspaceFilePath> files,
        CancellationToken cancellationToken
    )
    {
        using var held = await LockDocumentsAsync(cancellationToken);
        var uris = new List<string>(files.Count);
        var listings = paths.Listings();
        foreach (var file in files)
        {
            if (
                (await OpenCoreAsync(file, listings, cancellationToken)).IsError(
                    out var error,
                    out var uri
                )
            )
            {
                return error;
            }

            uris.Add(uri);
        }

        return uris;
    }

    public Task<Result> SynchronizeAsync(CancellationToken cancellationToken) =>
        BridgeTelemetry.TraceAsync(
            "roslyn_bridge.workspace.sync",
            BridgeTelemetry.SyncDuration,
            () => SynchronizeAllAsync(cancellationToken)
        );

    /// <summary>
    /// Sends files the bridge changed without waiting for the file watcher.
    /// </summary>
    public Task<Result> SynchronizeFilesAsync(
        IEnumerable<WorkspaceFilePath> files,
        CancellationToken cancellationToken
    )
    {
        foreach (var file in files)
        {
            _workspaceFiles.Queue(file);
        }

        return SynchronizeAsync(cancellationToken);
    }

    /// <summary>
    /// Announces requested files that the file watcher has not reported yet.
    /// Without the creation notice, Roslyn keeps a new file outside its project.
    /// </summary>
    public async Task<Result> SynchronizeNewFilesAsync(
        IEnumerable<WorkspaceFilePath> files,
        CancellationToken cancellationToken
    )
    {
        List<WorkspaceFilePath> unknown;
        using (await LockDocumentsAsync(cancellationToken))
        {
            unknown = [.. files.Where(file => !_workspaceFiles.Contains(file))];
        }

        return await SynchronizeFilesAsync(unknown, cancellationToken);
    }

    /// <summary>
    /// Sends every difference from what Roslyn last received. Returns the stamps Roslyn now has.
    /// </summary>
    public async Task<Result<Dictionary<WorkspaceFilePath, FileStamp>>> SynchronizeWorkspaceAsync(
        CancellationToken cancellationToken
    )
    {
        _workspaceFiles.RequestScan();
        if (await SynchronizeAsync(cancellationToken) is ToolError error)
            return error;

        using var held = await LockDocumentsAsync(cancellationToken);
        return _workspaceFiles.CopyStamps();
    }

    public async Task<Result<WorkspaceFilePath[]>> FilesAsync(CancellationToken cancellationToken)
    {
        if (await SynchronizeAsync(cancellationToken) is ToolError error)
            return error;

        using var held = await LockDocumentsAsync(cancellationToken);
        return _workspaceFiles.Files.ToArray();
    }

    /// <param name="listings">Shared by the documents of one batch, which repeat their folders.</param>
    private async Task<Result<string>> OpenCoreAsync(
        WorkspaceFilePath path,
        FolderListings listings,
        CancellationToken cancellationToken
    )
    {
        if (!WorkspacePaths.IsCSharpFile(path))
            return ToolError.InvalidRequest($"Only C# files can be opened: {path.RelativePath}");

        var uri = path.ToUri();
        if (_documents.TryGetValue(path, out var open))
        {
            if (paths.Recheck(path, listings) is ToolError linkError)
                return linkError;

            if (FileStamp.Read(path) is null)
                return ToolError.InvalidRequest($"The file does not exist: {path.RelativePath}");

            // Least recently used documents close first, so callers can keep a batch open
            _openedOrder.Remove(open.Node);
            _openedOrder.AddLast(open.Node);
            return uri;
        }

        return await ReadLocalDocumentAsync(path, listings, cancellationToken) switch
        {
            LocalDocument.Ready(var stamp, var text) => await SendDidOpenAsync(
                path,
                uri,
                stamp,
                text,
                cancellationToken
            )
                is ToolError openError
                ? openError
                : uri,
            LocalDocument.Missing => ToolError.InvalidRequest(
                $"The file does not exist: {path.RelativePath}"
            ),
            LocalDocument.Oversized => _oversizedDocument,
            LocalDocument.Unreadable(var error) => error,
        };
    }

    private async Task<Result> SendDidOpenAsync(
        WorkspaceFilePath path,
        string uri,
        FileStamp stamp,
        string text,
        CancellationToken cancellationToken
    )
    {
        if (_documents.Count >= MAXIMUM_OPEN_DOCUMENTS)
        {
            var closed = await CloseAsync(_openedOrder.First!.Value, cancellationToken);
            if (closed is ToolError closeError)
                return closeError;
        }

        var opened = await rpc.NotifyAsync(
            LspMethods.TEXT_DOCUMENT_DID_OPEN,
            new JsonObject
            {
                ["textDocument"] = new JsonObject
                {
                    ["uri"] = uri,
                    ["languageId"] = "csharp",
                    ["version"] = INITIAL_DOCUMENT_VERSION,
                    ["text"] = text,
                },
            },
            cancellationToken
        );
        if (opened is ToolError openError)
            return openError;

        _documents.Add(
            path,
            new OpenDocument(text, INITIAL_DOCUMENT_VERSION, _openedOrder.AddLast(path), stamp)
        );

        return Result.Success;
    }

    private async Task<Result> SynchronizeAllAsync(CancellationToken cancellationToken)
    {
        using var held = await LockDocumentsAsync(cancellationToken);
        foreach (var path in _documents.Keys.ToArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await SynchronizeOpenAsync(path, cancellationToken) is ToolError error)
                return error;
        }

        return await _workspaceFiles.SynchronizeAsync(SendFileChangesAsync, cancellationToken);
    }

    private async Task<LocalDocument> ReadLocalDocumentAsync(
        WorkspaceFilePath path,
        FolderListings listings,
        CancellationToken cancellationToken
    )
    {
        if (paths.Recheck(path, listings) is ToolError linkError)
            return new LocalDocument.Unreadable(linkError);

        if (FileStamp.Read(path) is not { } stamp)
            return LocalDocument.Missing.Instance;

        return await ReadDocumentAsync(path, stamp, cancellationToken);
    }

    private static async Task<LocalDocument> ReadDocumentAsync(
        WorkspaceFilePath path,
        FileStamp stamp,
        CancellationToken cancellationToken
    )
    {
        try
        {
            await using var stream = new FileStream(
                path.FullPath,
                new FileStreamOptions
                {
                    Access = FileAccess.Read,
                    Mode = FileMode.Open,
                    Share = FileShare.ReadWrite | FileShare.Delete,
                    Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
                }
            );
            using var reader = new StreamReader(
                stream,
                Encoding.UTF8,
                detectEncodingFromByteOrderMarks: true
            );
            // A file never holds more UTF-16 code units than bytes
            var builder = new StringBuilder(
                (int)Math.Min(stream.Length, MAXIMUM_DOCUMENT_CHARACTERS)
            );
            var buffer = new char[DOCUMENT_READ_BUFFER_CHARACTERS];
            while (true)
            {
                var count = await reader.ReadAsync(buffer, cancellationToken);
                if (count == 0)
                    return new LocalDocument.Ready(stamp, builder.ToString());

                if (builder.Length + count > MAXIMUM_DOCUMENT_CHARACTERS)
                    return LocalDocument.Oversized.Instance;

                builder.Append(buffer, 0, count);
            }
        }
        catch (Exception exception)
            when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return LocalDocument.Missing.Instance;
        }
        catch (Exception exception) when (ToolError.IsIo(exception))
        {
            return new LocalDocument.Unreadable(ToolError.Io(exception.Message));
        }
    }

    private async Task<Result> SynchronizeOpenAsync(
        WorkspaceFilePath path,
        CancellationToken cancellationToken
    )
    {
        if (FileStamp.Read(path) is not { } stamp)
            return await CloseAsync(path, cancellationToken);

        var document = _documents[path];
        if (stamp == document.Stamp)
            return Result.Success;

        return await ReadDocumentAsync(path, stamp, cancellationToken) switch
        {
            LocalDocument.Missing => await CloseAsync(path, cancellationToken),
            LocalDocument.Oversized => await CloseSkippedAsync(
                path,
                () => LogOversizedDocument(logger, path.FullPath),
                cancellationToken
            ),
            LocalDocument.Unreadable(var error) => await CloseSkippedAsync(
                path,
                () => LogUnreadableDocument(logger, path.FullPath, error.Message),
                cancellationToken
            ),
            LocalDocument.Ready(_, var text) => await SendDidChangeAsync(
                path,
                document,
                stamp,
                text,
                cancellationToken
            ),
        };
    }

    private Task<Result> CloseSkippedAsync(
        WorkspaceFilePath path,
        Action log,
        CancellationToken cancellationToken
    )
    {
        // Roslyn reads the file from disk once the document closes
        log();
        return CloseAsync(path, cancellationToken);
    }

    private async Task<Result> SendDidChangeAsync(
        WorkspaceFilePath path,
        OpenDocument document,
        FileStamp stamp,
        string text,
        CancellationToken cancellationToken
    )
    {
        if (string.Equals(document.Text, text, StringComparison.Ordinal))
        {
            _documents[path] = document with { Stamp = stamp };
            return Result.Success;
        }

        var version = document.Version + 1;
        var changed = await rpc.NotifyAsync(
            LspMethods.TEXT_DOCUMENT_DID_CHANGE,
            new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = path.ToUri(), ["version"] = version },
                // A change without a range replaces the whole document
                ["contentChanges"] = new JsonArray(new JsonObject { ["text"] = text }),
            },
            cancellationToken
        );
        if (changed is not ToolError)
        {
            _documents[path] = document with { Text = text, Version = version, Stamp = stamp };
        }

        return changed;
    }

    private async Task<Result> SynchronizeClosedAsync(
        WorkspaceFilePath path,
        CancellationToken cancellationToken
    )
    {
        if (_documents.ContainsKey(path) || !WorkspacePaths.IsCSharpFile(path))
            return Result.Success;

        // Opening the document sends its saved text in order, unlike asynchronous watched-file notifications
        return await ReadLocalDocumentAsync(path, paths.Listings(), cancellationToken) switch
        {
            LocalDocument.Missing => Result.Success,
            LocalDocument.Oversized => SkipClosed(() =>
                LogOversizedDocument(logger, path.FullPath)
            ),
            LocalDocument.Unreadable(var error) => SkipClosed(() =>
                LogUnreadableDocument(logger, path.FullPath, error.Message)
            ),
            LocalDocument.Ready(var stamp, var text) => await SendDidOpenAsync(
                path,
                path.ToUri(),
                stamp,
                text,
                cancellationToken
            )
                is ToolError openError
                ? openError
                : await CloseAsync(path, cancellationToken),
        };
    }

    private static Result SkipClosed(Action log)
    {
        log();
        return Result.Success;
    }

    private async Task<Result> CloseAsync(
        WorkspaceFilePath path,
        CancellationToken cancellationToken
    )
    {
        var closed = await rpc.NotifyAsync(
            LspMethods.TEXT_DOCUMENT_DID_CLOSE,
            new JsonObject { ["textDocument"] = new JsonObject { ["uri"] = path.ToUri() } },
            cancellationToken
        );
        if (closed is not ToolError && _documents.Remove(path, out var document))
            _openedOrder.Remove(document.Node);

        return closed;
    }

    public void Dispose()
    {
        StopWatching();
        _documentLock.Dispose();
    }

    private async ValueTask<LockRelease> LockDocumentsAsync(CancellationToken cancellationToken)
    {
        await _documentLock.WaitAsync(cancellationToken);
        return new LockRelease(_documentLock);
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Skipped {Path}: the document exceeds the one million UTF-16 code unit limit."
    )]
    private static partial void LogOversizedDocument(ILogger logger, string path);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Skipped unreadable document {Path}: {Reason}"
    )]
    private static partial void LogUnreadableDocument(ILogger logger, string path, string reason);

    private closed record LocalDocument
    {
        public sealed record Ready(FileStamp Stamp, string Text) : LocalDocument;

        public sealed record Missing : LocalDocument
        {
            public static Missing Instance { get; } = new();
        }

        public sealed record Oversized : LocalDocument
        {
            public static Oversized Instance { get; } = new();
        }

        public sealed record Unreadable(ToolError Error) : LocalDocument;
    }

    private sealed record OpenDocument(
        string Text,
        int Version,
        LinkedListNode<WorkspaceFilePath> Node,
        FileStamp Stamp
    );

    private readonly struct LockRelease(SemaphoreSlim semaphore) : IDisposable
    {
        public void Dispose() => semaphore.Release();
    }
}
