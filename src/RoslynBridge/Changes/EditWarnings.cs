// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Lsp.Protocol;
using RoslynBridge.Results;
using RoslynBridge.Symbols;

namespace RoslynBridge.Changes;

/// <summary>
/// The result lines for code that an edit can break without a diagnostic in the changed files.
/// </summary>
internal static class EditWarnings
{
    private const string GENERATED = "generated";
    private const string SOURCE = "source";
    private const string FRAMEWORK = "framework ";

    public static IEnumerable<string> Unbound(
        IReadOnlyList<LspLocation> locations,
        WorkspacePaths paths
    ) => locations.InactiveFiles(paths).Select(file => $"not updated in inactive code: {file}");

    public static IEnumerable<string> Broken(
        IReadOnlyList<BrokenCode> errors,
        WorkspacePaths paths
    ) =>
        errors.Select(error =>
        {
            var (kind, place) = error.Origin switch
            {
                GENERATED => ("generated code", error.Path),
                SOURCE => ("a use of generated code", paths.RelativePath(error.Path)),
                var framework when framework.StartsWith(FRAMEWORK, StringComparison.Ordinal) => (
                    framework[FRAMEWORK.Length..],
                    paths.RelativePath(error.Path)
                ),
                var symbols => ($"inactive code ({symbols})", paths.RelativePath(error.Path)),
            };
            return $"breaks {kind}: {place} {ResultText.Position(error.Position.OneBased)} {error.Code} {ResultText.OneLine(error.Message)}";
        });

    public static string Unchecked(ToolError error) =>
        $"inactive and generated code not checked: {ResultText.OneLine(error.Message)}";
}
