// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace RoslynBridge.Lsp.Protocol;

/// <summary>
/// One entry of a code action listing. Roslyn expects <paramref name="Raw"/> back to resolve the action.
/// </summary>
/// <param name="Group">The first part of the code action path, which names the parent menu of a nested action.</param>
/// <param name="Scope">The fix-all scope, or null for an action that applies to one place.</param>
internal sealed record LspCodeAction(
    string Title,
    string? Kind,
    string? Group,
    JsonElement Raw,
    string? Scope
)
{
    /// <summary>
    /// Nested actions become one entry per child, and fix-all actions one entry per scope.
    /// </summary>
    internal static LspCodeAction[] ReadAll(JsonElement[]? response)
    {
        var actions = new List<LspCodeAction>();
        foreach (var action in response ?? [])
        {
            Add(action, actions);
        }

        return [.. actions];
    }

    private static void Add(JsonElement action, List<LspCodeAction> actions)
    {
        var data = action.Member("data");
        if (data?.Items("NestedCodeActions") is { Length: > 0 } nested)
        {
            foreach (var child in nested)
            {
                Add(child, actions);
            }

            return;
        }

        var path = data?.Items("CodeActionPath") ?? [];
        var title = ActionTitle(action, path);
        var kind = action.Member("kind")?.AsString();
        var group = path is [var first, ..] ? first.AsString() : null;
        if (data?.Member("FixAllFlavors") is { ValueKind: JsonValueKind.Array } scopes)
        {
            foreach (
                var scope in scopes
                    .EnumerateArray()
                    .Select(static scope => scope.AsString())
                    .OfType<string>()
            )
            {
                actions.Add(new LspCodeAction($"{title} ({scope})", kind, group, action, scope));
            }

            return;
        }

        actions.Add(new LspCodeAction(title, kind, group, action, Scope: null));
    }

    // The path names the parent menus of a nested action, and its last part is the action itself
    private static string ActionTitle(JsonElement action, JsonElement[] path)
    {
        var title = action.Member("title")?.AsString() ?? string.Empty;
        return string.Join(
            " > ",
            path.SkipLast(1).Select(static part => part.AsString() ?? string.Empty).Append(title)
        );
    }
}

/// <param name="Command">Null when the action has none, or when the client has to run it.</param>
internal sealed record ResolvedCodeAction(WorkspaceEdit Edit, LspCommand? Command);
