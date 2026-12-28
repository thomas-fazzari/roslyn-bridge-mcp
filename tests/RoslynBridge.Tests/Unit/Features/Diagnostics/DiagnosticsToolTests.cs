// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;
using RoslynBridge.Lsp;
using RoslynBridge.Lsp.Protocol;
using RoslynBridge.Settings;
using RoslynBridge.Tests.Assertions;
using RoslynBridge.Tests.Fakes;
using static RoslynBridge.Tests.Fakes.LspLocationJson;
using static RoslynBridge.Tests.Unit.TestHelpers;

namespace RoslynBridge.Tests.Unit.Features.Diagnostics;

public sealed class DiagnosticsToolTests : TempWorkspaceTests
{
    private const int ERROR = (int)DiagnosticSeverity.Error;
    private const int WARNING = (int)DiagnosticSeverity.Warning;
    private const int HINT = (int)DiagnosticSeverity.Hint;
    private const string REPORTED_CODE = "CS0168";

    [Fact]
    public async Task DiagnosticWithoutARangeIsReportedAsInvalidLspDataAsync()
    {
        await WriteFileAsync(Root, "A.cs", "class A {}");
        await using var session = CreateSession(
            Root,
            FakeServer(server =>
                server.Handle = (_, _) =>
                    Task.FromResult<JsonNode?>(
                        FakeDiagnosticServer.FullReport([new JsonObject { ["message"] = "Broken" }])
                    )
            )
        );
        using var tool = CreateTool(Root, session);

        var response = await tool.ExecuteAsync(
            new LspRequest { Action = LspAction.Diagnostics, File = "A.cs" },
            TestCt
        );

        response.Should().BeError(ErrorCodes.LSP);
    }

    [Theory]
    [InlineData("{A,B}.cs")]
    [InlineData("{A.cs,Sub/*.cs}")]
    public async Task DiagnosticsExpandBraceAlternativesAsync(string file)
    {
        await WriteFileAsync(Root, "A.cs", "class A {}");
        await WriteFileAsync(Root, "B.cs", "class B {}");
        await WriteFileAsync(Root, "Sub/B.cs", "class C {}");
        await WriteFileAsync(Root, "Other.cs", "class D {}");
        await using var session = CreateSession(
            Root,
            FakeServer(server =>
                server.Handle = (_, _) =>
                    Task.FromResult<JsonNode?>(FakeDiagnosticServer.FullReport([]))
            )
        );
        using var tool = CreateTool(Root, session);

        var response = await tool.ExecuteAsync(
            new LspRequest { Action = LspAction.Diagnostics, File = file },
            TestCt
        );

        ResponseText(response).Should().StartWith("2 files checked");
    }

    [Theory]
    [InlineData("{a,b}", 12)]
    [InlineData("{a}", 40)]
    public async Task DiagnosticsRejectsExcessiveBraceExpansionAsync(string group, int count)
    {
        await WriteFileAsync(Root, "A.cs", "class A {}");
        await using var session = CreateSession(Root, FakeServer());
        using var tool = CreateTool(Root, session);
        var pattern = string.Concat(Enumerable.Repeat(group, count)) + "*.cs";

        var response = await tool.ExecuteAsync(
            new LspRequest { Action = LspAction.Diagnostics, File = pattern },
            TestCt
        );

        response.Should().BeError(ErrorCodes.INVALID_REQUEST);
    }

    [Fact]
    public async Task RepeatedDiagnosticsReuseTheReportThatRoslynKeepsUnchangedAsync()
    {
        await WriteFileAsync(Root, "A.cs", "class A {}");
        var sent = new ConcurrentQueue<string?>();
        await using var session = CreateSession(
            Root,
            FakeDiagnosticServer.WithResultIds(REPORTED_CODE, sent)
        );
        using var tool = CreateTool(Root, session);
        var request = new LspRequest { Action = LspAction.Diagnostics, File = "A.cs" };

        var first = ResponseText(await tool.ExecuteAsync(request, TestCt));
        var second = ResponseText(await tool.ExecuteAsync(request, TestCt));

        first.Should().Contain(REPORTED_CODE);
        second.Should().Be(first);
        sent.Should().Equal(null, FakeDiagnosticServer.RESULT_ID);
    }

