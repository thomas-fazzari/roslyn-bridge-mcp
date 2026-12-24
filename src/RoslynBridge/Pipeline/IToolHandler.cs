// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;

namespace RoslynBridge.Pipeline;

internal interface IToolHandler<in TRequest, TResult>
    where TRequest : ToolRequest
    where TResult : ToolResult
{
    Task<Result<TResult>> HandleAsync(TRequest request, CancellationToken cancellationToken);
}
