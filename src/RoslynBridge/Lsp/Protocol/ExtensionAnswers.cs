// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace RoslynBridge.Lsp.Protocol;

internal sealed record ExtensionAnswer<T>([property: JsonRequired] T? Found)
    where T : class;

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
    [property: JsonRequired] LspLocation[] Locations,
    [property: JsonRequired] LspLocation[] Written,
    [property: JsonRequired] int Generated,
    [property: JsonRequired] LspLocation[] Unbound
);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(RenameNotFound), "not_found")]
[JsonDerivedType(typeof(RenameUnchanged), "unchanged")]
[JsonDerivedType(typeof(RenameConflict), "conflict")]
[JsonDerivedType(typeof(RenameCompleted), "completed")]
internal closed record ExtensionRename;

internal sealed record RenameNotFound : ExtensionRename;

internal sealed record RenameUnchanged(LspLocation[] Unbound) : ExtensionRename;

internal sealed record RenameConflict(LspLocation Location) : ExtensionRename;

internal sealed record RenameCompleted(RenamedFile[] Files, LspLocation[] Unbound)
    : ExtensionRename;

internal sealed record RenamedFile(
    [property: JsonRequired] string Uri,
    [property: JsonRequired] TextEdit[] Edits
);

internal sealed record EditCheck(
    [property: JsonRequired] BrokenCode[] Broken,
    [property: JsonRequired] LspLocation[] Unbound
);

/// <param name="Path">The path of a source file, or the name of a generated one.</param>
internal sealed record BrokenCode(
    [property: JsonRequired] string Path,
    [property: JsonRequired] CodeOrigin Origin,
    [property: JsonRequired] LspPosition Position,
    [property: JsonRequired] string Code,
    [property: JsonRequired] string Message
);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(InactiveCode), "inactive")]
[JsonDerivedType(typeof(GeneratedCode), "generated")]
[JsonDerivedType(typeof(GeneratedCodeUse), "generated_use")]
[JsonDerivedType(typeof(FrameworkCode), "framework")]
internal closed record CodeOrigin;

internal sealed record InactiveCode(string Symbols) : CodeOrigin;

internal sealed record GeneratedCode : CodeOrigin;

internal sealed record GeneratedCodeUse : CodeOrigin;

internal sealed record FrameworkCode(string Framework) : CodeOrigin;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(ExpressionNotFound), "not_found")]
[JsonDerivedType(typeof(DescribedDeclaration), "declaration")]
[JsonDerivedType(typeof(DescribedUse), "use")]
internal closed record ExtensionExpression;

internal sealed record ExpressionNotFound : ExtensionExpression;

/// <param name="Text">The expression, or the declared name.</param>
/// <param name="Nullability">The annotation and the flow state, such as NotAnnotated/NotNull.</param>
/// <param name="Constant">Absent when the expression is not a constant.</param>
internal closed record DescribedCode(
    string Text,
    string SyntaxKind,
    string? Type,
    string? Nullability,
    string? Constant
) : ExtensionExpression;

internal sealed record DescribedDeclaration(
    string Text,
    string SyntaxKind,
    BoundExpression Binding,
    string? Type = null,
    string? Nullability = null,
    string? Constant = null
) : DescribedCode(Text, SyntaxKind, Type, Nullability, Constant);

/// <param name="Conversion">Absent for an identity conversion.</param>
internal sealed record DescribedUse(
    string Text,
    string SyntaxKind,
    ExpressionBinding Binding,
    string? Type = null,
    string? ConvertedType = null,
    string? Nullability = null,
    string? Conversion = null,
    string? Constant = null
) : DescribedCode(Text, SyntaxKind, Type, Nullability, Constant);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(BoundExpression), "bound")]
[JsonDerivedType(typeof(UnboundExpression), "unbound")]
[JsonDerivedType(typeof(SymbolFreeExpression), "none")]
internal closed record ExpressionBinding;

/// <param name="Symbol">The original definition of the bound symbol.</param>
/// <param name="Instantiation">The constructed generic or reduced extension method that the code uses.</param>
internal sealed record BoundExpression(
    LspSymbol Symbol,
    string? Instantiation = null,
    string? Documentation = null
) : ExpressionBinding;

internal sealed record UnboundExpression(string Reason, LspSymbol[] Candidates) : ExpressionBinding;

internal sealed record SymbolFreeExpression : ExpressionBinding;

internal sealed record ExtensionCallers(
    [property: JsonRequired] LspIncomingCall[] Calls,
    [property: JsonRequired] int Generated,
    [property: JsonRequired] LspLocation[] Unbound
);

internal sealed record ExtensionCallees(
    [property: JsonRequired] LspOutgoingCall[] Calls,
    [property: JsonRequired] int External,
    string? Uri = null
);
