// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;
using RoslynBridge.Lsp;
using RoslynBridge.Lsp.Protocol;

namespace RoslynBridge.Edits;

internal sealed class CommandEdits(
    WorkspaceEditService edits,
    WorkspaceSnapshot snapshot,
    Func<CancellationToken, Task<Result<WorkspaceSnapshot>>> capture,
    CancellationToken cancellationToken
) : IAsyncDisposable
{
    private readonly CancellationTokenSource _lifetime =
        CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _admission = new();
    private readonly List<FileOperation> _operations = [];

    // Roslyn's edit callbacks arrive outside the tool call, so their traces join the call that ran the command
    private readonly ActivityContext _call = Activity.Current?.Context ?? default;

    private WorkspaceSnapshot _snapshot = snapshot;
    private TaskCompletionSource? _callbacksDrained;
    private int _activeCallbacks;
    private bool _accepting = true;
    private EditStop? _stop;

    /// <summary>
    /// Combines the answer of the command with the edits it made. Call it after <see cref="StopAsync"/>.
    /// </summary>
    public EditOutcome Complete(Result<JsonElement?> executed)
    {
        var executeFailed = executed.IsError(out var executeError, out var commandResult);
        lock (_admission)
        {
            var written = new WrittenEdit(
                [.. _operations],
                executeFailed ? CommandNotExecuted.Instance : new CommandExecuted(Result: null)
            );
            return _stop switch
            {
                EditFailure failure => failure with { Written = written },
                EditRejected rejected => EditOutcome.Failed(
                    rejected.Error,
                    written,
                    CommandStep.Instance,
                    applied: false
                ),
                null when executeError is not null => EditOutcome.Failed(
                    executeError,
                    written,
                    CommandStep.Instance,
                    applied: true
                ),
                null => written with { Command = new CommandExecuted(commandResult) },
            };
        }
    }

    public async Task<ApplyWorkspaceEditResult> ApplyAsync(
        Result<WorkspaceEdit> edit,
        CancellationToken callbackToken
    )
    {
        if (!TryBeginCallback())
            return RejectedResponse();

        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                _lifetime.Token,
                callbackToken
            );
            try
            {
                await _gate.WaitAsync(linked.Token);
            }
            catch (OperationCanceledException exception)
            {
                return IsAcceptingEdits()
                    ? Reject(ToolError.Cancelled(exception))
                    : RejectedResponse();
            }

            try
            {
                if (!IsAcceptingEdits())
                    return RejectedResponse();

                return edit.IsError(out var parseError, out var parsed)
                    ? Reject(parseError)
                    : await ApplyAndCaptureAsync(parsed, linked.Token);
            }
            finally
            {
                _gate.Release();
            }
        }
        finally
        {
            EndCallback();
        }
    }

    public async Task StopAsync()
    {
        Task drained;
        lock (_admission)
        {
            _accepting = false;
            drained = _callbacksDrained?.Task ?? Task.CompletedTask;
        }

        await _lifetime.CancelAsync();
        await drained;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _lifetime.Dispose();
        _gate.Dispose();
    }

    private async Task<ApplyWorkspaceEditResult> ApplyAndCaptureAsync(
        WorkspaceEdit edit,
        CancellationToken token
    )
    {
        EditOutcome outcome;
        try
        {
            outcome = await edits.ApplyAsync(edit, _snapshot, token, parent: _call);
        }
        catch (OperationCanceledException exception)
        {
            return Reject(ToolError.Cancelled(exception));
        }

        return outcome switch
        {
            EditRejected rejected => Reject(rejected.Error),
            EditFailure failure => RecordFailure(failure),
            WrittenEdit written => await CaptureAsync(written, token),
        };
    }

    private ApplyWorkspaceEditResult RecordFailure(EditFailure failure)
    {
        Record(failure.Written);
        return Fail(failure);
    }

    private async Task<ApplyWorkspaceEditResult> CaptureAsync(
        WrittenEdit written,
        CancellationToken token
    )
    {
        Record(written);
        if (
            (await capture(token).OrCancelledAsync()).IsError(
                out var captureError,
                out var snapshot
            )
        )
        {
            return Fail(
                new EditFailure(captureError, written, SynchronizeStep.Instance, applied: true)
            );
        }

        _snapshot = snapshot;
        return new ApplyWorkspaceEditResult(Applied: true);
    }

    private bool TryBeginCallback()
    {
        lock (_admission)
        {
            if (!_accepting)
                return false;

            if (_activeCallbacks++ == 0)
            {
                _callbacksDrained = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously
                );
            }

            return true;
        }
    }

    private void EndCallback()
    {
        lock (_admission)
        {
            if (--_activeCallbacks == 0)
                _callbacksDrained!.TrySetResult();
        }
    }

    private bool IsAcceptingEdits()
    {
        lock (_admission)
        {
            return _accepting;
        }
    }

    private void Record(WrittenEdit written)
    {
        lock (_admission)
        {
            _operations.AddRange(written.Operations);
        }
    }

    private ApplyWorkspaceEditResult Reject(ToolError error) =>
        Stop(new EditRejected(error), applied: false);

    private ApplyWorkspaceEditResult Fail(EditFailure failure) => Stop(failure, failure.Applied);

    private ApplyWorkspaceEditResult Stop(EditStop stop, bool applied)
    {
        lock (_admission)
        {
            _stop ??= stop;
            _accepting = false;
            return new ApplyWorkspaceEditResult(applied, _stop.Value.Message);
        }
    }

    private static ApplyWorkspaceEditResult RejectedResponse() =>
        new(Applied: false, "The workspace edit callback is no longer accepting edits.");

    private readonly union EditStop(EditRejected, EditFailure)
    {
        public string Message =>
            this switch
            {
                EditRejected rejected => rejected.Error.Message,
                EditFailure failure => failure.Message,
            };
    }
}
