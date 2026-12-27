// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace RoslynBridge.Lsp.Protocol;

internal static class LspSymbolKinds
{
    private static readonly FrozenDictionary<LspSymbolKind, string> _names =
        Enum.GetValues<LspSymbolKind>()
            .ToFrozenDictionary(
                kind => kind,
                kind => JsonNamingPolicy.SnakeCaseLower.ConvertName(kind.ToString())
            );

    /// <summary>
    /// Null for a kind outside the LSP SymbolKind values, which a server may still send.
    /// </summary>
    public static string? Name(LspSymbolKind kind) => _names.GetValueOrDefault(kind);

    public static bool IsInvocable(LspSymbolKind? kind) =>
        kind
            is LspSymbolKind.Method
                or LspSymbolKind.Constructor
                or LspSymbolKind.Function
                or LspSymbolKind.Operator;

    /// <summary>
    /// Whether the compiler can insert calls into a member of this kind, such as a Dispose or a base constructor call.
    /// </summary>
    public static bool CanHideCalls(LspSymbolKind kind) =>
        IsInvocable(kind) || kind is LspSymbolKind.Property or LspSymbolKind.Event;

    public static bool IsType(LspSymbolKind kind) =>
        kind
            is LspSymbolKind.Class
                or LspSymbolKind.Enum
                or LspSymbolKind.Interface
                or LspSymbolKind.Struct;
}
