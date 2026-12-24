// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;
using RoslynBridge.Lsp;
using RoslynBridge.Tests.Assertions;
using static RoslynBridge.Tests.Assertions.ResultLines;

namespace RoslynBridge.Tests.Integration.Roslyn;

public sealed partial class RoslynMcpTests
{
    private const string CONTRACT_TEST_PROJECT = "Contracts/Contracts.csproj";
    private const string BROKEN_PROJECT_FIXTURE = "BrokenProject";
    private const string BROKEN_TEST_PROJECT = "Broken/Broken.csproj";
    private const string LOADING_LINE = "loading: true";

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task DiagnosticsOmitCleanFilesAndKeepCountsWhenTruncatedAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);

        const string CLEAN_FILE = "Contracts/Clean.cs";
        await workspace.WriteFileAsync(CLEAN_FILE, string.Empty);
        var clean = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Diagnostics, File = CLEAN_FILE }
        );
        clean.Should().Be("1 file checked, no diagnostics");

        var request = new LspRequest
        {
            Action = LspAction.Diagnostics,
            File = "Application/*.cs",
            Limit = Paging.MAXIMUM_LIMIT,
        };
        var full = await workspace.CallAsync(request);
        var limited = await workspace.CallAsync(request with { Limit = 1 });
        var fullSummary = Summary(full);

        fullSummary.FilesChecked.Should().Be(8);
        full.Should().NotContain("truncated:");
        fullSummary.FilesWithDiagnostics.Should().Be(Lines(full).Count(IsFileLine));
        Summary(limited).Should().Be(fullSummary);

        var withSuggestions = await workspace.CallAsync(
            request with
            {
                Severity = DiagnosticSeverity.Hint,
            }
        );
        Diagnostics(full)
            .Should()
            .OnlyContain(item => item.Severity == "error" || item.Severity == "warning");
        Summary(withSuggestions).Total.Should().Be(fullSummary.Total + fullSummary.BelowSeverity);

        limited.Should().Contain("truncated:").And.NotContain("incomplete:");
        Lines(limited).Count(IsFileLine).Should().Be(1);
        Diagnostics(limited).Should().ContainSingle();
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ImmediatelyReportsSemanticDiagnosticsForANewFileAsync()
    {
        const string NEW_FILE = "Application/NewFile.cs";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        await StartRoslynAsync(workspace);

        // Roslyn first treats a new file as a miscellaneous file, without semantic diagnostics
        await workspace.WriteFileAsync(
            NEW_FILE,
            "namespace Sample.Application;\n\npublic static class NewFile\n{\n    public static int Wrong() => \"text\";\n}\n"
        );
        var result = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Diagnostics, File = NEW_FILE }
        );

        result.Should().NotContain("incomplete:");
        Diagnostics(result).Should().Contain(item => item.Code == "CS0029");
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task WaitsOnlyOnceForANewFileOutsideEveryProjectAsync()
    {
        const string LOOSE_FILE = "Loose.cs";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        await StartRoslynAsync(workspace);
        await workspace.WriteFileAsync(LOOSE_FILE, "internal static class Loose\n{\n}\n");
        var request = new LspRequest { Action = LspAction.Diagnostics, File = LOOSE_FILE };
        await workspace.CallAsync(request);

        var started = Stopwatch.GetTimestamp();
        var again = await workspace.CallAsync(request);

        Stopwatch
            .GetElapsedTime(started)
            .Should()
            .BeLessThan(RoslynConnection.ProjectAttachTimeout);
        again.Should().Contain("incomplete:");
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task SkipsOversizedDocumentsDuringSynchronizationAsync()
    {
        const string BIG_FILE = "Application/Big.cs";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        var rename = await workspace.AtAsync(LspAction.Rename, CONTRACT_TEST_FILE, "Greet(");
        await StartRoslynAsync(workspace);

        // The watcher reports the file, so synchronization tries to open it
        await workspace.WriteFileAsync(
            BIG_FILE,
            "// " + new string('x', 1_100_000) + "\nnamespace Sample.Application;\n"
        );

        var preview = await workspace.CallAsync(rename with { NewName = "Welcome" });
        PreviewFiles(preview).Should().Contain(CONSUMER_TEST_FILE);

        var diagnostics = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Diagnostics, File = CONSUMER_TEST_FILE }
        );
        diagnostics.Should().NotContain("incomplete:");
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task StatusReportsTheLoadProgressWhileAReloadRunsAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        await StartRoslynAsync(workspace);

        var reload = workspace.CallAsync(new LspRequest { Action = LspAction.Reload });
        var statuses = new List<string>();
        while (!reload.IsCompleted)
        {
            statuses.Add(await workspace.CallAsync(new LspRequest { Action = LspAction.Status }));
        }

        await reload;
        var loading = statuses.Where(status =>
            status.Contains(LOADING_LINE, StringComparison.Ordinal)
        );
        loading.Should().NotBeEmpty("a status call during the reload sees the load");
        loading
            .Should()
            .Contain(status => status.Contains(PROGRESS_LINE, StringComparison.Ordinal));
        var after = await workspace.CallAsync(new LspRequest { Action = LspAction.Status });
        after.Should().Contain(IDLE_LINE).And.NotContain(PROGRESS_LINE);
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task LoadsOnlyTheProjectsOfTheSettingsFileAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(
            cancellationToken,
            settings: $$"""{ "projects": ["{{CONTRACT_TEST_PROJECT}}"] }"""
        );

        var symbols = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Symbols, Query = "Greeter" }
        );

        symbols.Should().Contain(CONTRACT_TEST_FILE).And.NotContain(IMPLEMENTATION_TEST_FILE);
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task StatusListsAProjectThatFailedToLoadAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(
            cancellationToken,
            settings: $$"""{ "projects": ["{{CONTRACT_TEST_PROJECT}}", "{{BROKEN_TEST_PROJECT}}"] }""",
            overlay: BROKEN_PROJECT_FIXTURE
        );
        await workspace.CallAsync(new LspRequest { Action = LspAction.Symbols, Query = "Greeter" });

        var status = await workspace.CallAsync(new LspRequest { Action = LspAction.Status });

        status
            .Should()
            .Contain($"\nproject not loaded: {BROKEN_TEST_PROJECT}: ")
            .And.NotContain($"project not loaded: {CONTRACT_TEST_PROJECT}");
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ReloadGetsTheStartupBudgetAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(
            cancellationToken,
            requestTimeoutSeconds: 1
        );

        // The first reload starts Roslyn, the second restarts a running session
        await workspace.CallAsync(new LspRequest { Action = LspAction.Reload });

        var reload = await workspace.CallAsync(new LspRequest { Action = LspAction.Reload });

        reload.Should().StartWith("running: true\nloading: false");
    }
}
