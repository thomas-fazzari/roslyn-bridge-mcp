// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;

namespace RoslynBridge.Features.Navigate;

internal enum NavigationAction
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
    Source = 9,
    Members = 10,
    Impact = 11,
    Reads = 12,
    Writes = 13,
    Expression = 14,
}

internal static class NavigationActions
{
    extension(NavigationAction action)
    {
        public LspAction ToLspAction() =>
            action switch
            {
                NavigationAction.Definition => LspAction.Definition,
                NavigationAction.TypeDefinition => LspAction.TypeDefinition,
                NavigationAction.Implementation => LspAction.Implementation,
                NavigationAction.References => LspAction.References,
                NavigationAction.Hover => LspAction.Hover,
                NavigationAction.Callers => LspAction.Callers,
                NavigationAction.Callees => LspAction.Callees,
                NavigationAction.Supertypes => LspAction.Supertypes,
                NavigationAction.Subtypes => LspAction.Subtypes,
                NavigationAction.Source => LspAction.Source,
                NavigationAction.Members => LspAction.Members,
                NavigationAction.Impact => LspAction.Impact,
                NavigationAction.Reads => LspAction.Reads,
                NavigationAction.Writes => LspAction.Writes,
                NavigationAction.Expression => LspAction.Expression,
            };
    }
}
