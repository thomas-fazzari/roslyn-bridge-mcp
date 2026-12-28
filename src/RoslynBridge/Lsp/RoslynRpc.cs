// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.IO.Pipelines;
using Microsoft.Extensions.Logging;
using RoslynBridge.Lsp.Protocol;
using RoslynBridge.Telemetry;
using StreamJsonRpc;

namespace RoslynBridge.Lsp;

/// <summary>
/// The JSON-RPC connection to one Roslyn process, which it stops when disposed.
/// </summary>
internal sealed partial class RoslynRpc(
    IRoslynServer server,
    TimeSpan requestTimeout,
    ClientCallbacks callbacks,
    TimeProvider time,
    ILogger logger
) : IAsyncDisposable
{
    internal const int MAXIMUM_PROTOCOL_BYTES = 16 * 1024 * 1024;

    // The pipe capacity of Linux and macOS. The 4 KB default reads a large answer in hundreds of segments
    private const int READ_BUFFER_BYTES = 64 * 1024;
    private const int STDERR_BUFFER_CHARACTERS = 2048;
    private const int STDERR_TAIL_CHARACTERS = 4096;
    private static readonly TimeSpan _shutdownTimeout = TimeSpan.FromSeconds(3);

    private readonly StringBuilder _stderrTail = new();
    private readonly Lock _stderrLock = new();
    private readonly CancellationTokenSource _lifetime = new();

    // Status reads both outside the call gate
    private volatile JsonRpc? _rpc;
    private volatile bool _restartRequired;
    private Task? _stderrTask;

    public bool IsAlive
    {
        get
        {
            if (
                _restartRequired
                || _rpc is not { IsDisposed: false, Completion.IsCompleted: false } rpc
            )
            {
                return false;
            }

            try
            {
                return !server.HasExited;
            }
            catch (InvalidOperationException) when (rpc.IsDisposed)
            {
                // A reload can dispose the process while status reads the previous session.
                return false;
            }
        }
    }

    private JsonRpc Rpc =>
        _rpc ?? throw new InvalidOperationException("The Roslyn connection is not started.");

    public void RequireRestart() => _restartRequired = true;

    public void Start()
    {
        _stderrTask = ReadStderrAsync(server.Error, _lifetime.Token);
        Listen();
    }

    /// <summary>
    /// A null value is a valid answer, as for a position without a symbol. An answer that is not a
    /// <typeparamref name="T"/> is an LSP error.
    /// </summary>
    /// <typeparam name="T">A nullable <see cref="JsonElement"/> for an answer whose shape varies.</typeparam>
    public Task<Result<T?>> RequestAsync<T>(
        string method,
        JsonNode? parameters,
        CancellationToken cancellationToken
    ) =>
        BridgeTelemetry.TraceLspAsync(method, () =>
            InvokeAsync<T>(method, parameters, requestTimeout, cancellationToken)
        );

    /// <summary>
    /// Asks for an answer that the call can go without. It gets a third of the timeout, which leaves time for the others.
    /// </summary>
    public Task<Result<T?>> RequestOptionalAsync<T>(
        string method,
        JsonNode? parameters,
        CancellationToken cancellationToken
    ) =>
        BridgeTelemetry.TraceLspAsync(method, () =>
            InvokeAsync<T>(method, parameters, requestTimeout / 3, cancellationToken)
        );

    /// <summary>
    /// Has no request timeout, as the caller limits the whole load.
    /// </summary>
    public Task<Result<InitializeAnswer?>> InitializeAsync(
        JsonObject parameters,
        CancellationToken cancellationToken
    ) => BridgeTelemetry.TraceLspAsync<InitializeAnswer?>(LspMethods.INITIALIZE, async () =>
        {
            try
            {
                return await Rpc.InvokeWithParameterObjectAsync<InitializeAnswer?>(
                    LspMethods.INITIALIZE,
                    parameters,
                    cancellationToken
                );
            }
            catch (Exception exception) when (exception is ConnectionLostException or IOException)
            {
                return ToolError.Io(
                    await WithStderrAsync("Roslyn exited during initialization.", cancellationToken)
                );
            }
            catch (Exception exception)
                when (exception is RemoteRpcException or JsonException or NotSupportedException)
            {
                return ProtocolError(exception);
            }
        });

    /// <summary>
    /// Waits for <paramref name="loaded"/>, or fails when Roslyn disconnects first.
    /// </summary>
    public async Task<Result> WaitForLoadAsync(Task loaded, CancellationToken cancellationToken)
    {
        // A message that does not parse faults the completion, which is a disconnect too
        var completion = Rpc.Completion;
        if (await Task.WhenAny(loaded, completion).WaitAsync(cancellationToken) == loaded)
        {
            await loaded;
            return Result.Success;
        }

        var reason = completion.Exception?.GetBaseException().Message;
        return ToolError.Io(
            await WithStderrAsync(
                $"Roslyn disconnected while loading the workspace. {reason}".TrimEnd(),
                cancellationToken
            )
        );
    }

    public async Task<Result> NotifyAsync(
        string method,
        JsonNode? parameters,
        CancellationToken cancellationToken
    )
    {
        var rpc = Rpc;
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            await rpc.NotifyWithParameterObjectAsync(method, parameters)
                .WaitAsync(cancellationToken);
            return Result.Success;
        }
        catch (Exception exception) when (exception is ConnectionLostException or IOException)
        {
            RequireRestart();
            return ToolError.Io(
                await WithStderrAsync($"Roslyn exited during '{method}'.", cancellationToken)
            );
        }
        catch (OperationCanceledException)
        {
            // A canceled write may still reach Roslyn, so document versions are untrusted until a reload
            RequireRestart();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await ShutdownAsync();
        }
        finally
        {
            await ReleaseAsync();
        }
    }

    private async Task<Result<T?>> InvokeAsync<T>(
        string method,
        JsonNode? parameters,
        TimeSpan limit,
        CancellationToken cancellationToken
    )
    {
        var rpc = Rpc;
        using var deadline = new CancellationTokenSource(limit, time);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            deadline.Token
        );
        try
        {
            return await rpc.InvokeWithParameterObjectAsync<T?>(method, parameters, timeout.Token);
        }
        // StreamJsonRpc turns a RequestCancelled answer into a cancellation of the call
        // https://microsoft.github.io/vs-streamjsonrpc/docs/exceptions.html
        catch (OperationCanceledException) when (!timeout.IsCancellationRequested)
        {
            return new RpcError(
                $"Roslyn cancelled request '{method}'.",
                LspErrorCodes.REQUEST_CANCELLED
            );
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new PlainError(
                ErrorCodes.TIMEOUT,
                $"Roslyn request '{method}' exceeded the request timeout."
            );
        }
        catch (Exception exception) when (exception is ConnectionLostException or IOException)
        {
            // A write to a dead process fails with a broken pipe before the connection loss is noticed
            RequireRestart();
            return ToolError.Io(
                await WithStderrAsync($"Roslyn exited during '{method}'.", cancellationToken)
            );
        }
        catch (Exception exception)
            when (exception is RemoteRpcException or JsonException or NotSupportedException)
        {
            return ProtocolError(exception);
        }
    }

    // A connection loss is also a RemoteRpcException, callers catch it first
    private static ToolError ProtocolError(Exception exception) =>
        exception is RemoteInvocationException remote
            ? new RpcError(remote.Message, (int)remote.ErrorCode)
            : ToolError.InvalidLspData(exception.Message);

    private async Task<string> WithStderrAsync(string message, CancellationToken cancellationToken)
    {
        if (_stderrTask is { } stderr)
        {
            // The pipe closes when Roslyn exits, so its last lines arrive shortly after
            try
            {
                await stderr.WaitAsync(_shutdownTimeout, time, cancellationToken);
            }
            catch (TimeoutException)
            {
                // Report what arrived so far
            }
        }

        string tail;
        lock (_stderrLock)
        {
            tail = _stderrTail.ToString().Trim();
        }

        return tail.Length == 0 ? message : $"{message} Roslyn stderr: {tail}";
    }

    [SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "JsonRpc owns and disposes the message handler, which disposes its formatter."
    )]
    private void Listen()
    {
        var reader = new BoundedPipeReader(
            PipeReader.Create(
                server.Output,
                new StreamPipeReaderOptions(bufferSize: READ_BUFFER_BYTES)
            ),
            MAXIMUM_PROTOCOL_BYTES
        );
        var writer = PipeWriter.Create(server.Input);
        var formatter = new SystemTextJsonFormatter { JsonSerializerOptions = LspJson.Options };
        _rpc = new JsonRpc(new HeaderDelimitedMessageHandler(writer, reader, formatter));
        _rpc.AddLocalRpcTarget(callbacks);
        _rpc.StartListening();
    }

    private async Task ReleaseAsync()
    {
        if (_rpc is not null)
        {
            _rpc.Dispose();
            // JsonRpc disposes its message handler in the background, then completes
            await _rpc.Completion.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        await _lifetime.CancelAsync();
        if (_stderrTask is not null)
            await _stderrTask;

        server.Dispose();
        _lifetime.Dispose();
    }

    private async Task ShutdownAsync()
    {
        if (server.HasExited)
            return;

        using var timeout = new CancellationTokenSource(_shutdownTimeout, time);
        try
        {
            if (_rpc is { IsDisposed: false } rpc)
            {
                await rpc.InvokeWithCancellationAsync(
                    LspMethods.SHUTDOWN,
                    cancellationToken: timeout.Token
                );
            }
        }
        catch (Exception exception)
            when (exception
                    is OperationCanceledException
                        or IOException
                        or ConnectionLostException
                        or RemoteInvocationException
                        or ObjectDisposedException
            )
        {
            LogShutdownFailure(logger, exception);
        }

        try
        {
            if (!server.HasExited)
                server.Kill();
        }
        // Killing the tree fails when a child process cannot be stopped
        catch (Exception exception)
            when (exception
                    is AggregateException
                        or InvalidOperationException
                        or System.ComponentModel.Win32Exception
            )
        {
            LogShutdownFailure(logger, exception);
        }

        await server.WaitForExitAsync(CancellationToken.None);
    }

    private async Task ReadStderrAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        var buffer = new char[STDERR_BUFFER_CHARACTERS];
        try
        {
            while (true)
            {
                var count = await reader.ReadAsync(buffer, cancellationToken);
                if (count == 0)
                    return;

                lock (_stderrLock)
                {
                    _stderrTail.Append(buffer, 0, count);
                    if (_stderrTail.Length > STDERR_TAIL_CHARACTERS)
                        _stderrTail.Remove(0, _stderrTail.Length - STDERR_TAIL_CHARACTERS);
                }

                if (logger.IsEnabled(LogLevel.Debug))
                {
                    var message = new string(buffer, 0, count);
                    LogStderr(logger, message);
                }
            }
        }
        catch (Exception exception)
            when (exception is OperationCanceledException or IOException or ObjectDisposedException)
        {
            LogStderrClosed(logger);
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Roslyn did not shut down cleanly.")]
    private static partial void LogShutdownFailure(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Roslyn stderr: {Message}")]
    private static partial void LogStderr(ILogger logger, string message);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Roslyn stderr stream closed.")]
    private static partial void LogStderrClosed(ILogger logger);
}
