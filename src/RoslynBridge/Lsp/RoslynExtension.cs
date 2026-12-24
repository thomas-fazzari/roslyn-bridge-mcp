// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using Microsoft.Extensions.Logging;
using RoslynBridge.Lsp.Protocol;

namespace RoslynBridge.Lsp;

/// <summary>
/// The requests that the bridge's extension answers inside the Roslyn process.
/// </summary>
internal sealed partial class RoslynExtension(RoslynRpc rpc, ILogger logger)
{
    internal const string REFERENCES_MESSAGE = "RoslynBridge.Extension.ReferencesHandler";
    internal const string CALLERS_MESSAGE = "RoslynBridge.Extension.CallersHandler";
    internal const string CALLEES_MESSAGE = "RoslynBridge.Extension.CalleesHandler";
    internal const string EXPRESSION_MESSAGE = "RoslynBridge.Extension.ExpressionHandler";
    internal const string RENAME_MESSAGE = "RoslynBridge.Extension.RenameHandler";
    internal const string CHECK_EDIT_MESSAGE = "RoslynBridge.Extension.CheckEditHandler";
    internal const string UNUSED_MESSAGE = "RoslynBridge.Extension.UnusedHandler";

    private static readonly string _extensionPath = Path.Combine(
        AppContext.BaseDirectory,
        "extension",
        "RoslynBridge.Extension.dll"
    );

    private static readonly ExtensionHandler[] _documentHandlers =
    [
        new(REFERENCES_MESSAGE, "references (uses the LSP request)"),
        new(CALLERS_MESSAGE, "callers (uses the LSP request)"),
        new(CALLEES_MESSAGE, "callees (uses the LSP request)"),
        new(EXPRESSION_MESSAGE, "expression (unavailable)"),
        new(RENAME_MESSAGE, "rename (uses the LSP request)"),
    ];
    private static readonly ExtensionHandler[] _workspaceHandlers =
    [
        new(UNUSED_MESSAGE, "unused (unavailable)"),
        new(CHECK_EDIT_MESSAGE, "the check of inactive and generated code (unavailable)"),
    ];

    // A failing handler leaves the others active, and bulk_navigate dispatches concurrently
    private readonly ConcurrentDictionary<string, byte> _activeDocumentMessages = new(
        StringComparer.Ordinal
    );
    private readonly HashSet<string> _activeWorkspaceMessages = [with(StringComparer.Ordinal)];

    /// <summary>
    /// Finds references inside Roslyn, without the batching delay of textDocument/references.
    /// </summary>
    public Task<Result<ExtensionReferences>> FindReferencesAsync(
        DocumentPosition position,
        CancellationToken cancellationToken
    ) =>
        DispatchWithFallbackAsync<ExtensionReferences>(
            REFERENCES_MESSAGE,
            position,
            cancellationToken
        );

    /// <summary>
    /// Finds callers inside Roslyn, with the calls through base and interface members.
    /// </summary>
    public Task<Result<ExtensionCalls>> FindCallersAsync(
        DocumentPosition position,
        CancellationToken cancellationToken
    ) => DispatchWithFallbackAsync<ExtensionCalls>(CALLERS_MESSAGE, position, cancellationToken);

    /// <summary>
    /// Finds callees inside Roslyn, with the calls that the compiler inserts without call syntax.
    /// </summary>
    public Task<Result<ExtensionCalls>> FindCalleesAsync(
        DocumentPosition position,
        CancellationToken cancellationToken
    ) => DispatchWithFallbackAsync<ExtensionCalls>(CALLEES_MESSAGE, position, cancellationToken);

    /// <summary>
    /// Reads the compiler facts of the expression or declared name at a position. It has no LSP fallback.
    /// </summary>
    public async Task<Result<ExtensionExpression>> DescribeExpressionAsync(
        DocumentPosition position,
        CancellationToken cancellationToken
    )
    {
        var described = await DispatchDocumentMessageAsync<ExtensionExpression>(
            EXPRESSION_MESSAGE,
            position,
            LspParameters.Position(position.Position),
            disableOnFailure: false,
            isOptional: false,
            cancellationToken
        );
        return described is ToolError error && error.IsRoslynCancellation
            ? ToolError.InvalidLspData(
                "Roslyn cancelled the description of the expression. Retry the call."
            )
            : described;
    }

