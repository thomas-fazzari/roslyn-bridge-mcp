// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace RoslynBridge.Tests.Unit;

public abstract class TempWorkspaceTests : IDisposable
{
    protected const string SOURCE_FILE = "Source.cs";
    protected const string RENAMED_FILE = "Renamed.cs";

    protected string Root { get; } =
        Directory.CreateTempSubdirectory("roslyn-bridge-tests-").FullName;

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    protected void SkipOnCaseSensitiveFileSystem()
    {
        var probe = Path.Combine(Root, "CaseProbe.tmp");
        File.WriteAllText(probe, string.Empty);
        try
        {
            Assert.SkipUnless(
                File.Exists(Path.Combine(Root, "caseprobe.tmp")),
                "The file system is case-sensitive."
            );
        }
        finally
        {
            File.Delete(probe);
        }
    }

    protected static void CreateFileLink(string link, string target) =>
        CreateLink(() => File.CreateSymbolicLink(link, target));

    protected static void CreateDirectoryLink(string link, string target) =>
        CreateLink(() => Directory.CreateSymbolicLink(link, target));

    protected virtual void Dispose(bool disposing)
    {
        if (!disposing)
            return;

        Directory.Delete(Root, recursive: true);
    }

    private static void CreateLink(Action create)
    {
        try
        {
            create();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("Creating a symbolic link needs privileges on this platform.");
        }
    }
}
