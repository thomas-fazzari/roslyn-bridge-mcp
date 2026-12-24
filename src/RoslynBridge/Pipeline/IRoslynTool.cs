// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace RoslynBridge.Pipeline;

/// <summary>
/// An MCP tool. Its single public method handles the call.
/// </summary>
internal interface IRoslynTool
{
    static abstract string Name { get; }

    static abstract string Description { get; }

    /// <summary>
    /// A tool that is not read-only may write workspace files.
    /// </summary>
    static abstract bool ReadOnly { get; }
}
