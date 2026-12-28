// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Lsp.Protocol;
using RoslynBridge.Telemetry;

namespace RoslynBridge.Lsp;

internal sealed partial class RoslynConnection
{
    private readonly ConcurrentDictionary<string, FullReport> _diagnosticReports = new(
        StringComparer.Ordinal
    );

    /// <summary>
    /// Returns the full report, reusing the previous one when Roslyn answers unchanged.
    /// </summary>
    public async Task<Result<FullReport>> DiagnosticReportAsync(
        string uri,
        CancellationToken cancellationToken
    )
    {
        var parameters = LspParameters.Document(uri);
        if (
            _diagnosticReports.TryGetValue(uri, out var previous)
            && previous.ResultId is { } resultId
        )
        {
            parameters["previousResultId"] = resultId;
        }

        var response = await _rpc.RequestAsync<LspDiagnosticReport>(
            LspMethods.TEXT_DOCUMENT_DIAGNOSTIC,
            parameters,
            cancellationToken
        );
        if (response.IsError(out var error, out var report))
            return error;

        return report switch
        {
            FullReport full => Remember(uri, full),
            UnchangedReport when previous is not null => Reuse(previous),
            UnchangedReport => ToolError.InvalidLspData(
                "Roslyn returned an unchanged diagnostic report without a previous one."
            ),
            null => ToolError.InvalidLspData("Roslyn returned no diagnostic report."),
        };
    }

    private FullReport Remember(string uri, FullReport report)
    {
        BridgeTelemetry.CountDiagnosticReport(reused: false);
        _diagnosticReports[uri] = report;
        return report;
    }

    private static FullReport Reuse(FullReport previous)
    {
        BridgeTelemetry.CountDiagnosticReport(reused: true);
        return previous;
    }
}
