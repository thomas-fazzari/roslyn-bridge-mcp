// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using Nerdbank.Streams;
using RoslynBridge.Lsp;
using RoslynBridge.Lsp.Protocol;
using StreamJsonRpc;

namespace RoslynBridge.Tests.Fakes;

internal sealed class FakeRoslynServer : IRoslynServer
{
    private static readonly string[] _notificationMethods =
    [
        LspMethods.SOLUTION_OPEN,
        LspMethods.PROJECT_OPEN,
        LspMethods.TEXT_DOCUMENT_DID_CLOSE,
        LspMethods.WORKSPACE_DID_CHANGE_WATCHED_FILES,
        LspMethods.TEXT_DOCUMENT_DID_OPEN,
        LspMethods.TEXT_DOCUMENT_DID_CHANGE,
    ];

    private static readonly string[] _cancellableRequestMethods =
    [
        LspMethods.TEXT_DOCUMENT_DISPATCH_EXTENSION_MESSAGE,
        LspMethods.TEXT_DOCUMENT_REFERENCES,
        LspMethods.TEXT_DOCUMENT_GET_PROJECT_CONTEXTS,
    ];

    private static readonly string[] _requestMethods =
    [
        LspMethods.TEXT_DOCUMENT_RENAME,
        LspMethods.WORKSPACE_WILL_RENAME_FILES,
        LspMethods.WORKSPACE_SYMBOL,
        LspMethods.TEXT_DOCUMENT_DOCUMENT_SYMBOL,
        LspMethods.TEXT_DOCUMENT_DEFINITION,
        LspMethods.TEXT_DOCUMENT_IMPLEMENTATION,
        LspMethods.TEXT_DOCUMENT_DOCUMENT_HIGHLIGHT,
        LspMethods.TEXT_DOCUMENT_DIAGNOSTIC,
        LspMethods.TEXT_DOCUMENT_CODE_ACTION,
        LspMethods.TEXT_DOCUMENT_PREPARE_CALL_HIERARCHY,
        LspMethods.CALL_HIERARCHY_INCOMING_CALLS,
        LspMethods.CALL_HIERARCHY_OUTGOING_CALLS,
        LspMethods.TEXT_DOCUMENT_PREPARE_TYPE_HIERARCHY,
        LspMethods.TYPE_HIERARCHY_SUPERTYPES,
        LspMethods.TYPE_HIERARCHY_SUBTYPES,
        LspMethods.CODE_ACTION_RESOLVE_FIX_ALL,
        LspMethods.WORKSPACE_EXECUTE_COMMAND,
    ];

