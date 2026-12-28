// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Lsp;
using RoslynBridge.Lsp.Protocol;

namespace RoslynBridge.Tests.Fakes;

internal static class FakeSymbolServer
{
    /// <param name="documents">By file name.</param>
    public static RoslynLauncher With(
        Dictionary<string, JsonObject[]> workspace,
        Dictionary<string, JsonObject[]>? documents = null
    )
    {
        var byFile = documents ?? [with(StringComparer.Ordinal)];
        return (_, _) =>
            new FakeRoslynServer
            {
                Handle = (method, parameters) =>
                    Task.FromResult<JsonNode?>(
                        method switch
                        {
                            LspMethods.WORKSPACE_SYMBOL => SymbolsFor(
                                workspace,
                                parameters!["query"]!.GetValue<string>()
                            ),
                            LspMethods.TEXT_DOCUMENT_DOCUMENT_SYMBOL => SymbolsFor(
                                byFile,
                                FileNameOf(parameters)
                            ),
                            _ => null,
                        }
                    ),
            };
    }

    private static JsonArray SymbolsFor(Dictionary<string, JsonObject[]> symbols, string key) =>
        [.. symbols.GetValueOrDefault(key, []).Select(symbol => symbol.DeepClone())];

    private static string FileNameOf(JsonNode? parameters) =>
        Path.GetFileName(
            new Uri(parameters!["textDocument"]!["uri"]!.GetValue<string>()).LocalPath
        );
}
