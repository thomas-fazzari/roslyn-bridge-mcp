// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Lsp.Protocol;

namespace RoslynBridge.Lsp;

internal sealed record UseLspRequest
{
    private UseLspRequest() { }

    public static UseLspRequest Instance { get; } = new();
}

// Fall back only on UseLspRequest. Return ToolError to the client.
internal readonly union ExtensionLookup<T>(T, UseLspRequest, ToolError)
    where T : class, IExtensionAnswer;
