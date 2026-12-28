// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;

namespace RoslynBridge.Features.Symbols;

internal sealed record SymbolsRequest(SymbolSource Source, Paging Page) : ToolRequest
{
    public override Paging Page { get; } = Page;

    public override CallPolicy Policy => new QueuedCall(LspAction.Symbols);

    public override SymbolsRequest WithFiles(FileResolver resolve) =>
        this with
        {
            Source = Source.WithFile(resolve),
        };
}

internal readonly union SymbolSource(DocumentSymbols, WorkspaceSearch)
{
    public static SymbolSource From(string? file, string? query) =>
        file is null ? new WorkspaceSearch(query ?? string.Empty) : new DocumentSymbols(file);

    public SymbolSource WithFile(FileResolver resolve) =>
        this switch
        {
            DocumentSymbols document => new DocumentSymbols(resolve(document.File)),
            WorkspaceSearch => this,
        };
}

internal sealed record DocumentSymbols(string File);

internal sealed record WorkspaceSearch(string Query);
