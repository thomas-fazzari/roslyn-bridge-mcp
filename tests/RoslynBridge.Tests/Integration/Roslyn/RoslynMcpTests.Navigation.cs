// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;
using RoslynBridge.Tests.Assertions;
using static RoslynBridge.Tests.Assertions.ResultLines;

namespace RoslynBridge.Tests.Integration.Roslyn;

public sealed partial class RoslynMcpTests
{
    private const string PROGRAM_FILE_NAME = "Program.cs";
    private const string TOTAL_TEST_SYMBOL = "Counter.Total";
    private const string STEP_TEST_SYMBOL = "Counter.Step";

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ReadsSourceAndMembersAcrossPartialDeclarationsAsync()
    {
        const string LEDGER_FILE = "Application/Ledger.cs";
        const string TOTALS_FILE = "Application/Ledger.Totals.cs";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        await StartRoslynAsync(workspace);
        await workspace.WriteFileAsync(
            LEDGER_FILE,
            "namespace Sample.Application;\n\npublic partial class Ledger\n{\n"
                + "    /// <summary>Adds an amount.</summary>\n"
                + "    public void Add(decimal amount) => Total += amount;\n}\n"
        );
        await workspace.WriteFileAsync(
            TOTALS_FILE,
            "namespace Sample.Application;\n\npublic partial class Ledger\n{\n"
                + "    public decimal Total { get; private set; }\n}\n"
        );
        await workspace.CallAsync(
            new LspRequest { Action = LspAction.Diagnostics, File = "Application/Ledger*.cs" }
        );

        var members = Lines(
            await workspace.CallAsync(
                new LspRequest { Action = LspAction.Members, Symbol = "Ledger" }
            )
        );
        members[0].Should().Be("class Sample.Application.Ledger");
        members.Should().Contain([LEDGER_FILE, TOTALS_FILE]);
        members
            .Should()
            .Contain(line =>
                line.EndsWith(" method Add(decimal) : void", StringComparison.Ordinal)
            );
        members
            .Should()
            .Contain(line => line.EndsWith(" property Total : decimal", StringComparison.Ordinal));

        var source = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Source, Symbol = "Ledger.Add" }
        );
        Lines(source)[0]
            .Should()
            .Be($"{LEDGER_FILE}:5-6 method Sample.Application.Ledger.Add(decimal)");
        source
            .Should()
            .Contain("/// <summary>Adds an amount.</summary>")
            .And.Contain("Total += amount;");

        var parts = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Source, Symbol = "Ledger" }
        );
        Lines(parts)
            .Where(line =>
                line.Contains(" class Sample.Application.Ledger", StringComparison.Ordinal)
            )
            .Select(line => line[..line.IndexOf(':', StringComparison.Ordinal)])
            .Should()
            .BeEquivalentTo([LEDGER_FILE, TOTALS_FILE]);

        var enclosing = await workspace.CallAsync(
            new LspRequest
            {
                Action = LspAction.Source,
                File = CONSUMER_TEST_FILE,
                Line = 7,
            }
        );
        Lines(enclosing)[0]
            .Should()
            .StartWith($"{CONSUMER_TEST_FILE}:7-7 method Sample.Application.Consumer.Run(");
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ListsWhatBaseClassesPassOnAfterTheOwnMembersAsync()
    {
        const string SHAPES_FILE = "Application/Shapes.cs";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);

        var request = new LspRequest
        {
            Action = LspAction.Members,
            Symbol = "Square",
            Inherited = true,
        };

        var members = await workspace.CallAsync(request);
        var page = await workspace.CallAsync(request with { Offset = 3, Limit = 2 });

        members
            .Should()
            .Be(
                $"""
                class Sample.Application.Square
                {SHAPES_FILE}
                  30:12 constructor Square(double)
                  33:19 property Side : double
                  35:28 method Area() : double
                inherited from Sample.Application.Polygon
                {SHAPES_FILE}
                  23:16 property Sides : int
                inherited from Sample.Application.Shape
                {SHAPES_FILE}
                  11:19 property Name : string
                  15:20 method Touch() : void
                """
            );
        page.Should()
            .Be(
                $"""
                class Sample.Application.Square
                inherited from Sample.Application.Polygon
                {SHAPES_FILE}
                  23:16 property Sides : int
                inherited from Sample.Application.Shape
                {SHAPES_FILE}
                  11:19 property Name : string
                truncated: 6 members in total, next offset: 5. Raise limit or narrow the query.
                """
            );
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task GathersTheImpactOfAMemberInOneCallAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);

        var impact = Lines(
            await workspace.CallAsync(
                new LspRequest { Action = LspAction.Impact, Symbol = "IGreeter.Greet" }
            )
        );

        Section(impact, "references").Select(FileOf).Should().Contain(CONSUMER_TEST_FILE);
        Section(impact, "callers")
            .Should()
            .ContainSingle(line =>
                line.StartsWith(CONSUMER_TEST_FILE + ":", StringComparison.Ordinal)
            );
        Section(impact, "implementation").Select(FileOf).Should().Contain(IMPLEMENTATION_TEST_FILE);
        impact
            .Should()
            .NotContain(line => line.StartsWith("## subtypes", StringComparison.Ordinal));

        var typeImpact = Lines(
            await workspace.CallAsync(
                new LspRequest { Action = LspAction.Impact, Symbol = "IGreeter" }
            )
        );
        Section(typeImpact, "subtypes").Select(FileOf).Should().Equal(IMPLEMENTATION_TEST_FILE);
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task NavigatesAHierarchyFromAUsageLikeFromItsDeclarationAsync()
    {
        // greeter.Greet("world") in Consumer.cs, and Bump(ref Total) in Counter.cs
        const int GREET_LINE = 7;
        const int GREET_CHARACTER = 59;
        const string COUNTER_FILE = "Application/Counter.cs";
        const int BUMP_LINE = 14;
        const int BUMP_CHARACTER = 9;
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        var declaredCallers = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Callers, Symbol = "IGreeter.Greet" }
        );
        var declaredImpact = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Impact, Symbol = "Counter.Bump" }
        );

        var callers = await workspace.CallAsync(
            new LspRequest
            {
                Action = LspAction.Callers,
                File = CONSUMER_TEST_FILE,
                Line = GREET_LINE,
                Character = GREET_CHARACTER,
            }
        );
        var impact = await workspace.CallAsync(
            new LspRequest
            {
                Action = LspAction.Impact,
                File = COUNTER_FILE,
                Line = BUMP_LINE,
                Character = BUMP_CHARACTER,
            }
        );

        callers.Should().Be(declaredCallers);
        impact.Should().Be(declaredImpact);
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ListsTheReadsAndWritesOfAFieldAndAPropertyAcrossFilesAsync()
    {
        const string COUNTER_FILE = "Application/Counter.cs";
        const string READER_FILE = "Application/CounterReader.cs";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);

        var totalReads = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Reads, Symbol = TOTAL_TEST_SYMBOL }
        );
        var totalWrites = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Writes, Symbol = TOTAL_TEST_SYMBOL }
        );
        var stepReads = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Reads, Symbol = STEP_TEST_SYMBOL }
        );
        var stepWrites = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Writes, Symbol = STEP_TEST_SYMBOL }
        );

        totalWrites
            .Should()
            .Be($"{COUNTER_FILE} 11:9 12:9 13:9 14:18 15:18 19:51\n{READER_FILE} 7:58");
        totalReads.Should().Be($"{COUNTER_FILE} 14:18 16:24 18:55 19:51\n{READER_FILE} 5:56");
        stepReads.Should().Be($"{COUNTER_FILE} 12:18");
        stepWrites.Should().Be($"{COUNTER_FILE} 17:9");

        var status = await workspace.CallAsync(new LspRequest { Action = LspAction.Status });
        status.Should().Contain(IDLE_LINE).And.NotContain(PROGRESS_LINE);
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task RunsSeveralNavigationsOfOneSymbolInOneBulkCallAsync()
    {
        const string SYMBOL = "IGreeter.Greet";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);

        var bulk = Lines(
            await workspace.CallAsync(
                new LspRequest
                {
                    Action = LspAction.Bulk,
                    Queries =
                    [
                        new LspRequest { Action = LspAction.Source, Symbol = SYMBOL },
                        new LspRequest { Action = LspAction.References, Symbol = SYMBOL },
                        new LspRequest { Action = LspAction.Callers, Symbol = SYMBOL },
                        new LspRequest { Action = LspAction.Impact, Symbol = SYMBOL },
                    ],
                }
            )
        );

        bulk.Where(line => line.StartsWith("## ", StringComparison.Ordinal))
            .Should()
            .Equal(
                $"## 1 source {SYMBOL}",
                $"## 2 references {SYMBOL}",
                $"## 3 callers {SYMBOL}",
                $"## 4 impact {SYMBOL}"
            );
        bulk.Should().NotContain(line => line.StartsWith("error ", StringComparison.Ordinal));
        Section(bulk, $"1 source {SYMBOL}").Should().Contain(line => line.Contains("string Greet"));
        Section(bulk, $"2 references {SYMBOL}").Select(FileOf).Should().Contain(CONSUMER_TEST_FILE);
        Section(bulk, $"3 callers {SYMBOL}")
            .Should()
            .ContainSingle(line =>
                line.StartsWith(CONSUMER_TEST_FILE + ":", StringComparison.Ordinal)
            );
        bulk.Should().Contain("### references").And.Contain("### callers");
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task PagesTheReferencesOfAFieldWithoutOverlapAsync()
    {
        const int PAGE_SIZE = 3;
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);

        var all = ReferenceLocations(
            await workspace.CallAsync(
                new LspRequest { Action = LspAction.References, Symbol = TOTAL_TEST_SYMBOL }
            )
        );
        var paged = new List<string>();
        var pages = 0;
        for (var offset = 0; offset >= 0; pages++)
        {
            var page = Lines(
                await workspace.CallAsync(
                    new LspRequest
                    {
                        Action = LspAction.References,
                        Symbol = TOTAL_TEST_SYMBOL,
                        Limit = PAGE_SIZE,
                        Offset = offset,
                    }
                )
            );
            paged.AddRange(ReferenceLocations(string.Join('\n', page)));
            offset = NextOffset(page);
        }

        pages.Should().BeGreaterThan(1);
        paged.Should().OnlyHaveUniqueItems().And.Equal(all);
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task BulkReportsAnAmbiguousFileOnlyInTheSectionThatNamesItAsync()
    {
        const string SOURCE = "namespace Sample;\n\ninternal static class Program\n{\n}\n";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        await StartRoslynAsync(workspace);
        foreach (var file in new[] { APPLICATION_PROGRAM_TEST_FILE, CONTRACTS_PROGRAM_TEST_FILE })
        {
            await workspace.WriteFileAsync(file, SOURCE);
            await workspace.CallAsync(
                new LspRequest { Action = LspAction.Diagnostics, File = file }
            );
        }

        var response = await workspace.CallAsync(
            new LspRequest
            {
                Action = LspAction.Bulk,
                Queries =
                [
                    new LspRequest { Action = LspAction.Writes, Symbol = TOTAL_TEST_SYMBOL },
                    new LspRequest { Action = LspAction.Reads, Symbol = TOTAL_TEST_SYMBOL },
                    new LspRequest
                    {
                        Action = LspAction.References,
                        File = PROGRAM_FILE_NAME,
                        Line = 3,
                        Character = 24,
                    },
                    new LspRequest { Action = LspAction.References, Symbol = "IGreeter.Greet" },
                ],
            }
        );

        var sections = response.Split("\n## ");
        sections.Should().HaveCount(4);
        sections
            .Where(section => section.Contains(ErrorCodes.AMBIGUOUS_FILE, StringComparison.Ordinal))
            .Should()
            .ContainSingle(response)
            .Which.Should()
            .Contain($"references {PROGRAM_FILE_NAME}");
        sections
            .Where(section => section.Contains("error ", StringComparison.Ordinal))
            .Should()
            .ContainSingle();
    }
}
