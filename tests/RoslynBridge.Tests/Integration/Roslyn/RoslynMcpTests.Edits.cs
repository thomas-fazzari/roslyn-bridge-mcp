// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;
using RoslynBridge.Features.Edit.CodeActions;
using RoslynBridge.Tests.Assertions;
using static RoslynBridge.Tests.Assertions.ResultLines;

namespace RoslynBridge.Tests.Integration.Roslyn;

public sealed partial class RoslynMcpTests
{
    private const string APPLY_FROM_PREVIEW = "preview";
    private const string APPLY_FROM_LISTING = "listing";
    private const string APPLY_WITHOUT_PROPOSAL = "direct";

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task RenamesFilesOnlyWhenRoslynAdvertisesSupportAsync()
    {
        const string DESTINATION = "Application/RenamedGreeter.cs";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        await workspace.CallAsync(
            new LspRequest { Action = LspAction.Symbols, File = IMPLEMENTATION_TEST_FILE }
        );
        var request = new LspRequest
        {
            Action = LspAction.RenameFile,
            File = IMPLEMENTATION_TEST_FILE,
            NewName = DESTINATION,
        };

        var capabilities = JsonNode.Parse(
            await workspace.CallAsync(new LspRequest { Action = LspAction.Capabilities })
        );
        if (capabilities?["workspace"]?["fileOperations"]?["willRename"] is null)
        {
            var original = await workspace.ReadFileAsync(IMPLEMENTATION_TEST_FILE);
            var rejected = await workspace.CallRawAsync(request);
            rejected.Should().BeError(ErrorCodes.INVALID_REQUEST);
            (await workspace.ReadFileAsync(IMPLEMENTATION_TEST_FILE)).Should().Be(original);
            File.Exists(workspace.FilePath(DESTINATION)).Should().BeFalse();
            TestContext.Current.TestOutputHelper!.WriteLine(
                "Roslyn did not advertise file rename support. Refusal preserved the source."
            );
            return;
        }

        var preview = await workspace.CallAsync(request);
        File.Exists(workspace.FilePath(IMPLEMENTATION_TEST_FILE)).Should().BeTrue();
        File.Exists(workspace.FilePath(DESTINATION)).Should().BeFalse();

        var applied = await workspace.CallAsync(ApplyProposal(LspAction.RenameFile, preview));
        applied.Should().BeApplied();
        File.Exists(workspace.FilePath(IMPLEMENTATION_TEST_FILE)).Should().BeFalse();
        File.Exists(workspace.FilePath(DESTINATION)).Should().BeTrue();

        var implementation = await workspace.CallAsync(
            await workspace.AtAsync(LspAction.Implementation, CONTRACT_TEST_FILE, "Greet(")
        );
        implementation.Should().HaveSingleLocation(DESTINATION);
        TestContext.Current.TestOutputHelper!.WriteLine(
            "Roslyn advertised file rename support. Preview, apply and navigation to the new path passed."
        );
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task AppliesRenameAcrossProjectsWithoutRenamingAHomonymAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        var unrelatedBefore = await workspace.ReadFileAsync(OTHER_GREETER_TEST_FILE);
        var request = await workspace.AtAsync(LspAction.Rename, CONTRACT_TEST_FILE, "Greet(");
        request = request with { NewName = "Welcome" };

        var preview = await workspace.CallAsync(request);
        var original = await workspace.ReadFileAsync(CONTRACT_TEST_FILE);
        original.Should().Contain("Greet(");
        original.Should().NotContain("Welcome(");
        var hunks = Hunks(preview);
        hunks
            .Should()
            .NotBeEmpty()
            .And.AllSatisfy(hunk =>
            {
                hunk.Before.Should().Contain("Greet");
                hunk.After.Should().Contain("Welcome");
            });

        var applied = await workspace.CallAsync(ApplyProposal(LspAction.Rename, preview));
        applied.Should().BeApplied();

        foreach (
            var file in new[] { CONTRACT_TEST_FILE, IMPLEMENTATION_TEST_FILE, CONSUMER_TEST_FILE }
        )
        {
            var content = await workspace.ReadFileAsync(file);
            content.Should().Contain("Welcome(");
            content.Should().NotContain("Greet(");
        }

        var unrelatedAfter = await workspace.ReadFileAsync(OTHER_GREETER_TEST_FILE);
        unrelatedAfter.Should().Be(unrelatedBefore);
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task RejectsRenamePreviewAfterAnExternalEditAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        var request = await workspace.AtAsync(LspAction.Rename, CONTRACT_TEST_FILE, "Greet(");
        request = request with { NewName = "Welcome" };

        var preview = await workspace.CallAsync(request);
        var original = await workspace.ReadFileAsync(CONSUMER_TEST_FILE);
        var changed = original.Replace("world", "friend", StringComparison.Ordinal);
        await workspace.WriteFileAsync(CONSUMER_TEST_FILE, changed);

        var rejected = await workspace.CallRawAsync(ApplyProposal(LspAction.Rename, preview));
        rejected.Should().BeError(ErrorCodes.STALE_EDIT);
        (await workspace.ReadFileAsync(CONSUMER_TEST_FILE)).Should().Be(changed);
        var contract = await workspace.ReadFileAsync(CONTRACT_TEST_FILE);
        contract.Should().Contain("Greet(");
        contract.Should().NotContain("Welcome(");
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task AppliesARenameWithoutAPreviewAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);

