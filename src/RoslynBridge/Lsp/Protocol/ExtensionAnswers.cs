// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace RoslynBridge.Lsp.Protocol;

/// <summary>
/// The answer of a Roslyn extension handler that has an LSP fallback.
/// </summary>
internal interface IExtensionAnswer<TSelf>
    where TSelf : IExtensionAnswer<TSelf>
{
    /// <summary>
    /// The answer that sends the caller to the LSP request.
    /// </summary>
    static abstract TSelf NotFound { get; }

    /// <summary>
    /// False when the caller must ask the LSP request instead.
    /// </summary>
    bool Found { get; }
}

/// <summary>
/// The answer of a dispatched extension message.
/// </summary>
/// <param name="Response">The JSON answer of the handler, empty when it threw.</param>
internal sealed record ExtensionDispatch(
    string? Response = null,
    ExtensionFailure? ExtensionException = null,
    bool ExtensionWasUnloaded = false
)
{
    private string? Answer => string.IsNullOrWhiteSpace(Response) ? null : Response;

    private string Error =>
        ExtensionException?.Message
        ?? (ExtensionWasUnloaded ? "Roslyn unloaded the extension." : "Roslyn returned no result.");

    /// <returns>The JSON answer of the handler, or an error that gives the reason it has none.</returns>
    public static Result<string> ReadAnswer(ExtensionDispatch? result)
    {
        var dispatch = result ?? new ExtensionDispatch();
        return dispatch.Answer is { } answer ? answer : ToolError.InvalidLspData(dispatch.Error);
    }
}

/// <summary>
/// The answer of the extension activation, with the message names Roslyn registered.
/// </summary>
internal sealed record ExtensionActivation(
    string[]? DocumentMessageHandlers = null,
    string[]? WorkspaceMessageHandlers = null,
    ExtensionFailure? ExtensionException = null
)
{
    public static ExtensionActivation None { get; } = new();
}

internal sealed record ExtensionFailure(
    [property: JsonPropertyName("Message")] string? Message = null
);

/// <param name="Written">The locations that documentHighlight marks as writes.</param>
/// <param name="Generated">References in source-generated documents, which are only counted.</param>
/// <param name="Unbound">Places in inactive code that hold the name, but where Roslyn finds no symbol.</param>
internal sealed record ExtensionReferences(
    [property: JsonRequired] bool Found,
    [property: JsonRequired] LspLocation[] Locations,
    [property: JsonRequired] LspLocation[] Written,
    [property: JsonRequired] int Generated,
    [property: JsonRequired] LspLocation[] Unbound
) : IExtensionAnswer<ExtensionReferences>
{
    public static ExtensionReferences NotFound { get; } = new(Found: false, [], [], 0, []);
}

/// <param name="Found">False when Roslyn finds no symbol to rename at the position.</param>
/// <param name="Files">The edits of the C# files, or null when those of the LSP request are complete.</param>
/// <param name="Conflicts">Places where no text fits every framework.</param>
internal sealed record ExtensionRename(
    [property: JsonRequired] bool Found,
    [property: JsonRequired] RenamedFile[]? Files,
    [property: JsonRequired] LspLocation[] Unbound,
    [property: JsonRequired] LspLocation[] Conflicts
);

internal sealed record RenamedFile(
    [property: JsonRequired] string Uri,
    [property: JsonRequired] TextEdit[] Edits
);

internal sealed record EditCheck(
    [property: JsonRequired] BrokenCode[] Broken,
    [property: JsonRequired] LspLocation[] Unbound
);

/// <param name="Path">The path of a source file, or the name of a generated one.</param>
/// <param name="Origin">The preprocessor symbols that compile the inactive code, <c>generated</c> for generated code,
/// <c>source</c> for a use of generated code, or <c>framework</c> and the target framework.</param>
internal sealed record BrokenCode(
    [property: JsonRequired] string Path,
    [property: JsonRequired] string Origin,
    [property: JsonRequired] LspPosition Position,
    [property: JsonRequired] string Code,
    [property: JsonRequired] string Message
);

/// <param name="Found">False when the position has no expression and declares no name. The caller has no fallback.</param>
/// <param name="Text">The expression, or the declared name.</param>
/// <param name="Kind">The syntax kind of the expression, or of the declaration.</param>
/// <param name="Declaration">True when the position is on the name that a declaration introduces.</param>
/// <param name="Nullability">The annotation and the flow state, such as NotAnnotated/NotNull.</param>
/// <param name="Conversion">Absent for an identity conversion.</param>
/// <param name="Constant">Absent when the expression is not a constant.</param>
/// <param name="Symbol">The original definition of the bound symbol.</param>
/// <param name="Instantiation">The constructed generic or reduced extension method that the code uses.</param>
/// <param name="UnboundReason">The Roslyn CandidateReason of an expression that binds to no symbol.</param>
internal sealed record ExtensionExpression(
    [property: JsonRequired] bool Found,
    [property: JsonRequired] string Text,
    [property: JsonRequired] string Kind,
    bool Declaration = false,
    string? Type = null,
    string? ConvertedType = null,
    string? Nullability = null,
    string? Conversion = null,
    string? Constant = null,
    LspSymbol? Symbol = null,
    string? Instantiation = null,
    string? UnboundReason = null,
    LspSymbol[]? Candidates = null,
    string? Documentation = null
);

/// <param name="Calls">
/// LSP incoming calls for callers, which may also name the member they go through, and outgoing calls for callees.
/// </param>
/// <param name="External">For callees, the number of distinct methods outside the workspace that the member calls. Callers leave it at 0.</param>
/// <param name="Generated">For callers, the calls in source-generated documents, which are only counted.</param>
internal sealed record ExtensionCalls(
    [property: JsonRequired] bool Found,
    [property: JsonRequired] LspCall[] Calls,
    int External = 0,
    int Generated = 0
) : IExtensionAnswer<ExtensionCalls>
{
    public LspLocation[] Unbound { get; init; } = [];

    public static ExtensionCalls NotFound { get; } = new(Found: false, []);
}
