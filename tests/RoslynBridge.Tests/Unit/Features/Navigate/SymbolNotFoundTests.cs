// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using ModelContextProtocol.Protocol;
using RoslynBridge.Contracts;
using RoslynBridge.Lsp;
using RoslynBridge.Tests.Assertions;
using RoslynBridge.Tests.Fakes;
using static RoslynBridge.Tests.Fakes.LspSymbolJson;
using static RoslynBridge.Tests.Unit.TestHelpers;

namespace RoslynBridge.Tests.Unit.Features.Navigate;

public sealed class SymbolNotFoundTests : TempWorkspaceTests
{
    [Fact]
    public async Task KnownContainerWithoutTheMemberListsItsMembersBeforeTheOtherTypesAsync()
    {
        var manager = await WriteFileAsync(
            Root,
            "ISessionManager.cs",
            "interface ISessionManager {}\n"
        );
        var controller = await WriteFileAsync(Root, "Controller.cs", "class Controller {}\n");
        var server = FakeSymbolServer.With(
            workspace: new(StringComparer.Ordinal)
            {
                ["ReportPlaybackStart"] = [MethodSymbol("ReportPlaybackStart", controller)],
                ["ISessionManager"] = [WorkspaceSymbol("ISessionManager", manager)],
            },
            documents: new(StringComparer.Ordinal)
            {
                ["ISessionManager.cs"] =
                [
                    DocumentSymbol("ISessionManager", DocumentMethod("OnPlaybackStart()")),
                ],
                ["Controller.cs"] =
                [
                    DocumentSymbol("Controller", DocumentMethod("ReportPlaybackStart()")),
                ],
            }
        );

        var response = await CallAsync(server, "ISessionManager.ReportPlaybackStart");

        response.Should().BeError(ErrorCodes.SYMBOL_NOT_FOUND);
        ResultLines
            .CandidateNames(ResponseText(response))
            .Should()
            .Equal("ISessionManager.OnPlaybackStart()", "Controller.ReportPlaybackStart()");
    }

    [Fact]
    public async Task KnownContainerWithTheMemberUnderOtherParametersListsItsOverloadFirstAsync()
    {
        var calculator = await WriteFileAsync(Root, "Calculator.cs", "class Calculator {}\n");
        var other = await WriteFileAsync(Root, "Other.cs", "class Other {}\n");
        var server = FakeSymbolServer.With(
            workspace: new(StringComparer.Ordinal)
            {
                ["Add"] = [MethodSymbol("Add", other), MethodSymbol("Add", calculator)],
                ["Calculator"] = [WorkspaceSymbol("Calculator", calculator)],
            },
            documents: new(StringComparer.Ordinal)
            {
                ["Calculator.cs"] = [DocumentSymbol("Calculator", DocumentMethod("Add()"))],
                ["Other.cs"] = [DocumentSymbol("Other", DocumentMethod("Add()"))],
            }
        );

        var response = await CallAsync(server, "Calculator.Add(int)");

        response.Should().BeError(ErrorCodes.SYMBOL_NOT_FOUND);
        ResultLines
            .CandidateNames(ResponseText(response))
            .Should()
            .Equal("Calculator.Add()", "Other.Add()");
    }

    [Fact]
    public async Task UnknownSymbolListsSimilarSymbolsThatResolveWhenSentBackAsync()
    {
        var path = await WriteFileAsync(Root, "Calculator.cs", "class Calculator\n{\n}\n");
        await using var session = CreateSession(
            Root,
            FakeSymbolServer.With(
                workspace: new(StringComparer.Ordinal)
                {
                    ["Calculator"] = [WorkspaceSymbol("Calculator", path)],
                    ["Calculater"] =
                    [
                        WorkspaceSymbol("Calculator", path),
                        WorkspaceSymbol("Zebra", Path.Combine(Root, "Zebra.cs")),
                    ],
                },
                documents: new(StringComparer.Ordinal)
                {
                    ["Calculator.cs"] = [DocumentSymbol("Calculator")],
                }
            )
        );
        using var tool = CreateTool(Root, session);

        var unknown = await tool.ExecuteAsync(SourceOf("Calculater"), TestCt);

        unknown.Should().BeError(ErrorCodes.SYMBOL_NOT_FOUND);
        var candidate = ResponseText(unknown).Split('\n').Skip(1).Should().ContainSingle().Which;
        var name = candidate.Split(' ', 3)[2];
        var resolved = await tool.ExecuteAsync(SourceOf(name), TestCt);
        resolved.Should().BeSuccessful();
    }

    [Fact]
    public async Task UnknownSymbolStillReportsNotFoundWhenASimilarSymbolsFileIsGoneAsync()
    {
        var server = FakeSymbolServer.With(
            workspace: new(StringComparer.Ordinal)
            {
                ["Calculater"] = [WorkspaceSymbol("Calculator", Path.Combine(Root, "Gone.cs"))],
            }
        );

        var response = await CallAsync(server, SourceOf("Calculater"));

        response.Should().BeError(ErrorCodes.SYMBOL_NOT_FOUND);
        ResponseText(response).Split('\n').Should().ContainSingle();
    }

