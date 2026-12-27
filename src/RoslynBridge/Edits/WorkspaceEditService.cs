// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;
using RoslynBridge.Lsp.Protocol;
using RoslynBridge.Telemetry;

namespace RoslynBridge.Edits;

internal sealed partial class WorkspaceEditService(WorkspacePaths paths)
{
    internal const int MAXIMUM_FILE_BYTES = 8 * BYTES_PER_MEBIBYTE;

    private const int BYTES_PER_MEBIBYTE = 1024 * 1024;
    private const int MAXIMUM_EDIT_BYTES = 64 * BYTES_PER_MEBIBYTE;
    private const int MAXIMUM_EDITED_FILES = 256;

    /// <summary>
    /// Computes the new content of every file that <paramref name="edit"/> touches, without a write.
    /// </summary>
    public async Task<Result<PlannedEdit>> PlanAsync(
        WorkspaceEdit edit,
        WorkspaceSnapshot snapshot,
        CancellationToken cancellationToken
    )
    {
        var documents = new Dictionary<WorkspaceFilePath, EditedDocument>();
        foreach (var operation in edit.Operations)
        {
            if (
                await PlanOperationAsync(operation, documents, snapshot, cancellationToken)
                is ToolError operationError
            )
            {
                return operationError;
            }

            if (CheckSize(documents.Values) is ToolError sizeError)
                return sizeError;
        }

        return ValidateParents(documents) is ToolError parentsError
            ? parentsError
            : new PlannedEdit([.. documents.Values], snapshot);
    }

    /// <summary>
    /// The returned snapshot has the fingerprints of the files the edit reads.
    /// </summary>
    public async Task<Result<EditPreview>> PreviewAsync(
        WorkspaceEdit edit,
        WorkspaceSnapshot snapshot,
        CancellationToken cancellationToken
    )
    {
        var planning = await PlanAsync(edit, snapshot, cancellationToken);
        return planning.Bind(planned => Preview(planned, cancellationToken));
    }

    /// <inheritdoc cref="PreviewAsync"/>
    public Result<EditPreview> Preview(PlannedEdit planned, CancellationToken cancellationToken)
    {
        var (documents, snapshot) = planned;
        return EnsureCurrent(documents, snapshot, cancellationToken) is ToolError staleError
            ? staleError
            : documents
                .Where(document => document.Changed)
                .Select(document => document.Describe())
                .All()
                .Map(files => new EditPreview(
                    files,
                    snapshot with
                    {
                        Fingerprints = Fingerprints(documents),
                    }
                ));
    }

    /// <summary>
    /// The new texts of the C# files that <paramref name="planned"/> changes.
    /// </summary>
    public static Result<IReadOnlyList<EditedFile>> EditedFiles(PlannedEdit planned)
    {
        var described = planned
            .Documents.Where(document =>
                document.Changed && WorkspacePaths.IsCSharpFile(document.Path)
            )
            .Select(document => document.EditedFiles())
            .All();
        return described.IsError(out var error, out var files)
            ? error
            : files.SelectMany(file => file).ToList();
    }

    /// <summary>
    /// Returns an <see cref="EditFailure"/> when the edit fails after it changed a file.
    /// </summary>
    public Task<EditOutcome> ApplyAsync(
        WorkspaceEdit edit,
        WorkspaceSnapshot snapshot,
        CancellationToken cancellationToken,
        ActivityContext parent = default
    ) =>
        TraceApplyAsync(
            async () =>
                await PlanAsync(edit, snapshot, cancellationToken) switch
                {
                    ToolError error => new EditRejected(error),
                    PlannedEdit planned => await ApplyPlannedAsync(planned, cancellationToken),
                },
            parent
        );

    /// <inheritdoc cref="ApplyAsync(WorkspaceEdit, WorkspaceSnapshot, CancellationToken, ActivityContext)"/>
    public Task<EditOutcome> ApplyAsync(PlannedEdit planned, CancellationToken cancellationToken) =>
        TraceApplyAsync(() => ApplyPlannedAsync(planned, cancellationToken));

