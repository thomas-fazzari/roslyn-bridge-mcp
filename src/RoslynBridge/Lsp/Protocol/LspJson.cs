// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace RoslynBridge.Lsp.Protocol;

internal static class LspJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        AllowOutOfOrderMetadataProperties = true,
    };

    extension(JsonElement element)
    {
        /// <summary>
        /// Reports a missing or malformed field as invalid LSP data.
        /// </summary>
        public Result<T> Read<T>() => Deserialize(() => element.Deserialize<T>(Options));

        /// <summary>
        /// Returns null for a missing or null member, and for an element that is not an object.
        /// </summary>
        public JsonElement? Member(string name) =>
            element.ValueKind is JsonValueKind.Object
            && element.TryGetProperty(name, out var value)
            && value.ValueKind is not JsonValueKind.Null
                ? value
                : null;

        /// <summary>
        /// Returns none for a missing member or a member that is not an array.
        /// </summary>
        public JsonElement[] Items(string name) =>
            element.Member(name) is { ValueKind: JsonValueKind.Array } items
                ? [.. items.EnumerateArray()]
                : [];

        /// <summary>
        /// Returns null for an element that is not a string.
        /// </summary>
        public string? AsString() =>
            element.ValueKind is JsonValueKind.String ? element.GetString() : null;

        /// <summary>
        /// A node for request parameters, which reads the element without copying it.
        /// </summary>
        public JsonNode? ToNode() =>
            element.ValueKind switch
            {
                JsonValueKind.Object => JsonObject.Create(element),
                JsonValueKind.Array => JsonArray.Create(element),
                _ => JsonValue.Create(element),
            };
    }

    /// <summary>
    /// Reads JSON text that Roslyn returned inside a string, such as an extension response.
    /// </summary>
    public static Result<T> Parse<T>(string json) =>
        Deserialize(() => JsonSerializer.Deserialize<T>(json, Options));

    private static Result<T> Deserialize<T>(Func<T?> read)
    {
        T? value;
        try
        {
            value = read();
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            return InvalidData(exception.Message);
        }

        return value is null ? InvalidData("The value is null.") : value;
    }

    private static ToolError InvalidData(string reason) =>
        ToolError.InvalidLspData($"Roslyn returned invalid data: {reason}");
}
