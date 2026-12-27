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

    [Fact]
    public async Task ImpactExcludesOwnImplementationBeforePagingAsync()
    {
        var baseFile = await WriteFileAsync(
            Root,
            "Base.cs",
            "class Base { public virtual void Go() {} }\n"
        );
        var implA = await WriteFileAsync(
            Root,
            "ImplA.cs",
            "class ImplA : Base { public override void Go() {} }\n"
        );
        var implB = await WriteFileAsync(
            Root,
            "ImplB.cs",
            "class ImplB : Base { public override void Go() {} }\n"
        );
        await using var session = CreateSession(
            Root,
            FakeServer(server =>
                server.Handle = (method, _) =>
                    Task.FromResult<JsonNode?>(
                        method switch
                        {
                            LspMethods.TEXT_DOCUMENT_IMPLEMENTATION => new JsonArray(
                                Location(baseFile, 0, 0),
                                Location(implA, 0, 0),
                                Location(implB, 0, 0)
                            ),
                            _ => new JsonArray(),
                        }
                    )
            )
        );
        using var tool = CreateTool(session);
        var request = new LspRequest
        {
            Action = LspAction.Impact,
            File = "Base.cs",
            Line = 1,
            Character = 1,
            Limit = 1,
        };

        var first = ResponseText(await tool.ExecuteAsync(request, TestCt));
        var second = ResponseText(await tool.ExecuteAsync(request with { Offset = 1 }, TestCt));

        first
            .Should()
            .Contain(
                "## implementation\nImplA.cs 1:1\ntruncated: 2 locations in total, next offset: 1."
            )
            .And.NotContain("offset past the end");
        second.Should().Contain("## implementation\nImplB.cs 1:1").And.NotContain("truncated:");
    }

    [Fact]
    public async Task SourceOnSingleLineDeclarationSelectsTheInnermostDeclarationAsync()
    {
        await WriteFileAsync(Root, "SingleLine.cs", "struct P { public int X; }\n");
        var field = new JsonObject
        {
            ["name"] = "X",
            ["kind"] = (int)LspSymbolKind.Field,
            ["range"] = Range(0, 11),
            ["selectionRange"] = Range(0, 22),
        };
        var type = new JsonObject
        {
            ["name"] = "P",
            ["kind"] = (int)LspSymbolKind.Struct,
            ["range"] = Range(0, 0),
            ["selectionRange"] = Range(0, 7),
            ["children"] = new JsonArray(field),
        };
        await using var session = CreateSession(
            Root,
            FakeServer(server =>
                server.Handle = (method, _) =>
                    Task.FromResult<JsonNode?>(
                        method is LspMethods.TEXT_DOCUMENT_DOCUMENT_SYMBOL
                            ? new JsonArray(type.DeepClone())
                            : null
                    )
            )
        );
        using var tool = CreateTool(session);

        var response = await tool.ExecuteAsync(
            new LspRequest
            {
                Action = LspAction.Source,
                File = "SingleLine.cs",
                Line = 1,
            },
            TestCt
        );
        var members = await tool.ExecuteAsync(
            new LspRequest
            {
                Action = LspAction.Members,
                File = "SingleLine.cs",
                Line = 1,
            },
            TestCt
        );

        ResponseText(response).Should().Contain("field P.X");
        ResponseText(members).Should().Contain("struct P\nSingleLine.cs\n  1:23 field X");
    }

    [Fact]
    public async Task InheritedMembersResolveSingleLineBaseClassToTheTypeAsync()
    {
        var file = await WriteFileAsync(
            Root,
            "Hierarchy.cs",
            "class Base { public int Value => 1; }\nclass Derived : Base { }\n"
        );
        var valueMember = new JsonObject
        {
            ["name"] = "Value",
            ["kind"] = (int)LspSymbolKind.Property,
            ["range"] = Range(0, 13),
            ["selectionRange"] = Range(0, 24),
        };
        var baseType = new JsonObject
        {
            ["name"] = "Base",
            ["kind"] = (int)LspSymbolKind.Class,
            ["range"] = Range(0, 0),
            ["selectionRange"] = Range(0, 6),
            ["children"] = new JsonArray(valueMember),
        };
        var derivedType = new JsonObject
        {
            ["name"] = "Derived",
            ["kind"] = (int)LspSymbolKind.Class,
            ["range"] = Range(1, 0),
            ["selectionRange"] = Range(1, 6),
        };
        var baseHierarchyItem = new JsonObject
        {
            ["name"] = "Base",
            ["kind"] = (int)LspSymbolKind.Class,
            ["uri"] = new Uri(file).AbsoluteUri,
            ["range"] = Range(0, 0),
            ["selectionRange"] = Range(0, 6),
        };
        var derivedHierarchyItem = new JsonObject
        {
            ["name"] = "Derived",
            ["kind"] = (int)LspSymbolKind.Class,
            ["uri"] = new Uri(file).AbsoluteUri,
            ["range"] = Range(1, 0),
            ["selectionRange"] = Range(1, 6),
        };
        await using var session = CreateSession(
            Root,
            FakeServer(server =>
                server.Handle = (method, parameters) =>
                    Task.FromResult<JsonNode?>(
                        method switch
                        {
                            LspMethods.WORKSPACE_SYMBOL => new JsonArray(
                                WorkspaceSymbol("Base", file, (int)LspSymbolKind.Class, 0, 6),
                                WorkspaceSymbol("Derived", file, (int)LspSymbolKind.Class, 1, 6)
                            ),
                            LspMethods.TEXT_DOCUMENT_DOCUMENT_SYMBOL => new JsonArray(
                                baseType.DeepClone(),
                                derivedType.DeepClone()
                            ),
                            LspMethods.TEXT_DOCUMENT_PREPARE_TYPE_HIERARCHY => new JsonArray(
                                derivedHierarchyItem.DeepClone()
                            ),
                            LspMethods.TYPE_HIERARCHY_SUPERTYPES => string.Equals(
                                parameters!["item"]!["name"]!.GetValue<string>(),
                                "Derived",
                                StringComparison.Ordinal
                            )
                                ? new JsonArray(baseHierarchyItem.DeepClone())
                                : new JsonArray(),
                            _ => null,
                        }
                    )
            )
        );
        using var tool = CreateTool(session);

        var response = await tool.ExecuteAsync(
            new LspRequest
            {
                Action = LspAction.Members,
                Symbol = "Derived",
                Inherited = true,
            },
            TestCt
        );

        ResponseText(response)
            .Should()
            .Contain("inherited from Base\nHierarchy.cs\n  1:25 property Value");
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
