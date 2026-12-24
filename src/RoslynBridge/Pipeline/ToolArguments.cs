// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using Fastenshtein;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using RoslynBridge.Contracts;
using Result = RoslynBridge.Model.Result;

namespace RoslynBridge.Pipeline;

/// <summary>
/// The SDK does not enforce the input schema that a tool publishes.
/// </summary>
internal static class ToolArguments
{
    private const int MAXIMUM_TYPO_DISTANCE = 2;

    public static McpRequestHandler<CallToolRequestParams, CallToolResult> Validate(
        McpRequestHandler<CallToolRequestParams, CallToolResult> next
    ) =>
        async (context, cancellationToken) =>
        {
            if (
                context.MatchedPrimitive is McpServerTool tool
                && CheckArguments(
                    tool.ProtocolTool,
                    context.Params?.Arguments
                        ?? new Dictionary<string, JsonElement>(StringComparer.Ordinal)
                )
                    is ToolError error
            )
            {
                return error.ToResponse();
            }

            try
            {
                return await next(context, cancellationToken);
            }
            // The SDK hides the message of a binding failure, such as an unknown key inside a nested object
            catch (JsonException exception)
            {
                return ToolError.InvalidRequest(exception.Message).ToResponse();
            }
        };

    private static Result CheckArguments(Tool tool, IDictionary<string, JsonElement> arguments)
    {
        // A tool without parameters publishes no properties
        tool.InputSchema.TryGetProperty("properties", out var properties);
        foreach (var (name, value) in arguments.ToArray())
        {
            if (
                properties.ValueKind is not JsonValueKind.Object
                || !properties.TryGetProperty(name, out var property)
            )
            {
                return UnknownArgument(tool.Name, name, properties);
            }

            if (value.ValueKind is not JsonValueKind.String || !DeclaresArray(property))
                continue;

            if (ParseArray(value.GetString()!) is not { } array)
                return ToolError.InvalidRequest($"Argument '{name}' must be a JSON array.");

            arguments[name] = array;
        }

        return MissingArgument(tool, arguments);
    }

    private static Result MissingArgument(Tool tool, IDictionary<string, JsonElement> arguments)
    {
        if (!tool.InputSchema.TryGetProperty("required", out var required))
            return Result.Success;

        var missing = required
            .EnumerateArray()
            .Select(name => name.GetString()!)
            .FirstOrDefault(name => !arguments.ContainsKey(name));
        return missing is null
            ? Result.Success
            : ToolError.InvalidRequest($"Missing argument '{missing}' for {tool.Name}.");
    }

    private static ToolError UnknownArgument(string tool, string name, JsonElement properties)
    {
        List<string> valid =
            properties.ValueKind is JsonValueKind.Object
                ? [.. properties.EnumerateObject().Select(property => property.Name)]
                : [];
        var message = $"Unknown argument '{name}' for {tool}.";
        if (Suggest(name, valid) is { } suggestion)
            message += $" Did you mean '{suggestion}'?";

        return ToolError.InvalidRequest($"{message} Valid arguments: {string.Join(", ", valid)}.");
    }

    private static bool DeclaresArray(JsonElement property) =>
        property.TryGetProperty("type", out var type)
        && (
            type.ValueKind is JsonValueKind.Array
                ? type.EnumerateArray().Any(item => item.ValueEquals("array"))
                : type.ValueEquals("array")
        );

    private static JsonElement? ParseArray(string text)
    {
        try
        {
            var array = JsonElement.Parse(text);
            return array.ValueKind is JsonValueKind.Array ? array : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Suggest(string name, IEnumerable<string> candidates)
    {
        string? suggestion = null;
        var best = int.MaxValue;
        var tied = false;
        var lowerName = name.ToLowerInvariant();
        foreach (var candidate in candidates)
        {
            var distance = Levenshtein.Distance(lowerName, candidate.ToLowerInvariant());
            if (distance > MAXIMUM_TYPO_DISTANCE)
                continue;

            if (distance < best)
            {
                (suggestion, best, tied) = (candidate, distance, false);
            }
            else if (distance == best)
            {
                tied = true;
            }
        }

        return tied ? null : suggestion;
    }
}
