// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;
using RoslynBridge.Lsp;
using RoslynBridge.Lsp.Protocol;
using RoslynBridge.Settings;
using RoslynBridge.Tests.Assertions;
using RoslynBridge.Tests.Fakes;
using StreamJsonRpc;
using static RoslynBridge.Tests.Unit.TestHelpers;

namespace RoslynBridge.Tests.Unit.Features.Server;

public sealed class ServerToolTests : TempWorkspaceTests
{
    [Fact]
    public async Task BridgeBugIsNotReportedAsAnInvalidRequestAsync()
    {
        await using var session = CreateSession(Root, (_, _) =>
            throw new InvalidOperationException("Bridge invariant failed.")
        );
        using var tool = CreateTool(session);

        await FluentActions.Awaiting(Execute).Should().ThrowAsync<InvalidOperationException>();
        return;

        Task Execute() => tool.ExecuteAsync(new LspRequest { Action = LspAction.Symbols }, TestCt);
    }

    [Theory]
    [InlineData(LspMethods.INITIALIZE)]
    [InlineData(LspMethods.TEXT_DOCUMENT_DID_OPEN)]
    [InlineData(LspMethods.WORKSPACE_DID_CHANGE_WATCHED_FILES)]
    [InlineData(LspMethods.WORKSPACE_APPLY_EDIT)]
    public async Task RawRequestRefusesMethodsTheBridgeOwnsAsync(string method)
    {
        await using var session = CreateSession(Root, FakeServer());
        using var tool = CreateTool(session);

        var response = await tool.ExecuteAsync(
            new LspRequest
            {
                Action = LspAction.Request,
                Method = method,
                Apply = true,
            },
            TestCt
        );

        response.Should().BeError(ErrorCodes.INVALID_REQUEST);
    }

    [Theory]
    [InlineData(LspMethods.WORKSPACE_EXECUTE_COMMAND)]
    [InlineData("custom/unlistedMethod")]
    public async Task RawRequestOutsideTheReadOnlyMethodsRequiresApplyAsync(string method)
    {
        await using var session = CreateSession(Root, FakeServer());
        using var tool = CreateTool(session);

        var response = await tool.ExecuteAsync(
            new LspRequest
            {
                Action = LspAction.Request,
                Method = method,
                Parameters = new JsonObject { ["command"] = "test.command" },
            },
            TestCt
        );

        response.Should().BeError(ErrorCodes.INVALID_REQUEST);
    }

    [Fact]
    public async Task CommandFailureAfterAWriteReportsTheAppliedFilesAsync()
    {
        var source = await WriteFileAsync(Root, SOURCE_FILE, "class A {}");
        await using var session = CreateSession(
            Root,
            FakeServer(server =>
                server.Handle = async (_, _) =>
                {
                    await server.RequestClientAsync(
                        LspMethods.WORKSPACE_APPLY_EDIT,
                        new JsonObject
                        {
                            ["edit"] = WorkspaceChanges(source, TextEdit(0, 6, 0, 7, "B")),
                        },
                        TestCt
                    );
                    throw new LocalRpcException("The command failed after its edit.");
                }
            )
        );
        using var tool = CreateTool(session);

        var response = await tool.ExecuteAsync(
            new LspRequest
            {
                Action = LspAction.Request,
                Method = LspMethods.WORKSPACE_EXECUTE_COMMAND,
                Parameters = new JsonObject { ["command"] = "test.command" },
                Apply = true,
            },
            TestCt
        );

        response.Should().BeError(ErrorCodes.LSP);
        ResponseText(response)
            .Should()
            .Contain("failed step: command")
            .And.Contain("applied: 1 file, 1 operation, Roslyn not synchronized")
            .And.Contain("change Source.cs");
        await AssertFileTextAsync(source, "class B {}");
    }

    [Fact]
    public async Task MissingServerExecutableIsReportedAsAnIoErrorAsync()
    {
        var options = new BridgeOptions
        {
            WorkspaceRoot = Root,
            ServerPath = Path.Combine(Root, "missing-server"),
        };
        await using var session = CreateSession(Root, RoslynProcess.Start, options);
        using var tool = CreateTool(session, options);

        var response = await tool.ExecuteAsync(SymbolQuery(), TestCt);

        response.Should().BeError(ErrorCodes.IO);
    }

    [Fact]
    public async Task CallReportsLoadingWhenTheWorkspaceLoadsPastTheStartupTimeoutAsync()
    {
        var load = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var options = new BridgeOptions
        {
            WorkspaceRoot = Root,
            StartupTimeout = TimeSpan.FromMilliseconds(50),
        };
        await using var session = CreateSession(
            Root,
            FakeServer(server => server.ProjectLoad = load.Task),
            options
        );
        using var tool = CreateTool(session, options);

        var response = await tool.ExecuteAsync(SymbolQuery(), TestCt);

        response.Should().BeError(ErrorCodes.LOADING);
        session.IsLoading.Should().BeTrue();
    }

    [Fact]
    public async Task CanceledCallLeavesTheLoadForTheNextCallAsync()
    {
        var load = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var launched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var launches = 0;
        await using var session = CreateSession(
            Root,
            FakeServer(server =>
            {
                launches++;
                server.ProjectLoad = load.Task;
                launched.SetResult();
            })
        );
        using var tool = CreateTool(session);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestCt);

