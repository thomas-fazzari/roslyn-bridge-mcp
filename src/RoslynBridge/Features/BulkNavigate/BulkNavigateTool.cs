// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using ModelContextProtocol.Protocol;
using RoslynBridge.Common;
using RoslynBridge.Features.Navigate;
using RoslynBridge.Requests;
using RoslynBridge.Results;

namespace RoslynBridge.Features.BulkNavigate;

internal sealed class BulkNavigateTool(
    ToolPipeline pipeline,
    IToolHandler<BulkNavigateRequest, ToolResult> handler
) : IRoslynTool
{
    public static string Name => "bulk_navigate";

    public static string Description =>
        "Run up to 16 navigate queries concurrently in one call. Use it for several lookups that do not need each other's results. Results come back in request order. Sections that do not fit are listed with their size.";

    public static bool ReadOnly => true;

    public Task<CallToolResult> BulkNavigateAsync(
        [Description("Independent navigate queries, each with its own action and target.")]
            BulkQuery[] queries,
        [Description(NavigateTool.CONTEXT_DESCRIPTION)] bool context = false,
        [Description(Paging.LIMIT_DESCRIPTION)]
        [Range(1, Paging.MAXIMUM_LIMIT)]
            int limit = Paging.DEFAULT_LIMIT,
        [Description(Paging.OFFSET_DESCRIPTION)] [Range(0, int.MaxValue)] int offset = 0,
        CancellationToken cancellationToken = default
    ) =>
        pipeline.RunAsync(
            handler,
            BulkNavigateRequest.From(queries, context, new Paging(limit, offset)),
            cancellationToken
        );
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record BulkQuery
{
    [Description(NavigateTool.ACTION_DESCRIPTION)]
    public required NavigationAction Action { get; init; }

    [Description(SymbolTarget.SYMBOL_DESCRIPTION)]
    public string? Symbol { get; init; }

    [Description(SymbolTarget.FILE_DESCRIPTION)]
    public string? File { get; init; }

    [Description(SymbolTarget.LINE_DESCRIPTION)]
    public int? Line { get; init; }

    [Description(SymbolTarget.CHARACTER_DESCRIPTION)]
    public int? Character { get; init; }

    [Description(NavigateTool.INHERITED_DESCRIPTION)]
    public bool Inherited { get; init; }

    public Result<NavigateRequest> ToRequest(bool context, Paging page) =>
        NavigateRequest.From(
            Action.ToLspAction(),
            (Symbol, File, Line, Character),
            Inherited,
            context,
            page
        );

    public string Label(int number) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{number} {Action.ToLspAction().Name} {Symbol ?? Position()}"
        );

    private string Position() =>
        (Line, Character) switch
        {
            ({ } line, { } character) => string.Create(
                CultureInfo.InvariantCulture,
                $"{File}:{line}:{character}"
            ),
            ({ } line, null) => string.Create(CultureInfo.InvariantCulture, $"{File}:{line}"),
            _ => File ?? string.Empty,
        };
}
