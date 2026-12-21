// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Security.Cryptography;

namespace RoslynBridge.Editing;

internal sealed partial class WorkspaceEditService
{
    private const int UNBUFFERED_STREAM_BUFFER_SIZE = 1;

    private static readonly FrozenSet<string> _sourceExtensions = new[]
    {
        ".cs",
        ".csx",
        ".csproj",
        ".props",
        ".targets",
        ".sln",
        ".slnx",
        ".json",
        ".config",
        ".editorconfig",
        ".globalconfig",
        ".razor",
        ".cshtml",
        ".resx",
        ".xaml",
        ".txt",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    // Changes to these files can change what an edit means, even when the edit does not touch them
    private static readonly FrozenSet<string> _projectExtensions = new[]
    {
        ".csproj",
        ".props",
        ".targets",
        ".sln",
        ".slnx",
        ".editorconfig",
        ".globalconfig",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly ToolError _staleWorkspace = ToolError.StaleEdit(
        "Workspace files changed after Roslyn computed this edit. Request the action again."
    );

    private static Dictionary<WorkspaceFilePath, string> Fingerprints(
        List<EditedDocument> documents
    ) =>
        documents
            .Where(document => document.Original is not null)
            .ToDictionary(
                document => document.OriginalPath,
                document => Convert.ToHexString(SHA256.HashData(document.Original!))
            );

    /// <returns>A stale edit error when a touched file or a project file changed since the snapshot.</returns>
    private Result EnsureCurrent(
        List<EditedDocument> documents,
        WorkspaceSnapshot snapshot,
        CancellationToken cancellationToken
    )
    {
        // A case-only rename targets the same file under another spelling
        var touched = documents.SelectMany(document =>
            document.CaseOnlyRename
                ? [document.OriginalPath]
                : (WorkspaceFilePath[])[document.OriginalPath, document.Path]
        );
        foreach (var path in touched.Distinct())
        {
            if (FileStamp.Read(path) != Expected(snapshot, path))
                return _staleWorkspace;
        }

        // Build output under obj also contains generated props and editorconfig files, so only sources count
        if (
            paths
                .StampedFiles(_projectExtensions, cancellationToken)
                .IsError(out var error, out var projectFiles)
        )
        {
            return error;
        }

        foreach (var file in projectFiles)
        {
            if (!snapshot.Files.TryGetValue(file.Path, out var stamp) || stamp != file.Stamp)
                return _staleWorkspace;
        }

        var snapshotProjectFiles = snapshot
            .Files.Keys.Where(file => IsProjectFile(file) && !paths.IsExcluded(file))
            .Take(projectFiles.Count + 1)
            .Count();
        return projectFiles.Count == snapshotProjectFiles ? Result.Success : _staleWorkspace;
    }

    private static FileStamp? Expected(WorkspaceSnapshot snapshot, WorkspaceFilePath path) =>
        snapshot.Files.TryGetValue(path, out var stamp) ? stamp : null;

    /// <returns>Null content for a file that does not exist.</returns>
    private static async Task<Result<byte[]?>> ReadOriginalAsync(
        WorkspaceFilePath path,
        WorkspaceSnapshot snapshot,
        CancellationToken cancellationToken
    )
    {
        var expected = Expected(snapshot, path);
        if (FileStamp.Read(path) is not { } stamp)
        {
            if (expected is null)
                return (byte[]?)null;

            return ToolError.StaleEdit($"The source file was deleted: {path.FullPath}");
        }

        if (stamp != expected)
            return ChangedFile(path);

        if (stamp.Length > MAXIMUM_FILE_BYTES)
        {
            return ToolError.InvalidRequest(
                $"The source file exceeds {MAXIMUM_FILE_BYTES / BYTES_PER_MEBIBYTE} MiB: {path.FullPath}"
            );
        }

        var content = new byte[stamp.Length];
        long length;
        try
        {
            await using var stream = new FileStream(
                path.FullPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                bufferSize: UNBUFFERED_STREAM_BUFFER_SIZE,
                FileOptions.Asynchronous | FileOptions.SequentialScan
            );
            await stream.ReadExactlyAsync(content, cancellationToken);
            length = stream.Length;
        }
        catch (Exception exception) when (ToolError.IsIo(exception))
        {
            return ToolError.Io(exception.Message);
        }

        if (
            length != content.Length
            || (
                snapshot.Fingerprints.TryGetValue(path, out var fingerprint)
                && !StringComparer.Ordinal.Equals(
                    fingerprint,
                    Convert.ToHexString(SHA256.HashData(content))
                )
            )
        )
        {
            return ChangedFile(path);
        }

        return content;
    }

    private static ToolError ChangedFile(WorkspaceFilePath path) =>
        ToolError.StaleEdit($"The source file changed after the request: {path.FullPath}");

    private Result<WorkspaceFilePath> ResolveEditPath(string value, bool isRenameTarget = false)
    {
        if (
            !Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || !uri.IsFile
            || !string.IsNullOrEmpty(uri.Host)
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment)
        )
        {
            return ToolError.InvalidLspData("Workspace edits require local file URIs.");
        }

        var local = WorkspacePaths.LocalPath(uri);
        var resolution = isRenameTarget ? paths.ResolveRenameTarget(local) : paths.Resolve(local);
        if (resolution.IsError(out var error, out var resolved))
            return error;

        if (!IsSourceFile(resolved))
        {
            return ToolError.InvalidRequest(
                "Workspace edits require a supported source or project file extension."
            );
        }

        if (paths.IsExcluded(resolved))
        {
            return ToolError.InvalidRequest(
                "Workspace edits cannot target excluded workspace directories."
            );
        }

        return resolved;
    }

    private static bool IsSourceFile(WorkspaceFilePath file) =>
        WorkspacePaths.HasExtension(file.FullPath, _sourceExtensions);

    private static bool IsProjectFile(WorkspaceFilePath file) =>
        WorkspacePaths.HasExtension(file.FullPath, _projectExtensions);
}
