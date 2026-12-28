// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace RoslynBridge.Contracts;

/// <summary>
/// A symbol name with an optional file, or a one-based position in a file.
/// </summary>
internal readonly union SymbolTarget(NamedSymbol, SymbolAt, ResolvedAt)
{
    internal const string SYMBOL_DESCRIPTION =
        "C# symbol name, such as Namespace.Type.Member, Type.Member or Type.Method(int). Replaces line and character. Add file to pick between same-named declarations. A constructor needs its parameter list.";
    internal const string FILE_DESCRIPTION = "Workspace-relative file path.";
    internal const string LINE_DESCRIPTION = "One-based line number.";
    internal const string CHARACTER_DESCRIPTION = "One-based UTF-16 character in the line.";

    /// <summary>
    /// A <see cref="NamedSymbol"/> or a <see cref="SymbolAt"/>.
    /// </summary>
    public static Result<SymbolTarget> From(
        string? symbol,
        string? file,
        int? line,
        int? character
    ) =>
        (symbol, file, line, character) switch
        {
            ({ } name, _, null, null) => (SymbolTarget)new NamedSymbol(name, file),
            (null, { } path, int number and > 0, int column and > 0) => (SymbolTarget)
                new SymbolAt(path, new SourcePosition(number, column)),
            (not null, _, _, _) => ToolError.InvalidRequest(
                "Pass symbol with an optional file, or a file with a line and character."
            ),
            _ => ToolError.InvalidRequest(
                "Provide symbol, or a file with a one-based line and character."
            ),
        };

    public SymbolTarget WithFile(FileResolver resolve) =>
        this switch
        {
            NamedSymbol named => named with { File = resolve(named.File) },
            SymbolAt at => at with { File = resolve(at.File) },
            ResolvedAt => this,
        };
}

internal readonly union DeclarationTarget(NamedSymbol, DeclarationLine)
{
    /// <summary>
    /// A <see cref="NamedSymbol"/> or a <see cref="DeclarationLine"/>, which ignores the character.
    /// </summary>
    public static Result<DeclarationTarget> From(
        string? symbol,
        string? file,
        int? line,
        int? character
    ) =>
        (symbol, file, line, character) switch
        {
            ({ } name, _, null, null) => (DeclarationTarget)new NamedSymbol(name, file),
            (null, { } path, int number and > 0, _) => (DeclarationTarget)
                new DeclarationLine(path, number),
            (not null, _, _, _) => ToolError.InvalidRequest(
                "Pass symbol with an optional file, or a file with a line."
            ),
            _ => ToolError.InvalidRequest("Provide symbol, or a file with a one-based line."),
        };

    public DeclarationTarget WithFile(FileResolver resolve) =>
        this switch
        {
            NamedSymbol named => named with { File = resolve(named.File) },
            DeclarationLine line => line with { File = resolve(line.File) },
        };
}

/// <param name="File">Picks between declarations of the same name.</param>
internal sealed record NamedSymbol(string Symbol, string? File);

internal sealed record SymbolAt(string File, SourcePosition Position);

/// <summary>
/// A location that the bridge already found, so it needs no lookup of its file.
/// </summary>
internal sealed record ResolvedAt(SourceLocation Location);

/// <summary>
/// The declaration that contains <paramref name="Line"/>.
/// </summary>
internal sealed record DeclarationLine(string File, int Line);
