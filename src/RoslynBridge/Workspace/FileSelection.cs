// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using Microsoft.Extensions.FileSystemGlobbing;

namespace RoslynBridge.Workspace;

internal sealed class FileSelection(WorkspacePaths paths)
{
    internal const int MAXIMUM_FILES = 1000;
    private const int MAXIMUM_BRACE_DEPTH = 32;

    /// <summary>
    /// Selects the files of <paramref name="file"/>, or fails when they are more than <see cref="MAXIMUM_FILES"/>.
    /// </summary>
    /// <param name="tool">The tool named in the error, such as Diagnostics.</param>
    public Result<WorkspaceFilePath[]> SelectAtMost(
        string? file,
        string tool,
        CancellationToken cancellationToken
    )
    {
        if (SelectFiles(file, cancellationToken).IsError(out var error, out var selected))
            return error;

        var files = selected.Take(MAXIMUM_FILES + 1).ToArray();
        return files.Length > MAXIMUM_FILES
            ? ToolError.InvalidRequest(
                $"{tool} accepts at most {MAXIMUM_FILES} files. Use a narrower glob."
            )
            : files;
    }

    public Result<List<WorkspaceFilePath>> SelectFiles(
        string? file,
        CancellationToken cancellationToken
    )
    {
        var input = file is null or "*" ? "**/*.cs" : file;
        if (ExpandBraces(input).IsError(out var braceError, out var patterns))
            return braceError;

        if (patterns.TrueForAll(pattern => pattern.IndexOfAny(['*', '?']) < 0))
        {
            return patterns
                .Select(paths.Resolve)
                .All()
                .Map(resolved => resolved.Distinct().ToList());
        }

        var matcher = new Matcher(StringComparison.Ordinal);
        matcher.AddIncludePatterns(patterns);
        return paths
            .CSharpFiles(cancellationToken)
            .Map(files =>
            {
                var byFullPath = files.ToDictionary(file => file.FullPath, StringComparer.Ordinal);
                return matcher
                    .Match(paths.Root, byFullPath.Keys)
                    .Files.Select(match =>
                        byFullPath.GetValueOrDefault(Path.GetFullPath(match.Path, paths.Root))
                    )
                    .OfType<WorkspaceFilePath>()
                    .Order(WorkspaceFilePath.Order)
                    .ToList();
            });
    }

    // The matcher has no brace alternatives, so `src/{A,B}.cs` becomes one pattern per alternative
    private static Result<List<string>> ExpandBraces(string pattern)
    {
        var expanded = new List<string>();
        return ExpandBraces(pattern, expanded, MAXIMUM_BRACE_DEPTH)
            ? expanded
            : ToolError.InvalidRequest(
                $"The glob expands to more than {MAXIMUM_FILES} patterns or {MAXIMUM_BRACE_DEPTH} brace groups. Use a simpler glob."
            );
    }

    private static bool ExpandBraces(string pattern, List<string> expanded, int depthRemaining)
    {
        var open = pattern.IndexOf('{', StringComparison.Ordinal);
        if (open < 0)
        {
            if (expanded.Count >= MAXIMUM_FILES)
                return false;

            expanded.Add(pattern);
            return true;
        }

        var depth = 0;
        var start = open + 1;
        var alternatives = new List<string>();
        for (var index = start; index < pattern.Length; index++)
        {
            switch (pattern[index])
            {
                case '{':
                    depth++;
                    break;
                case ',' when depth == 0:
                    alternatives.Add(pattern[start..index]);
                    start = index + 1;
                    break;
                case '}' when depth == 0:
                    if (depthRemaining <= 0)
                        return false;

                    alternatives.Add(pattern[start..index]);
                    var prefix = pattern[..open];
                    var suffix = pattern[(index + 1)..];
                    foreach (var alternative in alternatives)
                    {
                        if (
                            !ExpandBraces(
                                prefix + alternative + suffix,
                                expanded,
                                depthRemaining - 1
                            )
                        )
                        {
                            return false;
                        }
                    }

                    return true;
                case '}':
                    depth--;
                    break;
            }
        }

        if (expanded.Count >= MAXIMUM_FILES)
            return false;

        expanded.Add(pattern);
        return true;
    }
}
