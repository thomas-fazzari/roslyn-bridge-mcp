// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;
using RoslynBridge.Lsp;
using RoslynBridge.Settings;
using RoslynBridge.Tests.Assertions;
using static RoslynBridge.Tests.Fakes.LspLocationJson;
using static RoslynBridge.Tests.Unit.TestHelpers;

namespace RoslynBridge.Tests.Unit.Features.Symbols;

public sealed class SymbolsToolTests : TempWorkspaceTests
{
    [Fact]
    public async Task NegativeOffsetIsRejectedAsAnInvalidRequestAsync()
    {
        await using var session = CreateSession(Root, FakeServer());
        using var tool = CreateTool(session);

        var response = await tool.ExecuteAsync(SymbolQuery() with { Offset = -1 }, TestCt);

        response.Should().BeError(ErrorCodes.INVALID_REQUEST);
    }

    [Fact]
    public async Task WorkspaceSymbolsOfTheSameRankAreOrderedByLocationAsync()
    {
        await using var session = CreateSession(
            Root,
            FakeServer(server =>
                server.Handle = (_, _) =>
                    Task.FromResult<JsonNode?>(
                        new JsonArray(
                            GreeterSymbol("Z.cs", 0),
                            GreeterSymbol("A.cs", 2),
                            GreeterSymbol("A.cs", 0)
                        )
                    )
            )
        );
        using var tool = CreateTool(session);

        var response = await tool.ExecuteAsync(SymbolQuery(), TestCt);

        ResponseText(response)
            .Split('\n')
            .Should()
            .Equal("A.cs:1:1 class Greeter", "A.cs:3:1 class Greeter", "Z.cs:1:1 class Greeter");
    }

    [Theory]
    [InlineData("Calculator.cs", true)]
    [InlineData("Math/Calculator.cs", true)]
    [InlineData("ator.cs", false)]
    public async Task FileNameResolvesOnlyAtWholePathSegmentsAsync(string file, bool resolves)
    {
        await WriteFileAsync(Root, "src/Math/Calculator.cs", "class Calculator {}");
        await using var session = CreateSession(Root, FakeServer());
        using var tool = CreateTool(session);

        var response = await tool.ExecuteAsync(
            new LspRequest { Action = LspAction.Symbols, File = file },
            TestCt
        );

        if (resolves)
        {
            ResponseText(response)
                .Split('\n')[0]
                .Should()
                .Be(ResultText.RESOLVED_FILE_PREFIX + "src/Math/Calculator.cs");
            return;
        }

        response.Should().BeError(ErrorCodes.INVALID_REQUEST);
    }

    [Fact]
    public async Task FileNameThatMatchesSeveralFilesIsAmbiguousAsync()
    {
        await WriteFileAsync(Root, "A/Calculator.cs", "class A {}");
        await WriteFileAsync(Root, "B/Calculator.cs", "class B {}");
        await using var session = CreateSession(Root, FakeServer());
        using var tool = CreateTool(session);

        var response = await tool.ExecuteAsync(
            new LspRequest { Action = LspAction.Symbols, File = "Calculator.cs" },
            TestCt
        );

        response.Should().BeError(ErrorCodes.AMBIGUOUS_FILE);
        ResponseText(response).Should().Contain("A/Calculator.cs").And.Contain("B/Calculator.cs");
    }

    private JsonObject GreeterSymbol(string file, int line) =>
        new()
        {
            ["name"] = "Greeter",
            ["kind"] = 5,
            ["location"] = Location(Path.Combine(Root, file), line),
        };

    private ToolClient CreateTool(RoslynSession session, BridgeOptions? options = null) =>
        TestHelpers.CreateTool(Root, session, options);
}
