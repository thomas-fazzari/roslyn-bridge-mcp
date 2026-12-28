// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace RoslynBridge.Lsp.Protocol;

/// <param name="Code">A string or a number.</param>
internal sealed record LspDiagnostic(
    LspRange Range,
    string Message,
    int? Severity = null,
    JsonElement? Code = null
)
{
    public string? CodeText() =>
        Code is { ValueKind: JsonValueKind.String or JsonValueKind.Number } code
            ? code.ToString()
            : null;
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(FullReport), "full")]
[JsonDerivedType(typeof(UnchangedReport), "unchanged")]
internal closed record LspDiagnosticReport;

internal sealed record FullReport(LspDiagnostic[] Items, string? ResultId = null)
    : LspDiagnosticReport;

internal sealed record UnchangedReport : LspDiagnosticReport;
