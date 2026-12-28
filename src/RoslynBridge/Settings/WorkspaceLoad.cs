// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace RoslynBridge.Settings;

internal sealed record AutomaticLoad
{
    private AutomaticLoad() { }

    public static AutomaticLoad Instance { get; } = new();
}

internal sealed record SolutionLoad(string Path);

internal sealed record ProjectsLoad(IReadOnlyList<string> Paths);

internal readonly union WorkspaceLoad(AutomaticLoad, SolutionLoad, ProjectsLoad);
