// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;

namespace RoslynBridge.Tests.Integration.Roslyn;

public sealed partial class RoslynMcpTests
{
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
    public async Task ListsImplicitCallersForIndexesAndListPatternsAsync()
    {
        const string INDEX_FILE = "Application/ImplicitIndexes.cs";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        await WriteAndAnalyzeAsync(
            workspace,
            INDEX_FILE,
            """
            using System;

            namespace Sample.Application;

            public sealed class Buffer
            {
                public int Count => 2;
                public int this[int index]
                {
                    get => index;
                    set { }
                }
                public Buffer Slice(int start, int length) => this;
            }

            public sealed class BufferHost
            {
                public Buffer Items { get; } = new();
            }

            public static class IndexUses
            {
                public static int? Conditional(Buffer? buffer) => buffer?[^1];

                public static int Parenthesized(Buffer buffer) => buffer[(^1)];

                public static int Variable(Buffer buffer, Index index) => buffer[index];

                public static BufferHost Initializer() => new() { Items = { [^1] = 5 } };

                public static bool ListMatch(Buffer buffer) => buffer is [1, 2];

                public static bool SliceMatch(Buffer buffer) => buffer is [1, .. var rest];
            }
            """
        );

        var count = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Callers, Symbol = "Buffer.Count" }
        );
        var indexer = await workspace.CallAsync(
            await workspace.AtAsync(LspAction.Callers, INDEX_FILE, "this[int index]")
        );
        var slice = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Callers, Symbol = "Buffer.Slice" }
        );

        count
            .Should()
            .Be(
                $"""
                {INDEX_FILE}:23:24 method Sample.Application.IndexUses.Conditional(Buffer?)
                  calls 23:63
                {INDEX_FILE}:25:23 method Sample.Application.IndexUses.Parenthesized(Buffer)
                  calls 25:62
                {INDEX_FILE}:27:23 method Sample.Application.IndexUses.Variable(Buffer, Index)
                  calls 27:70
                {INDEX_FILE}:29:30 method Sample.Application.IndexUses.Initializer()
                  calls 29:66
                {INDEX_FILE}:31:24 method Sample.Application.IndexUses.ListMatch(Buffer)
                  calls 31:62
                {INDEX_FILE}:33:24 method Sample.Application.IndexUses.SliceMatch(Buffer)
                  calls 33:63
                """
            );
        indexer
            .Should()
            .Be(
                $"""
                {INDEX_FILE}:23:24 method Sample.Application.IndexUses.Conditional(Buffer?)
                  calls 23:62
                {INDEX_FILE}:25:23 method Sample.Application.IndexUses.Parenthesized(Buffer)
                  calls 25:61
                {INDEX_FILE}:27:23 method Sample.Application.IndexUses.Variable(Buffer, Index)
                  calls 27:69
                {INDEX_FILE}:29:30 method Sample.Application.IndexUses.Initializer()
                  calls 29:65
                {INDEX_FILE}:31:24 method Sample.Application.IndexUses.ListMatch(Buffer)
                  calls 31:62
                {INDEX_FILE}:33:24 method Sample.Application.IndexUses.SliceMatch(Buffer)
                  calls 33:63
                """
            );
        slice
            .Should()
            .Be(
                $"""
                {INDEX_FILE}:33:24 method Sample.Application.IndexUses.SliceMatch(Buffer)
                  calls 33:67
                """
            );
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ListsImplicitCallersForConditionAndShortCircuitOperatorsAsync()
    {
        const string CONDITION_FILE = "Application/ImplicitConditions.cs";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        await WriteAndAnalyzeAsync(
            workspace,
            CONDITION_FILE,
            """
            using System;

            namespace Sample.Application;

            public readonly struct Flag
            {
                public static bool operator true(Flag value) => true;
                public static bool operator false(Flag value) => false;
                public static Flag operator &(Flag left, Flag right) => left;
                public static Flag operator |(Flag left, Flag right) => left;
            }

            public static class ConditionUses
            {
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
            }
            """
        );

        var opTrue = await workspace.CallAsync(
            await workspace.AtAsync(LspAction.Callers, CONDITION_FILE, "true(Flag value)")
        );
        var opFalse = await workspace.CallAsync(
            await workspace.AtAsync(LspAction.Callers, CONDITION_FILE, "false(Flag value)")
        );
        var shortCircuitCallees = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Callees, Symbol = "ConditionUses.ShortCircuit" }
        );

        opTrue
            .Should()
            .Be(
                $"""
                {CONDITION_FILE}:15:24 method Sample.Application.ConditionUses.CatchWhen(Flag)
                  calls 18:33
                {CONDITION_FILE}:21:24 method Sample.Application.ConditionUses.SwitchWhen(Flag)
                  calls 25:25
                {CONDITION_FILE}:30:23 method Sample.Application.ConditionUses.ArmWhen(Flag)
                  calls 33:20
                {CONDITION_FILE}:37:24 method Sample.Application.ConditionUses.ShortCircuit(Flag, Flag)
                  calls 37:79
                """
            );
        opFalse
            .Should()
            .Be(
                $"""
                {CONDITION_FILE}:37:24 method Sample.Application.ConditionUses.ShortCircuit(Flag, Flag)
                  calls 37:69
                """
            );
        shortCircuitCallees
            .Should()
            .Be(
                $"""
                {CONDITION_FILE}:7:33 operator Sample.Application.Flag.operator true(Flag)
                  calls 37:79
                {CONDITION_FILE}:8:33 operator Sample.Application.Flag.operator false(Flag)
                  calls 37:69
                {CONDITION_FILE}:9:33 operator Sample.Application.Flag.operator &(Flag, Flag)
                  calls 37:69
                {CONDITION_FILE}:10:33 operator Sample.Application.Flag.operator |(Flag, Flag)
                  calls 37:79
                """
            );
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ListsInheritedEnumeratorDisposeWithoutUnrelatedInterfaceLoopsAsync()
    {
        const string DISPOSE_FILE = "Application/InheritedDispose.cs";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        await WriteAndAnalyzeAsync(
            workspace,
            DISPOSE_FILE,
            """
            using System;
            using System.Collections.Generic;
            using System.Threading.Tasks;

            namespace Sample.Application;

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

            public class InterfaceBaseDisposable : IDisposable
            {
                public void Dispose() { }
            }

            public sealed class DerivedIntEnumerator : InterfaceBaseDisposable, IEnumerator<int>
            {
                public int Current => 0;
                object System.Collections.IEnumerator.Current => 0;
                public bool MoveNext() => false;
                public void Reset() { }
            }

            public class UnrelatedResource : IDisposable, IAsyncDisposable
            {
                public void Dispose() { }

                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public static class DisposeUses
            {
                public static void LoopInherited(DerivedSequence sequence)
                {
                    foreach (var item in sequence) { }
                }

                public static async Task UnrelatedLoopsAsync(
                    IEnumerable<int> syncItems,
                    IEnumerable<string> stringItems,
                    IAsyncEnumerable<int> asyncItems
                )
                {
                    foreach (var item in syncItems) { }

                    foreach (var item in stringItems) { }

                    await foreach (var item in asyncItems) { }
                }
            }
            """
        );

        var inherited = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Callers, Symbol = "BaseDisposable.Dispose" }
        );
        var viaInterface = await workspace.CallAsync(
            new LspRequest
            {
                Action = LspAction.Callers,
                Symbol = "InterfaceBaseDisposable.Dispose",
            }
        );
        var unrelatedSync = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Callers, Symbol = "UnrelatedResource.Dispose" }
        );
        var unrelatedAsync = await workspace.CallAsync(
            new LspRequest { Action = LspAction.Callers, Symbol = "UnrelatedResource.DisposeAsync" }
        );

        inherited
            .Should()
            .Be(
                $"""
                {DISPOSE_FILE}:45:24 method Sample.Application.DisposeUses.LoopInherited(DerivedSequence)
                  calls 47:9
                """
            );
        viaInterface
            .Should()
            .Be(
                $"""
                {DISPOSE_FILE}:50:30 method Sample.Application.DisposeUses.UnrelatedLoopsAsync(IEnumerable<int>, IEnumerable<string>, IAsyncEnumerable<int>)
                  through IDisposable.Dispose()
                  calls 56:9
                """
            );
        unrelatedSync
            .Should()
            .Be("no callers\nreflection or code outside the workspace may still call the member");
        unrelatedAsync
            .Should()
            .Be("no callers\nreflection or code outside the workspace may still call the member");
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
}