    [Fact]
    public async Task QualifiedNameWithAnUnknownContainerNamesSimilarTypesWithoutCandidatesAsync()
    {
        var path = await WriteFileAsync(Root, "Nopes.cs", "class Nopes\n{\n}\n");
        var server = FakeSymbolServer.With(
            workspace: new(StringComparer.Ordinal)
            {
                ["Missing"] = [MethodSymbol("MissingFile", path)],
                ["Nope"] = [WorkspaceSymbol("Nopes", path), MethodSymbol("Nope", path)],
            },
            documents: new(StringComparer.Ordinal)
            {
                ["Nopes.cs"] = [DocumentSymbol("Nopes", DocumentMethod("MissingFile()"))],
            }
        );

        var response = await CallAsync(server, ReferencesOf("Nope.Missing"));

        response.Should().BeError(ErrorCodes.SYMBOL_NOT_FOUND);
        ResultLines
            .Lines(ResponseText(response))
            .Should()
            .ContainSingle()
            .Which.Should()
            .Contain("Nopes")
            .And.NotContain("MissingFile");
    }

    [Fact]
    public async Task QualifiedNameWithAKnownContainerListsOnlyItsMembersAsync()
    {
        var calculator = await WriteFileAsync(Root, "Calculator.cs", "class Calculator {}\n");
        var other = await WriteFileAsync(Root, "Other.cs", "class Other {}\n");
        var server = FakeSymbolServer.With(
            workspace: new(StringComparer.Ordinal)
            {
                ["Missing"] = [MethodSymbol("MissingA", other)],
                ["Calculator"] = [WorkspaceSymbol("Calculator", calculator)],
            },
            documents: new(StringComparer.Ordinal)
            {
                ["Calculator.cs"] =
                [
                    DocumentSymbol("Calculator", DocumentMethod("MissingTotalValue()")),
                ],
                ["Other.cs"] = [DocumentSymbol("Other", DocumentMethod("MissingA()"))],
            }
        );

        var response = await CallAsync(server, ReferencesOf("Calculator.Missing"));

        response.Should().BeError(ErrorCodes.SYMBOL_NOT_FOUND);
        ResultLines
            .CandidateNames(ResponseText(response))
            .Should()
            .Equal("Calculator.MissingTotalValue()");
    }

    [Fact]
    public async Task QualifiedNameWithAKnownContainerAndNoSimilarMemberListsNoCandidatesAsync()
    {
        var calculator = await WriteFileAsync(Root, "Calculator.cs", "class Calculator {}\n");
        var server = FakeSymbolServer.With(
            workspace: new(StringComparer.Ordinal)
            {
                ["Calculator"] = [WorkspaceSymbol("Calculator", calculator)],
            },
            documents: new(StringComparer.Ordinal)
            {
                ["Calculator.cs"] = [DocumentSymbol("Calculator", DocumentMethod("Add()"))],
            }
        );

        var response = await CallAsync(server, ReferencesOf("Calculator.Missing"));

        response.Should().BeError(ErrorCodes.SYMBOL_NOT_FOUND);
        ResultLines.CandidateNames(ResponseText(response)).Should().BeEmpty();
    }

    [Fact]
    public async Task SimilarTypesDeclaredInSeveralFilesAreNamedOnceAsync()
    {
        var first = await WriteFileAsync(Root, "Nopes.One.cs", "partial class Nopes {}\n");
        var second = await WriteFileAsync(Root, "Nopes.Two.cs", "partial class Nopes {}\n");
        var part = DocumentSymbol("Nopes", DocumentMethod("MissingFile()"));
        var server = FakeSymbolServer.With(
            workspace: new(StringComparer.Ordinal)
            {
                ["Missing"] = [MethodSymbol("MissingFile", first)],
                ["Nope"] = [WorkspaceSymbol("Nopes", first), WorkspaceSymbol("Nopes", second)],
            },
            documents: new(StringComparer.Ordinal)
            {
                ["Nopes.One.cs"] = [part],
                ["Nopes.Two.cs"] = [part],
            }
        );

        var response = await CallAsync(server, ReferencesOf("Nope.Missing"));

        response.Should().BeError(ErrorCodes.SYMBOL_NOT_FOUND);
        ResultLines.CandidateNames(ResponseText(response)).Should().BeEmpty();
        ResponseText(response).Should().Contain("Nopes", Exactly.Once());
    }

    [Fact]
    public async Task QualifiedNameInANamespaceStillListsTheSimilarTypeAsync()
    {
        var path = await WriteFileAsync(Root, "Calculator.cs", "class Calculator {}\n");
        var server = FakeSymbolServer.With(
            workspace: new(StringComparer.Ordinal)
            {
                ["Calculater"] = [WorkspaceSymbol("Calculator", path)],
            },
            documents: new(StringComparer.Ordinal)
            {
                ["Calculator.cs"] = [DocumentNamespace("Sample", DocumentSymbol("Calculator"))],
            }
        );

        var response = await CallAsync(server, ReferencesOf("Sample.Calculater"));

        response.Should().BeError(ErrorCodes.SYMBOL_NOT_FOUND);
        ResultLines.CandidateNames(ResponseText(response)).Should().Equal("Sample.Calculator");
    }

    private Task<CallToolResult> CallAsync(RoslynLauncher server, string symbol) =>
        CallAsync(server, ReferencesOf(symbol));

    private async Task<CallToolResult> CallAsync(RoslynLauncher server, LspRequest request)
    {
        await using var session = CreateSession(Root, server);
        using var tool = CreateTool(Root, session);
        return await tool.ExecuteAsync(request, TestCt);
    }

    private static LspRequest ReferencesOf(string symbol) =>
        new() { Action = LspAction.References, Symbol = symbol };

    private static LspRequest SourceOf(string symbol) =>
        new() { Action = LspAction.Source, Symbol = symbol };
}
