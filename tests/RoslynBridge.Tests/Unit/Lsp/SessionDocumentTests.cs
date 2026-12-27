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

    [Fact(Timeout = 30_000)]
    public async Task FilesCreatedAndDeletedDuringWorkspaceLoadAreAnnouncedOnFirstSyncAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await WriteFileAsync(Root, "Existing.cs", "class Existing {}");
        var removed = await WriteFileAsync(Root, "Removed.cs", "class Removed {}");
        var loadGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeRoslynServer? server = null;
        await using var session = CreateSession(
            Root,
            FakeServer(created =>
            {
                server = created;
                created.ProjectLoad = loadGate.Task;
            })
        );

        var startTask = session.EnsureStartedAsync(cancellationToken);
        // Wait until initialize completed and the server is loading projects
        while (server is null)
        {
            await Task.Yield();
        }

        await server.Initialized.WaitAsync(cancellationToken);
        var added = await WriteFileAsync(Root, "Added.cs", "class Added {}");
        File.Delete(removed);
        loadGate.SetResult();

        (await startTask).ErrorCode().Should().BeNull();
        await RegisterWatchedFilesAsync(server);
        (await session.Connection.Documents.SynchronizeAsync(cancellationToken))
            .ErrorCode()
            .Should()
            .BeNull();

        var watched = await ReceivedAsync(
            session,
            server,
            LspMethods.WORKSPACE_DID_CHANGE_WATCHED_FILES
        );
        watched
            .SelectMany(parameters => parameters!["changes"]!.AsArray())
            .Select(change =>
                (Uri: change!["uri"]!.GetValue<string>(), Type: change["type"]!.GetValue<int>())
            )
            .Should()
            .Contain((new Uri(added).AbsoluteUri, FILE_CREATED))
            .And.Contain((new Uri(removed).AbsoluteUri, FILE_DELETED));
        session.Connection.Documents.IsCreated(Resolved(Root, added)).Should().BeTrue();
    }

    [Fact]
    public async Task UnreadableOrMissingClosedFileDoesNotBlockUnrelatedSynchronizationAsync()
    {
        var good = await WriteFileAsync(Root, "Good.cs", "class Good {}");
        var locked = await WriteFileAsync(Root, "Locked.cs", "class Locked {}");
        var missing = Path.Combine(Root, "Missing.cs");
        var paths = new WorkspacePaths(Root);
        var servers = new List<FakeRoslynServer>();
        await using var session = CreateSession(Root, FakeServer(servers.Add));
        (await session.EnsureStartedAsync(TestCt)).ErrorCode().Should().BeNull();
        await RegisterWatchedFilesAsync(servers[0]);

        await using var exclusiveLock = OperatingSystem.IsWindows()
            ? new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None)
            : null;
        var lockedUnreadable = false;
        try
        {
            if (
                !OperatingSystem.IsWindows()
                && !string.Equals(Environment.UserName, "root", StringComparison.OrdinalIgnoreCase)
            )
            {
                File.SetUnixFileMode(locked, UnixFileMode.None);
                lockedUnreadable = true;
            }

            await File.WriteAllTextAsync(good, CHANGED_TEXT, TestCt);
            var sync = await session.Connection.Documents.SynchronizeFilesAsync(
                [Resolved(Root, good), Resolved(Root, locked), paths.Known(missing)],
                TestCt
            );

            sync.ErrorCode().Should().BeNull();
            var opened = await ReceivedAsync(
                session,
                servers[0],
                LspMethods.TEXT_DOCUMENT_DID_OPEN
            );
            opened
                .Select(parameters => parameters!["textDocument"]!["uri"]!.GetValue<string>())
                .Should()
                .Contain(new Uri(good).AbsoluteUri);
        }
        finally
        {
            if (!OperatingSystem.IsWindows() && lockedUnreadable)
                File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    [Fact]
    public async Task NotifyFailureDuringClosedFileSyncRemainsFatalAsync()
    {
        var good = await WriteFileAsync(Root, "Good.cs", "class Good {}");
        var servers = new List<FakeRoslynServer>();
        await using var session = CreateSession(Root, FakeServer(servers.Add));
        (await session.EnsureStartedAsync(TestCt)).ErrorCode().Should().BeNull();
        servers[0].Crash();
        // Observe the disconnect on the client RPC before sending the next notification
        _ = await session.Connection.RequestAsync<JsonElement?>(
            LspMethods.WORKSPACE_SYMBOL,
            new JsonObject { ["query"] = string.Empty },
            TestCt
        );

        await File.WriteAllTextAsync(good, CHANGED_TEXT, TestCt);
        var failed = await session.Connection.Documents.SynchronizeFilesAsync(
            [Resolved(Root, good)],
            TestCt
        );

        failed.ErrorCode().Should().NotBeNull();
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
