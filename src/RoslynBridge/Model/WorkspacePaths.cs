// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.IO.Enumeration;

namespace RoslynBridge.Model;

[DebuggerDisplay("{Root}")]
internal sealed class WorkspacePaths(string root)
{
    internal const int MAXIMUM_FILE_COUNT = 100_000;
    internal const string INTERMEDIATE_DIRECTORY_NAME = "obj";
    private const int PROJECT_SEARCH_DEPTH = 2;

    internal static FrozenSet<string> ExcludedDirectories { get; } =
        new[]
        {
            ".git",
            ".hg",
            ".svn",
            ".jj",
            ".bzr",
            ".vs",
            ".idea",
            ".vscode",
            ".fleet",
            ".ionide",
            ".history",
            "bin",
            INTERMEDIATE_DIRECTORY_NAME,
            "packages",
            "publish",
            "artifacts",
            "TestResults",
            "BenchmarkDotNet.Artifacts",
            ".sonarqube",
            ".sonarlint",
            ".cache",
            "node_modules",
            ".next",
            ".nuxt",
            ".svelte-kit",
            ".angular",
            ".astro",
            ".docusaurus",
            ".parcel-cache",
            ".turbo",
            ".pnpm-store",
            ".vercel",
            ".serverless",
            "dist",
            "build",
            "out",
            "coverage",
            ".venv",
            "venv",
            "__pycache__",
            "target",
        }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> _projectExtensions = new[]
    {
        ".sln",
        ".slnx",
        ".slnf",
        ".csproj",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private readonly ConcurrentDictionary<string, FolderListing> _listings = new(
        StringComparer.Ordinal
    );
    private FrozenSet<string> _excluded = ExcludedDirectories;

    public string Root { get; } = CanonicalRoot(root);

    public static string CanonicalRoot(string path) =>
        OnDiskSpelling(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)));

    public static bool IsCSharpFile(ReadOnlySpan<char> path) =>
        path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".csx", StringComparison.OrdinalIgnoreCase);

    public static bool IsCSharpFile(WorkspaceFilePath file) => IsCSharpFile(file.FullPath);

    public static bool IsExistingCSharpFile(WorkspaceFilePath file) =>
        IsCSharpFile(file) && File.Exists(file.FullPath);

    public static string FileUri(string fullPath) => new Uri(fullPath).AbsoluteUri;

    public string RootUri => FileUri(Root + Path.DirectorySeparatorChar);

    /// <summary>
    /// Turns a workspace-relative path, a full path or a file URI from a client or from Roslyn into a workspace file.
    /// </summary>
    /// <remarks>
    /// Existing path components take their on-disk casing, so a path has one spelling on a case-insensitive file system.
    /// </remarks>
    public Result<WorkspaceFilePath> Resolve(string file) => ResolveCore(file, Spelling.OnDisk);

    /// <summary>
    /// Like <see cref="Resolve(string)"/>, but the file name keeps its given casing, as a rename may change only that.
    /// </summary>
    public Result<WorkspaceFilePath> ResolveRenameTarget(string file) =>
        ResolveCore(file, Spelling.GivenFileName);

    /// <summary>
    /// Checks a file again before the bridge opens or writes it, as a symbolic link may have appeared since it was resolved.
    /// </summary>
    /// <param name="listings">Shared by the files of one batch. Null checks each folder on its own.</param>
    public Result Recheck(WorkspaceFilePath file, FolderListings? listings = null) =>
        ResolveCore(file.FullPath, Spelling.Given, listings) is ToolError error
            ? error
            : Result.Success;

    /// <summary>
    /// Folder contents for the paths of one answer or batch.
    /// </summary>
    public FolderListings Listings() => new(_listings);

    /// <summary>
    /// Handles a Windows drive written as c%3A, which <see cref="Uri.LocalPath"/> leaves unusable.
    /// </summary>
    public static string LocalPath(Uri uri)
    {
        if (!OperatingSystem.IsWindows() || !string.IsNullOrEmpty(uri.Host))
            return uri.LocalPath;

        var path = Uri.UnescapeDataString(uri.AbsolutePath);
        // Full paths are dictionary keys, so the drive letter must match Path.GetFullPath
        return path.Length > 2 && path[0] == '/' && path[2] == ':'
            ? char.ToUpperInvariant(path[1]) + path[2..].Replace('/', Path.DirectorySeparatorChar)
            : uri.LocalPath;
    }

    /// <summary>
    /// Returns null for a location outside the workspace or behind a symbolic link.
    /// </summary>
    /// <param name="listings">Shared by the locations of one call, see <see cref="LocationResolver"/>.</param>
    public WorkspaceFilePath? TryGetWorkspaceFile(string uri, FolderListings? listings = null)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var location) || !location.IsFile)
            return null;

        return ResolveCore(LocalPath(location), Spelling.OnDisk, listings)
            .IsError(out _, out var file)
            ? null
            : file;
    }

    /// <summary>
    /// Wraps a path without the checks of <see cref="Resolve"/>.
    /// </summary>
    /// <remarks>
    /// For a path inside the workspace that the bridge or the file watcher produced, such as one of an edit receipt.
    /// </remarks>
    public WorkspaceFilePath Known(string path)
    {
        var fullPath = Path.GetFullPath(path, Root);
        return new WorkspaceFilePath(fullPath, RelativePath(fullPath));
    }

    public string RelativePath(string fullPath) =>
        Relative(fullPath).Replace(Path.DirectorySeparatorChar, '/');

    /// <summary>
    /// Matches whole trailing path segments of <paramref name="name"/>, outside excluded directories.
    /// </summary>
    public List<string> RelativePathsEndingWith(IEnumerable<WorkspaceFilePath> files, string name)
    {
        var suffix = name.Replace('\\', '/');
        var fileName = Path.GetFileName(suffix);
        return
        [
            .. files
                .Where(file =>
                    file.FullPath.EndsWith(fileName, StringComparison.Ordinal) && !IsExcluded(file)
                )
                .Select(file => file.RelativePath)
                .Where(relative => EndsWithSegments(relative, suffix))
                .Order(StringComparer.Ordinal),
        ];
    }

    internal static bool IsOutside(string relative) =>
        Path.IsPathRooted(relative)
        || string.Equals(relative, "..", StringComparison.Ordinal)
        || relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal);

    /// <summary>
    /// Replaces the names of an earlier call. The built-in list always applies.
    /// </summary>
    public void Exclude(IEnumerable<string> names) =>
        Volatile.Write(
            ref _excluded,
            names.Concat(ExcludedDirectories).ToFrozenSet(StringComparer.Ordinal)
        );

    public bool IsExcludedDirectory(ReadOnlySpan<char> name) =>
        Volatile.Read(ref _excluded).GetAlternateLookup<ReadOnlySpan<char>>().Contains(name);

    // Restore changes under obj must still reach Roslyn's file watchers
    public bool IsWatchedDirectory(ReadOnlySpan<char> name) =>
        name is INTERMEDIATE_DIRECTORY_NAME || !IsExcludedDirectory(name);

    public bool IsExcluded(WorkspaceFilePath file)
    {
        var path = file.RelativePath.AsSpan();
        foreach (var part in path.Split('/'))
        {
            if (IsExcludedDirectory(path[part]))
                return true;
        }

        return false;
    }

    public bool IsWatched(WorkspaceFilePath file)
    {
        var path = file.RelativePath.AsSpan();
        foreach (var part in path.Split('/'))
        {
            if (!IsWatchedDirectory(path[part]))
                return false;
        }

        return true;
    }

    public bool ContainsProject()
    {
        try
        {
            return Walk(
                    static (ref _) => true,
                    static name => HasExtension(name, _projectExtensions),
                    name => !IsExcludedDirectory(name),
                    PROJECT_SEARCH_DEPTH
                )
                .Any();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// The C# files outside excluded directories. Reads no file metadata.
    /// </summary>
    public Result<List<WorkspaceFilePath>> CSharpFiles(CancellationToken cancellationToken) =>
        Collect(
            Walk(ToPath, static name => IsCSharpFile(name), name => !IsExcludedDirectory(name)),
            cancellationToken
        );

    /// <summary>
    /// The files outside excluded directories with one of <paramref name="extensions"/>.
    /// </summary>
    /// <param name="extensions">Compared by the comparer of the set.</param>
    public Result<List<WorkspaceFile>> StampedFiles(
        FrozenSet<string> extensions,
        CancellationToken cancellationToken
    ) =>
        Collect(
            Walk(
                ToStampedFile,
                name => HasExtension(name, extensions),
                name => !IsExcludedDirectory(name)
            ),
            cancellationToken
        );

    /// <summary>
    /// Every file that Roslyn may watch.
    /// </summary>
    public Result<List<WorkspaceFile>> WatchedFiles(CancellationToken cancellationToken) =>
        Collect(Walk(ToStampedFile, static _ => true, IsWatchedDirectory), cancellationToken);

    public static bool HasExtension(ReadOnlySpan<char> path, FrozenSet<string> extensions) =>
        extensions.GetAlternateLookup<ReadOnlySpan<char>>().Contains(Path.GetExtension(path));

    private static bool EndsWithSegments(string relative, string suffix) =>
        relative.EndsWith(suffix, StringComparison.Ordinal)
        && (relative.Length == suffix.Length || relative[^(suffix.Length + 1)] == '/');

    private Result<WorkspaceFilePath> ResolveCore(
        string file,
        Spelling spelling,
        FolderListings? listings = null
    )
    {
        // Path APIs reject a null character with an ArgumentException, which would read as a bridge bug
        if (string.IsNullOrWhiteSpace(file) || file.Contains('\0', StringComparison.Ordinal))
            return ToolError.InvalidRequest("Provide a valid workspace file path.");

        var local =
            Uri.TryCreate(file, UriKind.Absolute, out var uri) && uri.IsFile
                ? LocalPath(uri)
                : file;
        var fullPath = Path.GetFullPath(local, Root);
        var relative = Relative(fullPath);
        if (IsOutside(relative))
            return ToolError.InvalidRequest("The path must be inside the workspace.");

        var current = Root;
        var parts = string.Equals(relative, ".", StringComparison.Ordinal)
            ? []
            : relative.Split(Path.DirectorySeparatorChar);
        for (var index = 0; index < parts.Length; index++)
        {
            var part = parts[index];
            if (listings?.HasPlainEntry(current, part) is true)
            {
                current = Path.Combine(current, part);
                continue;
            }

            var keepsPart =
                spelling is Spelling.Given
                || (spelling is Spelling.GivenFileName && index == parts.Length - 1);
            current = Path.Combine(current, keepsPart ? part : OnDiskName(current, part));
            FileSystemInfo entry = Directory.Exists(current)
                ? new DirectoryInfo(current)
                : new FileInfo(current);
            if (entry.LinkTarget is not null)
            {
                return ToolError.InvalidRequest(
                    "Symbolic links inside the workspace are not supported."
                );
            }
        }

        return new WorkspaceFilePath(current, RelativePath(current));
    }

    private string Relative(string fullPath)
    {
        // Almost every path is under the root in its exact spelling, and GetRelativePath normalizes both paths again
        var start = Root.Length + (Path.EndsInDirectorySeparator(Root) ? 0 : 1);
        return
            fullPath.Length > start
            && fullPath[start - 1] == Path.DirectorySeparatorChar
            && fullPath.StartsWith(Root, StringComparison.Ordinal)
            ? fullPath[start..]
            : Path.GetRelativePath(Root, fullPath);
    }

    private static string OnDiskSpelling(string fullPath)
    {
        var top = Path.GetPathRoot(fullPath) ?? string.Empty;
        var current = top is [var drive, ':', ..] ? char.ToUpperInvariant(drive) + top[1..] : top;
        var parts = fullPath[top.Length..]
            .Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            current = Path.Combine(current, OnDiskName(current, part));
        }

        return current;
    }

    // Keeps the given name when the entry is missing or the file system is case-sensitive
    private static string OnDiskName(string parent, string name)
    {
        var swapped = SwapCase(name);
        if (
            string.Equals(swapped, name, StringComparison.Ordinal)
            || !Path.Exists(Path.Combine(parent, swapped))
            || !Path.Exists(Path.Combine(parent, name))
        )
        {
            return name;
        }

        try
        {
            List<string> matches =
            [
                .. new FileSystemEnumerable<string>(
                    parent,
                    static (ref entry) => entry.FileName.ToString(),
                    new EnumerationOptions { AttributesToSkip = default }
                )
                {
                    ShouldIncludePredicate = (ref entry) =>
                        entry.FileName.Equals(name, StringComparison.OrdinalIgnoreCase),
                },
            ];
            if (matches.Contains(name, StringComparer.Ordinal))
                return name;

            return matches is [var only] ? only : name;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return name;
        }
    }

    private static string SwapCase(string name) =>
        string.Create(name.Length, name, static (span, source) =>
        {
            for (var index = 0; index < source.Length; index++)
            {
                var letter = source[index];
                span[index] = char.IsUpper(letter)
                    ? char.ToLowerInvariant(letter)
                    : char.ToUpperInvariant(letter);
            }
        });

    private WorkspaceFilePath ToPath(ref FileSystemEntry entry)
    {
        var fullPath = entry.ToFullPath();
        return new WorkspaceFilePath(fullPath, RelativePath(fullPath));
    }

    private WorkspaceFile ToStampedFile(ref FileSystemEntry entry) =>
        new(ToPath(ref entry), new FileStamp(entry.Length, entry.LastWriteTimeUtc.UtcDateTime));

    // The walk skips symbolic links and unreadable directories, so its files need no link check
    private FileSystemEnumerable<T> Walk<T>(
        FileSystemEnumerable<T>.FindTransform transform,
        Func<ReadOnlySpan<char>, bool> includeFile,
        Func<ReadOnlySpan<char>, bool> includeDirectory,
        int maximumDepth = int.MaxValue
    ) =>
        new(
            Root,
            transform,
            new EnumerationOptions
            {
                RecurseSubdirectories = true,
                MaxRecursionDepth = maximumDepth,
                AttributesToSkip = FileAttributes.ReparsePoint,
                IgnoreInaccessible = true,
            }
        )
        {
            ShouldIncludePredicate = (ref entry) =>
                !entry.IsDirectory && includeFile(entry.FileName),
            ShouldRecursePredicate = (ref entry) => includeDirectory(entry.FileName),
        };

    private static Result<List<T>> Collect<T>(
        FileSystemEnumerable<T> found,
        CancellationToken cancellationToken
    )
    {
        List<T> files = [];
        try
        {
            foreach (var file in found)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (files.Count == MAXIMUM_FILE_COUNT)
                {
                    return ToolError.InvalidRequest(
                        $"The workspace exceeds {MAXIMUM_FILE_COUNT} files. Select a narrower root."
                    );
                }

                files.Add(file);
            }
        }
        catch (Exception exception) when (ToolError.IsIo(exception))
        {
            return ToolError.Io(exception.Message);
        }

        return files;
    }

    private enum Spelling
    {
        OnDisk = 0,
        GivenFileName = 1,
        Given = 2,
    }
}