    /// <summary>
    /// Completes the edit of textDocument/rename with the inactive code and a text that fits every framework.
    /// </summary>
    /// <param name="conflict">True when the edit of the LSP request has conflict markers.</param>
    public Task<Result<ExtensionRename>> CompleteRenameAsync(
        DocumentPosition position,
        string newName,
        bool conflict,
        CancellationToken cancellationToken
    )
    {
        var message = LspParameters.Position(position.Position);
        message["newName"] = newName;
        message["conflict"] = conflict;
        return DispatchDocumentMessageAsync<ExtensionRename>(
            RENAME_MESSAGE,
            position,
            message,
            disableOnFailure: false,
            isOptional: true,
            cancellationToken
        );
    }

    /// <summary>
    /// Finds the declarations of some files that no live code uses.
    /// </summary>
    /// <param name="files">C# files.</param>
    public async Task<Result<UnusedReport>> FindUnusedAsync(
        IReadOnlyCollection<WorkspaceFilePath> files,
        CancellationToken cancellationToken
    )
    {
        if (!_activeWorkspaceMessages.Contains(UNUSED_MESSAGE))
        {
            return ToolError.InvalidLspData(
                "Listing unused symbols needs the Roslyn extension, which is unavailable in this session."
            );
        }

        // A failure of this long search says nothing about the other handlers, so they stay active
        var searched = await rpc.RequestAsync<ExtensionDispatch>(
            LspMethods.WORKSPACE_DISPATCH_EXTENSION_MESSAGE,
            new JsonObject
            {
                ["messageName"] = UNUSED_MESSAGE,
                ["message"] = new JsonObject
                {
                    ["files"] = new JsonArray([
                        .. files.Select(file => JsonValue.Create(file.FullPath)),
                    ]),
                }.ToJsonString(),
            },
            cancellationToken
        );
        if (searched.IsError(out var error, out var result))
        {
            return error switch
            {
                _ when error.IsRoslynCancellation => ToolError.InvalidLspData(
                    "Roslyn cancelled the search for unused symbols. Retry the call."
                ),
                { Code: ErrorCodes.LSP } => UnusedFailure(error.Message),
                _ => error,
            };
        }

        if (ExtensionDispatch.ReadAnswer(result).IsError(out var noAnswer, out var response))
            return UnusedFailure(noAnswer.Message);

        if (LspJson.Parse<UnusedReport>(response).IsError(out var invalid, out var report))
            return invalid;

        var count = report.Symbols.Length;
        return report.Symbols.SelectMany(entry => entry.Via).Any(user => user < 0 || user >= count)
            ? ToolError.InvalidLspData("Roslyn returned an unused symbol index out of range.")
            : report;
    }

    /// <summary>
    /// Finds the errors that an edit adds to inactive and generated code.
    /// </summary>
    public async Task<Result<EditCheck>> CheckEditAsync(
        IReadOnlyList<EditedFile> files,
        CancellationToken cancellationToken
    )
    {
        if (!_activeWorkspaceMessages.Contains(CHECK_EDIT_MESSAGE))
        {
            return ToolError.InvalidLspData(
                "Checking an edit needs the Roslyn extension, which is unavailable in this session."
            );
        }

        var message = new JsonObject
        {
            ["files"] = new JsonArray([
                .. files.Select(file => new JsonObject
                {
                    ["path"] = file.Path.FullPath,
                    ["text"] = file.Text,
                }),
            ]),
        };
        var dispatched = await rpc.RequestOptionalAsync<ExtensionDispatch>(
            LspMethods.WORKSPACE_DISPATCH_EXTENSION_MESSAGE,
            new JsonObject
            {
                ["messageName"] = CHECK_EDIT_MESSAGE,
                ["message"] = message.ToJsonString(),
            },
            cancellationToken
        );
        return dispatched
            .Bind(ExtensionDispatch.ReadAnswer)
            .Bind(answer => LspJson.Parse<EditCheck>(answer));
    }

    // A failed or cancelled dispatch answers not found, which sends the caller to the LSP request
    private async Task<Result<T>> DispatchWithFallbackAsync<T>(
        string messageName,
        DocumentPosition position,
        CancellationToken cancellationToken
    )
        where T : IExtensionAnswer<T>
    {
        var dispatched = await DispatchDocumentMessageAsync<T>(
            messageName,
            position,
            LspParameters.Position(position.Position),
            disableOnFailure: true,
            isOptional: false,
            cancellationToken
        );
        return dispatched is ToolError { Code: ErrorCodes.LSP } ? T.NotFound : dispatched;
    }

