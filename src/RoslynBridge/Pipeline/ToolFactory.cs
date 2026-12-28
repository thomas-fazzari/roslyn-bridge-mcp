// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace RoslynBridge.Pipeline;

internal static class ToolFactory
{
    private static readonly AIJsonSchemaCreateOptions _schemaOptions = new()
    {
        TransformSchemaNode = static (_, node) => DropNullType(node),
    };

    internal static JsonSerializerOptions SerializerOptions { get; } = CreateSerializerOptions();

    public static McpServerTool Create<TTool>()
        where TTool : class, IRoslynTool =>
        McpServerTool.Create(
            typeof(TTool)
                .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Single(method => method.ReturnType == typeof(Task<CallToolResult>)),
            static context => ActivatorUtilities.CreateInstance<TTool>(context.Services!),
            new McpServerToolCreateOptions
            {
                Name = TTool.Name,
                Description = TTool.Description,
                ReadOnly = TTool.ReadOnly,
                Destructive = !TTool.ReadOnly,
                Idempotent = TTool.ReadOnly,
                OpenWorld = false,
                SchemaCreateOptions = _schemaOptions,
                SerializerOptions = SerializerOptions,
            }
        );

    // The SDK registers an enum converter that accepts integers (see https://github.com/modelcontextprotocol/csharp-sdk/issues/2071)
    // The first converter wins, even over a type attribute
    private static JsonSerializerOptions CreateSerializerOptions()
    {
        var options = new JsonSerializerOptions(McpJsonUtilities.DefaultOptions);
        options.Converters.Insert(
            0,
            new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false)
        );
        options.MakeReadOnly();
        return options;
    }

    // Some clients, such as Gemini function declarations, reject a type array
    private static JsonNode DropNullType(JsonNode node)
    {
        if (node is not JsonObject schema || schema["type"] is not JsonArray types)
            return node;

        var kept = types
            .Where(type =>
                !string.Equals(type?.GetValue<string>(), "null", StringComparison.Ordinal)
            )
            .ToArray();
        if (kept.Length == 1)
            schema["type"] = kept[0]!.DeepClone();

        return schema;
    }
}
