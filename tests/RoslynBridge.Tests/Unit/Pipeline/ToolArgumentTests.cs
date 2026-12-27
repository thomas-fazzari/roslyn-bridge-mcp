// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Features.BulkNavigate;
using RoslynBridge.Features.Navigate;
using RoslynBridge.Lsp;
using RoslynBridge.Tests.Assertions;
using static RoslynBridge.Tests.Unit.TestHelpers;

namespace RoslynBridge.Tests.Unit.Pipeline;

public sealed class ToolArgumentTests : TempWorkspaceTests, IAsyncDisposable
{
    private readonly RoslynSession _session;
    private int _launches;

    public ToolArgumentTests() => _session = CreateSession(Root, FakeServer(_ => _launches++));

    [Fact(Timeout = 30_000)]
    public async Task UnknownArgumentIsRejectedWithoutRunningTheToolAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var server = await ToolServer.StartAsync(Root, _session, cancellationToken);

        var response = await server.Client.CallToolAsync(
            NavigateTool.Name,
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["action"] = "definition",
                ["symbol"] = "Greeter",
                ["limt"] = 3,
            },
            cancellationToken: cancellationToken
        );

        response.Should().BeError(ErrorCodes.INVALID_REQUEST);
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
        await using var server = await ToolServer.StartAsync(Root, _session, cancellationToken);

        var response = await server.Client.CallToolAsync(
            NavigateTool.Name,
            sendOtherArguments
                ? new Dictionary<string, object?>(StringComparer.Ordinal) { ["symbol"] = "Greeter" }
                : null,
            cancellationToken: cancellationToken
        );

        response.Should().BeError(ErrorCodes.INVALID_REQUEST);
        _launches.Should().Be(0);
    }

    [Fact(Timeout = 30_000)]
    public async Task BulkNavigateRejectsNullQueriesAndNullElementsAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var server = await ToolServer.StartAsync(Root, _session, cancellationToken);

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
        await WriteFileAsync(Root, SOURCE_FILE, "class A {}\n");
        await using var server = await ToolServer.StartAsync(Root, _session, cancellationToken);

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
        await using var server = await ToolServer.StartAsync(Root, _session, cancellationToken);

        var response = await server.Client.CallToolAsync(
            BulkNavigateTool.Name,
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["queries"] = queries },
            cancellationToken: cancellationToken
        );

        response.Should().BeError(ErrorCodes.INVALID_REQUEST);
        _launches.Should().Be(0);
    }

    [Fact(Timeout = 30_000)]
    public async Task UnknownKeyInABulkQueryIsRejectedWithoutRunningTheToolAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await WriteFileAsync(Root, SOURCE_FILE, "class A {}\n");
        await using var server = await ToolServer.StartAsync(Root, _session, cancellationToken);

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
        await using var server = await ToolServer.StartAsync(Root, _session, cancellationToken);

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
        Dispose();
    }
}
