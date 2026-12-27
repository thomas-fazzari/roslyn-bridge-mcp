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

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ListsCallersOfGenericImplementationsAndOverridesAsync()
    {
        const string GENERICS_FILE = "Application/GenericCallers.cs";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        await WriteAndAnalyzeAsync(
            workspace,
            GENERICS_FILE,
            """
            namespace Sample.Application;

            public interface IRepo<T>
            {
                void Save(T item);
            }

            public interface IOtherRepo<T> : IRepo<T> { }

            public sealed class SealedRepo<T> : IRepo<T>
            {
                public void Save(T item) { }
            }

            public struct StructRepo<T> : IRepo<T>
            {
                public void Save(T item) { }
            }

            public class BaseRepo<T>
            {
                public virtual void Save(T item) { }
            }

            public sealed class DerivedRepo<T> : BaseRepo<T>
            {
                public override void Save(T item) { }
            }

            public static class RepoUses
            {
                public static void ViaInterface(IRepo<int> repo) => repo.Save(1);

                public static void ViaOther(IOtherRepo<int> repo) => repo.Save(1);

                public static void ViaBase(BaseRepo<int> repo) => repo.Save(1);
            }
            """
        );

        var sealedCallers = await workspace.CallAsync(
            await workspace.AtAsync(
                LspAction.Callers,
                GENERICS_FILE,
                "Save(T item) { }\n}\n\npublic struct"
            )
        );
        var structCallers = await workspace.CallAsync(
            await workspace.AtAsync(
                LspAction.Callers,
                GENERICS_FILE,
                "Save(T item) { }\n}\n\npublic class BaseRepo"
            )
        );
        var derivedCallers = await workspace.CallAsync(
            await workspace.AtAsync(
                LspAction.Callers,
                GENERICS_FILE,
                "Save(T item) { }\n}\n\npublic static class RepoUses"
            )
        );

        // SealedRepo<T> and StructRepo<T> implement IRepo<T> but not IOtherRepo<T>
        sealedCallers
            .Should()
            .Be(
                $"""
                {GENERICS_FILE}:32:24 method Sample.Application.RepoUses.ViaInterface(IRepo<int>)
                  through IRepo<T>.Save(T)
                  calls 32:62
                """
            );
        structCallers
            .Should()
            .Be(
                $"""
                {GENERICS_FILE}:32:24 method Sample.Application.RepoUses.ViaInterface(IRepo<int>)
                  through IRepo<T>.Save(T)
                  calls 32:62
                """
            );
        derivedCallers
            .Should()
            .Be(
                $"""
                {GENERICS_FILE}:36:24 method Sample.Application.RepoUses.ViaBase(BaseRepo<int>)
                  through BaseRepo<T>.Save(T)
                  calls 36:60
                """
            );
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ListsCallersInsideAnEnclosingCallOrVariableDeclarationAsync()
    {
        const string NESTED_FILE = "Application/NestedReceivers.cs";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        await WriteAndAnalyzeAsync(
            workspace,
            NESTED_FILE,
            """
            using System;
            using System.Runtime.CompilerServices;
            using System.Threading.Tasks;

            namespace Sample.Application;

            public interface IAwaiter : INotifyCompletion
            {
                bool IsCompleted { get; }
                int GetResult();
            }

            public interface IAwaitable
            {
                IAwaiter GetAwaiter();
            }

            public sealed class ConcreteAwaitable : IAwaitable
            {
                public IAwaiter GetAwaiter() => null!;
            }

            public interface IIndexed
            {
                int Count { get; }
                int this[int index] { get; }
            }

            public sealed class ConcreteIndexed : IIndexed
            {
                public int Count => 1;
                public int this[int index] => index;
            }

            public sealed class ReceiverHost
            {
                public void Take(int value) { }

                public async Task UseAsync(IAwaitable awaitable, IIndexed indexed)
                {
                    Take(await awaitable);
                    var first = await awaitable;
                    Take(indexed[^1]);
                    var second = indexed[^1];
                }
            }
            """
        );

        var getAwaiter = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Callers, Symbol = "ConcreteAwaitable.GetAwaiter" }
        );
        var indexer = await workspace.CallAsync(
            await workspace.AtAsync(LspAction.Callers, NESTED_FILE, "this[int index] =>")
        );

        // Neither await nor [^1] should climb into Take(...) or the enclosing local variable
        getAwaiter
            .Should()
            .Be(
                $"""
                {NESTED_FILE}:39:23 method Sample.Application.ReceiverHost.UseAsync(IAwaitable, IIndexed)
                  through IAwaitable.GetAwaiter()
                  calls 41:14 42:21
                """
            );
        indexer
            .Should()
            .Be(
                $"""
                {NESTED_FILE}:39:23 method Sample.Application.ReceiverHost.UseAsync(IAwaitable, IIndexed)
                  through IIndexed.this[int]
                  calls 43:21 44:29
                """
            );
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ListsMissingImplicitCallersForIndexesPatternsConditionsAndInheritedDisposeAsync()
    {
        const string EXTRA_IMPLICIT_FILE = "Application/ExtraImplicitCalls.cs";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        await WriteAndAnalyzeAsync(
            workspace,
            EXTRA_IMPLICIT_FILE,
            """
            using System;

            namespace Sample.Application;

            public sealed class Buffer
            {
                public int Count => 2;
                public int this[int index] => index;
                public Buffer Slice(int start, int length) => this;
            }

            public readonly struct Flag
            {
                public static bool operator true(Flag value) => true;
                public static bool operator false(Flag value) => false;
                public static Flag operator &(Flag left, Flag right) => left;
                public static Flag operator |(Flag left, Flag right) => left;
            }

            public class BaseDisposable : IDisposable
            {
                public void Dispose() { }
            }

            public sealed class DerivedSequence
            {
                public DerivedEnumerator GetEnumerator() => new();

                public sealed class DerivedEnumerator : BaseDisposable
                {
                    public int Current => 0;
                    public bool MoveNext() => false;
                }
            }

            public static class ExtraUses
            {
                public static int? ConditionalIndex(Buffer? buffer) => buffer?[^1];

                public static int ParenthesizedIndex(Buffer buffer) => buffer[(^1)];

                public static int VariableIndex(Buffer buffer, Index index) => buffer[index];

                public static bool ListMatch(Buffer buffer) => buffer is [1, 2];

                public static bool SliceMatch(Buffer buffer) => buffer is [1, .. var rest];

                public static void CatchWhen(Flag flag)
                {
                    try { }
                    catch (Exception) when (flag) { }
                }

                public static void SwitchWhen(Flag flag)
                {
                    switch (1)
                    {
                        case 1 when flag:
                            break;
                    }
                }

                public static int ArmWhen(Flag flag) =>
                    1 switch
                    {
                        1 when flag => 1,
                        _ => 0,
                    };

                public static Flag ShortCircuit(Flag left, Flag right) => (left && right) || left;

                public static void LoopInherited(DerivedSequence sequence)
                {
                    foreach (var item in sequence) { }
                }
            }
            """
        );

        var count = Lines(
            await workspace.CallAsync(
                new LspRequest { Action = LspAction.Callers, Symbol = "Buffer.Count" }
            )
        );
        var indexer = Lines(
            await workspace.CallAsync(
                await workspace.AtAsync(LspAction.Callers, EXTRA_IMPLICIT_FILE, "this[int index]")
            )
        );
        var slice = Lines(
            await workspace.CallAsync(
                new LspRequest { Action = LspAction.Callers, Symbol = "Buffer.Slice" }
            )
        );
        var opTrue = Lines(
            await workspace.CallAsync(
                await workspace.AtAsync(LspAction.Callers, EXTRA_IMPLICIT_FILE, "true(Flag value)")
            )
        );
        var opFalse = Lines(
            await workspace.CallAsync(
                await workspace.AtAsync(LspAction.Callers, EXTRA_IMPLICIT_FILE, "false(Flag value)")
            )
        );
        var shortCircuitCallees = Lines(
            await workspace.CallAsync(
                new LspRequest { Action = LspAction.Callees, Symbol = "ExtraUses.ShortCircuit" }
            )
        );
        var dispose = Lines(
            await workspace.CallAsync(
                new LspRequest { Action = LspAction.Callers, Symbol = "BaseDisposable.Dispose" }
            )
        );

        count
            .Should()
            .Contain(line =>
                line.Contains("ExtraUses.ConditionalIndex(", StringComparison.Ordinal)
            );
        count
            .Should()
            .Contain(line =>
                line.Contains("ExtraUses.ParenthesizedIndex(", StringComparison.Ordinal)
            );
        count
            .Should()
            .Contain(line => line.Contains("ExtraUses.VariableIndex(", StringComparison.Ordinal));
        count
            .Should()
            .Contain(line => line.Contains("ExtraUses.ListMatch(", StringComparison.Ordinal));
        count
            .Should()
            .Contain(line => line.Contains("ExtraUses.SliceMatch(", StringComparison.Ordinal));

        indexer
            .Should()
            .Contain(line => line.Contains("ExtraUses.ListMatch(", StringComparison.Ordinal));
        indexer
            .Should()
            .Contain(line => line.Contains("ExtraUses.SliceMatch(", StringComparison.Ordinal));
        slice
            .Should()
            .Contain(line => line.Contains("ExtraUses.SliceMatch(", StringComparison.Ordinal));

        opTrue
            .Should()
            .Contain(line => line.Contains("ExtraUses.CatchWhen(", StringComparison.Ordinal));
        opTrue
            .Should()
            .Contain(line => line.Contains("ExtraUses.SwitchWhen(", StringComparison.Ordinal));
        opTrue
            .Should()
            .Contain(line => line.Contains("ExtraUses.ArmWhen(", StringComparison.Ordinal));
        opTrue
            .Should()
            .Contain(line => line.Contains("ExtraUses.ShortCircuit(", StringComparison.Ordinal));
        opFalse
            .Should()
            .Contain(line => line.Contains("ExtraUses.ShortCircuit(", StringComparison.Ordinal));

        shortCircuitCallees
            .Should()
            .Contain(line => line.Contains("Flag.operator true(Flag)", StringComparison.Ordinal));
        shortCircuitCallees
            .Should()
            .Contain(line => line.Contains("Flag.operator false(Flag)", StringComparison.Ordinal));

        dispose
            .Should()
            .Contain(line => line.Contains("ExtraUses.LoopInherited(", StringComparison.Ordinal));
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ListsImplicitCallersThroughInterfacesAndBaseMembersAsync()
    {
        const string CONTRACTS_FILE = "Contracts/ImplicitContracts.cs";
        const string IMPL_FILE = "Application/ImplicitImplementations.cs";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        await workspace.WriteFileAsync(
            CONTRACTS_FILE,
            """
            using System;
            using System.Threading.Tasks;

            namespace Sample.Contracts;

            public interface IOtherAsyncDisposable : IAsyncDisposable { }

            public interface IPairContract
            {
                void Deconstruct(out int left, out int right);
            }

            public interface IOtherPairContract : IPairContract { }

            public interface ICountedContract
            {
                int Count { get; }
                int this[int index] { get; }
            }

            public interface IOtherCountedContract : ICountedContract { }

            public static class ContractImplicitUses
            {
                public static async Task DisposeAsync(IAsyncDisposable resource)
                {
                    await using var current = resource;
                }

                public static async Task DisposeOtherAsync(IOtherAsyncDisposable resource)
                {
                    await using var current = resource;
                }

                public static bool MatchPair(object value) => value is IPairContract(var left, _);

                public static bool MatchOtherPair(object value) =>
                    value is IOtherPairContract(var left, _);

                public static int LastItem(ICountedContract items) => items[^1];

                public static int LastOtherItem(IOtherCountedContract items) => items[^1];
            }
            """
        );
        await WriteAndAnalyzeAsync(
            workspace,
            IMPL_FILE,
            """
            using System;
            using System.Threading.Tasks;
            using Sample.Contracts;

            namespace Sample.Application;

            public sealed class AsyncResource : IAsyncDisposable
            {
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public sealed class ConcretePair : IPairContract
            {
                public void Deconstruct(out int left, out int right)
                {
                    left = 0;
                    right = 0;
                }
            }

            public sealed class ConcreteCounted : ICountedContract
            {
                public int Count => 1;
                public int this[int index] => index;
            }
            """
        );

        var disposeAsync = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Callers, Symbol = "AsyncResource.DisposeAsync" }
        );
        var deconstruct = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Callers, Symbol = "ConcretePair.Deconstruct" }
        );
        var count = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Callers, Symbol = "ConcreteCounted.Count" }
        );

        // Callers live in Contracts, which does not reference Application, and unrelated interfaces are filtered out
        disposeAsync
            .Should()
            .Be(
                $"""
                {CONTRACTS_FILE}:25:30 method Sample.Contracts.ContractImplicitUses.DisposeAsync(IAsyncDisposable)
                  through IAsyncDisposable.DisposeAsync()
                  calls 27:9
                """
            );
        deconstruct
            .Should()
            .Be(
                $"""
                {CONTRACTS_FILE}:35:24 method Sample.Contracts.ContractImplicitUses.MatchPair(object)
                  through IPairContract.Deconstruct(int, int)
                  calls 35:60
                """
            );
        count
            .Should()
            .Be(
                $"""
                {CONTRACTS_FILE}:40:23 method Sample.Contracts.ContractImplicitUses.LastItem(ICountedContract)
                  through ICountedContract.Count
                  calls 40:65
                """
            );
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ListsCalleesOfAPartialMembersDefiningPartAsync()
    {
        const string PARTIAL_FILE = "Application/PartialMembers.cs";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        await WriteAndAnalyzeAsync(
            workspace,
            PARTIAL_FILE,
            """
            using System;

            namespace Sample.Application;

            public sealed partial class PartialHost
            {
                public partial void Go();
                public partial int Value { get; }
                public partial event Action? Changed;
            }

            public sealed partial class PartialHost
            {
                public partial void Go() => Helper();

                public partial int Value => Compute();

                public partial event Action? Changed
                {
                    add => OnAdd();
                    remove => OnRemove();
                }

                private static void Helper() { }
                private static int Compute() => 1;
                private static void OnAdd() { }
                private static void OnRemove() { }
            }

            public sealed partial class GenericPartialHost<T>
            {
                public partial void Run();
            }

            public sealed partial class GenericPartialHost<T>
            {
                public partial void Run() => Work();
                private static void Work() { }
            }

            public static class PartialUses
            {
                public static void Invoke(PartialHost host, GenericPartialHost<int> genericHost)
                {
                    host.Go();
                    genericHost.Run();
                }
            }
            """
        );

        var methodDef = await workspace.CallAsync(
            await workspace.AtAsync(
                LspAction.Callees,
                PARTIAL_FILE,
                "Go();\n    public partial int"
            )
        );
        var methodCall = await workspace.CallAsync(
            await workspace.AtAsync(LspAction.Callees, PARTIAL_FILE, "Go();\n        genericHost")
        );
        var propertyDef = await workspace.CallAsync(
            await workspace.AtAsync(LspAction.Callees, PARTIAL_FILE, "Value { get; }")
        );
        var eventDef = await workspace.CallAsync(
            await workspace.AtAsync(LspAction.Callees, PARTIAL_FILE, "Changed;")
        );
        var genericCall = await workspace.CallAsync(
            await workspace.AtAsync(LspAction.Callees, PARTIAL_FILE, "Run();\n    }")
        );

        methodDef.Should().Contain("PartialHost.Helper()");
        methodCall.Should().Contain("PartialHost.Helper()");
        propertyDef.Should().Contain("PartialHost.Compute()");
        eventDef.Should().Contain("PartialHost.OnAdd()");
        eventDef.Should().Contain("PartialHost.OnRemove()");
        genericCall.Should().Contain("GenericPartialHost<T>.Work()");
    }
}
