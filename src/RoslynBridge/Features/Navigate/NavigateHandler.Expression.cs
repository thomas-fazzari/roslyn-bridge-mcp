// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;
using RoslynBridge.Lsp.Protocol;
using RoslynBridge.Symbols;

namespace RoslynBridge.Features.Navigate;

internal sealed partial class NavigateHandler
{
    /// <summary>
    /// Only the Roslyn extension answers, so a failure is an error and not an empty result.
    /// </summary>
    private async Task<Result<ToolResult>> ExpressionAsync(
        DocumentPosition position,
        CancellationToken cancellationToken
    )
    {
        var described = await session.Connection.Extension.DescribeExpressionAsync(
            position,
            cancellationToken
        );
        if (described.IsError(out var error, out var answer))
            return error;

        return answer switch
        {
            ExpressionNotFound => new NoExpression(),
            DescribedDeclaration declaration => await FactsAsync(
                declaration,
                declaration.Binding,
                cancellationToken
            ),
            DescribedUse use => await FactsAsync(use, use.Binding, cancellationToken),
        };
    }

    private async Task<Result<ToolResult>> FactsAsync(
        DescribedCode code,
        ExpressionBinding binding,
        CancellationToken cancellationToken
    )
    {
        var files = new LocationResolver(paths);
        var naming = await resolver.NameAsync(
            [.. SymbolsOf(binding).Select(item => item.ToSymbolItem(files))],
            cancellationToken
        );
        return naming.Map<ToolResult>(items => new ExpressionFacts(
            code,
            binding switch
            {
                BoundExpression bound => new BoundSymbol(
                    items[0],
                    bound.Instantiation,
                    bound.Documentation
                ),
                UnboundExpression unbound => new UnboundSymbol(unbound.Reason, items),
                SymbolFreeExpression => NoSymbol.Instance,
            }
        ));
    }

    private static LspSymbol[] SymbolsOf(ExpressionBinding binding) =>
        binding switch
        {
            BoundExpression bound => [bound.Symbol],
            UnboundExpression unbound => unbound.Candidates,
            SymbolFreeExpression => [],
        };
}
