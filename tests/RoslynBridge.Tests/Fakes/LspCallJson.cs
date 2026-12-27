// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Lsp.Protocol;
using static RoslynBridge.Tests.Fakes.LspLocationJson;

namespace RoslynBridge.Tests.Fakes;

internal static class LspCallJson
{
    public static JsonObject CallItem(string name) =>
        new() { ["name"] = name, ["kind"] = (int)LspSymbolKind.Method };

    public static JsonObject IncomingCall(
        string name,
        string path,
        int line = 0,
        int character = 6,
        params JsonObject[] fromRanges
    ) => Call("from", name, path, line, character, fromRanges);

    public static JsonObject OutgoingCall(
        string name,
        string path,
        int line = 0,
        int character = 6,
        params JsonObject[] fromRanges
    ) => Call("to", name, path, line, character, fromRanges);

    private static JsonObject Call(
        string member,
        string name,
        string path,
        int line,
        int character,
        JsonObject[] fromRanges
    ) =>
        new()
        {
            [member] = new JsonObject
            {
                ["name"] = name,
                ["kind"] = (int)LspSymbolKind.Method,
                ["uri"] = new Uri(path).AbsoluteUri,
                ["range"] = Range(line, character),
                ["selectionRange"] = Range(line, character),
            },
            ["fromRanges"] = new JsonArray(fromRanges),
        };
}
