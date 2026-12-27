// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;
using RoslynBridge.Symbols;

namespace RoslynBridge.Features.Navigate;

internal sealed record NavigateRequest(
    NavigationAction Action,
    SymbolTarget Target,
    bool Inherited,
    bool Context,
    Paging Page
) : ToolRequest
{
    public override Paging Page { get; } = Page;

    public override CallPolicy Policy => new(Action.ToLspAction());

    // source and members read the declaration that contains a line, so they need no character
    public static Result<NavigateRequest> From(
        NavigationAction action,
        (string? Symbol, string? File, int? Line, int? Character) target,
        bool inherited,
        bool context,
        Paging page
    )
    {
        if (inherited && action is not NavigationAction.Members)
            return ToolError.InvalidRequest("inherited only applies to members.");

        var (symbol, file, line, character) = target;
        var found = action is NavigationAction.Source or NavigationAction.Members
            ? SymbolTarget.Declaration(symbol, file, line, character)
            : SymbolTarget.From(symbol, file, line, character);
        return found.Map(valid => new NavigateRequest(action, valid, inherited, context, page));
    }

    public bool IsAccess => Action is NavigationAction.Reads or NavigationAction.Writes;

    private bool IsHierarchy =>
        Action
            is NavigationAction.Callers
                or NavigationAction.Callees
                or NavigationAction.Supertypes
                or NavigationAction.Subtypes;

    // Hierarchy and impact start from the declaration, and members and type hierarchies take a type
    public SymbolLookup Lookup =>
        new(
            PrefersTypes: Action
                is NavigationAction.Members
                    or NavigationAction.Subtypes
                    or NavigationAction.Supertypes,
            ToDeclaration: IsHierarchy || Action is NavigationAction.Impact
        );

    public override NavigateRequest WithFiles(FileResolver resolve) =>
        this with
        {
            Target = Target.WithFile(resolve),
        };
}