    private static async Task<EditOutcome> TraceApplyAsync(
        Func<Task<EditOutcome>> apply,
        ActivityContext parent = default
    )
    {
        using var activity = BridgeTelemetry.Source.StartActivity(
            "roslyn_bridge.edit.apply",
            ActivityKind.Internal,
            parent
        );
        try
        {
            var result = await apply();
            if (result.Error is { } error)
                BridgeTelemetry.MarkFailed(activity, error.Code);

            return result;
        }
        catch (Exception exception)
        {
            BridgeTelemetry.MarkFailed(activity, BridgeTelemetry.ErrorTypeOf(exception));
            throw;
        }
    }

    private async Task<EditOutcome> ApplyPlannedAsync(
        PlannedEdit planned,
        CancellationToken cancellationToken
    )
    {
        var writes = new List<FileWrite>();
        var createdDirectories = new List<string>();
        var completedOperations = new List<FileOperation>();
        ApplyFailure? failure;
        (ToolError Error, string Path)? cleanupFailure;
        try
        {
            failure = await ApplyMutationsAsync(
                planned.Documents,
                planned.Snapshot,
                writes,
                createdDirectories,
                completedOperations,
                cancellationToken
            );
        }
        finally
        {
            cleanupFailure = CleanupTemporaryFiles(writes);
            RemoveEmptyDirectories(createdDirectories);
        }

        BridgeTelemetry.EditOperations.Record(completedOperations.Count);
        return CompleteApply(completedOperations, failure, cleanupFailure);
    }

    private static EditOutcome CompleteApply(
        List<FileOperation> completedOperations,
        ApplyFailure? failure,
        (ToolError Error, string Path)? cleanupFailure
    )
    {
        if (failure is not null)
        {
            return completedOperations.Count == 0
                ? new EditRejected(failure.Error)
                : new EditFailure(
                    failure.Error,
                    new EditReceipt(Applied: false, completedOperations),
                    EditApplicationPhase.Write,
                    failure.Mutation?.Path,
                    failure.Mutation?.Operation
                );
        }

        return cleanupFailure is { Error: var cleanupError, Path: var cleanupPath }
            ? new EditFailure(
                cleanupError,
                new EditReceipt(Applied: true, completedOperations),
                EditApplicationPhase.Cleanup,
                cleanupPath
            )
            : new EditReceipt(Applied: true, completedOperations);
    }

