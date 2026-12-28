// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace RoslynBridge.Extension;

/// <param name="Line">Zero-based, as in LSP.</param>
/// <param name="Character">Zero-based UTF-16 offset, as in LSP.</param>
internal sealed record PositionRequest(
    [property: JsonPropertyName("line")] int Line,
    [property: JsonPropertyName("character")] int Character
);

internal sealed record RenameRequest(
    [property: JsonPropertyName("line")] int Line,
    [property: JsonPropertyName("character")] int Character,
    [property: JsonPropertyName("newName")] string NewName,
    [property: JsonPropertyName("conflict")] bool Conflict
);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(RenameNotFound), "not_found")]
[JsonDerivedType(typeof(RenameUnchanged), "unchanged")]
[JsonDerivedType(typeof(RenameConflict), "conflict")]
[JsonDerivedType(typeof(RenameCompleted), "completed")]
internal abstract record RenameResponse;

internal sealed record RenameNotFound : RenameResponse;

internal sealed record RenameUnchanged(
    [property: JsonPropertyName("unbound")] IReadOnlyList<LspLocation> Unbound
) : RenameResponse;

internal sealed record RenameConflict([property: JsonPropertyName("location")] LspLocation Location)
    : RenameResponse;

internal sealed record RenameCompleted(
    [property: JsonPropertyName("files")] IReadOnlyList<RenamedFile> Files,
    [property: JsonPropertyName("unbound")] IReadOnlyList<LspLocation> Unbound
) : RenameResponse;

internal sealed record RenamedFile(
    [property: JsonPropertyName("uri")] string Uri,
    [property: JsonPropertyName("edits")] IReadOnlyList<RenameEdit> Edits
);

internal sealed record RenameEdit(
    [property: JsonPropertyName("range")] LspRange Range,
    [property: JsonPropertyName("newText")] string NewText
);

internal sealed record CheckEditRequest(
    [property: JsonPropertyName("files")] IReadOnlyList<EditedFile> Files
);

internal sealed record EditedFile(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("text")] string? Text
);

internal sealed record CheckEditResponse(
    [property: JsonPropertyName("broken")] IReadOnlyList<BrokenCode> Broken,
    [property: JsonPropertyName("unbound")] IReadOnlyList<LspLocation> Unbound
);

internal sealed record BrokenCode(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("origin")] CodeOrigin Origin,
    [property: JsonPropertyName("position")] LspPosition Position,
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("message")] string Message
);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(InactiveCode), "inactive")]
[JsonDerivedType(typeof(GeneratedCode), "generated")]
[JsonDerivedType(typeof(GeneratedCodeUse), "generated_use")]
[JsonDerivedType(typeof(FrameworkCode), "framework")]
internal abstract record CodeOrigin;

internal sealed record InactiveCode([property: JsonPropertyName("symbols")] string Symbols)
    : CodeOrigin;

internal sealed record GeneratedCode : CodeOrigin;

internal sealed record GeneratedCodeUse : CodeOrigin;

internal sealed record FrameworkCode([property: JsonPropertyName("framework")] string Framework)
    : CodeOrigin;

internal sealed record SearchResponse<T>([property: JsonPropertyName("found")] T? Found)
    where T : class;

/// <param name="Locations">Workspace references, in the shape of LSP locations.</param>
/// <param name="Written">The locations that documentHighlight marks as writes.</param>
/// <param name="Generated">References in source-generated documents, which are only counted.</param>
internal sealed record FoundReferences(
    [property: JsonPropertyName("locations")] IReadOnlyList<LspLocation> Locations,
    [property: JsonPropertyName("written")] IReadOnlyList<LspLocation> Written,
    [property: JsonPropertyName("generated")] int Generated,
    [property: JsonPropertyName("unbound")] IReadOnlyList<LspLocation> Unbound
);

internal sealed record FoundCallers(
    [property: JsonPropertyName("calls")] IReadOnlyList<IncomingCall> Calls,
    [property: JsonPropertyName("generated")] int Generated,
    [property: JsonPropertyName("unbound")] IReadOnlyList<LspLocation> Unbound
);

/// <param name="Through">The base or interface member the calls go through, null for direct calls.</param>
internal sealed record IncomingCall(
    [property: JsonPropertyName("from")] SymbolEntry From,
    [property: JsonPropertyName("fromRanges")] IReadOnlyList<LspRange> FromRanges,
    [property: JsonPropertyName("through")] string? Through
);

/// <param name="External">The number of distinct methods declared outside the workspace that the member calls.</param>
/// <param name="Uri">The file holding the walked declaration, or null when it is not a workspace source file.</param>
internal sealed record FoundCallees(
    [property: JsonPropertyName("calls")] IReadOnlyList<OutgoingCall> Calls,
    [property: JsonPropertyName("external")] int External,
    [property: JsonPropertyName("uri")] string? Uri
);

