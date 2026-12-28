// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using RoslynBridge.Contracts;
using RoslynBridge.Features.Server;
using RoslynBridge.Lsp;
using RoslynBridge.Pipeline;
using RoslynBridge.Settings;

namespace RoslynBridge.Routing;

/// <summary>
/// Adds the workspace parameter to every tool and routes calls to that workspace's services.
/// </summary>
internal static class WorkspaceRouter
{
    internal const string WORKSPACE_PARAMETER = "workspace";

    extension(IMcpServerBuilder builder)
    {
        public IMcpServerBuilder WithWorkspaces(LaunchArguments arguments)
        {
            var access = new WorkspaceAccess(arguments);
            builder
                .Services.AddSingleton(arguments)
                .AddSingleton(access)
                .AddSingleton(TimeProvider.System)
                .AddSingleton<RoslynLauncher>(RoslynProcess.Start)
                .AddSingleton<WorkspacePool>()
                .PostConfigure<McpServerOptions>(options =>
                {
                    options.ServerInstructions = BridgeServices.WORKSPACES_INSTRUCTIONS;
                    foreach (var tool in options.ToolCollection ?? [])
                    {
                        AddParameter(tool.ProtocolTool, access.ParameterDescription);
                    }
                });
            return builder.WithRequestFilters(static filters => filters.AddCallToolFilter(Route));
        }
    }

    private static void AddParameter(Tool tool, string description)
    {
        var schema = JsonObject.Create(tool.InputSchema)!;
        schema["properties"]!.AsObject()[WORKSPACE_PARAMETER] = new JsonObject
        {
            ["description"] = description,
            ["type"] = "string",
        };
        tool.InputSchema = JsonSerializer.SerializeToElement(schema);
    }

    private static McpRequestHandler<CallToolRequestParams, CallToolResult> Route(
        McpRequestHandler<CallToolRequestParams, CallToolResult> next
    ) =>
        async (context, cancellationToken) =>
        {
            // The SDK rejects an unknown tool, which must not open a workspace
            if (context.MatchedPrimitive is not McpServerTool || context.Params is not { } call)
                return await next(context, cancellationToken);

            var services = context.Services!;
            var access = services.GetRequiredService<WorkspaceAccess>();
            if (
                TakeWorkspace(call.Arguments)
                    .Bind(access.Resolve)
                    .IsError(out var error, out var location)
            )
            {
                return error.ToResponse();
            }

            var pool = services.GetRequiredService<WorkspacePool>();
            try
            {
                await using var lease = IsStatus(call)
                    ? pool.Peek(location)
                    : await pool.OpenAsync(location, cancellationToken);
                // The SDK creates the tool from these services.
                context.Services = lease.Services;
                return await next(context, cancellationToken);
            }
            catch (InvalidSettingsException exception)
            {
                return new PlainError(ErrorCodes.INVALID_SETTINGS, exception.Message).ToResponse();
            }
        };

    // Tools do not declare workspace. Remove it before the SDK binds the other arguments.
    private static Result<string?> TakeWorkspace(IDictionary<string, JsonElement>? arguments)
    {
        if (arguments is null || !arguments.Remove(WORKSPACE_PARAMETER, out var value))
            return (string?)null;

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Null => (string?)null,
            _ => ToolError.InvalidRequest("workspace must be an absolute path."),
        };
    }

    // Status starts no Roslyn process and must never evict a workspace.
    private static bool IsStatus(CallToolRequestParams call) =>
        string.Equals(call.Name, ServerTool.Name, StringComparison.Ordinal)
        && call.Arguments?.TryGetValue("action", out var action) == true
        && action.Deserialize<ServerAction>(ToolFactory.SerializerOptions) is ServerAction.Status;
}