    private async Task<ApplyFailure?> ApplyMutationsAsync(
        List<EditedDocument> documents,
        WorkspaceSnapshot snapshot,
        List<FileWrite> writes,
        List<string> createdDirectories,
        List<FileOperation> completedOperations,
        CancellationToken cancellationToken
    )
    {
        try
        {
            if (
                await StageAsync(documents, writes, createdDirectories, cancellationToken)
                is ToolError error
            )
            {
                return new ApplyFailure(error, Mutation: null);
            }

            if (EnsureCurrent(documents, snapshot, cancellationToken) is ToolError staleError)
                return new ApplyFailure(staleError, Mutation: null);
        }
        catch (Exception exception) when (ToolError.IsIo(exception))
        {
            return new ApplyFailure(ToolError.Io(exception.Message), Mutation: null);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return Mutate(documents, writes, completedOperations);
    }

    private ApplyFailure? Mutate(
        List<EditedDocument> documents,
        List<FileWrite> writes,
        List<FileOperation> completedOperations
    )
    {
        PendingMutation? current = null;
        try
        {
            foreach (var write in writes)
            {
                current = new(write.Destination.RelativePath, write.Receipt.Kind);
                if (paths.Recheck(write.Destination) is ToolError error)
                    return new ApplyFailure(error, current);

                File.Move(write.Temporary, write.Destination.FullPath, overwrite: true);
                completedOperations.Add(write.Receipt);
            }

            foreach (
                var document in documents.Where(document =>
                    document is { CaseOnlyRename: true, Content: not null }
                )
            )
            {
                current = new(document.Path.RelativePath, FileChange.Rename);
                File.Move(document.OriginalPath.FullPath, document.Path.FullPath, overwrite: true);
                completedOperations.Add(
                    new(
                        document.Path.RelativePath,
                        FileChange.Rename,
                        document.OriginalPath.RelativePath
                    )
                );
            }

            foreach (
                var document in documents.Where(document =>
                    document is { Changed: true, Content: null }
                )
            )
            {
                current = new(document.Path.RelativePath, FileChange.Delete);
                if (paths.Recheck(document.Path) is ToolError error)
                    return new ApplyFailure(error, current);

                File.Delete(document.Path.FullPath);
                completedOperations.Add(new(document.Path.RelativePath, FileChange.Delete));
            }

            return null;
        }
        catch (Exception exception) when (ToolError.IsIo(exception))
        {
            return new ApplyFailure(ToolError.Io(exception.Message), current);
        }
    }

    private (ToolError Error, string Path)? CleanupTemporaryFiles(List<FileWrite> writes)
    {
        (ToolError Error, string Path)? failure = null;
        foreach (var write in writes)
        {
            try
            {
                File.Delete(write.Temporary);
            }
            catch (Exception exception) when (ToolError.IsIo(exception))
            {
                failure ??= (ToolError.Io(exception.Message), paths.RelativePath(write.Temporary));
            }
        }

        return failure;
    }

    private static void RemoveEmptyDirectories(List<string> createdDirectories)
    {
        for (var index = createdDirectories.Count - 1; index >= 0; index--)
        {
            try
            {
                Directory.Delete(createdDirectories[index]);
            }
            catch (Exception exception) when (ToolError.IsIo(exception))
            {
                // Keep directories that still contain files or were removed concurrently
            }
        }
    }

    private async Task<Result> StageAsync(
        List<EditedDocument> documents,
        List<FileWrite> writes,
        List<string> createdDirectories,
        CancellationToken cancellationToken
    )
    {
        foreach (var document in documents)
        {
            if (document is not { Changed: true, Content: { } content })
                continue;

            if (paths.Recheck(document.Path) is ToolError error)
                return error;

            CreateParentDirectory(
                Path.GetDirectoryName(document.Path.FullPath)!,
                createdDirectories
            );
            var write = new FileWrite(
                document.Path,
                $"{document.Path.FullPath}.{Guid.NewGuid():N}.tmp",
                WriteReceipt(document)
            );
            // Register before writing so the cleanup removes a partial temporary file
            writes.Add(write);
            await File.WriteAllBytesAsync(write.Temporary, content, cancellationToken);
            if (!OperatingSystem.IsWindows() && document.ModeSource is { } modeSource)
                File.SetUnixFileMode(write.Temporary, File.GetUnixFileMode(modeSource.FullPath));
        }

        return Result.Success;
    }

    private void CreateParentDirectory(string directory, List<string> createdDirectories)
    {
        var missing = new Stack<string>();
        var current = directory;
        while (
            !string.IsNullOrEmpty(current)
            && !StringComparer.Ordinal.Equals(current, paths.Root)
            && !Directory.Exists(current)
        )
        {
            missing.Push(current);
            current = Path.GetDirectoryName(current);
        }

        while (missing.TryPop(out var next))
        {
            Directory.CreateDirectory(next);
            createdDirectories.Add(next);
        }
    }

    private Result ValidateParents(Dictionary<WorkspaceFilePath, EditedDocument> documents)
    {
        var plannedFiles = documents
            .Where(entry => entry.Value.Content is not null)
            .Select(entry => entry.Key.FullPath)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var document in documents.Values.Where(document => document.Content is not null))
        {
            var parent = Path.GetDirectoryName(document.Path.FullPath);
            while (parent is not null && !StringComparer.Ordinal.Equals(parent, paths.Root))
            {
                if (File.Exists(parent) || plannedFiles.Contains(parent))
                {
                    return ToolError.InvalidRequest(
                        $"A file blocks the target directory: {parent}"
                    );
                }

                parent = Path.GetDirectoryName(parent);
            }
        }

        return Result.Success;
    }

