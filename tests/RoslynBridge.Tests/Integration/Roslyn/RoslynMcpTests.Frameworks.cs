// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;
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
        var applied = await workspace.CallAsync(Renaming("Texts.Prefix", "Start"));

        // Each target framework has its own copy of the generated call
        callers.Should().Be("generated code: 2 more omitted. Use lsp request to list them.");
        applied.Should().BeApplied();
        applied
            .Should()
            .Contain(
                "breaks generated code: Welcome.g.cs 5:42 CS0117 'Texts' does not contain a definition for 'Prefix'\n"
            );
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ReportsTheCodeThatUsesARenamedGeneratedMemberAsync()
    {
        await using var workspace = await FrameworksAsync(TestContext.Current.CancellationToken);

        var preview = await workspace.CallAsync(
            Renaming("Payload", "Invoice") with
            {
                Apply = false,
            }
        );

        preview
            .Should()
            .Contain("breaks a use of generated code: Application/PayloadUse.cs 5:59 CS1061 ");
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ReportsTheInactiveCodeThatACodeActionBreaksAsync()
    {
        await using var workspace = await FrameworksAsync(TestContext.Current.CancellationToken);
        var request = await workspace.AtAsync(
            LspAction.CodeActions,
            BRANCHES_TEST_FILE,
            "Helper() => 5"
        );
        var listing = await workspace.CallAsync(request);

        var applied = await workspace.CallAsync(
            request with
            {
                ActionIndex = ActionIndex(listing, line =>
                    line.EndsWith(" Remove unused member", StringComparison.Ordinal)
                ),
                Apply = true,
            }
        );

        applied.Should().BeApplied();
        applied
            .Should()
            .Contain(
                $"breaks inactive code (NEVER): {BRANCHES_TEST_FILE} 23:44 CS0103 The name 'Helper' does not exist in the current context\n"
            );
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
    public async Task ReportsTheGeneratedCodeThatUsesAnEnumMemberAsync()
    {
        await using var workspace = await FrameworksAsync(TestContext.Current.CancellationToken);

        var applied = await workspace.CallAsync(Renaming("Tone.Warm", "Soft"));

        applied.Should().Contain("breaks generated code: Welcome.g.cs 7:");
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ReportsTheFrameworkThatARenameBreaksAsync()
    {
        await using var workspace = await FrameworksAsync(TestContext.Current.CancellationToken);

        var applied = await workspace.CallAsync(Renaming("Primary.Load", "Read"));

        // Source is another class in each framework, so no text of the shared line fits both
        applied.Should().Contain($"breaks net10.0: {SETTINGS_TEST_FILE} 36:41 CS0117 ");
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ReportsTheFrameworkThatHasTheTypeOfTheSdkAsync()
    {
        await using var workspace = await FrameworksAsync(TestContext.Current.CancellationToken);

        var applied = await workspace.CallAsync(Renaming("Turnstile.TryEnter", "TryPass"));

        applied.Should().Contain("breaks net11.0: Application/Gates.cs 16:45 CS1061 ");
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

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ReportsSortedMultipleUnboundInactivePositionsInOneFileAsync()
    {
        const string UNBOUND_FILE = "Application/MultipleUnbound.cs";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        await WriteAndAnalyzeAsync(
            workspace,
            UNBOUND_FILE,
            """
            namespace Sample.Application;

            public static class MultiUnbound
            {
                public static int Target() => 1;

            #if NEVER
                public static int First() => Missing.Target() + Missing.Target();
                public static int Second() => Missing.Target();
            #endif
            }
            """
        );

        var references = await workspace.CallAsync(
            new LspRequest { Action = LspAction.References, Symbol = "MultiUnbound.Target" }
        );

        references
            .Should()
            .Be($"no locations\nunresolved in inactive code: {UNBOUND_FILE} 8:42 8:61 9:43");
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task FindsInactiveParameterUsesAcrossPartialPartsAndIndexerAccessorsAsync()
    {
        const string PARAMS_A = "Application/InactiveParams.PartA.cs";
        const string PARAMS_B = "Application/InactiveParams.PartB.cs";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        await workspace.WriteFileAsync(
            PARAMS_A,
            """
            namespace Sample.Application;

            public sealed partial class ParamHost(int timeout)
            {
                public int Current => timeout;

                public partial int Compute(int step);

                public int this[int slot]
                {
                    get
                    {
                        var local = slot;
                        return local;
                    }
                    set
                    {
            #if NEVER
                        _ = slot + value + Missing.local;
            #endif
                    }
                }
            }
            """
        );
        await WriteAndAnalyzeAsync(
            workspace,
            PARAMS_B,
            """
            namespace Sample.Application;

            public sealed partial class ParamHost
            {
            #if NEVER
                public int Delayed => timeout;
            #endif

                public partial int Compute(int step)
                {
            #if NEVER
                    return step + 1;
            #else
                    return step;
            #endif
                }
            }
            """
        );

        var primaryCtorParam = await workspace.CallAsync(
            await workspace.AtAsync(LspAction.References, PARAMS_A, "timeout)")
        );
        var partialMethodParam = await workspace.CallAsync(
            await workspace.AtAsync(LspAction.References, PARAMS_A, "step);")
        );
        var indexerParam = await workspace.CallAsync(
            await workspace.AtAsync(LspAction.References, PARAMS_A, "slot;")
        );
        var getterLocal = await workspace.CallAsync(
            await workspace.AtAsync(LspAction.References, PARAMS_A, "local =")
        );

        primaryCtorParam.Should().Be($"{PARAMS_A} 5:27\n{PARAMS_B} 6:27");
        partialMethodParam.Should().Be($"{PARAMS_B} 12:16 14:16");
        indexerParam.Should().Be($"{PARAMS_A} 13:25 19:17");
        getterLocal.Should().Be($"{PARAMS_A} 14:20");
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task IgnoresInactiveUsingAliasDeclarationInUnboundUsesAsync()
    {
        const string ALIAS_FILE = "Application/InactiveAlias.cs";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        await WriteAndAnalyzeAsync(
            workspace,
            ALIAS_FILE,
            """
            #if NEVER
            using AliasShadow = System.String;
            #endif

            namespace Sample.Application;

            internal sealed class AliasShadow { }
            """
        );

        var references = await workspace.CallAsync(
            new LspRequest { Action = LspAction.References, Symbol = "AliasShadow" }
        );
        var unused = await workspace.CallAsync(
            new LspRequest
            {
                Action = LspAction.Symbols,
                File = ALIAS_FILE,
                Unused = true,
            }
        );

        references.Should().Be("no locations");
        unused.Should().Contain("class Sample.Application.AliasShadow");
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task FindsInactiveCallersFromAPartialImplementationThroughItsInterfaceAsync()
    {
        const string CONTRACT_PING_FILE = "Contracts/PartialPing.cs";
        const string PARTIAL_IMPL_FILE = "Application/PartialPinger.cs";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        await workspace.WriteFileAsync(
            CONTRACT_PING_FILE,
            """
            namespace Sample.Contracts;

            public interface IPing
            {
                int Ping();
            }

            public static class InactivePartialCaller
            {
            #if NEVER
                public static int Call(IPing target) => target.Ping();
            #endif
            }
            """
        );
        await WriteAndAnalyzeAsync(
            workspace,
            PARTIAL_IMPL_FILE,
            """
            using Sample.Contracts;

            namespace Sample.Application;

            public sealed partial class PartialPinger : IPing
            {
                public partial int Ping();
            }

            public sealed partial class PartialPinger
            {
                public partial int Ping() => 1;
            }
            """
        );

        var callers = await workspace.CallAsync(
            await workspace.AtAsync(LspAction.Callers, PARTIAL_IMPL_FILE, "Ping() => 1;")
        );

        callers.Should().Contain("InactivePartialCaller.Call(IPing)");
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
