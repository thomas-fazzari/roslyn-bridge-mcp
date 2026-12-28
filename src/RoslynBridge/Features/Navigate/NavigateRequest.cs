// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;
using RoslynBridge.Symbols;

namespace RoslynBridge.Features.Navigate;

internal closed record NavigateRequest(Paging Page) : ToolRequest
{
    public override Paging Page { get; } = Page;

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
        return action switch
        {
            NavigationAction.Source => DeclarationTarget
                .From(symbol, file, line, character)
                .Map<NavigateRequest>(found => new SourceRequest(found, page)),
            NavigationAction.Members => DeclarationTarget
                .From(symbol, file, line, character)
                .Map<NavigateRequest>(found => new MembersRequest(found, inherited, page)),
            NavigationAction.Definition => AtSymbol(SymbolAction.Definition),
            NavigationAction.TypeDefinition => AtSymbol(SymbolAction.TypeDefinition),
            NavigationAction.Implementation => AtSymbol(SymbolAction.Implementation),
            NavigationAction.References => AtSymbol(SymbolAction.References),
            NavigationAction.Hover => AtSymbol(SymbolAction.Hover),
            NavigationAction.Callers => AtSymbol(SymbolAction.Callers),
            NavigationAction.Callees => AtSymbol(SymbolAction.Callees),
            NavigationAction.Supertypes => AtSymbol(SymbolAction.Supertypes),
            NavigationAction.Subtypes => AtSymbol(SymbolAction.Subtypes),
            NavigationAction.Impact => AtSymbol(SymbolAction.Impact),
            NavigationAction.Reads => AtSymbol(SymbolAction.Reads),
            NavigationAction.Writes => AtSymbol(SymbolAction.Writes),
            NavigationAction.Expression => AtSymbol(SymbolAction.Expression),
        };

        Result<NavigateRequest> AtSymbol(SymbolAction symbolAction) =>
            SymbolTarget
                .From(symbol, file, line, character)
                .Map<NavigateRequest>(found => new AtSymbolRequest(
                    symbolAction,
                    found,
                    context,
                    page
                ));
    }
}

internal sealed record SourceRequest(DeclarationTarget Target, Paging Page) : NavigateRequest(Page)
{
    public override CallPolicy Policy => new QueuedCall(LspAction.Source);

    public override SourceRequest WithFiles(FileResolver resolve) =>
        this with
        {
            Target = Target.WithFile(resolve),
        };
}

internal sealed record MembersRequest(DeclarationTarget Target, bool Inherited, Paging Page)
    : NavigateRequest(Page)
{
    public override CallPolicy Policy => new QueuedCall(LspAction.Members);

    public override MembersRequest WithFiles(FileResolver resolve) =>
        this with
        {
            Target = Target.WithFile(resolve),
        };
}

internal sealed record AtSymbolRequest(
    SymbolAction Action,
    SymbolTarget Target,
    bool Context,
    Paging Page
) : NavigateRequest(Page)
{
    public override CallPolicy Policy => new QueuedCall(Action.ToLspAction());

    // Hierarchy and impact start from the declaration, and type hierarchies take a type
    public SymbolLookup Lookup =>
        new(
            PrefersTypes: Action is SymbolAction.Subtypes or SymbolAction.Supertypes,
            ToDeclaration: Action
                is SymbolAction.Callers
                    or SymbolAction.Callees
                    or SymbolAction.Supertypes
                    or SymbolAction.Subtypes
                    or SymbolAction.Impact
        );

    public override AtSymbolRequest WithFiles(FileResolver resolve) =>
        this with
        {
            Target = Target.WithFile(resolve),
        };
}
