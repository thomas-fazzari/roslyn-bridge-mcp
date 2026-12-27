// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using ModelContextProtocol.Protocol;
using RoslynBridge.Features.BulkNavigate;
using RoslynBridge.Features.Navigate;
using RoslynBridge.Lsp;
using RoslynBridge.Tests.Assertions;
using static RoslynBridge.Tests.Unit.TestHelpers;

namespace RoslynBridge.Tests.Unit.Pipeline;

public sealed class ToolArgumentTests : IAsyncDisposable
{
    private const string SOURCE_FILE = "Source.cs";

    private readonly string _root = Directory
        .CreateTempSubdirectory("roslyn-tool-arguments-")
        .FullName;
    private readonly RoslynSession _session;
    private int _launches;

    public ToolArgumentTests() => _session = CreateSession(_root, FakeServer(_ => _launches++));

    [Theory(Timeout = 30_000)]
    [InlineData("limt", "limit")]
    [InlineData("fine", null)]
    public async Task UnknownArgumentIsRejectedWithoutRunningTheToolAsync(
        string argument,
        string? suggestion
    )
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var server = await ToolServer.StartAsync(_root, _session, cancellationToken);

        var response = await server.Client.CallToolAsync(
            NavigateTool.Name,
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["action"] = "definition",
                ["symbol"] = "Greeter",
                [argument] = 3,
            },
            cancellationToken: cancellationToken
        );

        response.Should().BeError(ErrorCodes.INVALID_REQUEST);
        QuotedNames(response)
            .Should()
            .Equal(suggestion is null ? [argument] : [argument, suggestion]);
        _launches.Should().Be(0);
    }

    [Theory(Timeout = 30_000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingRequiredArgumentIsRejectedWithoutRunningTheToolAsync(
        bool sendOtherArguments
    )
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var server = await ToolServer.StartAsync(_root, _session, cancellationToken);

        var response = await server.Client.CallToolAsync(
            NavigateTool.Name,
            sendOtherArguments
                ? new Dictionary<string, object?>(StringComparer.Ordinal) { ["symbol"] = "Greeter" }
                : null,
            cancellationToken: cancellationToken
        );

        response.Should().BeError(ErrorCodes.INVALID_REQUEST);
        ResponseText(response).Should().Contain("'action'");
        _launches.Should().Be(0);
    }

    [Fact(Timeout = 30_000)]
    public async Task BulkNavigateRejectsNullQueriesAndNullElementsAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var server = await ToolServer.StartAsync(_root, _session, cancellationToken);

        var nullQueries = await server.Client.CallToolAsync(
            BulkNavigateTool.Name,
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["queries"] = null },
            cancellationToken: cancellationToken
        );
        var nullElement = await server.Client.CallToolAsync(
            BulkNavigateTool.Name,
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["queries"] = new object?[] { null },
            },
            cancellationToken: cancellationToken
        );

        nullQueries.Should().BeError(ErrorCodes.INVALID_REQUEST);
        nullElement.Should().BeError(ErrorCodes.INVALID_REQUEST);
        _launches.Should().Be(0);
    }

    [Fact(Timeout = 30_000)]
    public async Task QueriesSentAsAJsonStringAreParsedAsAnArrayAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await WriteFileAsync(_root, SOURCE_FILE, "class A {}\n");
        await using var server = await ToolServer.StartAsync(_root, _session, cancellationToken);

        var response = await server.Client.CallToolAsync(
            BulkNavigateTool.Name,
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["queries"] =
                    $$"""[{"action":"references","file":"{{SOURCE_FILE}}","line":1,"character":1}]""",
            },
            cancellationToken: cancellationToken
        );

        response.Should().BeSuccessful();
        ResponseText(response).Should().Be($"## 1 references {SOURCE_FILE}:1:1: none");
        _launches.Should().Be(1);
    }

    [Theory(Timeout = 30_000)]
    [InlineData("not json")]
    [InlineData("""{"action":"references"}""")]
    public async Task QueriesSentAsAStringThatIsNotAnArrayAreRejectedAsync(string queries)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var server = await ToolServer.StartAsync(_root, _session, cancellationToken);

        var response = await server.Client.CallToolAsync(
            BulkNavigateTool.Name,
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["queries"] = queries },
            cancellationToken: cancellationToken
        );

        response.Should().BeError(ErrorCodes.INVALID_REQUEST);
        ResponseText(response).Should().Contain("'queries'");
        _launches.Should().Be(0);
    }

    [Fact(Timeout = 30_000)]
    public async Task UnknownKeyInABulkQueryIsRejectedWithoutRunningTheToolAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await WriteFileAsync(_root, SOURCE_FILE, "class A {}\n");
        await using var server = await ToolServer.StartAsync(_root, _session, cancellationToken);

        var response = await server.Client.CallToolAsync(
            BulkNavigateTool.Name,
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["queries"] = new JsonArray(
                    new JsonObject
                    {
                        ["action"] = "references",
                        ["file"] = SOURCE_FILE,
                        ["bogus"] = 1,
                    }
                ),
            },
            cancellationToken: cancellationToken
        );

        response.Should().BeError(ErrorCodes.INVALID_REQUEST);
        ResponseText(response).Should().Contain("'bogus'");
        _launches.Should().Be(0);
    }

    [Theory(Timeout = 30_000)]
    [InlineData("navigate", """{"action":99,"symbol":"A"}""")]
    [InlineData("edit", """{"action":99}""")]
    [InlineData("lsp", """{"action":99}""")]
    [InlineData("bulk_navigate", """{"queries":[{"action":99,"symbol":"A"}]}""")]
    [InlineData("diagnostics", """{"severity":99}""")]
    public async Task IntegerForAnEnumIsRejectedWithoutRunningTheToolAsync(
        string tool,
        string arguments
    )
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var server = await ToolServer.StartAsync(_root, _session, cancellationToken);

        var response = await server.Client.CallToolAsync(
            tool,
            JsonSerializer.Deserialize<Dictionary<string, object?>>(arguments),
            cancellationToken: cancellationToken
        );

        response.Should().BeError(ErrorCodes.INVALID_REQUEST);
        _launches.Should().Be(0);
    }

    public async ValueTask DisposeAsync()
    {
        await _session.DisposeAsync();
        Directory.Delete(_root, recursive: true);
    }

    // The error quotes the unknown argument, then the suggestion if there is one
    private static string[] QuotedNames(CallToolResult response) =>
        [.. ResponseText(response).Split('\'').Where((_, index) => index % 2 == 1)];
}
