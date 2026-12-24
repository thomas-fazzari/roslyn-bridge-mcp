// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using ModelContextProtocol.Protocol;
using RoslynBridge.Contracts;
using RoslynBridge.Lsp;
using RoslynBridge.Lsp.Protocol;
using RoslynBridge.Settings;
using static RoslynBridge.Tests.Fakes.LspLocationJson;
using static RoslynBridge.Tests.Fakes.LspSymbolJson;
using static RoslynBridge.Tests.Unit.TestHelpers;

namespace RoslynBridge.Tests.Unit.Features.Navigate;

public sealed class NavigateToolTests : TempWorkspaceTests
{
    private const string SOURCE_TEXT = "class A {}\nclass B {}\nclass C {}\nclass D {}\n";
    private const string HOVER_MARKDOWN = "```csharp\nvoid Greet()\n```";

    [Fact]
    public async Task OffsetReadsTheNextPageAndTheTruncationNamesTheNextOffsetAsync()
    {
        await WriteFileAsync(Root, SOURCE_FILE, SOURCE_TEXT);
        await using var session = CreateSession(
            Root,
            FakeServer(server =>
                server.Handle = (_, _) => Task.FromResult<JsonNode?>(FiveReferences())
            )
        );
        using var tool = CreateTool(session);
        var request = ReferencesAt(1) with { Limit = 2 };

        var first = await tool.ExecuteAsync(request, TestCt);
        var second = await tool.ExecuteAsync(request with { Offset = 2 }, TestCt);
        var last = await tool.ExecuteAsync(request with { Offset = 4 }, TestCt);
        var past = await tool.ExecuteAsync(request with { Offset = 9 }, TestCt);

        ResponseText(first)
            .Should()
            .StartWith("Found.cs 1:1 2:1\ntruncated: 5 locations in total, next offset: 2.");
        ResponseText(second)
            .Should()
            .StartWith("Found.cs 3:1 4:1\ntruncated: 5 locations in total, next offset: 4.");
        ResponseText(last).Should().Be("Found.cs 5:1");
        ResponseText(past).Should().Be("offset past the end: 5 locations in total");
    }

    [Fact]
    public async Task ConstructorsHaveTheConstructorKindInSymbolsMembersAndSourceAsync()
    {
        var box = await WriteFileAsync(
            Root,
            "Box.cs",
            """
            class Box
            {
                public Box(int value) {}
            }
            """
        );
        var constructor = WorkspaceSymbol(
            "Box",
            box,
            (int)LspSymbolKind.Method,
            METHOD_LINE,
            METHOD_CHARACTER
        );
        constructor["containerName"] = "in Box (project App)";
        await using var session = CreateSession(
            Root,
            FakeServer(server =>
                server.Handle = (method, _) =>
                    Task.FromResult<JsonNode?>(
                        method switch
                        {
                            LspMethods.WORKSPACE_SYMBOL => new JsonArray(
                                WorkspaceSymbol("Box", box),
                                constructor.DeepClone()
                            ),
                            LspMethods.TEXT_DOCUMENT_DOCUMENT_SYMBOL => new JsonArray(
                                DocumentSymbol("Box", DocumentMethod("Box(int)"))
                            ),
                            _ => null,
                        }
                    )
            )
        );
        using var tool = CreateTool(session);

        var document = await tool.ExecuteAsync(
            new LspRequest { Action = LspAction.Symbols, File = "Box.cs" },
            TestCt
        );
        var workspace = await tool.ExecuteAsync(
            new LspRequest { Action = LspAction.Symbols, Query = "Box" },
            TestCt
        );
        var members = await tool.ExecuteAsync(
            new LspRequest { Action = LspAction.Members, Symbol = "Box" },
            TestCt
        );
        var source = await tool.ExecuteAsync(
            new LspRequest { Action = LspAction.Source, Symbol = "Box.Box(int)" },
            TestCt
        );

        ResponseText(document).Should().Contain(" constructor Box(int)");
        ResponseText(workspace).Should().Contain("Box.cs:3:12 constructor Box in Box");
        ResponseText(members).Should().Contain(" constructor Box(int)");
        ResponseText(source).Should().Contain(" constructor Box.Box(int)");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HoverReducesItsContentsToTextAsync(bool markup)
    {
        await WriteFileAsync(Root, SOURCE_FILE, SOURCE_TEXT);
        await using var session = CreateSession(
            Root,
            FakeServer(server =>
                server.HoverContents = markup
                    ? new JsonObject
                    {
                        ["kind"] = "markdown",
                        ["value"] = HOVER_MARKDOWN + "\n  \n",
                    }
                    : new JsonArray(HOVER_MARKDOWN)
            )
        );
        using var tool = CreateTool(session);

        var response = await tool.ExecuteAsync(
            new LspRequest
            {
                Action = LspAction.Hover,
                File = SOURCE_FILE,
                Line = 1,
                Character = 1,
            },
            TestCt
        );

        ResponseText(response).Should().Be(HOVER_MARKDOWN);
    }

    [Fact]
    public async Task DefinitionAnswersTheSameForNoResultAndAnEmptyListAsync()
    {
        await WriteFileAsync(Root, SOURCE_FILE, SOURCE_TEXT);

        var none = await DefinitionAnsweredWithAsync(definitions: null);
        var empty = await DefinitionAnsweredWithAsync(new JsonArray());

        ResponseText(empty).Should().Be(ResponseText(none));
    }

    private async Task<CallToolResult> DefinitionAnsweredWithAsync(JsonNode? definitions)
    {
        await using var session = CreateSession(
            Root,
            FakeServer(server =>
                server.Handle = (method, _) =>
                    Task.FromResult(
                        method is LspMethods.TEXT_DOCUMENT_DEFINITION
                            ? definitions?.DeepClone()
                            : null
                    )
            )
        );
        using var tool = CreateTool(session);
        return await tool.ExecuteAsync(
            new LspRequest
            {
                Action = LspAction.Definition,
                File = SOURCE_FILE,
                Line = 1,
                Character = 1,
            },
            TestCt
        );
    }

    private static LspRequest ReferencesAt(int line) =>
        new()
        {
            Action = LspAction.References,
            File = SOURCE_FILE,
            Line = line,
            Character = 1,
        };

    private JsonArray FiveReferences() =>
        [.. Enumerable.Range(0, 5).Select(line => Location(Path.Combine(Root, "Found.cs"), line))];

    private ToolClient CreateTool(RoslynSession session, BridgeOptions? options = null) =>
        TestHelpers.CreateTool(Root, session, options);
}
