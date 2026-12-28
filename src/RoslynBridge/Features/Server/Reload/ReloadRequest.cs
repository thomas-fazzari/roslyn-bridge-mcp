// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;

namespace RoslynBridge.Features.Server.Reload;

internal sealed record ReloadRequest : ToolRequest
{
    public override CallPolicy Policy =>
        new QueuedCall(LspAction.Reload, ServerPreparation.None, MayRestart: true);
}
