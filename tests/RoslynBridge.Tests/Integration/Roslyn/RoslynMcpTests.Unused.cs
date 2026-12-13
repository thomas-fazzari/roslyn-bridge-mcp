// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Tests.Assertions;

namespace RoslynBridge.Tests.Integration.Roslyn;

public sealed partial class RoslynMcpTests
{
    private const string UNUSED_FIXTURE = "Unused";
    private const string UNUSED_KEPT_FIXTURE = "UnusedKept";
    private const string LEFTOVERS_TEST_FILE = "Application/Leftovers.cs";
    private const string LEFTOVER_CHECKS_TEST_FILE = "Checks/LeftoverChecks.cs";
    private const string KEPT_TEST_FILE = "Application/Kept.cs";

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ListsUnusedCodeWithTheUnusedCodeThatUsesItAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        // Checks references an xunit assembly, so it is a test project
        await using var workspace = await RoslynTestWorkspace.CreateAsync(
            cancellationToken,
            overlay: UNUSED_FIXTURE
        );

        var unused = await workspace.CallAsync(
            new LspRequest
            {
                Action = LspAction.Symbols,
                File = $"{{{LEFTOVERS_TEST_FILE},{LEFTOVER_CHECKS_TEST_FILE}}}",
                Unused = true,
            }
        );

        // Shout keeps its static class alive, Orphan stands for its member, and a test helper used by a test stays
        unused
            .Should()
            .Be(
                $"""
                {LEFTOVERS_TEST_FILE}:5:23 method Sample.Application.Leftovers.Entry()
                {LEFTOVERS_TEST_FILE}:7:23 method Sample.Application.Leftovers.Live()
                  via Sample.Application.Leftovers.Entry()
                {LEFTOVERS_TEST_FILE}:11:23 method Sample.Application.Leftovers.Tested()
                  tests only
                {LEFTOVERS_TEST_FILE}:17:21 class Sample.Application.Orphan
                2 files checked, 4 unused symbols, 4 skipped as framework code
                reflection or code outside the workspace may still use a public symbol
                """
            );
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task PagesUnusedCodeWithTheNamesOfUsersOnOtherPagesAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(
            cancellationToken,
            overlay: UNUSED_FIXTURE
        );

        var page = await workspace.CallAsync(
            new LspRequest
            {
                Action = LspAction.Symbols,
                File = Path.GetFileName(LEFTOVERS_TEST_FILE),
                Unused = true,
                Limit = 1,
                Offset = 1,
            }
        );

        page.Should()
            .Be(
                $"""
                resolved file: {LEFTOVERS_TEST_FILE}
                {LEFTOVERS_TEST_FILE}:7:23 method Sample.Application.Leftovers.Live()
                  via Sample.Application.Leftovers.Entry()
                1 file checked, 4 unused symbols, 2 skipped as framework code
                truncated: 4 unused symbols in total, next offset: 2. Raise limit or narrow the query.
                reflection or code outside the workspace may still use a public symbol
                """
            );
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task KeepsTheMembersThatADebuggerDisplayOrAFixedLayoutReachesAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(
            cancellationToken,
            overlay: UNUSED_KEPT_FIXTURE
        );

        var unused = await workspace.CallAsync(
            new LspRequest
            {
                Action = LspAction.Symbols,
                File = KEPT_TEST_FILE,
                Unused = true,
            }
        );

        // A DebuggerDisplay format names Inner, Label and both Count overloads, an interop layout holds
        // Magic and Length, and enum members are out of the check. Only Dump, used in inactive code, is left.
        unused
            .Should()
            .Be(
                $"""
                {KEPT_TEST_FILE}:33:26 method Sample.Application.Tracing.Dump()
                1 file checked, 1 unused symbol
                reflection or code outside the workspace may still use a public symbol
                """
            );
    }
}
