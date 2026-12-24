// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;
using RoslynBridge.Tests.Assertions;
using static RoslynBridge.Tests.Assertions.ResultLines;

namespace RoslynBridge.Tests.Integration.Roslyn;

public sealed partial class RoslynMcpTests
{
    private const string MULTI_TARGET_FIXTURE = "MultiTarget";
    private const string IMPLICIT_CALLS_TEST_FILE = "Application/ImplicitCalls.cs";
    private const string IMPLICIT_CALLS_SOURCE = """
        using System;
        using System.Runtime.CompilerServices;
        using System.Threading.Tasks;

        namespace Sample.Application;

        public sealed class Numbers
        {
            public Enumerator GetEnumerator() => new();

            public sealed class Enumerator : IDisposable
            {
                public int Current => 0;

                public bool MoveNext() => false;

                public void Dispose() { }
            }
        }

        public readonly struct Later
        {
            public Awaiter GetAwaiter() => new();

            public readonly struct Awaiter : INotifyCompletion
            {
                public bool IsCompleted => true;

                public int GetResult() => 1;

                public void OnCompleted(Action continuation) { }
            }
        }

        public sealed class Pair
        {
            public void Deconstruct(out int left, out int right)
            {
                left = 0;
                right = 0;
            }
        }

        public sealed class Items
        {
            public Items Select(Func<int, int> selector) => this;

            public Items Where(Func<int, bool> predicate) => this;
        }

        public sealed class Resource : IDisposable
        {
            public void Dispose() { }
        }

        public readonly struct Amount
        {
            public static Amount operator +(Amount left, Amount right) => left;
        }

        public static class Uses
        {
            public static void Loop(Numbers numbers)
            {
                foreach (var number in numbers) { }
            }

            public static async Task WaitAsync(Later later)
            {
                await later;
            }

            public static bool Match(object value) => value is Pair(var left, _);

            public static Items Query(Items items) =>
                from item in items where item > 1 select item + 1;

            public static async Task<Amount> EverythingAsync(
                Numbers numbers,
                Later later,
                Amount amount
            )
            {
                foreach (var number in numbers) { }

                await later;
                using var resource = new Resource();
                return amount + Identity(amount);
            }

            private static Amount Identity(Amount amount) => amount;
        }
        """;

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ListsReferencesOfAnOverrideWithoutItsSiblingsAsync()
    {
        const string CIRCLE_FILE = "Application/Circle.cs";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        await WriteAndAnalyzeAsync(
            workspace,
            CIRCLE_FILE,
            "namespace Sample.Application;\n\npublic sealed class Circle() : Shape(\"circle\")\n{\n"
                + "    public override double Area() => 3;\n}\n\npublic static class Areas\n{\n"
                + "    public static double OfSquare(Square square) => square.Area();\n\n"
                + "    public static double OfCircle(Circle circle) => circle.Area();\n}\n"
        );

        var references = Lines(
            await workspace.CallAsync(
                new LspRequest
                {
                    Action = LspAction.References,
                    Symbol = "Square.Area",
                    Context = true,
                }
            )
        );

        // A search that cascades through Shape.Area would also list the sibling override's call
        references
            .Should()
            .Contain(line => line.Contains("square.Area()", StringComparison.Ordinal));
        references
            .Should()
            .NotContain(line => line.Contains("circle.Area()", StringComparison.Ordinal));
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ListsCallersOfAnImplementationThroughItsInterfaceAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);

