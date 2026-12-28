// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;
using RoslynBridge.Lsp;
using RoslynBridge.Lsp.Protocol;

namespace RoslynBridge.Workspace;

/// <param name="Ids">Only these diagnostic codes. Null or empty keeps every code.</param>
internal sealed record DiagnosticFilter(
    DiagnosticSeverity Severity,
    IReadOnlyList<string>? Ids,
    bool Summary,
    Paging Page
)
{
    public static DiagnosticFilter Default { get; } =
        new(DiagnosticSeverity.Warning, Ids: null, Summary: false, Paging.Default);
}

internal sealed class DiagnosticScanner(RoslynSession session)
{
    public async Task<Result<DiagnosticReport>> ScanAsync(
        IReadOnlyCollection<WorkspaceFilePath> files,
        DiagnosticFilter filter,
        CancellationToken cancellationToken
    )
    {
        if (
            await session.Connection.Documents.SynchronizeNewFilesAsync(files, cancellationToken)
            is ToolError error
        )
        {
            return error;
        }

        var scanned = new List<ScannedFile>(files.Count);
        foreach (var batch in files.Chunk(RoslynDocuments.MAXIMUM_OPEN_DOCUMENTS))
        {
            var batchScan = await ScanBatchAsync(batch, cancellationToken);
            if (batchScan.IsError(out var scanError, out var batchFiles))
                return scanError;

            scanned.AddRange(batchFiles);
        }

        return Report(scanned, filter);
    }

    private async Task<Result<List<ScannedFile>>> ScanBatchAsync(
        WorkspaceFilePath[] batch,
        CancellationToken cancellationToken
    )
    {
        // Each open discards diagnostics of earlier solution versions, so this opens the batch before any pull
        var projects = await session.Connection.WaitForProjectsAsync(batch, cancellationToken);
        if (projects.IsError(out var waitError, out var miscellaneous))
            return waitError;

        var reports = await Task.WhenAll(
            batch.Select(file =>
                session.Connection.DiagnosticReportAsync(file.ToUri(), cancellationToken)
            )
        );
        return reports
            .All()
            .Map(read =>
                batch
                    .Zip(read, (file, report) =>
                        new ScannedFile(file, report.Items, miscellaneous.Contains(file))
                    )
                    .ToList()
            );
    }

    private static DiagnosticReport Report(List<ScannedFile> scanned, DiagnosticFilter filter)
    {
        var page = filter.Page;
        var ids = filter.Ids is { Count: > 0 }
            ? filter.Ids.ToHashSet(StringComparer.OrdinalIgnoreCase)
            : null;
        var found = new List<(string File, Diagnostic Diagnostic)>();
        var belowSeverity = 0;
        foreach (var file in scanned)
        {
            var matching = file
                .Reported.Where(diagnostic =>
                    ids is null || (diagnostic.CodeText() is { } code && ids.Contains(code))
                )
                .ToList();
            var selected = matching
                .Where(diagnostic => diagnostic.ToSeverity() <= filter.Severity)
                .ToList();
            belowSeverity += matching.Count - selected.Count;
            if (selected.Count == 0)
                continue;

            var relative = file.Path.RelativePath;
            found.AddRange(
                selected
                    .Select(diagnostic => diagnostic.ToDiagnostic())
                    .OrderBy(diagnostic => diagnostic.Start.Line)
                    .ThenBy(diagnostic => diagnostic.Start.Character)
                    .ThenBy(diagnostic => diagnostic.Code, StringComparer.Ordinal)
                    .Select(diagnostic => (relative, diagnostic))
            );
        }

        var (listing, listed) = filter.Summary ? ListCodes(found, page) : ListFiles(found, page);
        return new DiagnosticReport(
            scanned.Count,
            listing,
            found.Select(entry => entry.File).Distinct(StringComparer.Ordinal).Count(),
            found.Count,
            belowSeverity,
            page.NextOffset(listed),
            [.. scanned.Where(file => file.Miscellaneous).Select(file => file.Path.RelativePath)],
            ids is not null
        );
    }

    private static (DiagnosticListing Listing, int Total) ListFiles(
        List<(string File, Diagnostic Diagnostic)> found,
        Paging page
    ) =>
        (
            new FileListing([
                .. page.Slice(found)
                    .GroupBy(entry => entry.File, StringComparer.Ordinal)
                    .Select(group => new FileDiagnostics(
                        group.Key,
                        [.. group.Select(entry => entry.Diagnostic)]
                    )),
            ]),
            found.Count
        );

    private static (DiagnosticListing Listing, int Total) ListCodes(
        List<(string File, Diagnostic Diagnostic)> found,
        Paging page
    )
    {
        var codes = Summarize(found);
        return (new CodeListing([.. page.Slice(codes)], codes.Count), codes.Count);
    }

    private static List<CodeSummary> Summarize(List<(string File, Diagnostic Diagnostic)> found) =>
        [
            .. found
                .GroupBy(entry => entry.Diagnostic.Code, StringComparer.Ordinal)
                .Select(group => new CodeSummary(
                    group.Count(),
                    group.First().File,
                    group.First().Diagnostic
                ))
                .OrderByDescending(summary => summary.Count)
                .ThenBy(summary => summary.Example.Code, StringComparer.Ordinal),
        ];

    private sealed record ScannedFile(
        WorkspaceFilePath Path,
        LspDiagnostic[] Reported,
        bool Miscellaneous
    );
}

internal static class LspDiagnosticExtensions
{
    extension(LspDiagnostic diagnostic)
    {
        // LSP recommends that a client reads a missing severity as an error
        // https://microsoft.github.io/language-server-protocol/specifications/lsp/3.18/specification/#diagnostic
        public DiagnosticSeverity ToSeverity() =>
            diagnostic.Severity is { } severity && Enum.IsDefined((DiagnosticSeverity)severity)
                ? (DiagnosticSeverity)severity
                : DiagnosticSeverity.Error;

        public Diagnostic ToDiagnostic() =>
            new(
                diagnostic.Range.Start.OneBased,
                diagnostic.ToSeverity(),
                diagnostic.CodeText(),
                diagnostic.Message
            );
    }
}
