// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Features.BulkNavigate;
using RoslynBridge.Lsp;
using RoslynBridge.Lsp.Protocol;
using RoslynBridge.Requests;
using RoslynBridge.Results;
using RoslynBridge.Settings;
using RoslynBridge.Tests.Assertions;
using StreamJsonRpc;
using static RoslynBridge.Tests.Fakes.LspLocationJson;
using static RoslynBridge.Tests.Unit.TestHelpers;

namespace RoslynBridge.Tests.Unit.Tools;

public sealed class BulkNavigateToolTests : TempWorkspaceTests
{
    private const string SOURCE_TEXT = "class A {}\nclass B {}\nclass C {}\nclass D {}\n";

    [Fact]
    public async Task BulkAppliesItsOffsetToEveryQueryAsync()
    {
        await WriteFileAsync(Root, SOURCE_FILE, SOURCE_TEXT);
        await using var session = CreateSession(
            Root,
            FakeServer(server =>
                server.Handle = (_, _) => Task.FromResult<JsonNode?>(FiveReferences())
            )
        );
        using var tool = CreateTool(session);

        var response = await tool.ExecuteAsync(
            Bulk(ReferencesAt(1), ReferencesAt(2)) with
            {
                Limit = 1,
                Offset = 3,
            },
            TestCt
        );

        ResponseText(response)
            .Should()
            .Contain(
                "## 1 references Source.cs:1:1\nFound.cs 4:1\ntruncated: 5 locations in total, next offset: 4."
            )
            .And.Contain(
                "## 2 references Source.cs:2:1\nFound.cs 4:1\ntruncated: 5 locations in total, next offset: 4."
            );
    }

    [Fact(Timeout = 30_000)]
    public async Task BulkReportsEachQueryInRequestOrderAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await WriteFileAsync(Root, SOURCE_FILE, SOURCE_TEXT);
        var othersAnswered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var answered = 0;
        await using var session = CreateSession(
            Root,
            FakeServer(server =>
                server.Handle = async (_, parameters) =>
                {
                    var line = LineOf(parameters);
                    // The first query finishes last, so the order cannot be the order of completion
                    if (line == 1)
                    {
                        await othersAnswered.Task;
                    }
                    else if (Interlocked.Increment(ref answered) == 2)
                    {
                        othersAnswered.SetResult();
                    }

                    return Found(string.Create(CultureInfo.InvariantCulture, $"Found{line}.cs"));
                }
            )
        );
        using var tool = CreateTool(session);

        var response = await tool.ExecuteAsync(
            Bulk(ReferencesAt(1), ReferencesAt(2), ReferencesAt(3)),
            cancellationToken
        );