        var canceled = tool.ExecuteAsync(SymbolQuery(), cancellation.Token);
        await launched.Task;
        await cancellation.CancelAsync();
        await FluentActions.Awaiting(Canceled).Should().ThrowAsync<OperationCanceledException>();
        load.SetResult();
        var response = await tool.ExecuteAsync(SymbolQuery(), TestCt);

        response.Should().BeSuccessful();
        launches.Should().Be(1);
        return;

        Task Canceled() => canceled;
    }

    [Fact(Timeout = 30_000)]
    public async Task StatusAnswersWhileAnotherCallWaitsForTheLoadAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var load = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var launched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var session = CreateSession(
            Root,
            FakeServer(server =>
            {
                server.ProjectLoad = load.Task;
                launched.SetResult();
            })
        );
        using var tool = CreateTool(session);

        var waiting = tool.ExecuteAsync(SymbolQuery(), cancellationToken);
        await launched.Task;
        var status = await tool.ExecuteAsync(
            new LspRequest { Action = LspAction.Status },
            cancellationToken
        );
        load.SetResult();
        await waiting;

        ResponseText(status).Should().Contain("loading: true");
    }

    [Fact]
    public async Task PreloadBeginsTheLoadWithoutWaitingAndTheFirstCallUsesItAsync()
    {
        var load = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var launches = 0;
        await using var session = CreateSession(
            Root,
            FakeServer(server =>
            {
                launches++;
                server.ProjectLoad = load.Task;
            })
        );
        using var tool = CreateTool(session);

        await session.StartLoadingAsync();

        session.IsLoading.Should().BeTrue();
        load.SetResult();
        var response = await tool.ExecuteAsync(SymbolQuery(), TestCt);
        response.Should().BeSuccessful();
        launches.Should().Be(1);
    }

    [Fact]
    public async Task FileOutsideEveryProjectSinceTheLoadIsReportedWithoutWaitingAsync()
    {
        await WriteFileAsync(Root, "Loose.cs", "class Loose {}");
        var contextRequests = 0;
        await using var session = CreateSession(
            Root,
            FakeServer(server =>
                server.Handle = (method, _) =>
                {
                    if (method is not LspMethods.TEXT_DOCUMENT_GET_PROJECT_CONTEXTS)
                        return Task.FromResult<JsonNode?>(FakeDiagnosticServer.FullReport([]));

                    contextRequests++;
                    return Task.FromResult<JsonNode?>(
                        new JsonObject
                        {
                            ["_vs_projectContexts"] = new JsonArray(
                                new JsonObject { ["_vs_is_miscellaneous"] = true }
                            ),
                        }
                    );
                }
            )
        );
        using var tool = CreateTool(session);

        var response = await tool.ExecuteAsync(
            new LspRequest { Action = LspAction.Diagnostics, File = "Loose.cs" },
            TestCt
        );

        ResponseText(response)
            .Should()
            .Contain("not in a project, no semantic diagnostics: Loose.cs");
        contextRequests.Should().Be(1);
    }

    [Fact]
    public async Task ReloadReadsTheSettingsAgainAndKeepsThemWhenTheFileIsInvalidAsync()
    {
        const int FIRST_SECONDS = 20;
        const int SECOND_SECONDS = 40;

        var settingsPath = Path.Combine(Root, ProjectSettings.FILE_NAME);
        var arguments = LaunchArguments.Parse([LaunchArguments.WORKSPACE_ARGUMENT, Root]);

        await File.WriteAllTextAsync(settingsPath, StartupTimeoutSetting(FIRST_SECONDS), TestCt);
        var settings = new SettingsMonitor(() =>
            BridgeOptions.From(arguments, ProjectSettingsReader.Read(Root))
        );
        await using var session = CreateSession(Root, FakeServer());
        using var tool = CreateTool(session, settings);
        var reload = new LspRequest { Action = LspAction.Reload };

        await File.WriteAllTextAsync(settingsPath, StartupTimeoutSetting(SECOND_SECONDS), TestCt);
        var reloaded = await tool.ExecuteAsync(reload, TestCt);
        var afterReload = settings.CurrentValue.StartupTimeout;
        await File.WriteAllTextAsync(settingsPath, "{ \"unknown\": 1 }", TestCt);
        var invalid = await tool.ExecuteAsync(reload, TestCt);

        reloaded.Should().BeSuccessful();
        afterReload.Should().Be(TimeSpan.FromSeconds(SECOND_SECONDS));
        invalid.Should().BeError(ErrorCodes.INVALID_SETTINGS);
        ResponseText(invalid).Should().Contain("unknown");
        settings.CurrentValue.StartupTimeout.Should().Be(TimeSpan.FromSeconds(SECOND_SECONDS));
    }

    private static string StartupTimeoutSetting(int seconds) =>
        string.Create(CultureInfo.InvariantCulture, $"{{ \"startupTimeout\": {seconds} }}");

    private ToolClient CreateTool(RoslynSession session, SettingsMonitor settings) =>
        TestHelpers.CreateTool(Root, session, settings: settings);

    private ToolClient CreateTool(RoslynSession session, BridgeOptions? options = null) =>
        TestHelpers.CreateTool(Root, session, options);
}