    private readonly Stream _serverSide;
    private readonly Stream _errorWriter;
    private readonly SystemTextJsonFormatter _formatter = new();
    private readonly JsonRpc _rpc;
    private readonly TaskCompletionSource _exited = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );
    private readonly ConcurrentQueue<(string Method, JsonNode? Parameters)> _notifications = new();

    [SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "JsonRpc owns and disposes the message handler."
    )]
    public FakeRoslynServer()
    {
        (Input, _serverSide) = FullDuplexStream.CreatePair();
        var (errorReader, errorWriter) = FullDuplexStream.CreatePair();
        _errorWriter = errorWriter;
        Error = new StreamReader(errorReader, Encoding.UTF8);
        _rpc = new JsonRpc(new HeaderDelimitedMessageHandler(_serverSide, _serverSide, _formatter));
        _rpc.AddLocalRpcTarget(new Target(this), options: null);
        RegisterForwardedMethods();
        _rpc.StartListening();
    }

    /// <summary>
    /// On cancellation, references, extension dispatch and project contexts stop waiting for a reply.
    /// The default handler returns null.
    /// </summary>
    public Func<string, JsonNode?, Task<JsonNode?>> Handle { get; set; } =
        (_, _) => Task.FromResult<JsonNode?>(null);

    /// <summary>
    /// Completes when the fake reports the project load. Defaults to at once.
    /// </summary>
    public Task ProjectLoad { get; set; } = Task.CompletedTask;

    /// <summary>
    /// Completes as soon as the server receives the initialized notification.
    /// </summary>
    public Task Initialized => _initialized.Task;

    private readonly TaskCompletionSource _initialized = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );

    /// <summary>
    /// The capabilities of the initialize answer. Defaults to none.
    /// </summary>
    public JsonObject Capabilities { get; set; } = [];

    /// <summary>
    /// The hover contents at every position. Defaults to a plain string, so every position has a symbol.
    /// </summary>
    public JsonNode HoverContents { get; set; } = "symbol";

    /// <summary>
    /// Runs before the fake answers the shutdown request. Defaults to nothing.
    /// </summary>
    public Func<Task> OnShutdown { get; set; } = () => Task.CompletedTask;

    /// <summary>
    /// Only didOpen, didChange, didClose, didChangeWatchedFiles, solution/open and project/open, in arrival order.
    /// </summary>
    public IReadOnlyCollection<(string Method, JsonNode? Parameters)> Notifications =>
        _notifications;

    public Stream Input { get; }

    public Stream Output => Input;

    public StreamReader Error { get; }

    public bool HasExited { get; private set; }

    public async Task WriteErrorAsync(string text, CancellationToken cancellationToken)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        await _errorWriter.WriteAsync(bytes, cancellationToken);
        await _errorWriter.FlushAsync(cancellationToken);
    }

    public Task<JsonNode?> RequestClientAsync(
        string method,
        JsonNode parameters,
        CancellationToken cancellationToken
    ) => _rpc.InvokeWithParameterObjectAsync<JsonNode?>(method, parameters, cancellationToken);

    /// <summary>
    /// Returns after the bridge answers a request sent after the notification, so it has handled it.
    /// </summary>
    public Task ReportProgressAsync(
        string token,
        JsonObject value,
        CancellationToken cancellationToken
    ) =>
        NotifyClientAsync(
            LspMethods.PROGRESS,
            new JsonObject { ["token"] = token, ["value"] = value },
            cancellationToken
        );

    /// <summary>
    /// Sends window/logMessage. Returns after the bridge answers a request sent after it, so it has handled it.
    /// </summary>
    public Task LogMessageAsync(string message, CancellationToken cancellationToken) =>
        NotifyClientAsync(
            LspMethods.WINDOW_LOG_MESSAGE,
            new JsonObject { ["type"] = 1, ["message"] = message },
            cancellationToken
        );

    public void Crash()
    {
        if (HasExited)
            return;

        HasExited = true;
        _rpc.Dispose();
        _formatter.Dispose();
        _serverSide.Dispose();
        _errorWriter.Dispose();
        _exited.TrySetResult();
    }

    public void Kill() => Crash();

    public Task WaitForExitAsync(CancellationToken cancellationToken) =>
        _exited.Task.WaitAsync(cancellationToken);

    public void Dispose()
    {
        Crash();
        Input.Dispose();
        Error.Dispose();
    }

    private async Task NotifyClientAsync(
        string method,
        JsonObject parameters,
        CancellationToken cancellationToken
    )
    {
        await _rpc.NotifyWithParameterObjectAsync(method, parameters);
        await _rpc.InvokeWithCancellationAsync<JsonNode?>(
            LspMethods.WORKSPACE_WORKSPACE_FOLDERS,
            cancellationToken: cancellationToken
        );
    }

    private void RegisterForwardedMethods()
    {
        foreach (var method in _notificationMethods)
        {
            Action<JsonNode?> handler = parameters => _notifications.Enqueue((method, parameters));
            Register(method, handler);
        }

        foreach (var method in _cancellableRequestMethods)
        {
            Func<JsonNode?, CancellationToken, Task<JsonNode?>> handler = (
                parameters,
                cancellationToken
            ) => Handle(method, parameters).WaitAsync(cancellationToken);
            Register(method, handler);
        }

        foreach (var method in _requestMethods)
        {
            Func<JsonNode?, Task<JsonNode?>> handler = parameters => Handle(method, parameters);
            Register(method, handler);
        }
    }

    private void Register(string method, Delegate handler) =>
        _rpc.AddLocalRpcMethod(
            handler.Method,
            handler.Target,
            new JsonRpcMethodAttribute(method) { UseSingleObjectParameterDeserialization = true }
        );

    private sealed class Target(FakeRoslynServer server)
    {
        [JsonRpcMethod(LspMethods.INITIALIZE, UseSingleObjectParameterDeserialization = true)]
        public JsonObject Initialize(JsonObject parameters)
        {
            _ = parameters;
            return new JsonObject { ["capabilities"] = server.Capabilities.DeepClone() };
        }

        // Roslyn reports the project load after the handshake
        [JsonRpcMethod(LspMethods.INITIALIZED, UseSingleObjectParameterDeserialization = true)]
        public async Task InitializedAsync(JsonObject parameters)
        {
            _ = parameters;
            server._initialized.TrySetResult();
            await server.ProjectLoad;
            await server._rpc.NotifyAsync(LspMethods.WORKSPACE_PROJECT_INITIALIZATION_COMPLETE);
        }

        // Roslyn answers an object, so a handler that ignores the method leaves the extension inactive
        [JsonRpcMethod(
            LspMethods.SERVER_ACTIVATE_EXTENSION,
            UseSingleObjectParameterDeserialization = true
        )]
        public async Task<JsonNode?> ActivateExtensionAsync(JsonNode? parameters) =>
            await server.Handle(LspMethods.SERVER_ACTIVATE_EXTENSION, parameters) as JsonObject;

        [JsonRpcMethod(
            LspMethods.TEXT_DOCUMENT_HOVER,
            UseSingleObjectParameterDeserialization = true
        )]
        public JsonObject Hover(JsonNode? parameters)
        {
            _ = parameters;
            return new JsonObject { ["contents"] = server.HoverContents.DeepClone() };
        }

        [JsonRpcMethod(LspMethods.SHUTDOWN)]
        public Task ShutdownAsync() => server.OnShutdown();

        [JsonRpcMethod(LspMethods.EXIT)]
        public void Exit() => server.Crash();
    }
}
