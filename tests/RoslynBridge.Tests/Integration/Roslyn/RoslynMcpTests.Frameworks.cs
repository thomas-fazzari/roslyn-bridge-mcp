// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Tests.Assertions;

namespace RoslynBridge.Tests.Integration.Roslyn;

public sealed partial class RoslynMcpTests
{
    private const string FRAMEWORKS_FIXTURE = "Frameworks";
    private const string GENERATOR_PROJECT = "Generator/Generator.csproj";
    private const string SETTINGS_TEST_FILE = "Application/Settings.cs";
    private const string BRANCHES_TEST_FILE = "Application/Branches.cs";
    private const string SHADOW_TEST_FILE = "Application/Shadow.cs";

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task RenamesToOneTextThatFitsEveryFrameworkAsync()
    {
        await using var workspace = await FrameworksAsync(TestContext.Current.CancellationToken);
        var original = await workspace.ReadFileAsync(SHADOW_TEST_FILE);

        var applied = await workspace.CallAsync(Renaming("Shadow.source", "target"));

        // Only net11.0 has the local that hides the field, and both frameworks share the line
        applied.Should().BeApplied();
        (await workspace.ReadFileAsync(SHADOW_TEST_FILE))
            .Should()
            .Be(
                original
                    .Replace("int source =", "int target =", StringComparison.Ordinal)
                    .Replace("total = source;", "total = this.target;", StringComparison.Ordinal)
            );
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task RenamesTheUsesInInactiveBranchesAsync()
    {
        await using var workspace = await FrameworksAsync(TestContext.Current.CancellationToken);
        var original = await workspace.ReadFileAsync(BRANCHES_TEST_FILE);

        var applied = await workspace.CallAsync(Renaming("Branches.Shared", "Common"));

        applied.Should().BeApplied();
        applied.Should().Contain($"not updated in inactive code: {BRANCHES_TEST_FILE} 25:59\n");
        (await workspace.ReadFileAsync(BRANCHES_TEST_FILE))
            .Should()
            .Be(original.Replace(" Shared(", " Common(", StringComparison.Ordinal));
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task FindsTheUsesInInactiveBranchesAsync()
    {
        await using var workspace = await FrameworksAsync(TestContext.Current.CancellationToken);

        var references = await workspace.CallAsync(
            new LspRequest { Action = LspAction.References, Symbol = "Branches.Shared" }
        );
        var writes = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Writes, Symbol = "Branches._level" }
        );
        var callers = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Callers, Symbol = "Branches.Helper" }
        );

        references
            .Should()
            .Be(
                $"""
                {BRANCHES_TEST_FILE} 10:34 12:36 16:35 18:32
                unresolved in inactive code: {BRANCHES_TEST_FILE} 25:59
                """
            );
        writes.Should().Be($"{BRANCHES_TEST_FILE} 23:35");
        callers.Should().Be($"{BRANCHES_TEST_FILE}:23:24 method Branches.Reset()\n  calls 23:44");
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ReportsTheGeneratedCodeThatUsesASymbolAsync()
    {
        await using var workspace = await FrameworksAsync(TestContext.Current.CancellationToken);

        var callers = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Callers, Symbol = "Texts.Prefix" }
        );
        // Each target framework has its own copy of the generated call
        callers.Should().Be("generated code: 2 more omitted. Use lsp request to list them.");
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task RenamesADeclarationThatDebugAndReleaseRepeatAsync()
    {
        await using var workspace = await FrameworksAsync(TestContext.Current.CancellationToken);
        var original = await workspace.ReadFileAsync(SETTINGS_TEST_FILE);

        var applied = await workspace.CallAsync(Renaming("Settings.Address", "Url"));

        applied.Should().BeApplied();
        (await workspace.ReadFileAsync(SETTINGS_TEST_FILE))
            .Should()
            .Be(original.Replace("Address()", "Url()", StringComparison.Ordinal));
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task AnswersForASymbolWithoutANameAsync()
    {
        await using var workspace = await FrameworksAsync(TestContext.Current.CancellationToken);

        var references = await workspace.CallAsync(
            await workspace.AtAsync(LspAction.References, SETTINGS_TEST_FILE, "new { Size")
        );

        references.Should().Be("no locations");
    }

    private static Task<RoslynTestWorkspace> FrameworksAsync(CancellationToken cancellationToken) =>
        RoslynTestWorkspace.CreateAsync(
            cancellationToken,
            overlay: FRAMEWORKS_FIXTURE,
            generator: GENERATOR_PROJECT
        );

    private static LspRequest Renaming(string symbol, string newName) =>
        new()
        {
            Action = LspAction.Rename,
            Symbol = symbol,
            NewName = newName,
            Apply = true,
        };
}