        ResponseText(response)
            .Should()
            .Be(
                "## 1 references Source.cs:1:1\nFound1.cs 1:1\n"
                    + "## 2 references Source.cs:2:1\nFound2.cs 1:1\n"
                    + "## 3 references Source.cs:3:1\nFound3.cs 1:1"
            );
    }

    [Fact]
    public async Task BulkReportsAFailedQueryInItsSectionAndRunsTheOthersAsync()
    {
        await WriteFileAsync(Root, SOURCE_FILE, SOURCE_TEXT);
        await using var session = CreateSession(
            Root,
            FakeServer(server =>
                server.Handle = (_, parameters) =>
                    Task.FromResult<JsonNode?>(
                        parameters?["position"] is null ? null : Found("Found.cs")
                    )
            )
        );
        using var tool = CreateTool(session);

        var response = await tool.ExecuteAsync(
            Bulk(
                ReferencesAt(1),
                new LspRequest { Action = LspAction.References, Symbol = "Missing" },
                ReferencesAt(3)
            ),
            TestCt
        );

        response.Should().BeSuccessful();
        var sections = ResponseText(response).Split("\n## ");
        sections.Should().HaveCount(3);
        sections[0].Should().EndWith("Found.cs 1:1");
        sections[1]
            .Should()
            .StartWith($"2 references Missing\nerror {ErrorCodes.SYMBOL_NOT_FOUND}:");
        sections[2].Should().EndWith("Found.cs 1:1");
    }

    [Fact]
    public async Task BulkShowsTheRpcCodeOfAFailedRoslynRequestInItsSectionAsync()
    {
        const int HANDLER_FAILURE_CODE = -32603;
        await WriteFileAsync(Root, SOURCE_FILE, SOURCE_TEXT);
        await using var session = CreateSession(
            Root,
            FakeServer(server =>
                server.Handle = (method, parameters) =>
                    method is LspMethods.TEXT_DOCUMENT_REFERENCES && LineOf(parameters) == 2
                        ? throw new LocalRpcException("Roslyn failed.")
                        {
                            ErrorCode = HANDLER_FAILURE_CODE,
                        }
                        : Task.FromResult<JsonNode?>(Found("Found.cs"))
            )
        );
        using var tool = CreateTool(session);

        var response = await tool.ExecuteAsync(Bulk(ReferencesAt(1), ReferencesAt(2)), TestCt);

        ResponseText(response)
            .Should()
            .Contain(
                $"## 2 references Source.cs:2:1\nerror {ErrorCodes.LSP} (LSP {HANDLER_FAILURE_CODE}): Roslyn failed."
            );
    }

    [Fact]
    public async Task BulkResolvesASymbolOnceForEveryQueryThatNamesItAsync()
    {
        var symbolRequests = 0;
        await using var session = CreateSession(
            Root,
            FakeServer(server =>
                server.Handle = (method, _) =>
                {
                    if (method is LspMethods.WORKSPACE_SYMBOL)
                        Interlocked.Increment(ref symbolRequests);

                    return Task.FromResult<JsonNode?>(null);
                }
            )
        );
        using var tool = CreateTool(session);

        var response = await tool.ExecuteAsync(
            Bulk(
                new LspRequest { Action = LspAction.References, Symbol = "Missing" },
                new LspRequest { Action = LspAction.Callers, Symbol = "Missing" }
            ),
            TestCt
        );

        var sections = ResponseText(response).Split("\n## ");
        sections
            .Should()
            .HaveCount(2)
            .And.AllSatisfy(section =>
                section.Should().Contain($"error {ErrorCodes.SYMBOL_NOT_FOUND}:")
            );
        symbolRequests.Should().Be(1);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(BulkNavigateRequest.MAXIMUM_QUERIES + 1)]
    public async Task BulkRejectsAnEmptyOrOversizedBatchAsync(int count)
    {
        await using var session = CreateSession(Root, FakeServer());
        using var tool = CreateTool(session);

        var response = await tool.ExecuteAsync(
            Bulk([.. Enumerable.Repeat(ReferencesAt(1), count)]),
            TestCt
        );

        response.Should().BeError(ErrorCodes.INVALID_REQUEST);
    }

    [Fact]
    public async Task BulkOmitsTheSectionsThatDoNotFitAndListsTheirSizesAsync()
    {
        await WriteFileAsync(Root, SOURCE_FILE, SOURCE_TEXT);
        await using var session = CreateSession(
            Root,
            FakeServer(server =>
                server.Handle = (_, parameters) =>
                    Task.FromResult<JsonNode?>(
                        LineOf(parameters) switch
                        {
                            3 => Found("Small.cs"),
                            4 => new JsonArray(),
                            _ => LargeFound(),
                        }
                    )
            )
        );
        using var tool = CreateTool(session);

        var response = await tool.ExecuteAsync(
            Bulk(ReferencesAt(1), ReferencesAt(2), ReferencesAt(3), ReferencesAt(4)) with
            {
                Limit = Paging.MAXIMUM_LIMIT,
            },
            TestCt
        );

        response.Should().BeSuccessful();
        var text = ResponseText(response);
        text.Length.Should().BeLessThanOrEqualTo(ResultText.MAXIMUM_RESPONSE_CHARACTERS);
        text.Should()
            .Contain("## 3 references Source.cs:3:1\nSmall.cs 1:1")
            .And.Contain("## 4 references Source.cs:4:1: none");
        var omitted = text.Split('\n')
            .Single(line => line.StartsWith("omitted to fit: ", StringComparison.Ordinal));
        omitted
            .Should()
            .MatchRegex(@"^omitted to fit: 1 references Source\.cs:1:1 \([\d,]+ chars\)\. ");
        text.Should().NotContain("## 1 ");
    }

    [Fact(Timeout = 30_000)]
    public async Task BulkKeepsFinishedSectionsWhenTheTimeoutEndsTheCallAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await WriteFileAsync(Root, SOURCE_FILE, SOURCE_TEXT);
        var options = new BridgeOptions
        {
            WorkspaceRoot = Root,
            RequestTimeout = TimeSpan.FromSeconds(1),
        };
        await using var session = CreateSession(
            Root,
            FakeServer(server =>
                server.Handle = (_, parameters) =>
                    LineOf(parameters) == 2
                        ? new TaskCompletionSource<JsonNode?>().Task
                        : Task.FromResult<JsonNode?>(Found("Found.cs"))
            ),
            options
        );
        using var tool = CreateTool(session, options);
        await tool.ExecuteAsync(Bulk(ReferencesAt(1)), cancellationToken);

        var response = await tool.ExecuteAsync(
            Bulk(ReferencesAt(1), ReferencesAt(2), ReferencesAt(3)),
            cancellationToken
        );

        response.Should().BeSuccessful();
        var sections = ResponseText(response).Split("\n## ");
        sections.Should().HaveCount(3);
        sections[0].Should().EndWith("Found.cs 1:1");
        sections[1].Should().Contain($"error {ErrorCodes.TIMEOUT}:");
        sections[2].Should().EndWith("Found.cs 1:1");
    }

    [Fact]
    public async Task BulkResolvesEachQueryFileAndEchoesTheResolvedPathOnceAsync()
    {
        await WriteFileAsync(Root, "src/Math/Source.cs", SOURCE_TEXT);
        await using var session = CreateSession(
            Root,
            FakeServer(server =>
                server.Handle = (_, _) => Task.FromResult<JsonNode?>(Found("Found.cs"))
            )
        );
        using var tool = CreateTool(session);

        var response = await tool.ExecuteAsync(
            Bulk(
                ReferencesAt(1) with
                {
                    File = "Source.cs",
                },
                ReferencesAt(2) with
                {
                    File = "Math/Source.cs",
                }
            ),
            TestCt
        );

        ResponseText(response)
            .Should()
            .Be(
                $"{ResultText.RESOLVED_FILE_PREFIX}src/Math/Source.cs\n"
                    + "## 1 references src/Math/Source.cs:1:1\nFound.cs 1:1\n"
                    + "## 2 references src/Math/Source.cs:2:1\nFound.cs 1:1"
            );
    }

    [Fact]
    public async Task BulkReportsAnAmbiguousFileInTheSectionOfItsQueryAsync()
    {
        await WriteFileAsync(Root, "A/Calculator.cs", SOURCE_TEXT);
        await WriteFileAsync(Root, "B/Calculator.cs", SOURCE_TEXT);
        await WriteFileAsync(Root, "src/Math/Source.cs", SOURCE_TEXT);
        await using var session = CreateSession(
            Root,
            FakeServer(server =>
                server.Handle = (_, _) => Task.FromResult<JsonNode?>(Found("Found.cs"))
            )
        );
        using var tool = CreateTool(session);

        var response = await tool.ExecuteAsync(
            Bulk(
                ReferencesAt(1) with
                {
                    File = "Calculator.cs",
                },
                ReferencesAt(2) with
                {
                    File = "Source.cs",
                }
            ),
            TestCt
        );

        response.Should().BeSuccessful();
        var lines = ResultLines.Lines(ResponseText(response));
        lines.Should().HaveCount(5);
        lines[..2]
            .Should()
            .Equal(
                $"{ResultText.RESOLVED_FILE_PREFIX}src/Math/Source.cs",
                "## 1 references Calculator.cs:1:1"
            );
        lines[2]
            .Should()
            .StartWith($"error {ErrorCodes.AMBIGUOUS_FILE}:")
            .And.Contain("A/Calculator.cs")
            .And.Contain("B/Calculator.cs");
        lines[3..].Should().Equal("## 2 references src/Math/Source.cs:2:1", "Found.cs 1:1");
    }

    private static LspRequest Bulk(params LspRequest[] queries) =>
        new() { Action = LspAction.Bulk, Queries = queries };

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

    private static int LineOf(JsonNode? parameters) =>
        parameters!["position"]!["line"]!.GetValue<int>() + 1;

    private JsonArray Found(string file) => [Location(Path.Combine(Root, file))];

    // Each file name is long enough that two of these sections cannot share a response
    private JsonArray LargeFound() =>
        [
            .. Enumerable
                .Range(0, Paging.MAXIMUM_LIMIT)
                .Select(index =>
                    Location(
                        Path.Combine(
                            Root,
                            new string('d', 100),
                            string.Create(CultureInfo.InvariantCulture, $"File{index}.cs")
                        )
                    )
                ),
        ];

    private ToolClient CreateTool(RoslynSession session, BridgeOptions? options = null) =>
        TestHelpers.CreateTool(Root, session, options);
}
