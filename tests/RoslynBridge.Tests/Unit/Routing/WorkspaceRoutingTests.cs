// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using Microsoft.Extensions.Time.Testing;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using RoslynBridge.Features.Edit;
using RoslynBridge.Features.Symbols;
using RoslynBridge.Lsp.Protocol;
using RoslynBridge.Routing;
using RoslynBridge.Settings;
using RoslynBridge.Tests.Assertions;
using RoslynBridge.Tests.Fakes;
using static RoslynBridge.Tests.Unit.TestHelpers;

namespace RoslynBridge.Tests.Unit.Routing;

public sealed class WorkspaceRoutingTests : TempWorkspaceTests
{
    private const int TIMEOUT_MILLISECONDS = 20_000;
    private const string SOURCE_TEXT = "class A {}\n";

    private readonly string _allowed;
    private readonly FakeTimeProvider _time = new();
    private readonly ConcurrentQueue<(string Root, FakeRoslynServer Server)> _launched = new();

    public WorkspaceRoutingTests() =>
        _allowed = Directory.CreateDirectory(Path.Combine(Root, "Allowed")).FullName;

    [Theory]
    [InlineData("Outside")]
    [InlineData("AllowedToo")]
    [InlineData("Allowed/../Outside")]
    [InlineData("Allowed/Link")]
    [InlineData("Allowed/Link/Inner")]
    [InlineData("Allowed/Chain")]
    public async Task WorkspaceOutsideTheAllowedDirectoriesIsRefusedAsync(string workspace)
    {
        var outside = Directory.CreateDirectory(Path.Combine(Root, "Outside")).FullName;
        Directory.CreateDirectory(Path.Combine(outside, "Inner"));
        Directory.CreateDirectory(Path.Combine(Root, "AllowedToo"));
        CreateDirectoryLink(Path.Combine(_allowed, "Link"), outside);
        CreateDirectoryLink(Path.Combine(_allowed, "Chain"), Path.Combine("Link", "Inner"));
        await using var server = await StartAsync();

        var response = await SearchAsync(server, Path.Combine(Root, workspace));

        response.Should().BeError(ErrorCodes.INVALID_REQUEST);
        _launched.Should().BeEmpty();
    }

    [Fact]
    public async Task CallWithoutWorkspaceIsRefusedWhenTheLaunchDirectoryIsNotAllowedAsync()
    {
        await using var server = await StartAsync();

        var response = await SearchAsync(server, workspace: null);

        response.Should().BeError(ErrorCodes.INVALID_REQUEST);
        _launched.Should().BeEmpty();
    }

    [Fact]
    public async Task ProposalAppliesOnlyInItsWorkspaceAsync()
    {
        var (first, second) = (Workspace("First"), Workspace("Second"));
        var firstSource = await WriteFileAsync(first, SOURCE_FILE, SOURCE_TEXT);
        var secondSource = await WriteFileAsync(second, SOURCE_FILE, SOURCE_TEXT);
        await using var server = await StartAsync();
        var preview = await EditAsync(
            server,
            first,
            ("file", SOURCE_FILE),
            ("line", 1),
            ("character", 7),
            ("newName", "B")
        );
        (string, object?)[] apply =
        [
            ("proposalId", ResultLines.ProposalId(ResponseText(preview))),
            ("apply", true),
        ];

        var crossed = await EditAsync(server, second, apply);

        crossed.Should().BeError(ErrorCodes.INVALID_REQUEST);
        await AssertFileTextAsync(firstSource, SOURCE_TEXT);

        ResponseText(await EditAsync(server, first, apply)).Should().BeApplied();
        await AssertFileTextAsync(firstSource, "class B {}\n");
        await AssertFileTextAsync(secondSource, SOURCE_TEXT);
    }