/// <param name="FromRanges">The call sites, in the requested declaration.</param>
internal sealed record OutgoingCall(
    [property: JsonPropertyName("to")] SymbolEntry To,
    [property: JsonPropertyName("fromRanges")] IReadOnlyList<LspRange> FromRanges
);

/// <param name="Files">Full paths of the C# files whose declarations to check.</param>
internal sealed record UnusedRequest(
    [property: JsonPropertyName("files")] IReadOnlyList<string> Files
);

/// <param name="Symbols">In file and position order.</param>
/// <param name="Skipped">Declarations left out because a framework may reach them by reflection.</param>
/// <param name="Unmatched">Requested files that no project compiles.</param>
internal sealed record UnusedResponse(
    [property: JsonPropertyName("symbols")] IReadOnlyList<UnusedSymbol> Symbols,
    [property: JsonPropertyName("skipped")] int Skipped,
    [property: JsonPropertyName("unmatched")] IReadOnlyList<string> Unmatched
);

/// <param name="Via">Indexes of the unused symbols that reference this one, in ascending order.</param>
/// <param name="TestsOnly">True when test projects reference it.</param>
internal sealed record UnusedSymbol(
    [property: JsonPropertyName("symbol")] SymbolEntry Symbol,
    [property: JsonPropertyName("via")] IReadOnlyList<int> Via,
    [property: JsonPropertyName("testsOnly")] bool TestsOnly
);

/// <param name="Kind">An LSP SymbolKind.</param>
internal sealed record SymbolEntry(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("kind")] int Kind,
    [property: JsonPropertyName("location")] LspLocation? Location
);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(ExpressionNotFound), "not_found")]
[JsonDerivedType(typeof(DescribedDeclaration), "declaration")]
[JsonDerivedType(typeof(DescribedUse), "use")]
internal abstract record ExpressionResponse;

internal sealed record ExpressionNotFound : ExpressionResponse;

/// <param name="Text">The expression with its white space collapsed, or the declared name.</param>
/// <param name="Type">The type of the expression, or the declared type. The return type for a method.</param>
/// <param name="Nullability">The annotation and the flow state, such as NotAnnotated/NotNull.</param>
/// <param name="Constant">Null when the expression is not a constant.</param>
internal abstract record DescribedCode(
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("syntaxKind")] string SyntaxKind,
    [property: JsonPropertyName("type")] string? Type,
    [property: JsonPropertyName("nullability")] string? Nullability,
    [property: JsonPropertyName("constant")] string? Constant
) : ExpressionResponse;

internal sealed record DescribedDeclaration(
    string Text,
    string SyntaxKind,
    string? Type,
    string? Nullability,
    string? Constant,
    [property: JsonPropertyName("binding")] BoundExpression Binding
) : DescribedCode(Text, SyntaxKind, Type, Nullability, Constant);

/// <param name="Conversion">Null for an identity conversion.</param>
internal sealed record DescribedUse(
    string Text,
    string SyntaxKind,
    string? Type,
    string? Nullability,
    string? Constant,
    [property: JsonPropertyName("convertedType")] string? ConvertedType,
    [property: JsonPropertyName("conversion")] string? Conversion,
    [property: JsonPropertyName("binding")] ExpressionBinding Binding
) : DescribedCode(Text, SyntaxKind, Type, Nullability, Constant);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(BoundExpression), "bound")]
[JsonDerivedType(typeof(UnboundExpression), "unbound")]
[JsonDerivedType(typeof(SymbolFreeExpression), "none")]
internal abstract record ExpressionBinding;

/// <param name="Symbol">The original definition of the bound symbol.</param>
/// <param name="Instantiation">The constructed generic or reduced extension method that the code uses.</param>
internal sealed record BoundExpression(
    [property: JsonPropertyName("symbol")] SymbolEntry Symbol,
    [property: JsonPropertyName("instantiation")] string? Instantiation,
    [property: JsonPropertyName("documentation")] string? Documentation
) : ExpressionBinding;

internal sealed record UnboundExpression(
    [property: JsonPropertyName("reason")] string Reason,
    [property: JsonPropertyName("candidates")] IReadOnlyList<SymbolEntry> Candidates
) : ExpressionBinding;

internal sealed record SymbolFreeExpression : ExpressionBinding;

internal sealed record LspLocation(
    [property: JsonPropertyName("uri")] string Uri,
    [property: JsonPropertyName("range")] LspRange Range
);

internal sealed record LspRange(
    [property: JsonPropertyName("start")] LspPosition Start,
    [property: JsonPropertyName("end")] LspPosition End
);

internal sealed record LspPosition(
    [property: JsonPropertyName("line")] int Line,
    [property: JsonPropertyName("character")] int Character
);