    [Fact]
    public async Task UnchangedReportWithoutAPreviousOneIsNotACleanFileAsync()
    {
        await WriteFileAsync(Root, "A.cs", "class A {}");
        await using var session = CreateSession(
            Root,
            FakeServer(server =>
                server.Handle = (method, _) =>
                    Task.FromResult<JsonNode?>(
                        method is LspMethods.TEXT_DOCUMENT_DIAGNOSTIC
                            ? new JsonObject { ["kind"] = "unchanged", ["resultId"] = "unknown" }
                            : null
                    )
            )
        );
        using var tool = CreateTool(Root, session);

        var response = await tool.ExecuteAsync(
            new LspRequest { Action = LspAction.Diagnostics, File = "A.cs" },
            TestCt
        );

        response.Should().BeError(ErrorCodes.LSP);
    }

    [Fact]
    public async Task ReloadForgetsTheResultIdsOfTheStoppedServerAsync()
    {
        await WriteFileAsync(Root, "A.cs", "class A {}");
        var sent = new ConcurrentQueue<string?>();
        await using var session = CreateSession(
            Root,
            FakeDiagnosticServer.WithResultIds(REPORTED_CODE, sent)
        );
        using var tool = CreateTool(Root, session);
        var request = new LspRequest { Action = LspAction.Diagnostics, File = "A.cs" };

        await tool.ExecuteAsync(request, TestCt);
        await tool.ExecuteAsync(new LspRequest { Action = LspAction.Reload }, TestCt);
        var afterReload = ResponseText(await tool.ExecuteAsync(request, TestCt));

        afterReload.Should().Contain(REPORTED_CODE);
        sent.Should().Equal(null, null);
    }

    [Fact]
    public async Task DiagnosticsKeepOnlyTheRequestedIdsAndSayThatTheFilterAppliedAsync()
    {
        await WriteFileAsync(Root, "A.cs", "class A {}");
        await using var session = CreateSession(
            Root,
            DiagnosticServer(("A.cs", 0, 0, ERROR, "CS0246"), ("A.cs", 1, 0, WARNING, "CS8618"))
        );
        using var tool = CreateTool(Root, session);

        var filtered = await tool.ExecuteAsync(
            new LspRequest
            {
                Action = LspAction.Diagnostics,
                File = "A.cs",
                Ids = ["cs0246"],
            },
            TestCt
        );
        var unmatched = await tool.ExecuteAsync(
            new LspRequest
            {
                Action = LspAction.Diagnostics,
                File = "A.cs",
                Ids = ["CS9999"],
            },
            TestCt
        );

        ResponseText(filtered)
            .Split('\n')
            .Should()
            .Equal(
                "A.cs",
                "  1:1 error CS0246 Message CS0246",
                "1 file checked, 1 diagnostic in 1 file, filtered by ids"
            );
        ResponseText(unmatched).Should().Be("1 file checked, no diagnostics, filtered by ids");
    }

    [Fact]
    public async Task DiagnosticSummaryListsEachCodeByCountThenCodeAsync()
    {
        await WriteFileAsync(Root, "A.cs", "class A {}");
        await WriteFileAsync(Root, "B.cs", "class B {}");
        await using var session = CreateSession(
            Root,
            DiagnosticServer(
                ("A.cs", 0, 2, WARNING, "CS8618"),
                ("A.cs", 1, 0, ERROR, "CS0246"),
                ("A.cs", 3, 4, ERROR, "CS0246"),
                ("A.cs", 5, 0, WARNING, "CS0168"),
                ("B.cs", 0, 0, ERROR, "CS0246"),
                ("B.cs", 1, 1, WARNING, "CS0168"),
                ("B.cs", 2, 0, WARNING, "CS8618"),
                ("B.cs", 3, 0, WARNING, "IDE0051")
            )
        );
        using var tool = CreateTool(Root, session);
        var request = new LspRequest { Action = LspAction.Diagnostics, Summary = true };

        var full = await tool.ExecuteAsync(request, TestCt);
        var firstPage = await tool.ExecuteAsync(request with { Limit = 2 }, TestCt);
        var secondPage = await tool.ExecuteAsync(request with { Limit = 2, Offset = 2 }, TestCt);

        ResponseText(full)
            .Split('\n')
            .Should()
            .Equal(
                "CS0246 x3 error A.cs:2:1 Message CS0246",
                "CS0168 x2 warning A.cs:6:1 Message CS0168",
                "CS8618 x2 warning A.cs:1:3 Message CS8618",
                "IDE0051 x1 warning B.cs:4:1 Message IDE0051",
                "2 files checked, 8 diagnostics in 2 files"
            );
        ResponseText(firstPage)
            .Should()
            .StartWith(
                "CS0246 x3 error A.cs:2:1 Message CS0246\nCS0168 x2 warning A.cs:6:1 Message CS0168\n2 files checked, 8 diagnostics in 2 files\ntruncated: 4 codes in total, next offset: 2."
            );
        ResponseText(secondPage).Should().StartWith("CS8618 x2 ").And.NotContain("truncated:");
    }

