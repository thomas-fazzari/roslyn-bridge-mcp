// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace RoslynBridge.Model;

internal closed record ToolError(string Code, string Message)
{
    public static ToolError InvalidRequest(string message) =>
        new PlainError(ErrorCodes.INVALID_REQUEST, message);

    public static ToolError InvalidLspData(string message) =>
        new PlainError(ErrorCodes.LSP, message);

    public static ToolError StaleEdit(string message) =>
        new PlainError(ErrorCodes.STALE_EDIT, message);

    public static ToolError Io(string message) => new PlainError(ErrorCodes.IO, message);

    /// <summary>
    /// A cancellation that reaches a step which must report the files it already wrote.
    /// </summary>
    public static ToolError Cancelled(OperationCanceledException exception) =>
        new PlainError(ErrorCodes.CANCELLED, exception.Message);

    /// <summary>
    /// Whether Roslyn, the file system or a timeout failed, as opposed to a request that is wrong.
    /// </summary>
    public bool IsInfrastructureFailure =>
        Code is ErrorCodes.LSP or ErrorCodes.IO or ErrorCodes.TIMEOUT;

    /// <summary>
    /// Whether Roslyn cancelled the request itself, as it does when the workspace changes. That says nothing about the request.
    /// </summary>
    public bool IsRoslynCancellation =>
        this
            is RpcError
            {
                RpcCode: LspErrorCodes.REQUEST_CANCELLED or LspErrorCodes.SERVER_CANCELLED
            };

    /// <summary>
    /// Whether a file system call failed for a reason outside the bridge, such as a locked or unreadable file.
    /// </summary>
    public static bool IsIo(Exception exception) =>
        exception is IOException or UnauthorizedAccessException;
}

internal sealed record PlainError(string Code, string Message) : ToolError(Code, Message);

/// <param name="RpcCode">The JSON-RPC error code of a failed Roslyn request.</param>
internal sealed record RpcError(string Message, int RpcCode) : ToolError(ErrorCodes.LSP, Message);

/// <param name="Candidates">Values the client can send instead, such as the symbols an ambiguous name may mean.</param>
internal sealed record SymbolError(
    string Code,
    string Message,
    IReadOnlyList<SymbolItem> Candidates
) : ToolError(Code, Message);

internal sealed record Success
{
    private Success() { }

    public static Success Instance { get; } = new();
}

/// <summary>
/// The outcome of an operation that returns no value.
/// </summary>
internal readonly union Result(Success, ToolError)
{
    public static Result Success => RoslynBridge.Model.Success.Instance;
}

/// <summary>
/// The outcome of an operation that returns a value.
/// </summary>
internal readonly union Result<T>(T, ToolError)
{
    /// <summary>
    /// Splits the result so that the value is readable only after the error check.
    /// </summary>
    public bool IsError([NotNullWhen(true)] out ToolError? error, [MaybeNullWhen(true)] out T value)
    {
        (error, value) = this switch
        {
            ToolError failure => (failure, default(T)),
            T held => (failure: null, held),
            // LSP allows null. An empty result must never become zero or false.
            null when default(T) is null => (failure: null, default),
            null => throw new InvalidOperationException("The result holds no value."),
        };
        return error is not null;
    }

    public Result<TResult> Map<TResult>(Func<T, TResult> map) =>
        IsError(out var error, out var value) ? error : map(value);

    public Result<TResult> Bind<TResult>(Func<T, Result<TResult>> next) =>
        IsError(out var error, out var value) ? error : next(value);
}

internal static class ResultExtensions
{
    extension<T>(IEnumerable<Result<T>> results)
    {
        /// <summary>
        /// Stops at the first error.
        /// </summary>
        public Result<List<T>> All()
        {
            var values = new List<T>();
            foreach (var result in results)
            {
                if (result.IsError(out var error, out var value))
                    return error;

                values.Add(value);
            }

            return values;
        }

        /// <summary>
        /// Skips the errors.
        /// </summary>
        public IEnumerable<T> Values()
        {
            foreach (var result in results)
            {
                if (!result.IsError(out _, out var value))
                    yield return value;
            }
        }
    }

    extension<T>(Task<Result<T>> task)
    {
        /// <summary>
        /// Turns a cancellation into <see cref="ToolError.Cancelled"/>.
        /// </summary>
        public async Task<Result<T>> OrCancelledAsync()
        {
            try
            {
                return await task;
            }
            catch (OperationCanceledException exception)
            {
                return ToolError.Cancelled(exception);
            }
        }
    }

    extension(Task<Result> task)
    {
        /// <summary>
        /// Turns a cancellation into <see cref="ToolError.Cancelled"/>.
        /// </summary>
        public async Task<Result> OrCancelledAsync()
        {
            try
            {
                return await task;
            }
            catch (OperationCanceledException exception)
            {
                return ToolError.Cancelled(exception);
            }
        }
    }
}

/// <summary>
/// JSON-RPC error codes that LSP defines.
/// </summary>
internal static class LspErrorCodes
{
    internal const int REQUEST_CANCELLED = -32800;
    internal const int SERVER_CANCELLED = -32802;
}

internal static class ErrorCodes
{
    internal const string INVALID_REQUEST = "invalid_request";
    internal const string INVALID_SETTINGS = "invalid_settings";
    internal const string STALE_EDIT = "stale_edit";
    internal const string LOADING = "loading";
    internal const string TIMEOUT = "timeout";
    internal const string CANCELLED = "cancelled";
    internal const string LSP = "lsp_error";
    internal const string IO = "io_error";
    internal const string RESULT_TOO_LARGE = "result_too_large";
    internal const string SYMBOL_NOT_FOUND = "symbol_not_found";
    internal const string AMBIGUOUS_SYMBOL = "ambiguous_symbol";
    internal const string AMBIGUOUS_FILE = "ambiguous_file";
}
