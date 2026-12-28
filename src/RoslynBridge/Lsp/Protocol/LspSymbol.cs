// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace RoslynBridge.Lsp.Protocol;

/// <param name="Glyph">A Roslyn extension that encodes the kind and accessibility of a document symbol.</param>
internal sealed record LspSymbol(
    string Name,
    LspSymbolKind Kind,
    string? Detail = null,
    string? ContainerName = null,
    string? Uri = null,
    LspRange? Range = null,
    LspRange? SelectionRange = null,
    LspLocation? Location = null,
    LspSymbol[]? Children = null,
    int? Glyph = null
);

/// <param name="Through">
/// Set by the Roslyn extension on calls made through a base or interface member, which it names.
/// </param>
internal sealed record LspIncomingCall(
    LspSymbol From,
    LspRange[]? FromRanges = null,
    string? Through = null
);

internal sealed record LspOutgoingCall(LspSymbol To, LspRange[]? FromRanges = null);

internal sealed record LspHighlight(LspRange Range, int? Kind = null);
