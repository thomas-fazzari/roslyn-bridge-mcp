// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;
using RoslynBridge.Edits;
using RoslynBridge.Lsp.Protocol;
using static RoslynBridge.Tests.Unit.TestHelpers;

namespace RoslynBridge.Tests.Unit.Edits;

public sealed class WorkspaceEditServiceTests : TempWorkspaceTests
{
    private readonly string _outside = Directory
        .CreateTempSubdirectory("roslyn-bridge-tests-outside-")
        .FullName;

    [Theory]
    [InlineData("\u2028")]
    [InlineData("\u2029")]
    [InlineData("\u0085")]
    public async Task ApplyCountsUnicodeLineSeparatorsLikeRoslynAsync(string separator)
    {
        var path = Path.Combine(Root, SOURCE_FILE);
        await File.WriteAllTextAsync(path, $"// a{separator}b\nclass C {{}}\n", TestCt);
        var service = CreateService();
        var snapshot = Snapshot(Root);
        var edit = WorkspaceChanges(path, TextEdit(2, 6, 2, 7, "D"));

        await service.ApplyAsync(Parse(edit), snapshot, TestCt);

        (await File.ReadAllTextAsync(path, TestCt))
            .Should()
            .Be($"// a{separator}b\nclass D {{}}\n");
    }

    [Fact]
    public async Task ApplyPreservesUtf8BomCrLfAndUtf16PositionsAsync()
    {
        var path = Path.Combine(Root, SOURCE_FILE);
        await File.WriteAllBytesAsync(
            path,
            [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("// 😀 name\r\nclass C {}\r\n")],
            TestCt
        );
        var service = CreateService();
        var snapshot = Snapshot(Root);
        var edit = WorkspaceChanges(path, TextEdit(0, 6, 0, 10, "value"));

        var result = (await service.ApplyAsync(Parse(edit), snapshot, TestCt))
            .Value.Should()
            .BeOfType<EditReceipt>()
            .Subject;

        result.Applied.Should().BeTrue();
        var bytes = await File.ReadAllBytesAsync(path, TestCt);
        bytes
            .Should()
            .Equal([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("// 😀 value\r\nclass C {}\r\n")]);
    }

