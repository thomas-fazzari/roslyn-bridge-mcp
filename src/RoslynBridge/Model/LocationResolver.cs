// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.IO.Enumeration;

namespace RoslynBridge.Model;

/// <summary>
/// Turns the URIs of one Roslyn answer into files. Checks each file and folder once, as an answer repeats them.
/// </summary>
/// <remarks>
/// Not thread-safe. Keep one for a single answer, because the files can change before the next one.
/// </remarks>
internal sealed class LocationResolver(WorkspacePaths paths)
{
    private readonly Dictionary<string, LocationFile> _files = [with(StringComparer.Ordinal)];
    private readonly FolderListings _listings = paths.Listings();

    /// <summary>
    /// The workspace file at <paramref name="uri"/>, otherwise the URI itself.
    /// </summary>
    public LocationFile Resolve(string uri)
    {
        if (!_files.TryGetValue(uri, out var file))
        {
            file = paths.TryGetWorkspaceFile(uri, _listings) is { } found
                ? new LocationFile.Workspace(found)
                : new LocationFile.External(uri);
            _files.Add(uri, file);
        }

        return file;
    }
}

/// <summary>
/// Reads each folder at most once while <see cref="WorkspacePaths"/> resolves the paths of one answer or batch.
/// </summary>
/// <param name="known">Listings of earlier calls, valid while the modification time of their folder is the same.</param>
internal sealed class FolderListings(ConcurrentDictionary<string, FolderListing> known)
{
    private readonly Dictionary<string, FolderListing> _checked = [with(StringComparer.Ordinal)];

    /// <summary>
    /// Whether <paramref name="folder"/> holds an entry spelled exactly <paramref name="name"/> that is not a reparse point.
    /// </summary>
    /// <remarks>
    /// Such an entry already has its on-disk casing and needs no link check (any other entry takes the full checks).
    /// </remarks>
    public bool HasPlainEntry(string folder, string name)
    {
        if (!_checked.TryGetValue(folder, out var listing))
        {
            listing = Current(folder);
            _checked.Add(folder, listing);
        }

        return listing.Entries.Contains(name);
    }

    private FolderListing Current(string folder)
    {
        try
        {
            // Read before the entries, so a change during the listing makes it stale
            var modified = Directory.GetLastWriteTimeUtc(folder);
            return known.TryGetValue(folder, out var listing) && listing.ModifiedUtc == modified
                ? listing
                : (known[folder] = new FolderListing(modified, Entries(folder)));
        }
        catch (Exception exception) when (ToolError.IsIo(exception))
        {
            return FolderListing.Empty;
        }
    }

    private static HashSet<string> Entries(string folder) =>
        [
            with(StringComparer.Ordinal),
            .. new FileSystemEnumerable<string>(
                folder,
                static (ref entry) => entry.FileName.ToString(),
                new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint }
            ),
        ];
}

/// <param name="Entries">The names of the files and folders that are not reparse points.</param>
internal sealed record FolderListing(DateTime ModifiedUtc, HashSet<string> Entries)
{
    public static FolderListing Empty { get; } = new(default, [with(StringComparer.Ordinal)]);
}
