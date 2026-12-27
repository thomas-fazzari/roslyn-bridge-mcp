// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace RoslynBridge.Tests.Fakes;

/// <summary>
/// Positions are zero-based.
/// </summary>
internal static class LspLocationJson
{
    public static JsonObject Location(string path, int line = 0, int character = 0) =>
        new() { ["uri"] = new Uri(path).AbsoluteUri, ["range"] = Range(line, character) };

    public static JsonObject Range(int line, int character) =>
        Range(line, character, line, character + 1);

    public static JsonObject Range(
        int startLine,
        int startCharacter,
        int endLine,
        int endCharacter
    ) =>
        new()
        {
            ["start"] = new JsonObject { ["line"] = startLine, ["character"] = startCharacter },
            ["end"] = new JsonObject { ["line"] = endLine, ["character"] = endCharacter },
        };
}
