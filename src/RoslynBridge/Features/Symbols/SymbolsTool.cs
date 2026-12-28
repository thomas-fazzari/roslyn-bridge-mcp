// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using ModelContextProtocol.Protocol;
using RoslynBridge.Contracts;
using RoslynBridge.Pipeline;

namespace RoslynBridge.Features.Symbols;

internal sealed class SymbolsTool(
    ToolPipeline pipeline,
    IToolHandler<SymbolsRequest, SymbolList> symbols,
    IToolHandler<UnusedRequest, UnusedSymbols> unusedSymbols
) : IRoslynTool
{
    private const string UNUSED_DESCRIPTION =
        "List the types and members of file that nothing uses, or that only unused code or tests use. Slow on many files.";

    public static string Name => "symbols";

    public static string Description =>
        "List the symbols declared in a C# file, search workspace symbols by name, or list the types and members that no live code uses. Positions are one-based.";

    public static bool ReadOnly => true;

    public Task<CallToolResult> SymbolsAsync(
        [Description(
            "Workspace-relative file path. Omit it to search the workspace. With unused, a path or glob, or omit it for every C# file."
        )]
            string? file = null,
        [Description("Symbol name to search when file is omitted.")] string? query = null,
        [Description(UNUSED_DESCRIPTION)] bool unused = false,
        [Description(Paging.LIMIT_DESCRIPTION)]
        [Range(1, Paging.MAXIMUM_LIMIT)]
            int limit = Paging.DEFAULT_LIMIT,
        [Description(Paging.OFFSET_DESCRIPTION)] [Range(0, int.MaxValue)] int offset = 0,
        CancellationToken cancellationToken = default
    ) =>
        unused
            ? pipeline.RunAsync(
                unusedSymbols,
                UnusedRequest.From(file, query, new Paging(limit, offset)),
                cancellationToken
            )
            : pipeline.RunAsync(
                symbols,
                new SymbolsRequest(SymbolSource.From(file, query), new Paging(limit, offset)),
                cancellationToken
            );
}
