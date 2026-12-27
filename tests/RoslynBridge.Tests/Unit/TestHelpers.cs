// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Protocol;
using RoslynBridge.Contracts;
using RoslynBridge.Edits;
using RoslynBridge.Lsp;
using RoslynBridge.Settings;
using RoslynBridge.Tests.Fakes;
using Result = RoslynBridge.Model.Result;

namespace RoslynBridge.Tests.Unit;

internal static class TestHelpers
{
    public static CancellationToken TestCt => TestContext.Current.CancellationToken;

    public static RoslynSession CreateSession(
        string root,
        RoslynLauncher launcher,
        BridgeOptions? options = null,
        TimeProvider? time = null
    ) =>
        new(
            Monitor(options ?? new BridgeOptions { WorkspaceRoot = root }),
            new WorkspacePaths(root),
            launcher,
            time ?? TimeProvider.System,
            NullLogger<RoslynSession>.Instance
        );

    public static SettingsMonitor Monitor(BridgeOptions options) => new(() => options);

    public static ToolClient CreateTool(
        string root,
        RoslynSession session,
        BridgeOptions? options = null,
        SettingsMonitor? settings = null,
        TimeProvider? time = null
    )
    {
        settings ??= Monitor(options ?? new BridgeOptions { WorkspaceRoot = root });
        return new ToolClient(root, session, settings, time ?? TimeProvider.System);
    }

    public static WorkspaceSnapshot Snapshot(string root) =>
        new(
            new WorkspacePaths(root)
                .WatchedFiles(TestCt)
                .Succeeded()
                .ToDictionary(file => file.Path, file => file.Stamp),
            new Dictionary<WorkspaceFilePath, int>()
        );

    public static WorkspaceFilePath Resolved(string root, string file) =>
        new WorkspacePaths(root).Resolve(file).Succeeded();

    // Null for a success, so an assertion on the code fails when no error came back
    public static string? ErrorCode<T>(this Result<T> result) =>
        result is ToolError error ? error.Code : null;

    public static string? ErrorCode(this Result result) =>
        result is ToolError error ? error.Code : null;

    public static T Succeeded<T>(this Result<T> result)
    {
        if (result.IsError(out var error, out var value))
            Assert.Fail($"Expected a value, got the error {error.Code}: {error.Message}");

        return value;
    }

    public static RoslynLauncher FakeServer(Action<FakeRoslynServer>? configure = null) =>
        (_, _) =>
        {
            var server = new FakeRoslynServer();
            configure?.Invoke(server);
            return server;
        };

    public static LspRequest SymbolQuery() =>
        new() { Action = LspAction.Symbols, Query = "Greeter" };

    public static LspRequest ReferencesAt(int line, string file = "Source.cs") =>
        new()
        {
            Action = LspAction.References,
            File = file,
            Line = line,
            Character = 1,
        };

    public static JsonArray FiveReferences(string root) =>
        [
            .. Enumerable
                .Range(0, 5)
                .Select(line => LspLocationJson.Location(Path.Combine(root, "Found.cs"), line)),
        ];

    public static string ServerExecutable => Executable(RoslynLocator.SERVER_NAME);

    public static string Executable(string name) =>
        OperatingSystem.IsWindows() ? $"{name}.exe" : name;

    public static string CreateEmptyFile(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, string.Empty);
        return path;
    }

    public static string ResponseText(CallToolResult response)
    {
        response.StructuredContent.Should().BeNull();
        return response.Content.OfType<TextContentBlock>().Single().Text;
    }

    public static string? ErrorCode(CallToolResult response)
    {
        var text = ResponseText(response);
        if (!text.StartsWith("error ", StringComparison.Ordinal))
            return null;

        var end = text.IndexOfAny([' ', ':'], "error ".Length);
        return text["error ".Length..end];
    }

    public static async Task<string> WriteFileAsync(string root, string relativePath, string text)
    {
        var path = Path.Combine(root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, text, TestCt);
        return path;
    }

    public static async Task AssertFileTextAsync(string path, string expected)
    {
        var actual = await File.ReadAllTextAsync(path, TestCt);

        actual.Should().Be(expected, "file {0} should contain the expected text", path);
    }

    public static JsonElement Element(this JsonNode node) =>
        JsonSerializer.SerializeToElement(node);

    public static JsonObject WorkspaceChanges(string path, params JsonObject[] edits) =>
        new()
        {
            ["changes"] = new JsonObject { [new Uri(path).AbsoluteUri] = new JsonArray(edits) },
        };

    public static JsonObject DocumentChanges(params JsonObject[] operations) =>
        new() { ["documentChanges"] = new JsonArray(operations) };

    public static JsonObject DocumentEdit(string path, int? version, params JsonObject[] edits) =>
        new()
        {
            ["textDocument"] = new JsonObject
            {
                ["uri"] = new Uri(path).AbsoluteUri,
                ["version"] = version,
            },
            ["edits"] = new JsonArray(edits),
        };

    public static JsonObject CreateFile(string path) =>
        new() { ["kind"] = "create", ["uri"] = new Uri(path).AbsoluteUri };

    public static JsonObject RenameFile(string source, string destination) =>
        new()
        {
            ["kind"] = "rename",
            ["oldUri"] = new Uri(source).AbsoluteUri,
            ["newUri"] = new Uri(destination).AbsoluteUri,
        };

    public static JsonObject DeleteFile(string path) =>
        new() { ["kind"] = "delete", ["uri"] = new Uri(path).AbsoluteUri };

    public static JsonObject TextEdit(
        int startLine,
        int startCharacter,
        int endLine,
        int endCharacter,
        string text
    ) =>
        new()
        {
            ["range"] = LspLocationJson.Range(startLine, startCharacter, endLine, endCharacter),
            ["newText"] = text,
        };
}
