// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;

namespace RoslynBridge.Features.Edit.Proposals;

internal sealed record ProposalRequest(
    LspAction Action,
    string ProposalId,
    int? ActionIndex,
    bool Apply,
    Paging Page
) : EditRequest(Apply, Page)
{
    public override LspAction Action { get; } = Action;

    protected override ServerPreparation Server => ServerPreparation.StartAndSynchronize;
}
