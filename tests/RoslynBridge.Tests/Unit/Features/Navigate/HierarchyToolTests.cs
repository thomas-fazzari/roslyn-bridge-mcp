// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;
using RoslynBridge.Lsp;
using RoslynBridge.Lsp.Protocol;
using RoslynBridge.Settings;
using RoslynBridge.Tests.Assertions;
using static RoslynBridge.Tests.Fakes.LspLocationJson;
using static RoslynBridge.Tests.Fakes.LspSymbolJson;
using static RoslynBridge.Tests.Unit.TestHelpers;

namespace RoslynBridge.Tests.Unit.Features.Navigate;

public sealed class HierarchyToolTests : TempWorkspaceTests
{
    private const string SOURCE_TEXT = "class A {}\nclass B {}\nclass C {}\nclass D {}\n";

    [Fact]
    public async Task CalleesListConstructorsWithTheConstructorKindAsync()
    {
        await WriteFileAsync(Root, SOURCE_FILE, SOURCE_TEXT);
        var box = await WriteFileAsync(Root, "Box.cs", "class Box\n{\n    public Box() {}\n}\n");
        var greeter = await WriteFileAsync(Root, "Greeter.cs", "class Greeter(string name);\n");
        await using var session = CreateSession(
            Root,
            FakeServer(server =>
                server.Handle = (method, parameters) =>
                    Task.FromResult<JsonNode?>(
                        method switch
                        {
                            LspMethods.TEXT_DOCUMENT_PREPARE_CALL_HIERARCHY => PreparedItem(),
                            LspMethods.CALL_HIERARCHY_OUTGOING_CALLS => new JsonArray(
                                OutgoingCall("Box.Box()", box, METHOD_LINE, METHOD_CHARACTER),
                                OutgoingCall("Greeter.Greeter(string)", greeter, 0, 6)
                            ),
                            LspMethods.TEXT_DOCUMENT_DOCUMENT_SYMBOL => parameters![
                                "textDocument"
                            ]!["uri"]!
                                .GetValue<string>()
                                .EndsWith("Box.cs", StringComparison.Ordinal)
                                ? new JsonArray(DocumentSymbol("Box", DocumentMethod("Box()")))
                                : new JsonArray(DocumentSymbol("Greeter")),
                            _ => null,
                        }
                    )
            )
        );
        using var tool = CreateTool(session);

        var response = await tool.ExecuteAsync(
            new LspRequest
            {
                Action = LspAction.Callees,
                File = SOURCE_FILE,
                Line = 1,
                Character = 1,
            },
            TestCt
        );

        ResultLines
            .Lines(ResponseText(response))
            .Should()
            .Equal(
                "Box.cs:3:12 constructor Box.Box()",
                "Greeter.cs:1:7 constructor Greeter",
                "compiler-inserted calls not included"
            );
    }

    [Theory]
    [InlineData("callers", 3)]
    [InlineData("callees", 2)]
    [InlineData("supertypes", 1)]
    [InlineData("subtypes", 1)]
    public async Task EmptyHierarchyResultNamesWhatIsMissingAsync(string action, int lineCount)
    {
        await WriteFileAsync(Root, SOURCE_FILE, SOURCE_TEXT);
        await using var session = CreateSession(
            Root,
            FakeServer(server =>
                server.Handle = (method, _) =>
                    Task.FromResult<JsonNode?>(
                        method
                            is LspMethods.TEXT_DOCUMENT_PREPARE_CALL_HIERARCHY
                                or LspMethods.TEXT_DOCUMENT_PREPARE_TYPE_HIERARCHY
                            ? PreparedItem()
                            : null
                    )
            )
        );
        using var tool = CreateTool(session);

        var response = await tool.ExecuteAsync(
            new LspRequest
            {
                Action = Enum.Parse<LspAction>(action, ignoreCase: true),
                File = SOURCE_FILE,
                Line = 1,
                Character = 1,
            },
            TestCt
        );

        var lines = ResultLines.Lines(ResponseText(response));
        lines[0].Should().Be($"no {action}");
        lines.Should().HaveCount(lineCount);
    }

    [Fact]
    public async Task HierarchyWithoutAPreparedItemReportsNoSymbolsAsync()
    {
        await WriteFileAsync(Root, SOURCE_FILE, SOURCE_TEXT);
        await using var session = CreateSession(Root, FakeServer());
        using var tool = CreateTool(session);

        var response = await tool.ExecuteAsync(
            new LspRequest
            {
                Action = LspAction.Callers,
                File = SOURCE_FILE,
                Line = 1,
                Character = 1,
            },
            TestCt
        );

        ResponseText(response).Should().Be("no symbols");
    }

    private static JsonArray PreparedItem() =>
        [new JsonObject { ["name"] = "A.Run()", ["kind"] = (int)LspSymbolKind.Method }];

    private static JsonObject OutgoingCall(string name, string path, int line, int character) =>
        new()
        {
            ["to"] = new JsonObject
            {
                ["name"] = name,
                ["kind"] = (int)LspSymbolKind.Method,
                ["uri"] = new Uri(path).AbsoluteUri,
                ["selectionRange"] = Range(line, character),
            },
            ["fromRanges"] = new JsonArray(),
        };

    private ToolClient CreateTool(RoslynSession session, BridgeOptions? options = null) =>
        TestHelpers.CreateTool(Root, session, options);
}
