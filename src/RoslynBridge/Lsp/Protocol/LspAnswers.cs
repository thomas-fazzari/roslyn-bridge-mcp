// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace RoslynBridge.Lsp.Protocol;

/// <summary>
/// Reads the LSP answers whose shape varies, so that no record describes them alone.
/// </summary>
internal static class LspAnswers
{
    // VS Code implements these commands itself, so the server has no handler for them
    private const string CLIENT_COMMAND_PREFIX = "roslyn.client.";

    // A location result is null, one location or an array of them
    public static Result<LspLocation[]> ReadLocations(JsonElement? answer) =>
        answer switch
        {
            null => Array.Empty<LspLocation>(),
            { ValueKind: JsonValueKind.Array } locations => locations.Read<LspLocation[]>(),
            { ValueKind: JsonValueKind.Object } location => location
                .Read<LspLocation>()
                .Map(found => new[] { found }),
            _ => ToolError.InvalidLspData("Roslyn returned an invalid location result."),
        };

    public static Result<HierarchyItem[]> ReadHierarchy(JsonElement[]? answer) =>
        (answer ?? [])
            .Select(item => item.Read<LspSymbol>().Map(symbol => new HierarchyItem(symbol, item)))
            .All()
            .Map(items => items.ToArray());

    /// <summary>
    /// Accepts markup, a marked string or an array.
    /// </summary>
    public static string ReadHover(JsonElement? answer) =>
        HoverText(answer?.Member("contents")).Trim();

    public static Result<ResolvedCodeAction> ReadResolvedCodeAction(JsonElement? answer)
    {
        if (answer is not { ValueKind: JsonValueKind.Object } value)
            return ToolError.InvalidLspData("Roslyn could not resolve the code action.");

        // A code action holds its command, while a bare command names it
        JsonElement? command = value.Member("command") switch
        {
            { ValueKind: JsonValueKind.Object } held => held,
            { ValueKind: JsonValueKind.String } => value,
            _ => null,
        };
        if (IsClientCommand(command))
            command = null;

        var edit = value.Member("edit");
        return edit is not { ValueKind: JsonValueKind.Object } && command is null
            ? ToolError.InvalidLspData("The selected action contains no edit or command.")
            : WorkspaceEdit
                .Parse(edit)
                .Map(parsed => new ResolvedCodeAction(
                    parsed,
                    command is { } raw ? new LspCommand(raw) : null
                ));
    }

    private static string HoverText(JsonElement? contents) =>
        contents switch
        {
            { ValueKind: JsonValueKind.Array } parts => string.Join(
                "\n\n",
                parts.EnumerateArray().Select(part => HoverText(part))
            ),
            { ValueKind: JsonValueKind.Object } markup => markup.Member("value")?.AsString()
                ?? string.Empty,
            { } text => text.AsString() ?? string.Empty,
            null => string.Empty,
        };

    private static bool IsClientCommand(JsonElement? command) =>
        command?.Member("command")?.AsString() is { } name
        && name.StartsWith(CLIENT_COMMAND_PREFIX, StringComparison.Ordinal);
}