    /// <summary>
    /// A failure other than a cancellation disables the handler of <paramref name="messageName"/> for the session when <paramref name="disableOnFailure"/> is set.
    /// </summary>
    private async Task<Result<T>> DispatchDocumentMessageAsync<T>(
        string messageName,
        DocumentPosition position,
        JsonObject message,
        bool disableOnFailure,
        bool isOptional,
        CancellationToken cancellationToken
    )
    {
        if (!_activeDocumentMessages.ContainsKey(messageName))
        {
            return ToolError.InvalidLspData(
                $"The Roslyn extension handler {messageName} is unavailable in this session."
            );
        }

        var parameters = LspParameters.Document(position.Uri);
        parameters["messageName"] = messageName;
        parameters["message"] = message.ToJsonString();
        const string METHOD = LspMethods.TEXT_DOCUMENT_DISPATCH_EXTENSION_MESSAGE;
        var dispatched = isOptional
            ? await rpc.RequestOptionalAsync<ExtensionDispatch>(
                METHOD,
                parameters,
                cancellationToken
            )
            : await rpc.RequestAsync<ExtensionDispatch>(METHOD, parameters, cancellationToken);
        if (dispatched.IsError(out var error, out var result))
        {
            return error is { Code: ErrorCodes.LSP } && !error.IsRoslynCancellation
                ? DocumentMessageFailure(messageName, error.Message, disableOnFailure)
                : error;
        }

        if (ExtensionDispatch.ReadAnswer(result).IsError(out var noAnswer, out var response))
            return DocumentMessageFailure(messageName, noAnswer.Message, disableOnFailure);

        return LspJson.Parse<T>(response).IsError(out var invalid, out var answer)
            ? DocumentMessageFailure(messageName, invalid.Message, disableOnFailure)
            : answer;
    }

    public async Task<Result> ActivateAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_extensionPath))
        {
            LogExtensionUnavailable(logger, $"{_extensionPath} is missing");
            return Result.Success;
        }

        var activated = await rpc.RequestAsync<ExtensionActivation>(
            LspMethods.SERVER_ACTIVATE_EXTENSION,
            new JsonObject { ["assemblyFilePath"] = _extensionPath },
            cancellationToken
        );
        if (activated.IsError(out var error, out var answer))
        {
            // A server without the extension handlers reports an unknown method
            if (error is not { Code: ErrorCodes.LSP })
                return error;

            LogExtensionUnavailable(logger, error.Message);
            return Result.Success;
        }

        var activation = answer ?? ExtensionActivation.None;
        var unregisteredDocuments = Unregistered(
            activation.DocumentMessageHandlers,
            _documentHandlers
        );
        foreach (var handler in _documentHandlers.Except(unregisteredDocuments))
        {
            _activeDocumentMessages.TryAdd(handler.Message, 0);
        }

        var unregisteredWorkspace = Unregistered(
            activation.WorkspaceMessageHandlers,
            _workspaceHandlers
        );
        _activeWorkspaceMessages.UnionWith(
            _workspaceHandlers.Except(unregisteredWorkspace).Select(handler => handler.Message)
        );
        List<ExtensionHandler> unregistered = [.. unregisteredDocuments, .. unregisteredWorkspace];
        if (unregistered.Count > 0)
        {
            LogHandlersUnregistered(
                logger,
                string.Join(", ", unregistered.Select(handler => handler.Consequence)),
                activation.ExtensionException?.Message ?? "Roslyn reported no error"
            );
        }

        return Result.Success;
    }

    // A broken handler would fail every request the same way, so one warning per handler is enough
    private ToolError DocumentMessageFailure(string messageName, string reason, bool disable)
    {
        if (disable && _activeDocumentMessages.TryRemove(messageName, out _))
            LogExtensionFailed(logger, messageName, reason);

        return ToolError.InvalidLspData(
            $"The Roslyn extension handler {messageName} failed: {reason}"
        );
    }

    private static ToolError UnusedFailure(string reason) =>
        ToolError.InvalidLspData($"The Roslyn extension failed to list unused symbols: {reason}");

    private static List<ExtensionHandler> Unregistered(
        string[]? registered,
        ExtensionHandler[] handlers
    ) =>
        [
            .. handlers.Where(handler =>
                registered?.Contains(handler.Message, StringComparer.Ordinal) is not true
            ),
        ];

    private sealed record ExtensionHandler(string Message, string Consequence);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The Roslyn extension is unavailable, references, callers and callees will use the LSP requests, and unused symbols and expressions cannot be listed or described: {Reason}"
    )]
    private static partial void LogExtensionUnavailable(ILogger logger, string reason);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The Roslyn extension did not register some handlers: {Handlers}. Reason: {Reason}"
    )]
    private static partial void LogHandlersUnregistered(
        ILogger logger,
        string handlers,
        string reason
    );

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The Roslyn extension handler {Handler} failed and stays disabled until Roslyn restarts: {Reason}"
    )]
    private static partial void LogExtensionFailed(ILogger logger, string handler, string reason);
}
