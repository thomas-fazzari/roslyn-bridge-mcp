// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;
using RoslynBridge.Tests.Assertions;
using RoslynBridge.Tests.Fakes;
using static RoslynBridge.Tests.Fakes.LspSymbolJson;
using static RoslynBridge.Tests.Unit.TestHelpers;

namespace RoslynBridge.Tests.Unit.Features.Navigate;

public sealed class AmbiguousSymbolTests : TempWorkspaceTests
{
    private const int ENUM_KIND = 10;
    private const int ENUM_MEMBER_KIND = 22;
    private const int ENUM_MEMBER_LINE = 2;

    [Fact]
    public async Task TypeOnlyActionsResolveANameSharedWithAnEnumMemberToTheTypeAsync()
    {
        var folder = await WriteFileAsync(Root, "Folder.cs", "class Folder {}\n");
        var kinds = await WriteFileAsync(Root, "Kinds.cs", "enum ItemKind { Folder }\n");
        await using var session = CreateSession(
            Root,
            FakeSymbolServer.With(
                workspace: new(StringComparer.Ordinal)
                {
                    ["Folder"] =
                    [
                        WorkspaceSymbol("Folder", folder),
                        WorkspaceSymbol("Folder", kinds, ENUM_MEMBER_KIND, ENUM_MEMBER_LINE, 4),
                    ],
                },
                documents: new(StringComparer.Ordinal)
                {
                    ["Folder.cs"] = [DocumentSymbol("Folder", DocumentMethod("Add()"))],
                    ["Kinds.cs"] =
                    [
                        DocumentSymbol(
                            "ItemKind",
                            ENUM_KIND,
                            0,
                            DocumentSymbol("Folder", ENUM_MEMBER_KIND, ENUM_MEMBER_LINE)
                        ),
                    ],
                }
            )
        );
        using var tool = CreateTool(Root, session);

        var members = await tool.ExecuteAsync(
            new LspRequest { Action = LspAction.Members, Symbol = "Folder" },
            TestCt
        );
        var source = await tool.ExecuteAsync(
            new LspRequest { Action = LspAction.Source, Symbol = "Folder" },
            TestCt
        );

        members.Should().BeSuccessful();
        ResponseText(members).Should().Contain("method Add()");
        // Source reads any declaration, so the enum member stays a candidate
        source.Should().BeError(ErrorCodes.AMBIGUOUS_SYMBOL);
    }
}
