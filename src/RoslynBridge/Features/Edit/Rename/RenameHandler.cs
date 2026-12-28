// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;
using RoslynBridge.Edits;
using RoslynBridge.Lsp;
using RoslynBridge.Lsp.Protocol;
using RoslynBridge.Pipeline;
using RoslynBridge.Symbols;

namespace RoslynBridge.Features.Edit.Rename;

internal sealed class RenameHandler(
    RoslynSession session,
    WorkspacePaths paths,
    SymbolLocator locator,
    ChangeExecutor executor
) : IToolHandler<RenameRequest, ToolResult>
{
    public async Task<Result<ToolResult>> HandleAsync(
        RenameRequest request,
        CancellationToken cancellationToken
    )
    {
        var captured = await executor.CaptureAsync(
            token => locator.PositionAsync(request.Target, SymbolLookup.AtPosition, token),
            cancellationToken
        );
        if (captured.IsError(out var error, out var located))
            return error;

        var (versioned, position) = located;
        var renamed = await session.Connection.RenameAsync(
            position,
            request.NewName,
            cancellationToken
        );
        if (renamed.IsError(out var renameError, out var edit))
            return renameError;

        if (edit is null)
            return await RenameRefusalAsync(position, request.NewName, cancellationToken);

        var completion = await CompletedAsync(position, request, edit, cancellationToken);
        if (completion.IsError(out var conflictError, out var completed))
            return conflictError;

        return await executor.CompleteAsync(
            new ProposedEdit(request.Action, versioned, completed.Edit, Unbound: completed.Unbound),
            request.Apply,
            cancellationToken
        );
    }

    // The edit of textDocument/rename has no inactive code, and markers where frameworks need different texts
    private async Task<
        Result<(WorkspaceEdit Edit, IReadOnlyList<LspLocation> Unbound)>
    > CompletedAsync(
        DocumentPosition position,
        RenameRequest request,
        WorkspaceEdit edit,
        CancellationToken cancellationToken
    )
    {
        var completing = await session.Connection.Extension.CompleteRenameAsync(
            position,
            request.NewName,
            edit.HasConflictMarkers,
            cancellationToken
        );
        // The check of the edit then warns about what it breaks
        if (completing.IsError(out var error, out var completion))
        {
            return error.IsInfrastructureFailure ? (edit, Array.Empty<LspLocation>()) : error;
        }

        return completion switch
        {
            RenameNotFound => (edit, Array.Empty<LspLocation>()),
            RenameConflict { Location: var conflict } => ConflictError(conflict),
            RenameUnchanged unchanged => (edit, unchanged.Unbound),
            RenameCompleted completed => (Replaced(edit, completed.Files), completed.Unbound),
        };
    }

    private ToolError ConflictError(LspLocation conflict)
    {
        var file = paths.TryGetWorkspaceFile(conflict.Uri!)?.RelativePath ?? conflict.Uri;
        return ToolError.InvalidRequest(
            $"The target frameworks of {file} need different texts at {ResultText.Position(conflict.Range!.Value.Start.OneBased)} for this rename. Pass another name."
        );
    }

    private WorkspaceEdit Replaced(WorkspaceEdit edit, RenamedFile[] files)
    {
        var replaced = files.Select(file => paths.TryGetWorkspaceFile(file.Uri)).ToHashSet();
        return new WorkspaceEdit([
            .. edit.Operations.Where(operation =>
                operation is not TextDocumentEdit { Uri: var uri }
                || !replaced.Contains(paths.TryGetWorkspaceFile(uri))
            ),
            .. files.Select(file => new TextDocumentEdit(file.Uri, Version: null, file.Edits)),
        ]);
    }

    // Roslyn returns no edit both for a position without a symbol and for a name it rejects
    private async Task<ToolError> RenameRefusalAsync(
        DocumentPosition position,
        string newName,
        CancellationToken cancellationToken
    )
    {
        var preparation = await session.Connection.PrepareRenameAsync(position, cancellationToken);
        if (preparation.IsError(out var error, out var prepared))
            return error;

        return prepared
            ? ToolError.InvalidRequest(
                $"Roslyn rejects '{newName}' as the new name. Pass one valid C# identifier, without dots."
            )
            : await locator.MissingSymbolAsync(position, cancellationToken)
                ?? ToolError.InvalidRequest(
                    "Roslyn cannot rename this symbol. It may be declared outside the workspace."
                );
    }
}
