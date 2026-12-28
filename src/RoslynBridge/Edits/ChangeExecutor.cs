// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using Microsoft.Extensions.Logging;
using RoslynBridge.Contracts;
using RoslynBridge.Lsp;
using RoslynBridge.Lsp.Protocol;
using RoslynBridge.Workspace;

namespace RoslynBridge.Edits;

/// <summary>
/// Previews and applies changes. A failure after a write makes Roslyn reload the workspace from disk.
/// </summary>
internal sealed partial class ChangeExecutor(
    RoslynSession session,
    WorkspacePaths paths,
    WorkspaceEditService edits,
    DiagnosticScanner diagnostics,
    ProposalStore proposals,
    ILogger<ChangeExecutor> logger
)
{
    private const int MAXIMUM_CHECKED_FILES = 128;

    /// <summary>
    /// Runs a command of a raw request. It adds no diagnostics.
    /// </summary>
    public async Task<Result<EditReceipt>> ExecuteCommandAsync(
        LspCommand command,
        CancellationToken cancellationToken
    )
    {
        var generation = session.Generation;
        var outcome = await RunCommandAsync(command, cancellationToken);
        return await FinishAsync(outcome, generation, cancellationToken);
    }

    /// <summary>
    /// Previews <paramref name="change"/> as a new proposal, or applies it and adds the diagnostics of the changed files.
    /// </summary>
    public async Task<Result<ToolResult>> CompleteAsync(
        ProposedEdit change,
        bool apply,
        CancellationToken cancellationToken
    )
    {
        var planning = await edits.PlanAsync(change.Edit, change.Snapshot, cancellationToken);
        if (planning.IsError(out var planError, out var planned))
            return planError;

        // The check compares with the state before the edit, so it runs before the write
        var checking = await WarningsAsync(change, planned, cancellationToken);
        if (checking.IsError(out var checkError, out var warnings))
            return checkError;

        if (!apply)
            return Preview(change, planned, warnings, cancellationToken);

        var generation = session.Generation;
        var outcome = await ApplyAsync(change, planned, cancellationToken);
        return await FinishAsync(outcome, generation, cancellationToken) switch
        {
            ToolError error => error,
            EditReceipt receipt => await WithDiagnosticsAsync(
                receipt with
                {
                    Warnings = warnings,
                },
                cancellationToken
            ),
        };
    }

    /// <summary>
    /// Resolves the code action at <paramref name="actionIndex"/> and completes its edit.
    /// </summary>
    public async Task<Result<ToolResult>> CompleteAsync(
        ActionChoices choices,
        int? actionIndex,
        bool apply,
        CancellationToken cancellationToken
    )
    {
        if (
            actionIndex is not { } index
            || choices.Actions.ElementAtOrDefault(index) is not { } choice
        )
        {
            return ToolError.InvalidRequest(
                "Select a valid actionIndex from the code action listing."
            );
        }

        // CompleteAsync rejects a stale snapshot before any preview or write
        var resolution = await session.Connection.ResolveCodeActionAsync(choice, cancellationToken);
        if (resolution.IsError(out var error, out var resolved))
            return error;

        var selected = new ProposedEdit(
            choices.Action,
            choices.Snapshot,
            resolved.Edit,
            resolved.Command
        );
        return await CompleteAsync(selected, apply, cancellationToken);
    }

    /// <summary>
    /// Call before the first Roslyn read of a change.
    /// </summary>
    public async Task<Result<WorkspaceSnapshot>> CaptureAsync(
        CancellationToken cancellationToken
    ) =>
        await session.Connection.Documents.SynchronizeWorkspaceAsync(cancellationToken) switch
        {
            ToolError error => error,
            Dictionary<WorkspaceFilePath, FileStamp> files => new WorkspaceSnapshot(
                files,
                await session.Connection.Documents.CopyVersionsAsync(cancellationToken)
            ),
        };

    /// <summary>
    /// Captures the workspace, then runs <paramref name="locate"/>, which may open documents before the edit request.
    /// </summary>
    public async Task<Result<(WorkspaceSnapshot Snapshot, T Located)>> CaptureAsync<T>(
        Func<CancellationToken, Task<Result<T>>> locate,
        CancellationToken cancellationToken
    )
    {
        var captured = await CaptureAsync(cancellationToken);
        if (captured.IsError(out var captureError, out var snapshot))
            return captureError;

        var located = await locate(cancellationToken);
        if (located.IsError(out var error, out var value))
            return error;

        // Opening a document changes its version, so the versions are recorded again
        var versions = await session.Connection.Documents.CopyVersionsAsync(cancellationToken);
        return (snapshot with { DocumentVersions = versions }, value);
    }

    // The edit stays usable without the check, so a failed check is itself a warning
    private async Task<Result<IReadOnlyList<string>>> WarningsAsync(
        ProposedEdit change,
        PlannedEdit planned,
        CancellationToken cancellationToken
    )
    {
        if (WorkspaceEditService.EditedFiles(planned).IsError(out var editError, out var files))
            return editError;

        var unbound = change.Unbound ?? [];
        if (files.Count == 0)
            return EditWarnings.Unbound(unbound, paths).ToList();

        var checking = await session.Connection.Extension.CheckEditAsync(files, cancellationToken);
        if (checking.IsError(out var error, out var check))
        {
            return EditWarnings
                .Unbound(unbound, paths)
                .Append(EditWarnings.Unchecked(error))
                .ToList();
        }

        return EditWarnings
            .Unbound([.. unbound, .. check.Unbound], paths)
            .Concat(EditWarnings.Broken(check.Broken, paths))
            .ToList();
    }

    private Result<ToolResult> Preview(
        ProposedEdit change,
        PlannedEdit planned,
        IReadOnlyList<string> warnings,
        CancellationToken cancellationToken
    ) =>
        edits.Preview(planned, cancellationToken) switch
        {
            ToolError error => error,
            EditPreview preview => new ProposalPreview(
                proposals.Remember(change with { Snapshot = preview.Snapshot }),
                preview.Files,
                change.Command?.Raw
            )
            {
                Warnings = warnings,
            },
        };

    private async Task<EditOutcome> ApplyAsync(
        ProposedEdit change,
        PlannedEdit planned,
        CancellationToken cancellationToken
    )
    {
        var outcome = await edits.ApplyAsync(planned, cancellationToken);
        if (change.Command is null || outcome is not WrittenEdit edit)
            return outcome;

        var written = edit with { Command = CommandNotExecuted.Instance };
        try
        {
            return await RunCommandAsync(change.Command, cancellationToken) switch
            {
                WrittenEdit command => written.Merge(command),
                EditRejected rejected => EditOutcome.Failed(
                    rejected.Error,
                    written,
                    CommandStep.Instance,
                    applied: true
                ),
                EditFailure failure => failure with { Written = written.Merge(failure.Written) },
            };
        }
        catch (OperationCanceledException exception) when (written.Operations.Count != 0)
        {
            return new EditFailure(
                ToolError.Cancelled(exception),
                written,
                CommandStep.Instance,
                applied: true
            );
        }
    }

    // The edit is already applied, so a failed check returns the receipt without diagnostics
    private async Task<EditReceipt> WithDiagnosticsAsync(
        EditReceipt receipt,
        CancellationToken cancellationToken
    )
    {
        WorkspaceFilePath[] files =
        [
            .. receipt
                .Written.Operations.Select(operation => paths.Known(operation.Path))
                .Distinct()
                .Where(WorkspacePaths.IsExistingCSharpFile),
        ];
        if (files.Length is 0 or > MAXIMUM_CHECKED_FILES)
            return receipt;

        var checkedFiles = await diagnostics
            .ScanAsync(files, DiagnosticFilter.Default, cancellationToken)
            .OrCancelledAsync();
        if (checkedFiles.IsError(out var error, out var report))
        {
            DiagnosticsFailed(logger, error.Code, error.Message);
            return receipt;
        }

        return receipt with
        {
            Diagnostics = report,
        };
    }

    // One sync covers the edit and all command callbacks.
    private async Task<Result<EditReceipt>> FinishAsync(
        EditOutcome outcome,
        int generation,
        CancellationToken cancellationToken
    ) =>
        outcome switch
        {
            WrittenEdit written => await SynchronizeWrittenAsync(
                written,
                generation,
                cancellationToken
            ),
            EditRejected rejected => rejected.Error,
            EditFailure failure => Recover(failure, generation),
        };

    private async Task<Result<EditReceipt>> SynchronizeWrittenAsync(
        WrittenEdit written,
        int generation,
        CancellationToken cancellationToken
    )
    {
        var synchronized = await SynchronizeAsync(written, cancellationToken).OrCancelledAsync();
        if (synchronized is not ToolError error)
            return new EditReceipt(written);

        return written.Operations.Count == 0
            ? error
            : Recover(
                new EditFailure(error, written, SynchronizeStep.Instance, applied: true),
                generation
            );
    }

    private EditFailure Recover(EditFailure failure, int generation)
    {
        session.RequireReload(generation);
        return failure;
    }

    private async Task<EditOutcome> RunCommandAsync(
        LspCommand command,
        CancellationToken cancellationToken
    )
    {
        var capture = await CaptureAsync(cancellationToken);
        if (capture.IsError(out var captureError, out var captured))
            return new EditRejected(captureError);

        await using var callbacks = new CommandEdits(
            edits,
            captured,
            CaptureAsync,
            cancellationToken
        );
        var executed = await session
            .Connection.ExecuteCommandAsync(command, callbacks.ApplyAsync, cancellationToken)
            .OrCancelledAsync();

        // Late callbacks must finish before the receipt is read
        await callbacks.StopAsync();

        return callbacks.Complete(executed);
    }

    /// <summary>
    /// Reloads Roslyn when a created C# file stays outside every project.
    /// </summary>
    private async Task<Result> SynchronizeAsync(
        WrittenEdit written,
        CancellationToken cancellationToken
    )
    {
        var changed = written
            .Operations.SelectMany(operation =>
                operation is FileRenamed renamed
                    ? [renamed.Path, renamed.OldPath]
                    : (string[])[operation.Path]
            )
            .Select(paths.Known)
            .ToList();
        if (
            await session.Connection.Documents.SynchronizeFilesAsync(changed, cancellationToken)
            is ToolError error
        )
        {
            return error;
        }

        WorkspaceFilePath[] created =
        [
            .. written
                .Operations.Where(operation => operation is FileCreated or FileRenamed)
                .Select(operation => paths.Known(operation.Path))
                .Where(WorkspacePaths.IsExistingCSharpFile),
        ];
        if (created.Length == 0)
            return Result.Success;

        var waited = await session.Connection.WaitForProjectsAsync(created, cancellationToken);
        if (waited.IsError(out var waitError, out var outside))
            return waitError;

        return outside.Count == 0 ? Result.Success : await session.ReloadAsync(cancellationToken);
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "LSP diagnostics failed with {Code}: {Reason}"
    )]
    private static partial void DiagnosticsFailed(ILogger logger, string code, string reason);
}
