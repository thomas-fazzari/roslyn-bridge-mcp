// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Lsp.Protocol;

namespace RoslynBridge.Tests.Fakes;

internal static class LspSymbolJson
{
    public const int LSP_CLASS_KIND = (int)LspSymbolKind.Class;
    public const int METHOD_LINE = 2;
    public const int METHOD_CHARACTER = 11;

    public static JsonObject WorkspaceSymbol(
        string name,
        string path,
        int kind = LSP_CLASS_KIND,
        int line = 0,
        int character = 6
    ) =>
        new()
        {
            ["name"] = name,
            ["kind"] = kind,
            ["location"] = LspLocationJson.Location(path, line, character),
        };

    public static JsonObject DocumentSymbol(string name, params JsonObject[] children) =>
        new()
        {
            ["name"] = name,
            ["kind"] = LSP_CLASS_KIND,
            ["range"] = LspLocationJson.Range(0, 0, 2, 1),
            ["selectionRange"] = LspLocationJson.Range(0, 6, 0, 16),
            ["children"] = new JsonArray([.. children]),
        };

    public static JsonObject DocumentNamespace(string name, params JsonObject[] children)
    {
        var symbol = DocumentSymbol(name, children);
        symbol["kind"] = (int)LspSymbolKind.Namespace;
        return symbol;
    }

    public static JsonObject DocumentMethod(string name) =>
        new()
        {
            ["name"] = name,
            ["kind"] = (int)LspSymbolKind.Method,
            ["range"] = LspLocationJson.Range(METHOD_LINE, 4, METHOD_LINE, 30),
            ["selectionRange"] = LspLocationJson.Range(
                METHOD_LINE,
                METHOD_CHARACTER,
                METHOD_LINE,
                20
            ),
        };

    public static JsonObject MethodSymbol(string name, string path) =>
        WorkspaceSymbol(name, path, (int)LspSymbolKind.Method, METHOD_LINE, METHOD_CHARACTER);

    public static JsonObject DocumentSymbol(
        string name,
        int kind,
        int line,
        params JsonObject[] children
    ) =>
        new()
        {
            ["name"] = name,
            ["kind"] = kind,
            ["range"] = LspLocationJson.Range(line, 4, line, 4),
            ["selectionRange"] = LspLocationJson.Range(line, 4, line, 4),
            ["children"] = new JsonArray([.. children]),
        };
}
