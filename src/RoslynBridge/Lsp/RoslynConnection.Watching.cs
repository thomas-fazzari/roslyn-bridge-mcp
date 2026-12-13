// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Lsp.Protocol;

namespace RoslynBridge.Lsp;

internal sealed partial class RoslynConnection
{
    private const int FILE_CHANGE_BATCH_SIZE = 128;

    internal string? WatcherFailure => _workspaceFiles.WatcherFailure;

    private async Task<Result> SendFileChangesAsync(
        List<FileEvent> changes,
        CancellationToken cancellationToken
    )
    {
        foreach (var batch in changes.Chunk(FILE_CHANGE_BATCH_SIZE))
        {
            if (callbacks.WatchesFiles)
            {
                var notified = await NotifyAsync(
                    LspMethods.WORKSPACE_DID_CHANGE_WATCHED_FILES,
                    new JsonObject
                    {
                        ["changes"] = new JsonArray([
                            .. WithProjectReloads(batch).Select(ToFileEvent),
                        ]),
                    },
                    cancellationToken
                );
                if (notified is ToolError notifyError)
                    return notifyError;
            }

            foreach (var change in batch)
            {
                if (change.Type is FileEventType.Deleted)
                {
                    _workspaceFiles.ForgetCreated(change.Path);
                    continue;
                }

                if (change.Type is FileEventType.Created)
                    _workspaceFiles.MarkCreated(change.Path);

                if (
                    await SynchronizeClosedDocumentAsync(change.Path, cancellationToken)
                    is ToolError error
                )
                {
                    return error;
                }
            }
        }

        return Result.Success;
    }

    // On Windows, Roslyn checks a created or deleted file against the project globs with a lowercase drive
    // letter and a case-sensitive match, so the project never reloads. A project file change always does.
    private IEnumerable<FileEvent> WithProjectReloads(FileEvent[] batch)
    {
        if (!OperatingSystem.IsWindows() || !Array.Exists(batch, IsSourceFileAddedOrRemoved))
            return batch;

        var projectsByDirectory = _workspaceFiles
            .Files.Where(path =>
                string.Equals(
                    Path.GetExtension(path.FullPath),
                    ".csproj",
                    StringComparison.OrdinalIgnoreCase
                )
            )
            .ToLookup(
                path => Path.GetDirectoryName(path.FullPath) ?? string.Empty,
                StringComparer.Ordinal
            );
        var reloads = batch
            .Where(IsSourceFileAddedOrRemoved)
            .SelectMany(change => NearestProjects(change.Path, projectsByDirectory))
            .Distinct()
            .Select(project => new FileEvent(project, FileEventType.Changed));
        return batch.Concat(reloads);
    }

    private static bool IsSourceFileAddedOrRemoved(FileEvent change) =>
        change.Type is FileEventType.Created or FileEventType.Deleted
        && WorkspacePaths.IsCSharpFile(change.Path);

    private IEnumerable<WorkspaceFilePath> NearestProjects(
        WorkspaceFilePath path,
        ILookup<string, WorkspaceFilePath> projectsByDirectory
    )
    {
        var directory = Path.GetDirectoryName(path.FullPath);
        while (directory is not null && directory.Length >= paths.Root.Length)
        {
            if (projectsByDirectory.Contains(directory))
                return projectsByDirectory[directory];

            directory = Path.GetDirectoryName(directory);
        }

        return [];
    }

    private JsonNode ToFileEvent(FileEvent change) =>
        new JsonObject { ["uri"] = change.Path.ToUri(), ["type"] = (int)change.Type };
}
