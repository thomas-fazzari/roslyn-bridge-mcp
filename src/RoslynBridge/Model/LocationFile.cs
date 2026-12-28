// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace RoslynBridge.Model;

internal sealed record WorkspaceLocationFile(WorkspaceFilePath File);

internal sealed record ExternalLocationFile(string Uri);

/// <summary>
/// The file of a result location.
/// </summary>
internal readonly union LocationFile(WorkspaceLocationFile, ExternalLocationFile)
{
    /// <summary>
    /// The text a result line shows: a workspace-relative path, or the URI of an external or generated document.
    /// </summary>
    public string Text =>
        this switch
        {
            WorkspaceLocationFile workspace => workspace.File.RelativePath,
            ExternalLocationFile external => external.Uri,
        };

    /// <summary>
    /// Null for an external or generated document.
    /// </summary>
    public WorkspaceFilePath? WorkspaceFile =>
        this is WorkspaceLocationFile workspace ? workspace.File : null;
}
