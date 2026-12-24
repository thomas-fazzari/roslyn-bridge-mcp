// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using ModelContextProtocol.Protocol;
using RoslynBridge.Common;
using RoslynBridge.Requests;
using RoslynBridge.Results;

namespace RoslynBridge.Features.Navigate;

internal sealed class NavigateTool(
    ToolPipeline pipeline,
    IToolHandler<NavigateRequest, ToolResult> handler
) : IRoslynTool
{
    internal const string ACTION_DESCRIPTION =
        "What to find. hover returns the type information and documentation. source returns the declaration's text. members lists what a type declares. expression gives the type, conversion, constant and chosen overload at a position. impact gathers the references, callers and implementations of a member, or the references and subtypes of a type.";
    internal const string CONTEXT_DESCRIPTION =
        "Show the trimmed source line of each result position. Uses more tokens.";
    internal const string INHERITED_DESCRIPTION =
        "For members, also list the members that base classes in the workspace pass on, after the type's own.";

    public static string Name => "navigate";

    public static string Description =>
        "Find the definition, type definition, implementations, references, callers, callees, supertypes or subtypes of a C# symbol, or the reads and writes of a field, property, local, parameter or event. Also returns its documentation, source, members, compiler facts, or the impact of changing it. Name the symbol, or give its one-based position.";

    public static bool ReadOnly => true;

    public Task<CallToolResult> NavigateAsync(
        [Description(ACTION_DESCRIPTION)] NavigationAction action,
        [Description(SymbolTarget.SYMBOL_DESCRIPTION)] string? symbol = null,
        [Description(SymbolTarget.FILE_DESCRIPTION)] string? file = null,
        [Description(SymbolTarget.LINE_DESCRIPTION)] int? line = null,
        [Description(SymbolTarget.CHARACTER_DESCRIPTION)] int? character = null,
        [Description(CONTEXT_DESCRIPTION)] bool context = false,
        [Description(INHERITED_DESCRIPTION)] bool inherited = false,
        [Description(Paging.LIMIT_DESCRIPTION)]
        [Range(1, Paging.MAXIMUM_LIMIT)]
            int limit = Paging.DEFAULT_LIMIT,
        [Description(Paging.OFFSET_DESCRIPTION)] [Range(0, int.MaxValue)] int offset = 0,
        CancellationToken cancellationToken = default
    ) =>
        pipeline.RunAsync(
            handler,
            NavigateRequest.From(
                action.ToLspAction(),
                (symbol, file, line, character),
                inherited,
                context,
                new Paging(limit, offset)
            ),
            cancellationToken
        );
}