    [Fact]
    public async Task WorkspaceClosedForRoomOpensAgainOnTheNextCallAsync()
    {
        await using var server = await StartAsync();
        var roots = Workspaces(WorkspacePool.MAXIMUM_OPEN_WORKSPACES + 1);
        foreach (var root in roots[..^1])
        {
            (await SearchAsync(server, root)).Should().BeSuccessful();
            _time.Advance(TimeSpan.FromSeconds(1));
        }

        (await SearchAsync(server, roots[0])).Should().BeSuccessful();
        _time.Advance(TimeSpan.FromSeconds(1));
        (await SearchAsync(server, roots[^1])).Should().BeSuccessful();

        _launched
            .Where(launch => !launch.Server.HasExited)
            .Should()
            .HaveCount(WorkspacePool.MAXIMUM_OPEN_WORKSPACES);
        _launched
            .Single(launch => string.Equals(launch.Root, roots[1], StringComparison.Ordinal))
            .Server.HasExited.Should()
            .BeTrue();
        _launched
            .Single(launch => string.Equals(launch.Root, roots[0], StringComparison.Ordinal))
            .Server.HasExited.Should()
            .BeFalse();
        (await SearchAsync(server, roots[1])).Should().BeSuccessful();
    }

    [Theory]
    [InlineData("missing_tool", "status")]
    [InlineData("lsp", "Status")]
    [InlineData("lsp", 99)]
    public async Task CallThatNeedsNoWorkspaceClosesNoneAsync(string tool, object action)
    {
        await using var server = await StartAsync();
        var roots = Workspaces(WorkspacePool.MAXIMUM_OPEN_WORKSPACES + 1);
        foreach (var root in roots[..^1])
        {
            (await SearchAsync(server, root)).Should().BeSuccessful();
        }

        try
        {
            await CallAsync(server, tool, roots[^1], ("action", action));
        }
        catch (McpException) when (tool is "missing_tool")
        {
            // The SDK reports an unknown tool as a protocol error
        }

        _launched.Should().OnlyContain(launch => !launch.Server.HasExited);
    }

    [Fact(Timeout = TIMEOUT_MILLISECONDS)]
    public async Task ParallelCallsToANewWorkspaceCloseOnlyOneOtherAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var close = NewSignal();
        await using var server = await StartAsync(fake => fake.OnShutdown = () => close.Task);
        var roots = Workspaces(WorkspacePool.MAXIMUM_OPEN_WORKSPACES + 1);
        foreach (var root in roots[..^1])
        {
            (await SearchAsync(server, root)).Should().BeSuccessful();
        }

        using var waiting = new SemaphoreSlim(0);
        server.Pool.OnWait = () => waiting.Release();
        var calls = Enumerable
            .Range(0, WorkspacePool.MAXIMUM_OPEN_WORKSPACES)
            .Select(_ => SearchAsync(server, roots[^1]))
            .ToArray();
        for (var index = 0; index < calls.Length; index++)
        {
            await waiting.WaitAsync(cancellationToken);
        }

        close.SetResult();

        foreach (var response in await Task.WhenAll(calls).WaitAsync(cancellationToken))
        {
            response.Should().BeSuccessful();
        }