    [Fact]
    public async Task DiagnosticOffsetCrossesFilesInPositionOrderAndKeepsTheTotalsAsync()
    {
        await WriteFileAsync(Root, "A.cs", "class A {}");
        await WriteFileAsync(Root, "B.cs", "class B {}");
        await using var session = CreateSession(
            Root,
            DiagnosticServer(
                ("A.cs", 4, 0, ERROR, "CS0001"),
                ("A.cs", 1, 0, ERROR, "CS0002"),
                ("B.cs", 0, 0, ERROR, "CS0003"),
                ("B.cs", 2, 0, ERROR, "CS0004")
            )
        );
        using var tool = CreateTool(Root, session);

        var response = await tool.ExecuteAsync(
            new LspRequest
            {
                Action = LspAction.Diagnostics,
                Limit = 2,
                Offset = 1,
            },
            TestCt
        );

        ResponseText(response)
            .Should()
            .StartWith(
                "A.cs\n  5:1 error CS0001 Message CS0001\nB.cs\n  1:1 error CS0003 Message CS0003\n2 files checked, 4 diagnostics in 2 files\ntruncated: 4 diagnostics in total, next offset: 3."
            );
    }

    [Fact]
    public async Task DiagnosticsUseTheProjectSeverityWhenTheCallGivesNoneAsync()
    {
        const string HINT_CODE = "IDE0005";
        await WriteFileAsync(Root, "A.cs", "class A {}");
        var options = new BridgeOptions
        {
            WorkspaceRoot = Root,
            DiagnosticsSeverity = DiagnosticSeverity.Hint,
        };
        await using var session = CreateSession(
            Root,
            DiagnosticServer(("A.cs", 0, 0, ERROR, "CS0246"), ("A.cs", 1, 0, HINT, HINT_CODE))
        );
        using var withProjectSeverity = CreateTool(Root, session, options);
        using var withBuiltInSeverity = CreateTool(
            Root,
            session,
            options with
            {
                DiagnosticsSeverity = null,
            }
        );

        var unset = new LspRequest { Action = LspAction.Diagnostics, File = "A.cs" };

        var projectDefault = await withProjectSeverity.ExecuteAsync(unset, TestCt);
        var explicitWarning = await withProjectSeverity.ExecuteAsync(
            unset with
            {
                Severity = DiagnosticSeverity.Warning,
            },
            TestCt
        );
        var builtInDefault = await withBuiltInSeverity.ExecuteAsync(unset, TestCt);

        ResponseText(projectDefault).Should().Contain(HINT_CODE);
        ResponseText(explicitWarning).Should().NotContain(HINT_CODE);
        ResponseText(builtInDefault).Should().NotContain(HINT_CODE);
    }

    // a diagnostic is its file, zero-based line and character, LSP severity and code
    private static RoslynLauncher DiagnosticServer(
        params (string File, int Line, int Character, int Severity, string Code)[] diagnostics
    ) =>
        FakeServer(server =>
            server.Handle = (method, parameters) =>
            {
                var items = new JsonArray();
                if (method is LspMethods.TEXT_DOCUMENT_DIAGNOSTIC)
                {
                    var uri = parameters!["textDocument"]!["uri"]!.GetValue<string>();
                    var file = Path.GetFileName(new Uri(uri).LocalPath);
                    foreach (
                        var diagnostic in diagnostics.Where(found =>
                            string.Equals(found.File, file, StringComparison.Ordinal)
                        )
                    )
                    {
                        items.Add(
                            new JsonObject
                            {
                                ["range"] = Range(diagnostic.Line, diagnostic.Character),
                                ["severity"] = diagnostic.Severity,
                                ["code"] = diagnostic.Code,
                                ["message"] = $"Message {diagnostic.Code}",
                            }
                        );
                    }
                }

                return Task.FromResult<JsonNode?>(FakeDiagnosticServer.FullReport(items));
            }
        );
}
