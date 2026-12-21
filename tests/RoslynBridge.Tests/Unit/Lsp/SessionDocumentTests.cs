// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Lsp;
using RoslynBridge.Lsp.Protocol;
using RoslynBridge.Tests.Fakes;
using static RoslynBridge.Tests.Unit.TestHelpers;

namespace RoslynBridge.Tests.Unit.Lsp;

public sealed class SessionDocumentTests : TempWorkspaceTests
{
    private const string CHANGED_TEXT = "class B {}";
    private const int FILE_CREATED = 1;
    private const int FILE_DELETED = 3;

    [Fact]
    public async Task ConcurrentOpensOfOneFileSendOneDidOpenAsync()
    {
        var path = await WriteFileAsync(Root, "Greeter.cs", "class A {}");
        var servers = new List<FakeRoslynServer>();
        await using var session = CreateSession(Root, FakeServer(servers.Add));
        (await session.EnsureStartedAsync(TestCt)).ErrorCode().Should().BeNull();

        var opened = await Task.WhenAll(
            Enumerable
                .Range(0, 8)
                .Select(_ => session.Connection.Documents.OpenAsync(Resolved(Root, path), TestCt))
        );

        opened.Should().AllSatisfy(result => result.ErrorCode().Should().BeNull());

        (await ReceivedAsync(session, servers[0], LspMethods.TEXT_DOCUMENT_DID_OPEN))
            .Should()
            .ContainSingle();
    }

    [Fact]
    public async Task FileGivenInAnotherCasingIsNeitherAnnouncedNorOpenedTwiceAsync()
    {
        SkipOnCaseSensitiveFileSystem();
        var path = await WriteFileAsync(Root, "Greeter.cs", "class A {}");
        var servers = new List<FakeRoslynServer>();
        await using var session = CreateSession(Root, FakeServer(servers.Add));
        (await session.EnsureStartedAsync(TestCt)).ErrorCode().Should().BeNull();
        await RegisterWatchedFilesAsync(servers[0]);
        var other = Resolved(Root, "greeter.cs");

        (await session.Connection.Documents.SynchronizeNewFilesAsync([other], TestCt))
            .ErrorCode()
            .Should()
            .BeNull();
        (await session.Connection.Documents.OpenAsync(other, TestCt)).Succeeded();
        (await session.Connection.Documents.OpenAsync(Resolved(Root, path), TestCt)).Succeeded();
        (await session.Connection.Documents.SynchronizeWorkspaceAsync(TestCt)).Succeeded();

        // The macOS watcher can report the write made before it started, which opens and closes the file once
        var opened = await ReceivedAsync(session, servers[0], LspMethods.TEXT_DOCUMENT_DID_OPEN);
        var closed = await ReceivedAsync(session, servers[0], LspMethods.TEXT_DOCUMENT_DID_CLOSE);
        (opened.Count - closed.Count).Should().Be(1);
        var watched = await ReceivedAsync(
            session,
            servers[0],
            LspMethods.WORKSPACE_DID_CHANGE_WATCHED_FILES
        );
        watched
            .SelectMany(parameters => parameters!["changes"]!.AsArray())
            .Select(change => change!["type"]!.GetValue<int>())
            .Should()
            .NotContain(FILE_CREATED);
    }

    [Fact]
    public async Task SendsSameLengthEditsButNotTouchedFilesAsync()
    {
        var path = await WriteFileAsync(Root, "Greeter.cs", "class A {}");
        var written = File.GetLastWriteTimeUtc(path);
        var servers = new List<FakeRoslynServer>();
        await using var session = CreateSession(Root, FakeServer(servers.Add));
        (await session.EnsureStartedAsync(TestCt)).ErrorCode().Should().BeNull();
        (await session.Connection.Documents.OpenAsync(Resolved(Root, path), TestCt)).Succeeded();

        File.SetLastWriteTimeUtc(path, written.AddSeconds(1));
        (await session.Connection.Documents.SynchronizeAsync(TestCt)).ErrorCode().Should().BeNull();
        (await ReceivedAsync(session, servers[0], LspMethods.TEXT_DOCUMENT_DID_CHANGE))
            .Should()
            .BeEmpty();

        await File.WriteAllTextAsync(path, CHANGED_TEXT, TestCt);
        File.SetLastWriteTimeUtc(path, written.AddSeconds(2));
        (await session.Connection.Documents.SynchronizeAsync(TestCt)).ErrorCode().Should().BeNull();

        var changes = await ReceivedAsync(session, servers[0], LspMethods.TEXT_DOCUMENT_DID_CHANGE);
        var change = changes.Should().ContainSingle().Subject;
        change!["contentChanges"]![0]!["text"]!.GetValue<string>().Should().Be(CHANGED_TEXT);
    }

