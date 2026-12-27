// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;
using RoslynBridge.Tests.Assertions;
using static RoslynBridge.Tests.Assertions.ResultLines;

namespace RoslynBridge.Tests.Integration.Roslyn;

public sealed partial class RoslynMcpTests
{
    private const string MULTI_TARGET_FIXTURE = "MultiTarget";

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

            public sealed class IntOnlyRepo<TTag> : IRepo<int>
            {
                public void Save(int item) { }
            }

            public sealed class ConcreteIntRepo : IRepo<int>
            {
                public void Save(int item) { }
            }

            public interface IOut<out T>
            {
                T Take();
            }

            public sealed class OutList<T> : IOut<System.Collections.Generic.List<T>>
            {
                public System.Collections.Generic.List<T> Take() => [];
            }

            public sealed class GenericService<T>(IRepo<T> repo)
            {
                public void Forward(T item) => repo.Save(item);
            }

            public static class RepoUses
            {
                public static void ViaInterface(IRepo<int> repo) => repo.Save(1);

                public static void ViaString(IRepo<string> repo) => repo.Save("a");

                public static void ViaOther(IOtherRepo<int> repo) => repo.Save(1);

                public static void ViaBase(BaseRepo<int> repo) => repo.Save(1);

                public static object ViaCovariant(
                    IOut<System.Collections.Generic.IEnumerable<int>> source
                ) => source.Take();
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
                "Save(T item) { }\n}\n\npublic sealed class IntOnlyRepo"
            )
        );
        var intOnlyCallers = await workspace.CallAsync(
            await workspace.AtAsync(
                LspAction.Callers,
                GENERICS_FILE,
                "Save(int item) { }\n}\n\npublic sealed class ConcreteIntRepo"
            )
        );
        var concreteCallers = await workspace.CallAsync(
            await workspace.AtAsync(
                LspAction.Callers,
                GENERICS_FILE,
                "Save(int item) { }\n}\n\npublic interface IOut"
            )
        );
        var covariantCallers = await workspace.CallAsync(
            await workspace.AtAsync(LspAction.Callers, GENERICS_FILE, "Take() => []")
        );

        // SealedRepo<T> and StructRepo<T> implement IRepo<T> but not IOtherRepo<T>;
        // IntOnlyRepo<TTag> and ConcreteIntRepo match IRepo<int> and open IRepo<T> but not IRepo<string>
        sealedCallers
            .Should()
            .Be(
                $"""
                {GENERICS_FILE}:52:17 method Sample.Application.GenericService<T>.Forward(T)
                  through IRepo<T>.Save(T)
                  calls 52:41
                {GENERICS_FILE}:57:24 method Sample.Application.RepoUses.ViaInterface(IRepo<int>)
                  through IRepo<T>.Save(T)
                  calls 57:62
                {GENERICS_FILE}:59:24 method Sample.Application.RepoUses.ViaString(IRepo<string>)
                  through IRepo<T>.Save(T)
                  calls 59:62
                """
            );
        structCallers
            .Should()
            .Be(
                $"""
                {GENERICS_FILE}:52:17 method Sample.Application.GenericService<T>.Forward(T)
                  through IRepo<T>.Save(T)
                  calls 52:41
                {GENERICS_FILE}:57:24 method Sample.Application.RepoUses.ViaInterface(IRepo<int>)
                  through IRepo<T>.Save(T)
                  calls 57:62
                {GENERICS_FILE}:59:24 method Sample.Application.RepoUses.ViaString(IRepo<string>)
                  through IRepo<T>.Save(T)
                  calls 59:62
                """
            );
        derivedCallers
            .Should()
            .Be(
                $"""
                {GENERICS_FILE}:63:24 method Sample.Application.RepoUses.ViaBase(BaseRepo<int>)
                  through BaseRepo<T>.Save(T)
                  calls 63:60
                """
            );
        intOnlyCallers
            .Should()
            .Be(
                $"""
                {GENERICS_FILE}:52:17 method Sample.Application.GenericService<T>.Forward(T)
                  through IRepo<T>.Save(T)
                  calls 52:41
                {GENERICS_FILE}:57:24 method Sample.Application.RepoUses.ViaInterface(IRepo<int>)
                  through IRepo<T>.Save(T)
                  calls 57:62
                """
            );
        concreteCallers
            .Should()
            .Be(
                $"""
                {GENERICS_FILE}:52:17 method Sample.Application.GenericService<T>.Forward(T)
                  through IRepo<T>.Save(T)
                  calls 52:41
                {GENERICS_FILE}:57:24 method Sample.Application.RepoUses.ViaInterface(IRepo<int>)
                  through IRepo<T>.Save(T)
                  calls 57:62
                """
            );
        covariantCallers
            .Should()
            .Be(
                $"""
                {GENERICS_FILE}:65:26 method Sample.Application.RepoUses.ViaCovariant(IOut<IEnumerable<int>>)
                  through IOut<T>.Take()
                  calls 67:17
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
    public async Task ListsCalleesOfAPartialMembersDefiningPartAsync()
    {
        const string PARTIAL_DEF_FILE = "Application/PartialMembers.cs";
        const string PARTIAL_IMPL_FILE = "Application/PartialMembers.Impl.cs";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        await workspace.WriteFileAsync(
            PARTIAL_DEF_FILE,
            """
            using System;

            namespace Sample.Application;

            public sealed partial class PartialHost
            {
                public static string Unrelated => "not a call";
                public partial void Go();
                public partial int Value { get; }
                public partial event Action? Changed;
            }

            public sealed partial class GenericPartialHost<T>
            {
                public partial void Run();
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
        await WriteAndAnalyzeAsync(
            workspace,
            PARTIAL_IMPL_FILE,
            """
            using System;

            namespace Sample.Application;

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
                public partial void Run() => Work();
                private static void Work() { }
            }
            """
        );

        var methodDef = await workspace.CallAsync(
            await workspace.AtAsync(
                LspAction.Callees,
                PARTIAL_DEF_FILE,
                "Go();\n    public partial int"
            )
        );
        var methodDefContext = await workspace.CallAsync(
            (
                await workspace.AtAsync(
                    LspAction.Callees,
                    PARTIAL_DEF_FILE,
                    "Go();\n    public partial int"
                )
            ) with
            {
                Context = true,
            }
        );
        var methodCall = await workspace.CallAsync(
            await workspace.AtAsync(
                LspAction.Callees,
                PARTIAL_DEF_FILE,
                "Go();\n        genericHost"
            )
        );
        var propertyDef = await workspace.CallAsync(
            await workspace.AtAsync(LspAction.Callees, PARTIAL_DEF_FILE, "Value { get; }")
        );
        var eventDef = await workspace.CallAsync(
            await workspace.AtAsync(LspAction.Callees, PARTIAL_DEF_FILE, "Changed;")
        );
        var genericCall = await workspace.CallAsync(
            await workspace.AtAsync(LspAction.Callees, PARTIAL_DEF_FILE, "Run();\n    }")
        );

        methodDef
            .Should()
            .Be(
                $"""
                call sites in {PARTIAL_IMPL_FILE}
                {PARTIAL_IMPL_FILE}:17:25 method Sample.Application.PartialHost.Helper()
                  calls 7:33
                """
            );
        methodDefContext
            .Should()
            .Be(
                $"""
                call sites in {PARTIAL_IMPL_FILE}
                {PARTIAL_IMPL_FILE}:17:25 method Sample.Application.PartialHost.Helper()
                  7:33 public partial void Go() => Helper();
                """
            );
        methodCall
            .Should()
            .Be(
                $"""
                call sites in {PARTIAL_IMPL_FILE}
                {PARTIAL_IMPL_FILE}:17:25 method Sample.Application.PartialHost.Helper()
                  calls 7:33
                """
            );
        propertyDef
            .Should()
            .Be(
                $"""
                call sites in {PARTIAL_IMPL_FILE}
                {PARTIAL_IMPL_FILE}:18:24 method Sample.Application.PartialHost.Compute()
                  calls 9:33
                """
            );
        eventDef
            .Should()
            .Be(
                $"""
                call sites in {PARTIAL_IMPL_FILE}
                {PARTIAL_IMPL_FILE}:19:25 method Sample.Application.PartialHost.OnAdd()
                  calls 13:16
                {PARTIAL_IMPL_FILE}:20:25 method Sample.Application.PartialHost.OnRemove()
                  calls 14:19
                """
            );
        genericCall
            .Should()
            .Be(
                $"""
                call sites in {PARTIAL_IMPL_FILE}
                {PARTIAL_IMPL_FILE}:26:25 method Sample.Application.GenericPartialHost<T>.Work()
                  calls 25:34
                """
            );
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ListsCalleesOfAGeneratedPartialMethodWithoutGeneratedPositionsAsync()
    {
        const string GENERATED_PARTIAL_FILE = "Application/GeneratedPartial.cs";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        await WriteAndAnalyzeAsync(
            workspace,
            GENERATED_PARTIAL_FILE,
            """
            using System.Text.RegularExpressions;

            namespace Sample.Application;

            public sealed partial class RegexHolder
            {
                [GeneratedRegex("abc")]
                public static partial Regex Pattern();
            }
            """
        );

        var callees = await workspace.CallAsync(
            await workspace.AtAsync(LspAction.Callees, GENERATED_PARTIAL_FILE, "Pattern();")
        );

        callees.Should().NotContain("calls ");
        callees.Should().NotContain("call sites in ");
    }
}
