// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;
using RoslynBridge.Lsp;
using RoslynBridge.Lsp.Protocol;
using static RoslynBridge.Tests.Unit.TestHelpers;

namespace RoslynBridge.Tests.Integration.Roslyn;

public sealed partial class RoslynMcpTests
{
    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ChecksNewlyAddedInactiveBranchInExistingFileAsync()
    {
        const string FILE = "Application/AddedInactive.cs";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        const string BEFORE = """
            namespace Sample.Application;

            public sealed class AddedInactive
            {
            #if F1
                public int A1 => 1;
            #endif
            #if F2
                public int A2 => 2;
            #endif
            #if F3
                public int A3 => 3;
            #endif
            #if F4
                public int A4 => 4;
            #endif
            #if F5
                public int A5 => 5;
            #endif
            #if F6
                public int A6 => 6;
            #endif
            #if F7
                public int A7 => 7;
            #endif
            #if F8
                public int A8 => 8;
            #endif
            }
            """;
        await WriteAndAnalyzeAsync(workspace, FILE, BEFORE);

        var check = await CheckEditAsync(
            workspace,
            (
                FILE,
                BEFORE.Replace(
                    "#endif\n}",
                    """
                    #endif
                    #if generated
                        private Nope? _missing;
                    #endif
                    }
                    """,
                    StringComparison.Ordinal
                )
            )
        );

        check
            .Broken.Should()
            .ContainSingle(error =>
                error.Path == workspace.FilePath(FILE)
                && error.Origin == new InactiveCode("generated")
                && error.Code == "CS0246"
            );
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ChecksLostIndexersOperatorsBaseInterfacesAndPrimaryConstructorsAsync()
    {
        const string DECL_FILE = "Application/LostShape.cs";
        const string USE_FILE = "Application/LostShapeUse.cs";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        await workspace.WriteFileAsync(
            DECL_FILE,
            """
            namespace Sample.Application;

            public delegate void ShapeHandler(int value);

            public interface IShapeMarker { }

            public sealed class ShapeBox(int seed) : IShapeMarker
            {
                public int Seed => seed;

                public int this[int index] => index;

                public static ShapeBox operator +(ShapeBox left, ShapeBox right) => left;

                public static ShapeBox operator -(ShapeBox left, ShapeBox right) => left;

                public static void Go(int[] values) { }
            }
            """
        );
        await WriteAndAnalyzeAsync(
            workspace,
            USE_FILE,
            """
            namespace Sample.Application;

            public static class ShapeUse
            {
            #if NEVER
                public static int Index(ShapeBox box) => box[0];

                public static ShapeBox Add(ShapeBox left, ShapeBox right) => left + right;

                public static IShapeMarker Mark(ShapeBox box) => box;

                public static ShapeBox Create() => new(1);

                public static int Unbound() => Missing.Thing.Seed + Missing.Thing.Go() + Missing.Thing.ShapeHandler();
            #endif
            }
            """
        );

        var removedIndexer = await CheckEditAsync(
            workspace,
            (
                DECL_FILE,
                """
                namespace Sample.Application;

                public interface IShapeMarker { }

                public sealed class ShapeBox(int seed) : IShapeMarker
                {
                    public int Seed => seed;

                    public static ShapeBox operator +(ShapeBox left, ShapeBox right) => left;

                    public static ShapeBox operator -(ShapeBox left, ShapeBox right) => left;
                }
                """
            )
        );
        var removedOperator = await CheckEditAsync(
            workspace,
            (
                DECL_FILE,
                """
                namespace Sample.Application;

                public interface IShapeMarker { }

                public sealed class ShapeBox(int seed) : IShapeMarker
                {
                    public int Seed => seed;

                    public int this[int index] => index;

                    public static ShapeBox operator -(ShapeBox left, ShapeBox right) => left;
                }
                """
            )
        );
        var removedInterface = await CheckEditAsync(
            workspace,
            (
                DECL_FILE,
                """
                namespace Sample.Application;

                public interface IShapeMarker { }

                public sealed class ShapeBox(int seed)
                {
                    public int Seed => seed;

                    public int this[int index] => index;

                    public static ShapeBox operator +(ShapeBox left, ShapeBox right) => left;

                    public static ShapeBox operator -(ShapeBox left, ShapeBox right) => left;
                }
                """
            )
        );
        var changedPrimaryCtor = await CheckEditAsync(
            workspace,
            (
                DECL_FILE,
                """
                namespace Sample.Application;

                public interface IShapeMarker { }

                public sealed class ShapeBox(string seed) : IShapeMarker
                {
                    public int Seed => seed.Length;

                    public int this[int index] => index;

                    public static ShapeBox operator +(ShapeBox left, ShapeBox right) => left;

                    public static ShapeBox operator -(ShapeBox left, ShapeBox right) => left;
                }
                """
            )
        );
        var changedPropertyType = await CheckEditAsync(
            workspace,
            (
                DECL_FILE,
                """
                namespace Sample.Application;

                public delegate void ShapeHandler(string value);

                public interface IShapeMarker { }

                public sealed class ShapeBox(int seed) : IShapeMarker
                {
                    public long Seed => seed;

                    public int this[int index] => index;

                    public static ShapeBox operator +(ShapeBox left, ShapeBox right) => left;

                    public static ShapeBox operator -(ShapeBox left, ShapeBox right) => left;

                    public static void Go(params int[] values) { }
                }
                """
            )
        );

        removedIndexer
            .Broken.Should()
            .Contain(error =>
                error.Path == workspace.FilePath(USE_FILE)
                && error.Origin == new InactiveCode("NEVER")
                && error.Code == "CS0021"
            );
        removedOperator
            .Broken.Should()
            .Contain(error =>
                error.Path == workspace.FilePath(USE_FILE)
                && error.Origin == new InactiveCode("NEVER")
                && error.Code == "CS0019"
            );
        removedInterface
            .Broken.Should()
            .Contain(error =>
                error.Path == workspace.FilePath(USE_FILE)
                && error.Origin == new InactiveCode("NEVER")
                && error.Code == "CS0029"
            );
        changedPrimaryCtor
            .Broken.Should()
            .Contain(error =>
                error.Path == workspace.FilePath(USE_FILE)
                && error.Origin == new InactiveCode("NEVER")
                && error.Code == "CS1503"
            );
        changedPropertyType.Unbound.Should().BeEmpty();
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ChecksMemberTypeChangeAgainstGeneratedCodeAsync()
    {
        const string TEXTS_FILE = "Application/Texts.cs";
        await using var workspace = await FrameworksAsync(TestContext.Current.CancellationToken);

        var check = await CheckEditAsync(
            workspace,
            (
                TEXTS_FILE,
                """
                namespace Sample.Application;

                public static class Texts
                {
                    public static int Prefix() => 1;
                }
                """
            )
        );

        check
            .Broken.Should()
            .Contain(error =>
                error.Path == "Welcome.g.cs"
                && error.Origin == new GeneratedCode()
                && error.Code == "CS0029"
            );
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task DoesNotHideNewErrorInCreatedFileBehindSamePositionErrorInExistingFileAsync()
    {
        const string EXISTING_FILE = "Application/ExistingBroken.cs";
        const string CREATED_FILE = "Application/CreatedBroken.cs";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        const string EXISTING_TEXT = """
            #if NEVER
            class A { NopeA _a; }
            #endif
            """;
        await WriteAndAnalyzeAsync(workspace, EXISTING_FILE, EXISTING_TEXT);

        var differentMessage = await CheckEditAsync(
            workspace,
            (EXISTING_FILE, EXISTING_TEXT + "\n"),
            (
                CREATED_FILE,
                """
                #if NEVER
                class B { NopeB _b; }
                #endif
                """
            )
        );
        var sameMessage = await CheckEditAsync(
            workspace,
            (EXISTING_FILE, EXISTING_TEXT + "\n"),
            (
                CREATED_FILE,
                """
                #if NEVER
                class B { NopeA _b; }
                #endif
                """
            )
        );
        var replacedFile = await CheckEditAsync(
            workspace,
            (EXISTING_FILE, null),
            (
                CREATED_FILE,
                """
                #if NEVER
                class B { NopeB _b; }
                #endif
                """
            )
        );

        differentMessage
            .Broken.Should()
            .ContainSingle(error =>
                error.Path == workspace.FilePath(CREATED_FILE)
                && error.Origin == new InactiveCode("NEVER")
                && error.Code == "CS0246"
            );
        sameMessage
            .Broken.Should()
            .ContainSingle(error =>
                error.Path == workspace.FilePath(CREATED_FILE)
                && error.Origin == new InactiveCode("NEVER")
                && error.Code == "CS0246"
            );
        replacedFile.Broken.Should().BeEmpty();
    }

    [Fact(Explicit = true, Timeout = TEST_TIMEOUT_MILLISECONDS)]
    public async Task ChecksNewlyAddedInactiveBranchAcrossProjectsWithConditionalGlobalUsingAsync()
    {
        const string USINGS_FILE = "Application/ConditionalGlobalUsing.cs";
        const string APP_FILE = "Application/ConditionalApp.cs";
        const string CONTRACT_FILE = "Contracts/ConditionalContract.cs";
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var workspace = await RoslynTestWorkspace.CreateAsync(cancellationToken);
        await workspace.WriteFileAsync(
            USINGS_FILE,
            """
            #if NEVER
            global using System.Text;
            #endif
            """
        );
        await workspace.WriteFileAsync(
            APP_FILE,
            """
            namespace Sample.Application;

            public sealed class ConditionalApp { }
            """
        );
        await WriteAndAnalyzeAsync(
            workspace,
            CONTRACT_FILE,
            """
            namespace Sample.Contracts;

            public sealed class ConditionalContract { }
            """
        );

        var check = await CheckEditAsync(
            workspace,
            (
                APP_FILE,
                """
                namespace Sample.Application;

                public sealed class ConditionalApp
                {
                    public int Value => 1;
                }
                """
            ),
            (
                CONTRACT_FILE,
                """
                namespace Sample.Contracts;

                public sealed class ConditionalContract
                {
                #if NEVER
                    private Nope? _missing;
                #endif
                }
                """
            )
        );

        check
            .Broken.Should()
            .ContainSingle(error =>
                error.Path == workspace.FilePath(CONTRACT_FILE)
                && error.Origin == new InactiveCode("NEVER")
                && error.Code == "CS0246"
            );
    }

    private static async Task<EditCheck> CheckEditAsync(
        RoslynTestWorkspace workspace,
        params (string RelativePath, string? Text)[] files
    )
    {
        var message = new JsonObject
        {
            ["files"] = new JsonArray([
                .. files.Select(file => new JsonObject
                {
                    ["path"] = workspace.FilePath(file.RelativePath),
                    ["text"] = file.Text,
                }),
            ]),
        };
        var raw = await workspace.CallAsync(
            new LspRequest
            {
                Action = LspAction.Request,
                Method = LspMethods.WORKSPACE_DISPATCH_EXTENSION_MESSAGE,
                Parameters = new JsonObject
                {
                    ["messageName"] = RoslynExtension.CHECK_EDIT_MESSAGE,
                    ["message"] = message.ToJsonString(),
                },
                Apply = true,
            }
        );
        var response = JsonNode.Parse(raw)!["response"]!.GetValue<string>();
        return LspJson.Parse<EditCheck>(response).Succeeded();
    }
}
