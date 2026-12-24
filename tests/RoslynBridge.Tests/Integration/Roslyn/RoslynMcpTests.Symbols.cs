// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;
using RoslynBridge.Tests.Assertions;
using static RoslynBridge.Tests.Assertions.ResultLines;

namespace RoslynBridge.Tests.Integration.Roslyn;

public sealed partial class RoslynMcpTests
{
    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ResolvesSymbolsInFilesDeclaringComparisonOperatorsAsync()
    {
        const string MONEY_FILE = "Application/Money.cs";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        await WriteAndAnalyzeAsync(
            workspace,
            MONEY_FILE,
            "namespace Sample.Application;\n\npublic readonly record struct Money(decimal Amount)\n{\n"
                + "    public Money Add(Money other) => new(Amount + other.Amount);\n"
                + "    public static bool operator <(Money left, Money right) => left.Amount < right.Amount;\n"
                + "    public static bool operator >(Money left, Money right) => left.Amount > right.Amount;\n}\n"
        );

        var definition = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Definition, Symbol = "Money.Add" }
        );

        Locations(definition).Should().Equal(MONEY_FILE);
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task RejectsFilesAndLinesItCannotAnalyzeAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        await workspace.WriteFileAsync("README.md", "# Sample\n\n[Link](https://example.com)\n");

        var markdown = await workspace.CallRawAsync(
            new LspRequest { Action = LspAction.Diagnostics, File = "README.md" }
        );
        var missing = await workspace.CallRawAsync(
            new LspRequest { Action = LspAction.Diagnostics, File = "Application/Missing.cs" }
        );
        var pastTheEnd = await workspace.CallRawAsync(
            new LspRequest
            {
                Action = LspAction.Hover,
                File = CONSUMER_TEST_FILE,
                Line = 9_999,
                Character = 1,
            }
        );

        markdown.Should().BeError(ErrorCodes.INVALID_REQUEST);
        missing.Should().BeError(ErrorCodes.INVALID_REQUEST);
        pastTheEnd.Should().BeError(ErrorCodes.INVALID_REQUEST);
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ReportsAPositionBesideANameInsteadOfAnEmptyResultAsync()
    {
        // In `    string Greet(string name);`, 25 is on name and 30 on the semicolon
        const int GREET_LINE = 5;
        const int NAME_CHARACTER = 25;
        const int SEMICOLON_CHARACTER = 30;
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);

        var beside = await workspace.CallRawAsync(
            new LspRequest
            {
                Action = LspAction.References,
                File = CONTRACT_TEST_FILE,
                Line = GREET_LINE,
                Character = SEMICOLON_CHARACTER,
            }
        );
        var unused = await workspace.CallRawAsync(
            new LspRequest
            {
                Action = LspAction.References,
                File = CONTRACT_TEST_FILE,
                Line = GREET_LINE,
                Character = NAME_CHARACTER,
            }
        );

        beside.Should().BeError(ErrorCodes.SYMBOL_NOT_FOUND);
        unused.Should().BeSuccessful();
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ReportsNoSymbolForACharacterPastTheEndOfTheLineAsync()
    {
        // Counter.cs line 6 is empty, character 17 falls on Step of line 7, and the file ends on line 25
        const string COUNTER_FILE = "Application/Counter.cs";
        const int EMPTY_LINE = 6;
        const int NEXT_LINE_CHARACTER = 17;
        const int LAST_LINE = 25;
        const int PAST_THE_LAST_LINE = 500;
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        var pastTheLineEnd = new LspRequest
        {
            Action = LspAction.References,
            File = COUNTER_FILE,
            Line = EMPTY_LINE,
            Character = NEXT_LINE_CHARACTER,
        };

        var references = await workspace.CallRawAsync(pastTheLineEnd);
        var reads = await workspace.CallRawAsync(pastTheLineEnd with { Action = LspAction.Reads });
        var writes = await workspace.CallRawAsync(
            pastTheLineEnd with
            {
                Action = LspAction.Writes,
            }
        );
        var pastTheFileEnd = await workspace.CallRawAsync(
            pastTheLineEnd with
            {
                Line = LAST_LINE,
                Character = PAST_THE_LAST_LINE,
            }
        );

        references.Should().BeError(ErrorCodes.SYMBOL_NOT_FOUND);
        reads.Should().BeError(ErrorCodes.SYMBOL_NOT_FOUND);
        writes.Should().BeError(ErrorCodes.SYMBOL_NOT_FOUND);
        pastTheFileEnd.Should().BeError(ErrorCodes.SYMBOL_NOT_FOUND);
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task TellsAMissedSymbolFromARejectedNameOnRenameAsync()
    {
        // In `namespace Sample.Contracts;`, 18 is on Contracts and 28 past the semicolon
        const int NAMESPACE_CHARACTER = 18;
        const int LINE_END_CHARACTER = 28;
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);

        var beside = await workspace.CallRawAsync(
            new LspRequest
            {
                Action = LspAction.Rename,
                File = CONTRACT_TEST_FILE,
                Line = 1,
                Character = LINE_END_CHARACTER,
                NewName = "Other",
            }
        );
        var dotted = await workspace.CallRawAsync(
            new LspRequest
            {
                Action = LspAction.Rename,
                File = CONTRACT_TEST_FILE,
                Line = 1,
                Character = NAMESPACE_CHARACTER,
                NewName = "Other.Contracts",
            }
        );

        beside.Should().BeError(ErrorCodes.SYMBOL_NOT_FOUND);
        dotted.Should().BeError(ErrorCodes.INVALID_REQUEST);
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ResolvesExtensionBlockMembersByTheirClassAsync()
    {
        const string EXTENSIONS_FILE = "Application/GreetingExtensions.cs";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        await WriteAndAnalyzeAsync(
            workspace,
            EXTENSIONS_FILE,
            "namespace Sample.Application;\n\npublic static class GreetingExtensions\n{\n"
                + "    extension(string name)\n    {\n"
                + "        public string Shout() => name.ToUpperInvariant();\n    }\n}\n"
        );

        var definition = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Definition, Symbol = "GreetingExtensions.Shout" }
        );

        Locations(definition).Should().Equal(EXTENSIONS_FILE);
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ListsSameNamedTypesOfDifferentProjectsAsCandidatesAsync()
    {
        const string SOURCE =
            "namespace Sample.Application;\n\ninternal static class Program\n{\n    public static void Run() { }\n}\n";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        await StartRoslynAsync(workspace);
        await workspace.WriteFileAsync(APPLICATION_PROGRAM_TEST_FILE, SOURCE);
        await workspace.WriteFileAsync(CONTRACTS_PROGRAM_TEST_FILE, SOURCE);
        foreach (var file in new[] { APPLICATION_PROGRAM_TEST_FILE, CONTRACTS_PROGRAM_TEST_FILE })
        {
            await workspace.CallAsync(
                new LspRequest { Action = LspAction.Diagnostics, File = file }
            );
        }

        var ambiguous = await workspace.CallRawAsync(
            new LspRequest { Action = LspAction.Definition, Symbol = "Program.Run" }
        );
        ambiguous.Should().BeError(ErrorCodes.AMBIGUOUS_SYMBOL);
        Candidates(ambiguous)
            .Select(FileOf)
            .Should()
            .BeEquivalentTo([APPLICATION_PROGRAM_TEST_FILE, CONTRACTS_PROGRAM_TEST_FILE]);

        var resolved = await workspace.CallAsync(
            new LspRequest
            {
                Action = LspAction.Definition,
                Symbol = "Program.Run",
                File = CONTRACTS_PROGRAM_TEST_FILE,
            }
        );
        resolved.Should().HaveSingleLocation(CONTRACTS_PROGRAM_TEST_FILE);
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ListsAnExplicitImplementationBesideItsSameNamedMemberAsCandidatesAsync()
    {
        const string BAG_FILE = "Application/Bag.cs";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);

        var dispose = await workspace.CallRawAsync(
            new LspRequest { Action = LspAction.Definition, Symbol = "Bag.Dispose" }
        );
        var hook = await workspace.CallRawAsync(
            new LspRequest { Action = LspAction.Definition, Symbol = "Bag.Hook" }
        );

        dispose.Should().BeError(ErrorCodes.AMBIGUOUS_SYMBOL);
        Candidates(dispose)
            .Select(line => line.Split(' ')[0])
            .Should()
            .Equal($"{BAG_FILE}:7:17", $"{BAG_FILE}:9:22");
        hook.Should().BeSuccessful();
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task NavigatesAndRenamesBySymbolNameAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);

        var references = await workspace.CallAsync(
            new LspRequest { Action = LspAction.References, Symbol = "IGreeter.Greet" }
        );
        Locations(references)
            .Should()
            .Contain(CONSUMER_TEST_FILE)
            .And.NotContain(OTHER_GREETER_TEST_FILE);

        var ambiguous = await workspace.CallRawAsync(
            new LspRequest { Action = LspAction.Definition, Symbol = "Greet" }
        );
        ambiguous.Should().BeError(ErrorCodes.AMBIGUOUS_SYMBOL);
        var candidates = Candidates(ambiguous).Select(SymbolName).ToArray();
        candidates.Should().HaveCount(3);
        var contract = candidates.Should().ContainSingle(name => name.Contains("IGreeter")).Which;
        var resolved = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Definition, Symbol = contract }
        );
        resolved.Should().HaveSingleLocation(CONTRACT_TEST_FILE);

        var preview = await workspace.CallAsync(
            new LspRequest
            {
                Action = LspAction.Rename,
                Symbol = "Consumer.Run",
                NewName = "Execute",
            }
        );
        PreviewFiles(preview).Should().Equal(CONSUMER_TEST_FILE);
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task MisspelledSymbolListsACandidateThatResolvesAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);

        var unknown = await workspace.CallRawAsync(
            new LspRequest { Action = LspAction.Definition, Symbol = "Greter" }
        );

        unknown.Should().BeError(ErrorCodes.SYMBOL_NOT_FOUND);
        var candidate = Candidates(unknown)
            .Select(SymbolName)
            .Should()
            .ContainSingle(name => name.EndsWith(".Greeter", StringComparison.Ordinal))
            .Which;
        var resolved = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Definition, Symbol = candidate }
        );
        resolved.Should().HaveSingleLocation(IMPLEMENTATION_TEST_FILE);
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task UnknownMemberOfAKnownTypeListsOnlyThatTypesMembersAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);

        var misspelled = await workspace.CallRawAsync(
            new LspRequest { Action = LspAction.References, Symbol = "Counter.Totl" }
        );
        var unrelated = await workspace.CallRawAsync(
            new LspRequest { Action = LspAction.References, Symbol = "Counter.Nothing" }
        );

        misspelled.Should().BeError(ErrorCodes.SYMBOL_NOT_FOUND);
        Candidates(misspelled)
            .Select(SymbolName)
            .Should()
            .Contain(name => name.EndsWith(".Counter.Total", StringComparison.Ordinal))
            .And.OnlyContain(name => name.Contains(".Counter.", StringComparison.Ordinal));
        unrelated.Should().BeError(ErrorCodes.SYMBOL_NOT_FOUND);
        Candidates(unrelated).Should().BeEmpty();
    }
}