    [Fact]
    public async Task DeletedFileClosesItsDocumentAndIsReportedAsDeletedAsync()
    {
        var path = await WriteFileAsync(Root, "Greeter.cs", "class A {}");
        var servers = new List<FakeRoslynServer>();
        await using var session = CreateSession(Root, FakeServer(servers.Add));
        (await session.EnsureStartedAsync(TestCt)).ErrorCode().Should().BeNull();
        (await session.Connection.Documents.OpenAsync(Resolved(Root, path), TestCt)).Succeeded();
        await RegisterWatchedFilesAsync(servers[0]);

        File.Delete(path);
        (await session.Connection.Documents.SynchronizeWorkspaceAsync(TestCt)).Succeeded();

        var uri = new Uri(path).AbsoluteUri;
        var closed = await ReceivedAsync(session, servers[0], LspMethods.TEXT_DOCUMENT_DID_CLOSE);
        closed
            .Select(parameters => parameters!["textDocument"]!["uri"]!.GetValue<string>())
            .Should()
            .Equal(uri);
        var watched = await ReceivedAsync(
            session,
            servers[0],
            LspMethods.WORKSPACE_DID_CHANGE_WATCHED_FILES
        );
        watched
            .SelectMany(parameters => parameters!["changes"]!.AsArray())
            .Select(change =>
                (Uri: change!["uri"]!.GetValue<string>(), Type: change["type"]!.GetValue<int>())
            )
            .Should()
            .Contain((uri, FILE_DELETED));
    }

    [Fact]
    public async Task FileWatchRegisteredDuringShutdownStaysWithItsProcessAsync()
    {
        var servers = new List<FakeRoslynServer>();
        await using var session = CreateSession(Root, FakeServer(servers.Add));
        (await session.EnsureStartedAsync(TestCt)).ErrorCode().Should().BeNull();
        servers[0].OnShutdown = () => RegisterWatchedFilesAsync(servers[0]);
        session.RequireReload(session.Generation);
        (await session.EnsureStartedAsync(TestCt)).ErrorCode().Should().BeNull();

        var path = await WriteFileAsync(Root, "Added.cs", "class Added {}");
        (await session.Connection.Documents.SynchronizeFilesAsync([Resolved(Root, path)], TestCt))
            .ErrorCode()
            .Should()
            .BeNull();

        (await ReceivedAsync(session, servers[1], LspMethods.WORKSPACE_DID_CHANGE_WATCHED_FILES))
            .Should()
            .BeEmpty();
    }

    private static Task<JsonNode?> RegisterWatchedFilesAsync(FakeRoslynServer server) =>
        server.RequestClientAsync(
            LspMethods.CLIENT_REGISTER_CAPABILITY,
            new JsonObject
            {
                ["registrations"] = new JsonArray(
                    new JsonObject
                    {
                        ["id"] = "watched-files",
                        ["method"] = LspMethods.WORKSPACE_DID_CHANGE_WATCHED_FILES,
                    }
                ),
            },
            TestCt
        );

    private static async Task<List<JsonNode?>> ReceivedAsync(
        RoslynSession session,
        FakeRoslynServer server,
        string method
    )
    {
        // Roslyn answers a request after the notifications that precede it
        await session.Connection.RequestAsync<JsonElement?>(
            LspMethods.WORKSPACE_SYMBOL,
            new JsonObject { ["query"] = string.Empty },
            TestCt
        );
        return
        [
            .. server
                .Notifications.Where(notification =>
                    string.Equals(notification.Method, method, StringComparison.Ordinal)
                )
                .Select(notification => notification.Parameters),
        ];
    }
}
