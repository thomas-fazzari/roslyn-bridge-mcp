// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;
using RoslynBridge.Lsp.Protocol;
using RoslynBridge.Symbols;

namespace RoslynBridge.Edits;

/// <summary>
/// The result lines for code that an edit can break without a diagnostic in the changed files.
/// </summary>
internal static class EditWarnings
{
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
                GeneratedCode => ("generated code", error.Path),
                GeneratedCodeUse => ("a use of generated code", paths.RelativePath(error.Path)),
                FrameworkCode code => (code.Framework, paths.RelativePath(error.Path)),
                InactiveCode code => (
                    $"inactive code ({code.Symbols})",
                    paths.RelativePath(error.Path)
                ),
            };
            return $"breaks {kind}: {place} {ResultText.Position(error.Position.OneBased)} {error.Code} {ResultText.OneLine(error.Message)}";
        });

    public static string Unchecked(ToolError error) =>
        $"inactive and generated code not checked: {ResultText.OneLine(error.Message)}";
}
