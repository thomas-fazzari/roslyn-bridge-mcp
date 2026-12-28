// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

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
        public string Name => JsonNamingPolicy.SnakeCaseLower.ConvertName(action.ToString());
    }
}
