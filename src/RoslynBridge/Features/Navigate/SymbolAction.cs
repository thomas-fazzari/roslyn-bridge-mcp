// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;

namespace RoslynBridge.Features.Navigate;

internal enum SymbolAction
{
    Definition = 0,
    TypeDefinition = 1,
    Implementation = 2,
    References = 3,
    Hover = 4,
    Callers = 5,
    Callees = 6,
    Supertypes = 7,
    Subtypes = 8,
    Impact = 9,
    Reads = 10,
    Writes = 11,
    Expression = 12,
}

internal static class SymbolActions
{
    extension(SymbolAction action)
    {
        public LspAction ToLspAction() =>
            action switch
            {
                SymbolAction.Definition => LspAction.Definition,
                SymbolAction.TypeDefinition => LspAction.TypeDefinition,
                SymbolAction.Implementation => LspAction.Implementation,
                SymbolAction.References => LspAction.References,
                SymbolAction.Hover => LspAction.Hover,
                SymbolAction.Callers => LspAction.Callers,
                SymbolAction.Callees => LspAction.Callees,
                SymbolAction.Supertypes => LspAction.Supertypes,
                SymbolAction.Subtypes => LspAction.Subtypes,
                SymbolAction.Impact => LspAction.Impact,
                SymbolAction.Reads => LspAction.Reads,
                SymbolAction.Writes => LspAction.Writes,
                SymbolAction.Expression => LspAction.Expression,
            };
    }
}
