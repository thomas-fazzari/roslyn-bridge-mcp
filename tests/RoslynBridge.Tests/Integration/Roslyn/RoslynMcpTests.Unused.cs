// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;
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
        // Magic and Length, enum members are out of the check, and inactive code uses Dump
        unused.Should().Be("1 file checked, no unused symbols");
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task KeepsExplicitInterfacePropertiesEventsAndDerivedInterfaceImplementationsAsync()
    {
        const string INTERFACE_FILE = "Contracts/IMemberContract.cs";
        const string CONTRACTS_FILE = "Application/InterfaceMembers.cs";
        const string CALLER_FILE = "Application/InterfaceMembersUse.cs";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        await workspace.WriteFileAsync(
            INTERFACE_FILE,
            """
            using System;

            namespace Sample.Contracts;

            public interface IMemberContract
            {
                int Value { get; }
                event Action? Changed;
                void Run();
            }
            """
        );
        await workspace.WriteFileAsync(
            CALLER_FILE,
            """
            namespace Sample.Application;

            public static class InterfaceMembersUse
            {
                public static object Keep() =>
                    (new ExplicitMemberHost(), new DerivedSatisfier(), (IRedefinedMember?)null);
            }
            """
        );
        await WriteAndAnalyzeAsync(
            workspace,
            CONTRACTS_FILE,
            """
            using System;
            using Sample.Contracts;

            namespace Sample.Application;

            public interface IRedefinedMember : IMemberContract
            {
                int IMemberContract.Value => 1;
                event Action? IMemberContract.Changed
                {
                    add { }
                    remove { }
                }
            }

            public sealed class ExplicitMemberHost : IMemberContract
            {
                int IMemberContract.Value => 1;
                event Action? IMemberContract.Changed
                {
                    add { }
                    remove { }
                }
                void IMemberContract.Run() { }
            }

            public class BaseSatisfier
            {
                public int Value => 1;
                public event Action? Changed
                {
                    add { }
                    remove { }
                }
                public void Run() { }
                private void DeadHelper() { }
            }

            public sealed class DerivedSatisfier : BaseSatisfier, IMemberContract { }
            """
        );

        var unused = await workspace.CallAsync(
            new LspRequest
            {
                Action = LspAction.Symbols,
                File = CONTRACTS_FILE,
                Unused = true,
            }
        );

        unused
            .Should()
            .Be(
                $"""
                {CONTRACTS_FILE}:36:18 method Sample.Application.BaseSatisfier.DeadHelper()
                1 file checked, 1 unused symbol
                reflection or code outside the workspace may still use a public symbol
                """
            );
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ReportsTypesUsedOnlyByDeadFieldsAsync()
    {
        const string DEAD_FIELDS_FILE = "Application/DeadFields.cs";
        const string LIVE_CALLER_FILE = "Application/DeadFieldsUse.cs";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        await workspace.WriteFileAsync(
            LIVE_CALLER_FILE,
            """
            namespace Sample.Application;

            public static class DeadFieldsUse
            {
                public static object Keep() => new FieldHolder().ReadLive()!;
            }
            """
        );
        await WriteAndAnalyzeAsync(
            workspace,
            DEAD_FIELDS_FILE,
            """
            namespace Sample.Application;

            internal sealed class DeadFieldType { }
            internal delegate void DeadEventHandler();
            internal sealed class DeadPairType { }
            internal sealed class MixedPairType { }

            public sealed class FieldHolder
            {
                private DeadFieldType? _single;
                private event DeadEventHandler? _event;
                private DeadPairType? _firstDead, _secondDead;
                private MixedPairType? _deadHalf, _liveHalf;

                public object? ReadLive() => _liveHalf;
            }
            """
        );

        var unused = await workspace.CallAsync(
            new LspRequest
            {
                Action = LspAction.Symbols,
                File = DEAD_FIELDS_FILE,
                Unused = true,
            }
        );

        unused
            .Should()
            .Be(
                $"""
                {DEAD_FIELDS_FILE}:3:23 class Sample.Application.DeadFieldType
                  via Sample.Application.FieldHolder._single
                {DEAD_FIELDS_FILE}:4:24 class Sample.Application.DeadEventHandler()
                  via Sample.Application.FieldHolder._event
                {DEAD_FIELDS_FILE}:5:23 class Sample.Application.DeadPairType
                  via Sample.Application.FieldHolder._firstDead
                  via Sample.Application.FieldHolder._secondDead
                {DEAD_FIELDS_FILE}:10:28 field Sample.Application.FieldHolder._single
                {DEAD_FIELDS_FILE}:11:37 event Sample.Application.FieldHolder._event
                {DEAD_FIELDS_FILE}:12:27 field Sample.Application.FieldHolder._firstDead
                {DEAD_FIELDS_FILE}:12:39 field Sample.Application.FieldHolder._secondDead
                {DEAD_FIELDS_FILE}:13:28 field Sample.Application.FieldHolder._deadHalf
                1 file checked, 8 unused symbols
                reflection or code outside the workspace may still use a public symbol
                """
            );
    }
}