    [Fact]
    public async Task ApplyReportsCompletedWritesWhenLaterDeleteFailsAsync()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("This test requires Unix directory permissions.");
            return;
        }

        Assert.SkipWhen(
            string.Equals(Environment.UserName, "root", StringComparison.OrdinalIgnoreCase),
            "The root user bypasses Unix directory permissions."
        );

        var first = await WriteFileAsync(Root, "First.cs", "class First {}");
        var directory = Directory.CreateDirectory(Path.Combine(Root, "Nested"));
        var deleted = await WriteFileAsync(
            Root,
            Path.Combine("Nested", "Delete.cs"),
            "class Delete {}"
        );
        var service = CreateService();
        var snapshot = Snapshot(Root);
        var edit = DocumentChanges(
            DocumentEdit(first, version: null, TextEdit(0, 6, 0, 11, "Changed")),
            DeleteFile(deleted)
        );
        var originalMode = File.GetUnixFileMode(directory.FullName);
        File.SetUnixFileMode(directory.FullName, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        try
        {
            var result = await service.ApplyAsync(Parse(edit), snapshot, TestCt);
            var failure = result.Value.Should().BeOfType<EditFailure>().Subject;

            failure.Phase.Should().Be(EditApplicationPhase.Write);
            failure.FailedPath.Should().Be(Path.Combine("Nested", "Delete.cs"));
            failure.FailedOperation.Should().Be(FileChange.Delete);
            failure.Code.Should().Be(ErrorCodes.IO);
            failure.Receipt.Applied.Should().BeFalse();
            failure
                .Receipt.Operations.Should()
                .Equal(new FileOperation("First.cs", FileChange.Change));
            await AssertFileTextAsync(first, "class Changed {}");
            File.Exists(deleted).Should().BeTrue();
        }
        finally
        {
            File.SetUnixFileMode(directory.FullName, originalMode);
        }
    }

    [Fact]
    public async Task PreviewDoesNotChangeFilesAsync()
    {
        var path = await WriteFileAsync(Root, SOURCE_FILE, "class A {}");
        var service = CreateService();
        var snapshot = Snapshot(Root);

        var (preview, _) = (
            await service.PreviewAsync(
                Parse(WorkspaceChanges(path, TextEdit(0, 6, 0, 7, "B"))),
                snapshot,
                TestCt
            )
        ).Succeeded();

        preview.Should().ContainSingle().Which.Changes[0].After.Should().Be("class B {}");
        await AssertFileTextAsync(path, "class A {}");
    }

    [Fact]
    public async Task GlobalPreviewBudgetDoesNotLimitAppliedFilesAsync()
    {
        const int FILE_COUNT = 64;
        var before = new string('a', EditedDocument.MAXIMUM_PREVIEW_CHARACTERS + 100);
        var after = new string('b', before.Length);
        var changes = new JsonObject();
        var paths = new string[FILE_COUNT];
        for (var index = 0; index < FILE_COUNT; index++)
        {
            var path = await WriteFileAsync(
                Root,
                string.Create(CultureInfo.InvariantCulture, $"Source{index}.cs"),
                before
            );
            paths[index] = path;
            changes[new Uri(path).AbsoluteUri] = new JsonArray(
                TextEdit(0, 0, 0, before.Length, after)
            );
        }

        var edit = new JsonObject { ["changes"] = changes };
        var service = CreateService();
        var snapshot = Snapshot(Root);

        var (preview, _) = (await service.PreviewAsync(Parse(edit), snapshot, TestCt)).Succeeded();
        var rendered = ResponseText(
            new ProposalPreview("proposal", preview, Command: null).ToResponse()
        );

        preview.Should().HaveCount(FILE_COUNT);
        rendered.Should().Contain("files shown");
        rendered.Length.Should().BeLessThanOrEqualTo(ResultText.MAXIMUM_RESPONSE_CHARACTERS);
        await AssertFileTextAsync(Path.Combine(Root, "Source0.cs"), before);

        var applied = (await service.ApplyAsync(Parse(edit), snapshot, TestCt))
            .Value.Should()
            .BeOfType<EditReceipt>()
            .Subject;

        applied.Applied.Should().BeTrue();
        applied.Operations.Should().HaveCount(FILE_COUNT);
        foreach (var path in paths)
        {
            await AssertFileTextAsync(path, after);
        }
    }

    [Fact]
    public async Task StaleSecondFilePreventsEveryWriteAsync()
    {
        var first = await WriteFileAsync(Root, "First.cs", "class A {}");
        var second = await WriteFileAsync(Root, "Second.cs", "class B {}");
        var service = CreateService();
        var snapshot = Snapshot(Root);
        var edit = WorkspaceChanges(first, TextEdit(0, 6, 0, 7, "Changed"));
        edit["changes"]![new Uri(second).AbsoluteUri] = new JsonArray(
            TextEdit(0, 6, 0, 7, "Changed")
        );
        await File.WriteAllTextAsync(second, "class External {}", TestCt);

        await AssertErrorAsync(Apply, ErrorCodes.STALE_EDIT);
        await AssertFileTextAsync(first, "class A {}");
        await AssertFileTextAsync(second, "class External {}");
        return;

        Task<EditOutcome> Apply() => service.ApplyAsync(Parse(edit), snapshot, TestCt);
    }

    [Fact]
    public async Task ExternalChangeToAProjectFileInvalidatesEditAsync()
    {
        var target = await WriteFileAsync(Root, "Target.cs", "class A {}");
        var project = await WriteFileAsync(Root, "Sample.csproj", "<Project />");
        var service = CreateService();
        var snapshot = Snapshot(Root);
        await File.WriteAllTextAsync(project, "<Project Sdk=\"Microsoft.NET.Sdk\" />", TestCt);

        await AssertErrorAsync(Apply, ErrorCodes.STALE_EDIT);
        await AssertFileTextAsync(target, "class A {}");
        return;

        Task<EditOutcome> Apply() =>
            service.ApplyAsync(
                Parse(WorkspaceChanges(target, TextEdit(0, 6, 0, 7, "C"))),
                snapshot,
                TestCt
            );
    }

    [Fact]
    public async Task ExternalChangeToAnUntouchedSourceKeepsTheEditAsync()
    {
        var target = await WriteFileAsync(Root, "Target.cs", "class A {}");
        var other = await WriteFileAsync(Root, "Other.cs", "class B {}");
        var service = CreateService();
        var snapshot = Snapshot(Root);
        await File.WriteAllTextAsync(other, "class Other {}", TestCt);

        await service.ApplyAsync(
            Parse(WorkspaceChanges(target, TextEdit(0, 6, 0, 7, "C"))),
            snapshot,
            TestCt
        );

        await AssertFileTextAsync(target, "class C {}");
    }

    [Fact]
    public async Task PreviewedFileChangedWithItsStampKeptInvalidatesTheApplyAsync()
    {
        var target = await WriteFileAsync(Root, "Target.cs", "class A {}");
        var service = CreateService();
        var edit = WorkspaceChanges(target, TextEdit(0, 6, 0, 7, "C"));
        var (_, previewed) = (
            await service.PreviewAsync(Parse(edit), Snapshot(Root), TestCt)
        ).Succeeded();
        var written = File.GetLastWriteTimeUtc(target);
        await File.WriteAllTextAsync(target, "class B {}", TestCt);
        File.SetLastWriteTimeUtc(target, written);

        await AssertErrorAsync(Apply, ErrorCodes.STALE_EDIT);
        await AssertFileTextAsync(target, "class B {}");
        return;

        Task<EditOutcome> Apply() => service.ApplyAsync(Parse(edit), previewed, TestCt);
    }

    [Fact]
    public async Task SamePositionInsertsPreserveProtocolOrderAsync()
    {
        var source = await WriteFileAsync(Root, SOURCE_FILE, "class A {}");
        var service = CreateService();
        var snapshot = Snapshot(Root);
        var edit = WorkspaceChanges(
            source,
            TextEdit(0, 0, 0, 0, "public "),
            TextEdit(0, 0, 0, 0, "sealed ")
        );

        await service.ApplyAsync(Parse(edit), snapshot, TestCt);

        await AssertFileTextAsync(source, "public sealed class A {}");
    }

    [Fact]
    public async Task RenameCanChangeOnlyFileNameCaseAsync()
    {
        var source = await WriteFileAsync(Root, "Name.cs", "class Name {}");
        var destination = Path.Combine(Root, "name.cs");
        var service = CreateService();
        var snapshot = Snapshot(Root);
        var edit = DocumentChanges(
            RenameFile(source, destination),
            DocumentEdit(destination, version: null, TextEdit(0, 6, 0, 10, "name"))
        );

        await service.ApplyAsync(Parse(edit), snapshot, TestCt);

        Directory.EnumerateFiles(Root).Select(Path.GetFileName).Should().Equal("name.cs");
        await AssertFileTextAsync(destination, "class name {}");
    }

    [Fact]
    public async Task RenamedFileKeepsItsUnixModeAsync()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("This test requires Unix file modes.");
            return;
        }

        var source = await WriteFileAsync(Root, "Script.cs", "class Script {}");
        const UnixFileMode EXECUTABLE =
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        File.SetUnixFileMode(source, EXECUTABLE);
        var destination = Path.Combine(Root, "Renamed.cs");
        var service = CreateService();
        var snapshot = Snapshot(Root);

        await service.ApplyAsync(
            Parse(DocumentChanges(RenameFile(source, destination))),
            snapshot,
            TestCt
        );

        File.GetUnixFileMode(destination).Should().Be(EXECUTABLE);
    }

    [Fact]
    public async Task RenameOnlyCaseAndBackLeavesOriginalFileAsync()
    {
        var source = await WriteFileAsync(Root, "Name.cs", "class Name {}");
        var destination = Path.Combine(Root, "name.cs");
        var service = CreateService();
        var snapshot = Snapshot(Root);
        var edit = DocumentChanges(
            RenameFile(source, destination),
            RenameFile(destination, source)
        );

        var result = (await service.ApplyAsync(Parse(edit), snapshot, TestCt))
            .Value.Should()
            .BeOfType<EditReceipt>()
            .Subject;

        result.Operations.Should().BeEmpty();
        Directory.EnumerateFiles(Root).Select(Path.GetFileName).Should().Equal("Name.cs");
    }

    [Fact]
    public async Task CancelledApplyWritesNothingAsync()
    {
        var source = await WriteFileAsync(Root, SOURCE_FILE, "class A {}");
        var service = CreateService();
        var snapshot = Snapshot(Root);

        await FluentActions.Awaiting(Apply).Should().ThrowAsync<OperationCanceledException>();
        await AssertFileTextAsync(source, "class A {}");
        return;

        Task<EditOutcome> Apply() =>
            service.ApplyAsync(
                Parse(WorkspaceChanges(source, TextEdit(0, 6, 0, 7, "B"))),
                snapshot,
                new CancellationToken(canceled: true)
            );
    }

    [Theory]
    [InlineData("bin/Generated.cs")]
    [InlineData(".git/Hook.cs")]
    [InlineData("Notes.md")]
    public async Task EditTargetMustBeAnIncludedSourceFileAsync(string relativePath)
    {
        var target = Path.Combine(Root, relativePath);
        var service = CreateService();
        var snapshot = Snapshot(Root);

        await AssertErrorAsync(Apply, ErrorCodes.INVALID_REQUEST);
        File.Exists(target).Should().BeFalse();
        return;

        Task<EditOutcome> Apply() =>
            service.ApplyAsync(Parse(DocumentChanges(CreateFile(target))), snapshot, TestCt);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EditTargetMustBeInsideTheWorkspaceAsync(bool createsFile)
    {
        var source = await WriteFileAsync(Root, SOURCE_FILE, "class Source {}");
        var target = Path.Combine(_outside, "Target.cs");
        var service = CreateService();
        var snapshot = Snapshot(Root);
        var operation = createsFile ? CreateFile(target) : RenameFile(source, target);

        await AssertErrorAsync(Apply, ErrorCodes.INVALID_REQUEST);
        File.Exists(target).Should().BeFalse();
        await AssertFileTextAsync(source, "class Source {}");
        return;

        Task<EditOutcome> Apply() =>
            service.ApplyAsync(Parse(DocumentChanges(operation)), snapshot, TestCt);
    }

    [Theory]
    [InlineData("https://example.com{0}")]
    [InlineData("file://server{0}")]
    [InlineData("file://{0}?query")]
    [InlineData("file://{0}#fragment")]
    [InlineData("file://server:{0}")]
    public async Task EditRequiresALocalFileUriAsync(string targetFormat)
    {
        var target = Path.Combine(Root, "Created.cs");
        var service = CreateService();
        var snapshot = Snapshot(Root);
        var operation = CreateFile(target);
        operation["uri"] = string.Format(
            CultureInfo.InvariantCulture,
            targetFormat,
            // Windows paths have no leading slash in AbsolutePath
            $"/{new Uri(target).AbsolutePath.TrimStart('/')}"
        );

        await AssertErrorAsync(Apply, ErrorCodes.LSP);
        File.Exists(target).Should().BeFalse();
        return;

        Task<EditOutcome> Apply() =>
            service.ApplyAsync(Parse(DocumentChanges(operation)), snapshot, TestCt);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReplacingAnExistingFileRequiresOverwriteAsync(bool createsFile)
    {
        var source = await WriteFileAsync(Root, SOURCE_FILE, "class Source {}");
        var target = await WriteFileAsync(Root, "Target.cs", "class Target {}");
        var service = CreateService();
        var snapshot = Snapshot(Root);
        var operation = createsFile ? CreateFile(target) : RenameFile(source, target);

        await AssertErrorAsync(Apply, ErrorCodes.INVALID_REQUEST);
        await AssertFileTextAsync(source, "class Source {}");
        await AssertFileTextAsync(target, "class Target {}");
        return;

        Task<EditOutcome> Apply() =>
            service.ApplyAsync(Parse(DocumentChanges(operation)), snapshot, TestCt);
    }

    [Fact]
    public async Task StaleEditRemovesNewlyCreatedEmptyDirectoriesAsync()
    {
        var project = await WriteFileAsync(Root, "Sample.csproj", "<Project />");
        var created = Path.Combine(Root, "NewDir", "Nested", "Created.cs");
        var service = CreateService();
        var snapshot = Snapshot(Root);
        var edit = DocumentChanges(
            CreateFile(created),
            DocumentEdit(created, version: null, TextEdit(0, 0, 0, 0, "class Created {}"))
        );
        await File.WriteAllTextAsync(project, "<Project Sdk=\"Microsoft.NET.Sdk\" />", TestCt);

        await AssertErrorAsync(Apply, ErrorCodes.STALE_EDIT);
        Directory.Exists(Path.Combine(Root, "NewDir")).Should().BeFalse();
        return;

        Task<EditOutcome> Apply() => service.ApplyAsync(Parse(edit), snapshot, TestCt);
    }

    [Fact]
    public async Task CancelledEditRemovesNewlyCreatedEmptyDirectoriesAsync()
    {
        var created = Path.Combine(Root, "CancelledDir", "Sub", "Created.cs");
        var service = CreateService();
        var snapshot = Snapshot(Root);
        var edit = DocumentChanges(
            CreateFile(created),
            DocumentEdit(created, version: null, TextEdit(0, 0, 0, 0, "class Created {}"))
        );
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(Apply);
        Directory.Exists(Path.Combine(Root, "CancelledDir")).Should().BeFalse();
        return;

        Task<EditOutcome> Apply() => service.ApplyAsync(Parse(edit), snapshot, cancellation.Token);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            Directory.Delete(_outside, recursive: true);

        base.Dispose(disposing);
    }

    private WorkspaceEditService CreateService() => new(new WorkspacePaths(Root));

    private static WorkspaceEdit Parse(JsonObject edit) =>
        WorkspaceEdit.Parse(edit.Element()).Succeeded();

    private static async Task AssertErrorAsync(Func<Task<EditOutcome>> apply, string code) =>
        (await apply())
            .Value.Should()
            .BeOfType<EditRejected>()
            .Subject.Error.Code.Should()
            .Be(code);
}