        var applied = await workspace.CallAsync(
            new LspRequest
            {
                Action = LspAction.Rename,
                Symbol = "IGreeter.Greet",
                NewName = "Welcome",
                Apply = true,
            }
        );

        applied.Should().BeApplied();
        foreach (
            var file in new[] { CONTRACT_TEST_FILE, IMPLEMENTATION_TEST_FILE, CONSUMER_TEST_FILE }
        )
        {
            (await workspace.ReadFileAsync(file)).Should().Contain("Welcome(");
        }
    }

    [Theory(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    [InlineData(APPLY_FROM_PREVIEW)]
    [InlineData(APPLY_FROM_LISTING)]
    [InlineData(APPLY_WITHOUT_PROPOSAL)]
    public async Task ResolvesAndAppliesRoslynCodeActionAsync(string mode)
    {
        const string TITLE = "using System.Collections.Generic;";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        var request = await workspace.AtAsync(
            LspAction.CodeActions,
            PROBLEMS_TEST_FILE,
            "List<string>"
        );
        var listing = await workspace.CallAsync(request);
        request = request with
        {
            ActionIndex = ActionIndex(listing, line =>
                line.EndsWith(" " + TITLE, StringComparison.Ordinal)
            ),
        };

        var preview = await workspace.CallAsync(request);
        (await DiagnosticsAsync(workspace)).Should().Contain(item => item.Code == "CS0246");

        var applyRequest = mode switch
        {
            APPLY_FROM_LISTING => ApplyProposal(LspAction.CodeActions, listing) with
            {
                ActionIndex = request.ActionIndex,
            },
            APPLY_FROM_PREVIEW => ApplyProposal(LspAction.CodeActions, preview),
            _ => request with { Apply = true },
        };
        var applied = await workspace.CallAsync(applyRequest);
        applied.Should().BeApplied();

        Diagnostics(applied).Should().Contain(item => item.Code == "CS8603");
        Diagnostics(applied).Should().NotContain(item => item.Code == "CS0246");

        if (mode is not APPLY_WITHOUT_PROPOSAL)
        {
            (await workspace.CallRawAsync(applyRequest))
                .Should()
                .BeError(ErrorCodes.INVALID_REQUEST);
        }

        var text = await workspace.ReadFileAsync(PROBLEMS_TEST_FILE);
        text.Should().Contain(TITLE);

        var diagnostics = await DiagnosticsAsync(workspace);
        diagnostics.Should().NotContain(item => item.Code == "CS0246");
        diagnostics.Should().Contain(item => item.Code == "CS8603");
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ListsSuppressionsOnlyOnRequestAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        var request = new LspRequest
        {
            Action = LspAction.CodeActions,
            File = PROBLEMS_TEST_FILE,
            Diagnostic = "CS0246",
        };

        var hidden = Lines(await workspace.CallAsync(request));
        var all = Lines(await workspace.CallAsync(request with { All = true }));

        var suppressions = all.Where(line =>
                line.Contains(CodeActionsHandler.SUPPRESSION_GROUP, StringComparison.Ordinal)
            )
            .ToArray();
        suppressions.Should().NotBeEmpty();
        hidden.Should().NotContain(suppressions);
        hidden[^1]
            .Split(' ')[0]
            .Should()
            .Be(suppressions.Length.ToString(CultureInfo.InvariantCulture));
        all.Should().Contain(hidden.Skip(1).SkipLast(1));
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task FixesEveryOccurrenceOfADiagnosticInADocumentAsync()
    {
        const string FILE = "Application/Usings.cs";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        await workspace.WriteFileAsync(
            FILE,
            "using System.IO;\nusing System.Text;\n\nnamespace Sample.Application;\n\npublic static class Usings;\n"
        );
        var request = new LspRequest
        {
            Action = LspAction.CodeActions,
            File = FILE,
            Diagnostic = "IDE0005",
        };

        var listing = await workspace.CallAsync(request);
        var applied = await workspace.CallAsync(
            ApplyProposal(LspAction.CodeActions, listing) with
            {
                ActionIndex = ActionIndex(listing, line =>
                    line.Contains("Fix All", StringComparison.Ordinal)
                    && line.EndsWith(" (Document)", StringComparison.Ordinal)
                ),
            }
        );

        applied.Should().BeApplied();
        (await workspace.ReadFileAsync(FILE)).Should().NotContain("using");
    }
}
