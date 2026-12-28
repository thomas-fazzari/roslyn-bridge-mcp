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

    static abstract bool ReadOnly { get; }
}