    private async Task<Result> PlanOperationAsync(
        DocumentOperation operation,
        Dictionary<WorkspaceFilePath, EditedDocument> documents,
        WorkspaceSnapshot snapshot,
        CancellationToken cancellationToken
    ) =>
        operation switch
        {
            TextDocumentEdit textEdit => await PlanTextEditAsync(
                textEdit,
                documents,
                snapshot,
                cancellationToken
            ),
            CreateFile create => await PlanCreateAsync(
                create,
                documents,
                snapshot,
                cancellationToken
            ),
            RenameFile rename => await PlanRenameAsync(
                rename,
                documents,
                snapshot,
                cancellationToken
            ),
            DeleteFile delete => await PlanDeleteAsync(
                delete,
                documents,
                snapshot,
                cancellationToken
            ),
        };

    private async Task<Result> PlanTextEditAsync(
        TextDocumentEdit operation,
        Dictionary<WorkspaceFilePath, EditedDocument> documents,
        WorkspaceSnapshot snapshot,
        CancellationToken cancellationToken
    )
    {
        var loaded = await GetDocumentAsync(operation.Uri, documents, snapshot, cancellationToken);
        if (loaded.IsError(out var error, out var document))
            return error;

        return
            operation.Version is { } version
            && (
                !snapshot.DocumentVersions.TryGetValue(document.OriginalPath, out var expected)
                || version != expected
            )
            ? ToolError.StaleEdit(
                $"The document version is stale or unknown: {document.Path.FullPath}"
            )
            : document.Apply(operation.Edits);
    }

    private async Task<Result> PlanCreateAsync(
        CreateFile operation,
        Dictionary<WorkspaceFilePath, EditedDocument> documents,
        WorkspaceSnapshot snapshot,
        CancellationToken cancellationToken
    )
    {
        var loaded = await GetDocumentAsync(operation.Uri, documents, snapshot, cancellationToken);
        if (loaded.IsError(out var error, out var document))
            return error;

        if (document.Content is not null && operation.Options is not { Overwrite: true })
        {
            return operation.Options is { IgnoreIfExists: true }
                ? Result.Success
                : ToolError.InvalidRequest($"The file already exists: {document.Path.FullPath}");
        }

        document.Content = [];
        return Result.Success;
    }

    private async Task<Result> PlanRenameAsync(
        RenameFile operation,
        Dictionary<WorkspaceFilePath, EditedDocument> documents,
        WorkspaceSnapshot snapshot,
        CancellationToken cancellationToken
    )
    {
        var sourceDocument = await GetDocumentAsync(
            operation.OldUri,
            documents,
            snapshot,
            cancellationToken
        );
        if (sourceDocument.IsError(out var sourceError, out var source))
            return sourceError;

        if (source.Content is null)
        {
            return ToolError.InvalidRequest(
                $"The file to rename does not exist: {source.Path.FullPath}"
            );
        }

        if (
            ResolveEditPath(operation.NewUri, isRenameTarget: true)
                .IsError(out var pathError, out var destinationPath)
        )
        {
            return pathError;
        }

        if (IsCaseOnlyAlias(source, destinationPath, snapshot))
        {
            source.Path = destinationPath;
            return Result.Success;
        }

        var destinationDocument = await GetDocumentAsync(
            operation.NewUri,
            documents,
            snapshot,
            cancellationToken
        );
        if (destinationDocument.IsError(out var destinationError, out var destination))
            return destinationError;

        if (ReferenceEquals(source, destination))
            return Result.Success;

        if (destination.Content is not null && operation.Options is not { Overwrite: true })
        {
            return operation.Options is { IgnoreIfExists: true }
                ? Result.Success
                : ToolError.InvalidRequest(
                    $"The rename target already exists: {destination.Path.FullPath}"
                );
        }

        destination.Content = source.Content;
        destination.ModeSource = source.ModeSource;
        source.Content = null;
        return Result.Success;
    }

