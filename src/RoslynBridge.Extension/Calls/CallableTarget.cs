// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Extensions;
using Microsoft.CodeAnalysis.FindSymbols;

namespace RoslynBridge.Extension;

/// <summary>
/// The method, property or event at a position, whose callers or callees the extension finds.
/// </summary>
internal readonly record struct CallableTarget(ISymbol Symbol, Solution Solution)
{
    public static async Task<CallableTarget?> FindAsync(
        PositionRequest message,
        ExtensionDocumentMessageContext context,
        CancellationToken cancellationToken
    )
    {
        var target = await context.FindPositionAsync(
            message.Line,
            message.Character,
            cancellationToken
        );
        if (target is not (var document, var position))
            return null;

        var symbol = await SymbolFinder.FindSymbolAtPositionAsync(
            document,
            position,
            cancellationToken
        );
        // callHierarchy keeps handling the other symbols, such as fields and types
        if (symbol?.Kind is not (SymbolKind.Method or SymbolKind.Property or SymbolKind.Event))
            return null;

        return new CallableTarget(symbol, document.Project.Solution);
    }
}