        var callers = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Callers, Symbol = "Greeter.Greet" }
        );

        // Consumer only calls IGreeter.Greet, which Greeter implements
        callers
            .Should()
            .Be(
                $"""
                {CONSUMER_TEST_FILE}:7:26 method Sample.Application.Consumer.Run(IGreeter)
                  through IGreeter.Greet(string)
                  calls 7:59
                """
            );
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task KeepsOnlyTheCallsThroughABaseMemberWhoseReceiverCanHoldTheTypeAsync()
    {
        const string LEASES_FILE = "Application/Leases.cs";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        await WriteAndAnalyzeAsync(
            workspace,
            LEASES_FILE,
            "namespace Sample.Application;\n\npublic interface IHandle : System.IDisposable { }\n\n"
                + "public sealed class Lease : System.IDisposable\n{\n    public void Dispose() { }\n}\n\n"
                + "public static class Leases\n{\n    public static IHandle Open() => null!;\n\n"
                + "    public static void Release(System.IDisposable lease) => lease.Dispose();\n\n"
                + "    public static void Hold(IHandle handle) => handle.Dispose();\n\n"
                + "    public static void Keep()\n    {\n        var handle = Open();\n    }\n}\n"
        );

        var callers = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Callers, Symbol = "Lease.Dispose" }
        );

        // A sealed Lease is never an IHandle, so Hold and the declaration in Keep cannot reach it
        callers
            .Should()
            .Be(
                $"""
                {LEASES_FILE}:14:24 method Sample.Application.Leases.Release(IDisposable)
                  through IDisposable.Dispose()
                  calls 14:67
                """
            );
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ListsASourceGeneratedCalleeWithoutAPositionAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        await WriteAndAnalyzeAsync(workspace, JSON_CONTEXT_TEST_FILE, JSON_CONTEXT_SOURCE);

        var callees = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Callees, Symbol = "JsonUse.Create" }
        );

        callees
            .Should()
            .Be(
                """
                constructor Ctx.Ctx(JsonSerializerOptions)
                  calls 13:40
                1 callees outside the workspace omitted
                """
            );
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task DoesNotCountTheImplicitObjectConstructorCallAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        await WriteAndAnalyzeAsync(workspace, JSON_CONTEXT_TEST_FILE, JSON_CONTEXT_SOURCE);

        var callees = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Callees, Symbol = "ObjectUse.ObjectUse()" }
        );

        // The explicit new object() counts, the implicit base() of the constructor does not
        callees.Should().Be("no callees\n1 callees outside the workspace omitted");
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ListsEachCallerOnceInAMultiTargetedProjectAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(
            cancellationToken,
            overlay: MULTI_TARGET_FIXTURE
        );

        var callers = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Callers, Symbol = "Greeter.Greet" }
        );

        callers.Should().HaveSingleLocation(CONSUMER_TEST_FILE);
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ListsTheCompilerInsertedCallersOfAnEnumeratorAndAnAwaiterAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        await WriteAndAnalyzeAsync(workspace, IMPLICIT_CALLS_TEST_FILE, IMPLICIT_CALLS_SOURCE);

        var dispose = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Callers, Symbol = "Numbers.Enumerator.Dispose" }
        );
        var result = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Callers, Symbol = "Later.Awaiter.GetResult" }
        );

        // The call site is the foreach or await keyword, as for a using
        dispose
            .Should()
            .Be(
                $"""
                {IMPLICIT_CALLS_TEST_FILE}:63:24 method Sample.Application.Uses.Loop(Numbers)
                  calls 65:9
                {IMPLICIT_CALLS_TEST_FILE}:78:38 method Sample.Application.Uses.EverythingAsync(Numbers, Later, Amount)
                  calls 84:9
                """
            );
        result
            .Should()
            .Be(
                $"""
                {IMPLICIT_CALLS_TEST_FILE}:68:30 method Sample.Application.Uses.WaitAsync(Later)
                  calls 70:9
                {IMPLICIT_CALLS_TEST_FILE}:78:38 method Sample.Application.Uses.EverythingAsync(Numbers, Later, Amount)
                  calls 86:9
                """
            );
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ListsTheCompilerInsertedCallersOfAPatternAndAQueryAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        await WriteAndAnalyzeAsync(workspace, IMPLICIT_CALLS_TEST_FILE, IMPLICIT_CALLS_SOURCE);

        var deconstruct = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Callers, Symbol = "Pair.Deconstruct" }
        );
        var where = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Callers, Symbol = "Items.Where" }
        );
        var select = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Callers, Symbol = "Items.Select" }
        );

        // The call site is the type of the pattern and the keyword of the query clause
        deconstruct
            .Should()
            .Be(
                $"""
                {IMPLICIT_CALLS_TEST_FILE}:73:24 method Sample.Application.Uses.Match(object)
                  calls 73:56
                """
            );
        where
            .Should()
            .Be(
                $"""
                {IMPLICIT_CALLS_TEST_FILE}:75:25 method Sample.Application.Uses.Query(Items)
                  calls 76:28
                """
            );
        select
            .Should()
            .Be(
                $"""
                {IMPLICIT_CALLS_TEST_FILE}:75:25 method Sample.Application.Uses.Query(Items)
                  calls 76:43
                """
            );
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ListsTheCompilerInsertedCalleesOfAMethodAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        await WriteAndAnalyzeAsync(workspace, IMPLICIT_CALLS_TEST_FILE, IMPLICIT_CALLS_SOURCE);

        var callees = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Callees, Symbol = "Uses.EverythingAsync" }
        );

        // Only members declared in the workspace are listed. Current and IsCompleted are accesses
        callees
            .Should()
            .Be(
                $"""
                {IMPLICIT_CALLS_TEST_FILE}:9:23 method Sample.Application.Numbers.GetEnumerator()
                  calls 84:9
                {IMPLICIT_CALLS_TEST_FILE}:15:21 method Sample.Application.Numbers.Enumerator.MoveNext()
                  calls 84:9
                {IMPLICIT_CALLS_TEST_FILE}:17:21 method Sample.Application.Numbers.Enumerator.Dispose()
                  calls 84:9
                {IMPLICIT_CALLS_TEST_FILE}:23:20 method Sample.Application.Later.GetAwaiter()
                  calls 86:9
                {IMPLICIT_CALLS_TEST_FILE}:29:20 method Sample.Application.Later.Awaiter.GetResult()
                  calls 86:9
                {IMPLICIT_CALLS_TEST_FILE}:51:21 constructor Sample.Application.Resource
                  calls 87:30
                {IMPLICIT_CALLS_TEST_FILE}:53:17 method Sample.Application.Resource.Dispose()
                  calls 87:9
                {IMPLICIT_CALLS_TEST_FILE}:58:35 operator Sample.Application.Amount.operator +(Amount, Amount)
                  calls 88:23
                {IMPLICIT_CALLS_TEST_FILE}:91:27 method Sample.Application.Uses.Identity(Amount)
                  calls 88:25
                2 property, field or constant accesses omitted
                """
            );
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task CountsGeneratedPartsOfImplementationsWithoutListingThemAsync()
    {
        const string MATCHER_FILE = "Application/Matcher.cs";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        await WriteAndAnalyzeAsync(
            workspace,
            MATCHER_FILE,
            "using System.Text.RegularExpressions;\nusing Sample.Contracts;\n\n"
                + "namespace Sample.Application;\n\n"
                + "public sealed partial class Matcher : IGreeter\n{\n"
                + "    public string Greet(string name) => Pattern().Replace(name, \"\");\n\n"
                + "    [GeneratedRegex(\"a\")]\n    private static partial Regex Pattern();\n}\n"
        );

        var implementations = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Implementation, Symbol = "IGreeter" }
        );

        // The regex generator adds a second partial declaration of Matcher
        implementations
            .Should()
            .Be(
                $"""
                {IMPLEMENTATION_TEST_FILE} 5:21
                {MATCHER_FILE} 6:29
                generated code: 1 more omitted. Use lsp request to list them.
                """
            );
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ListsReadsThroughAnInterfaceAndTheBaseInOneFileAsync()
    {
        const string BOX_FILE = "Application/Box.cs";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        await WriteAndAnalyzeAsync(
            workspace,
            BOX_FILE,
            "namespace Sample.Application;\n\npublic interface ISized\n{\n    int Size { get; }\n}\n\n"
                + "public class Box\n{\n    public int Size { get; set; }\n}\n\n"
                + "public sealed class Crate : Box, ISized { }\n\n"
                + "public static class Sizes\n{\n"
                + "    public static int OfSized(ISized sized) => sized.Size;\n\n"
                + "    public static int OfBox(Box box) => box.Size;\n}\n"
        );

        var references = await workspace.CallAsync(
            new LspRequest { Action = LspAction.References, Symbol = "Box.Size" }
        );
        var reads = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Reads, Symbol = "Box.Size" }
        );

        // Box.Size implements ISized.Size for Crate. A highlight from the file's first reference,
        // which goes through ISized, would miss box.Size
        references.Should().Be($"{BOX_FILE} 17:54 19:45");
        reads.Should().Be($"{BOX_FILE} 17:54 19:45");
    }
}
