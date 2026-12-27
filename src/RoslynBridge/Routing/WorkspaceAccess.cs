// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Settings;

namespace RoslynBridge.Routing;

/// <param name="Root">The client path we open and report.</param>
/// <param name="RealPath">The resolved path. Retargeting a symbolic link selects a different workspace.</param>
internal sealed record WorkspaceLocation(string Root, string RealPath);

/// <summary>
/// Decides which directories a call may open.
/// Loading a .NET project can run its build code.
/// </summary>
internal sealed class WorkspaceAccess
{
    private const int MAXIMUM_LINKS = 40;

    private readonly IReadOnlyList<string> _allowed;
    private readonly string _allowedText;
    private readonly string? _default;

    public WorkspaceAccess(LaunchArguments arguments)
    {
        _allowedText = string.Join(", ", arguments.AllowedWorkspaces);
        _allowed = [.. arguments.AllowedWorkspaces.Select(RealPath)];
        _default =
            Locate(arguments.WorkspaceRoot) is WorkspaceLocation ? arguments.WorkspaceRoot : null;
    }

    public string ParameterDescription =>
        $"Absolute path of the folder that holds the solution or project to use, at or below {_allowedText}. "
        + (
            _default is null
                ? "Pass it in every call."
                : $"Pass it unless the call is about {_default}."
        );

    /// <param name="workspace">Null selects the launch directory when it is allowed.</param>
    public Result<WorkspaceLocation> Resolve(string? workspace)
    {
        if (workspace is null)
        {
            return _default is not null
                ? Locate(_default)
                : ToolError.InvalidRequest(
                    $"Pass workspace, the absolute path of the folder that holds the solution or project. It must be at or below {_allowedText}."
                );
        }

        return
            Path.IsPathFullyQualified(workspace)
            && !workspace.Contains('\0', StringComparison.Ordinal)
            ? Locate(workspace)
            : ToolError.InvalidRequest("workspace must be an absolute path.");
    }

    private Result<WorkspaceLocation> Locate(string path)
    {
        WorkspaceLocation location;
        try
        {
            var root = WorkspacePaths.CanonicalRoot(path);
            location = new WorkspaceLocation(root, RealPath(root));
        }
        catch (Exception exception) when (ToolError.IsIo(exception))
        {
            return ToolError.Io(exception.Message);
        }

        if (!_allowed.Any(allowed => Contains(allowed, location.RealPath)))
        {
            return ToolError.InvalidRequest(
                $"The workspace must be at or below {_allowedText}. The --allow-workspace option of the bridge sets these directories."
            );
        }

        if (!Directory.Exists(location.Root))
        {
            return ToolError.InvalidRequest(
                $"The workspace directory does not exist: {location.Root}"
            );
        }

        return IsDiskRoot(location.RealPath)
            ? ToolError.InvalidRequest("The root of a disk cannot be a workspace.")
            : location;
    }

    private static bool IsDiskRoot(string path) =>
        string.Equals(Path.GetPathRoot(path), path, StringComparison.Ordinal);

    // Both paths use on-disk spelling. Ordinal comparison works on any file system.
    private static bool Contains(string allowed, string path) =>
        string.Equals(path, allowed, StringComparison.Ordinal)
        || path.StartsWith(
            Path.EndsInDirectorySeparator(allowed)
                ? allowed
                : allowed + Path.DirectorySeparatorChar,
            StringComparison.Ordinal
        );

    /// <summary>
    /// Resolves links in every path segment. .NET checks only the last segment.
    /// </summary>
    private static string RealPath(string fullPath)
    {
        var current = Path.GetPathRoot(fullPath)!;
        var pending = new Stack<string>();
        Push(pending, fullPath[current.Length..]);
        var links = 0;
        while (pending.TryPop(out var name))
        {
            if (name is ".")
                continue;

            // We resolve each link before taking the parent directory.
            if (name is "..")
            {
                current = Path.GetDirectoryName(current) ?? current;
                continue;
            }

            var next = Path.Combine(current, name);
            if (new DirectoryInfo(next).LinkTarget is not { } target)
            {
                current = next;
                continue;
            }

            links++;
            if (links > MAXIMUM_LINKS)
                throw new IOException($"Too many symbolic links in {fullPath}.");

            var targetRoot = Path.GetPathRoot(target) ?? string.Empty;
            if (targetRoot.Length > 0)
                current = Path.GetPathRoot(Path.GetFullPath(target, current))!;

            Push(pending, target[targetRoot.Length..]);
        }

        return WorkspacePaths.CanonicalRoot(current);
    }

    private static void Push(Stack<string> pending, string path)
    {
        var names = path.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries
        );
        foreach (var name in names.Reverse())
        {
            pending.Push(name);
        }
    }
}