    private static bool IsCaseOnlyAlias(
        EditedDocument source,
        WorkspaceFilePath destination,
        WorkspaceSnapshot snapshot
    ) =>
        source.Path != destination
        && StringComparer.OrdinalIgnoreCase.Equals(source.Path.FullPath, destination.FullPath)
        && StringComparer.Ordinal.Equals(
            Path.GetDirectoryName(source.Path.FullPath),
            Path.GetDirectoryName(destination.FullPath)
        )
        && File.Exists(destination.FullPath)
        && (!snapshot.Files.ContainsKey(destination) || source.OriginalPath == destination);

    private async Task<Result> PlanDeleteAsync(
        DeleteFile operation,
        Dictionary<WorkspaceFilePath, EditedDocument> documents,
        WorkspaceSnapshot snapshot,
        CancellationToken cancellationToken
    )
    {
        var loaded = await GetDocumentAsync(operation.Uri, documents, snapshot, cancellationToken);
        if (loaded.IsError(out var error, out var document))
            return error;

        if (document.Content is null && operation.Options is not { IgnoreIfNotExists: true })
        {
            return ToolError.InvalidRequest(
                $"The file to delete does not exist: {document.Path.FullPath}"
            );
        }

        document.Content = null;
        return Result.Success;
    }

    private async Task<Result<EditedDocument>> GetDocumentAsync(
        string uri,
        Dictionary<WorkspaceFilePath, EditedDocument> documents,
        WorkspaceSnapshot snapshot,
        CancellationToken cancellationToken
    )
    {
        if (ResolveEditPath(uri).IsError(out var pathError, out var path))
            return pathError;

        if (documents.TryGetValue(path, out var document))
            return document;

        document = documents.Values.FirstOrDefault(candidate =>
            candidate.CaseOnlyRename && candidate.Path == path
        );
        if (document is not null)
            return document;

        if (Directory.Exists(path.FullPath))
        {
            return ToolError.InvalidRequest($"Workspace edits support files only: {path.FullPath}");
        }

        var original = await ReadOriginalAsync(path, snapshot, cancellationToken);
        if (original.IsError(out var readError, out var content))
            return readError;

        document = new EditedDocument(path, content);
        documents.Add(path, document);
        return CheckSize(documents.Values) is ToolError sizeError ? sizeError : document;
    }

    // A case-only rename reports its write under the original path and its rename under both paths
    private static FileOperation WriteReceipt(EditedDocument document) =>
        new(
            (document.CaseOnlyRename ? document.OriginalPath : document.Path).RelativePath,
            document.Original is null ? FileChange.Create : FileChange.Change
        );

    private static Result CheckSize(
        Dictionary<WorkspaceFilePath, EditedDocument>.ValueCollection documents
    )
    {
        var total = documents.Sum(document =>
            (long)(document.Original?.Length ?? 0)
            + (
                ReferenceEquals(document.Original, document.Content)
                    ? 0
                    : document.Content?.Length ?? 0
            )
        );
        return documents.Count > MAXIMUM_EDITED_FILES || total > MAXIMUM_EDIT_BYTES
            ? ToolError.InvalidRequest(
                $"The workspace edit exceeds {MAXIMUM_EDITED_FILES} files or {MAXIMUM_EDIT_BYTES / BYTES_PER_MEBIBYTE} MiB."
            )
            : Result.Success;
    }

    private readonly record struct PendingMutation(string Path, FileChange Operation);

    private sealed record ApplyFailure(ToolError Error, PendingMutation? Mutation);

    private sealed record FileWrite(
        WorkspaceFilePath Destination,
        string Temporary,
        FileOperation Receipt
    );
}

/// <summary>
/// The files an edit touches, with their new content. Shared by the check, the preview and the write.
/// </summary>
internal sealed record PlannedEdit(List<EditedDocument> Documents, WorkspaceSnapshot Snapshot);

internal sealed record EditPreview(IReadOnlyList<FilePreview> Files, WorkspaceSnapshot Snapshot);
