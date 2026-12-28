// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;

namespace RoslynBridge.Features.Edit.CodeActions;

internal sealed record CodeActionsRequest(CodeActionScope Scope, CodeActionStep Step, Paging Page)
    : EditRequest(Step is ChooseAction { Apply: true }, Page)
{
    public override LspAction Action => LspAction.CodeActions;

    public static Result<CodeActionsRequest> From(
        Result<CodeActionScope> scope,
        int? actionIndex,
        bool all,
        bool apply,
        Paging page
    )
    {
        if (scope.IsError(out var error, out var found))
            return error;

        if (actionIndex is { } index)
            return new CodeActionsRequest(found, new ChooseAction(index, apply), page);

        return apply
            ? ToolError.InvalidRequest("Choose actionIndex before applying a code action.")
            : new CodeActionsRequest(found, new ListActions(all), page);
    }

    public override CodeActionsRequest WithFiles(FileResolver resolve) =>
        this with
        {
            Scope = Scope.WithFile(resolve),
        };
}

internal readonly union CodeActionStep(ListActions, ChooseAction);

/// <param name="All">Also lists the suppress and configure actions.</param>
internal sealed record ListActions(bool All);

internal sealed record ChooseAction(int Index, bool Apply);

/// <summary>
/// Where the listed code actions apply.
/// </summary>
internal readonly union CodeActionScope(Selection, DiagnosticFixes)
{
    /// <summary>
    /// The fixes of <paramref name="diagnostic"/>, or else a selection from the target to the optional end.
    /// </summary>
    public static Result<CodeActionScope> From(
        string? diagnostic,
        string? symbol,
        string? file,
        int? line,
        int? character,
        int? endLine,
        int? endCharacter
    )
    {
        if (diagnostic is not null)
        {
            return
                (symbol, file, line, character, endLine, endCharacter)
                    is (null, { } path, null or > 0, null, null, null)
                ? (CodeActionScope)new DiagnosticFixes(diagnostic, path, line)
                : ToolError.InvalidRequest(
                    "Pass diagnostic with a file and an optional line, without a symbol or character."
                );
        }

        var target = SymbolTarget.From(symbol, file, line, character);
        return target.IsError(out var error, out var start)
            ? error
            : (start, endLine, endCharacter) switch
            {
                (_, null, null) => (CodeActionScope)new Selection(start, End: null),
                (NamedSymbol, _, _) => ToolError.InvalidRequest(
                    "A selection end needs a file with a line and character, not a symbol."
                ),
                (_, null, _) or (_, _, null) => ToolError.InvalidRequest(
                    "Pass both endLine and endCharacter."
                ),
                (SymbolAt { Position: var first } at, int last and > 0, int column and > 0)
                    when (last, column).CompareTo((first.Line, first.Character)) >= 0 =>
                    (CodeActionScope)new Selection(at, new SourcePosition(last, column)),
                _ => ToolError.InvalidRequest("The selection end must follow its start."),
            };
    }

    public CodeActionScope WithFile(FileResolver resolve) =>
        this switch
        {
            Selection selection => selection with { Start = selection.Start.WithFile(resolve) },
            DiagnosticFixes fixes => fixes with { File = resolve(fixes.File) },
        };
}

/// <param name="End">The one-based end of the selection, which is the start without one.</param>
internal sealed record Selection(SymbolTarget Start, SourcePosition? End);

/// <param name="Line">Picks the first occurrence on this one-based line instead of in the file.</param>
internal sealed record DiagnosticFixes(string Code, string File, int? Line);