        _launched.Count(launch => launch.Server.HasExited).Should().Be(1);
    }

    [Fact(Timeout = TIMEOUT_MILLISECONDS)]
    public async Task CallDuringTheCloseOfAnIdleWorkspaceOpensItAgainAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var root = Workspace("First");
        var closing = NewSignal();
        var close = NewSignal();
        await using var server = await StartAsync(fake =>
            fake.OnShutdown = () =>
            {
                closing.TrySetResult();
                return close.Task;
            }
        );
        (await SearchAsync(server, root)).Should().BeSuccessful();
        _time.Advance(WorkspacePool.IdleTimeout);
        await closing.Task.WaitAsync(cancellationToken);

        var waiting = NewSignal();
        server.Pool.OnWait = () => waiting.TrySetResult();
        var call = SearchAsync(server, root);
        await waiting.Task.WaitAsync(cancellationToken);
        close.SetResult();

        (await call).Should().BeSuccessful();
        _launched.Should().HaveCount(2);
    }

    [Fact(Timeout = TIMEOUT_MILLISECONDS)]
    public async Task RunningCallKeepsItsWorkspaceOpenAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var roots = Workspaces(WorkspacePool.MAXIMUM_OPEN_WORKSPACES + 1);
        var answer = new TaskCompletionSource<JsonNode?>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        using var searching = new SemaphoreSlim(0);
        await using var server = await StartAsync(fake =>
            fake.Handle = (method, _) =>
            {
                if (method is not LspMethods.WORKSPACE_SYMBOL)
                    return Task.FromResult<JsonNode?>(null);

                searching.Release();
                return answer.Task;
            }
        );
        var running = roots[..^1].Select(root => SearchAsync(server, root)).ToArray();
        foreach (var _ in running)
        {
            await searching.WaitAsync(cancellationToken);
        }

        var queued = NewSignal();
        server.Pool.OnWait = () => queued.TrySetResult();
        var waiting = SearchAsync(server, roots[^1]);
        await queued.Task.WaitAsync(cancellationToken);

        waiting.IsCompleted.Should().BeFalse();
        _launched.Should().OnlyContain(launch => !launch.Server.HasExited);
        answer.SetResult(new JsonArray());
        foreach (var response in await Task.WhenAll([.. running, waiting]))
        {
            response.Should().BeSuccessful();
        }
    }

    [Fact]
    public async Task InvalidSettingsAffectOnlyTheirWorkspaceAsync()
    {
        var (broken, valid) = (Workspace("Broken"), Workspace("Valid"));
        await WriteFileAsync(broken, ProjectSettings.FILE_NAME, "{ \"unknown\": 1 }");
        await using var server = await StartAsync();

        (await SearchAsync(server, broken)).Should().BeError(ErrorCodes.INVALID_SETTINGS);
        (await SearchAsync(server, valid)).Should().BeSuccessful();

        File.Delete(Path.Combine(broken, ProjectSettings.FILE_NAME));
        (await SearchAsync(server, broken)).Should().BeSuccessful();
    }

    private Task<ToolServer> StartAsync(Action<FakeRoslynServer>? configure = null) =>
        ToolServer.StartAsync(
            new LaunchArguments { WorkspaceRoot = Root, AllowedWorkspaces = [_allowed] },
            (options, _) =>
            {
                var server = new FakeRoslynServer { Handle = Rename(options.WorkspaceRoot) };
                configure?.Invoke(server);
                _launched.Enqueue((options.WorkspaceRoot, server));
                return server;
            },
            _time,
            TestCt
        );

    private static Func<string, JsonNode?, Task<JsonNode?>> Rename(string root) =>
        (method, _) =>
            Task.FromResult<JsonNode?>(
                method switch
                {
                    LspMethods.TEXT_DOCUMENT_RENAME => WorkspaceChanges(
                        Path.Combine(root, SOURCE_FILE),
                        TextEdit(0, 6, 0, 7, "B")
                    ),
                    LspMethods.WORKSPACE_SYMBOL => new JsonArray(),
                    _ => null,
                }
            );

    private static TaskCompletionSource NewSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private string Workspace(string name) =>
        Directory.CreateDirectory(Path.Combine(_allowed, name)).FullName;

    private string[] Workspaces(int count) =>
        [.. Enumerable.Range(0, count).Select(index => Workspace($"Workspace{index}"))];

    private static Task<CallToolResult> SearchAsync(ToolServer server, string? workspace) =>
        CallAsync(server, SymbolsTool.Name, workspace, ("query", "Greeter"));

    private static Task<CallToolResult> EditAsync(
        ToolServer server,
        string workspace,
        params (string Name, object? Value)[] arguments
    ) => CallAsync(server, EditTool.Name, workspace, [("action", "rename"), .. arguments]);

    private static async Task<CallToolResult> CallAsync(
        ToolServer server,
        string tool,
        string? workspace,
        params (string Name, object? Value)[] arguments
    )
    {
        var values = arguments.ToDictionary(StringComparer.Ordinal);
        if (workspace is not null)
            values["workspace"] = workspace;

        return await server.Client.CallToolAsync(tool, values, cancellationToken: TestCt);
    }
}
