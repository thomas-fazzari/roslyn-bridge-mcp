// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace RoslynBridge.Lsp.Protocol;

/// <param name="Text">The text after the edit, or null for a deleted file.</param>
internal sealed record EditedFile(WorkspaceFilePath Path, string? Text);
