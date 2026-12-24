// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace RoslynBridge.Model;

internal readonly record struct WorkspaceFile(WorkspaceFilePath Path, FileStamp Stamp);

internal readonly record struct FileStamp(long Length, DateTime ModifiedUtc)
{
    /// <summary>
    /// Returns null for a missing file or a symlink, which the workspace scan skips.
    /// </summary>
    public static FileStamp? Read(WorkspaceFilePath path)
    {
        var file = new FileInfo(path.FullPath);
        return file.Exists && !file.Attributes.HasFlag(FileAttributes.ReparsePoint)
            ? new FileStamp(file.Length, file.LastWriteTimeUtc)
            : null;
    }
}
