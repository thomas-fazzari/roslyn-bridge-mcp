// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Extensions;
using Microsoft.CodeAnalysis.Text;

namespace RoslynBridge.Extension;

/// <summary>
/// Finds the errors that an edit adds to code that the diagnostics of the changed files leave out:
/// inactive code, the generated code that uses a changed declaration, and the uses of that generated code.
/// </summary>
internal sealed class CheckEditHandler
    : IExtensionWorkspaceMessageHandler<CheckEditRequest, CheckEditResponse>
{
    private const string GLOBAL_USING = "global using";

    public async Task<CheckEditResponse> ExecuteAsync(
        CheckEditRequest message,
        ExtensionWorkspaceMessageContext context,
        CancellationToken cancellationToken
    )
    {
        var solution = context.Solution;
        var texts = message.Files.ToDictionary(
            file => file.Path,
            file => file.Text is { } text ? SourceText.From(text) : null,
            StringComparer.Ordinal
        );
        var lost = await LostDeclarations.FindAsync(solution, texts, cancellationToken);
        // An error of a loaded framework also shows in its variants, and the first one stays
        var frameworks = await FrameworkErrors.FindAsync(solution, texts, lost, cancellationToken);
        var (inactive, unbound, checkedVariants) = await InactiveErrorsAsync(
            solution,
            texts,
            lost,
            cancellationToken
        );
        BrokenCode[] errors =
        [
            .. frameworks,
            .. inactive,
            .. await EditedInactiveErrorsAsync(solution, texts, checkedVariants, cancellationToken),
            .. await GeneratedErrorsAsync(solution, texts, lost, cancellationToken),
        ];
        return new CheckEditResponse(
            [.. errors.DistinctBy(error => (error.Path, error.Position, error.Message))],
            unbound
        );
    }

    private static async Task<(
        IReadOnlyList<BrokenCode> Errors,
        IReadOnlyList<LspLocation> Unbound,
        IReadOnlySet<(DocumentId Id, string Label)> Checked
    )> InactiveErrorsAsync(
        Solution solution,
        IReadOnlyDictionary<string, SourceText?> texts,
        IReadOnlyList<LostDeclarations> lost,
        CancellationToken cancellationToken
    )
    {
        var branches = await InactiveSitesAsync(solution, texts.Keys, cancellationToken);

        foreach (var declarations in lost)
        {
            branches.AddRange(
                await InactiveBranches.NamingAsync(
                    declarations.Names,
                    solution.ProjectsThatSee(declarations.Project),
                    cancellationToken
                )
            );
        }

        // A conditional global using changes what the names of the other files mean
        List<Document> changed = [.. texts.Keys.SelectMany(solution.DocumentsAt)];
        var usings = await InactiveBranches.NamingAsync(
            [GLOBAL_USING],
            changed.Select(document => document.Project).DistinctBy(project => project.Id),
            cancellationToken
        );
        branches.AddRange(usings);
        var usingFiles = usings
            .Select(site => site.Documents[0].FilePath!)
            .ToHashSet(StringComparer.Ordinal);

        var errors = new List<BrokenCode>();
        var unbound = new List<LspLocation>();
        var checkedVariants = new HashSet<(DocumentId Id, string Label)>();
        string[] removed =
        [
            .. lost.SelectMany(declarations => declarations.Removed)
                .Distinct(StringComparer.Ordinal),
        ];
        var (variants, left) = await InactiveBranches.CompileAsync(
            solution,
            branches,
            cache: null,
            cancellationToken
        );
        foreach (var variant in variants)
        {
            unbound.AddRange(await InactiveUses.UnboundAsync(variant, removed, cancellationToken));
            var variantProjects = InactiveBranches.ProjectsOf(variant.Sites).ToHashSet();
            var after = variant.Solution.WithTexts(texts);
            var affected = variant.Sites.SelectMany(site => site.Documents);
            if (variant.Sites.Any(site => usingFiles.Contains(site.Documents[0].FilePath!)))
                affected = affected.Concat(changed);

            foreach (var id in affected.Select(document => document.Id).Distinct())
            {
                if (after.GetDocument(id) is not { } document)
                    continue;

                if (variantProjects.Contains(id.ProjectId))
                    checkedVariants.Add((id, variant.Label));

                errors.AddRange(
                    await EditErrors.NewErrorsAsync(
                        [variant.Solution.GetDocument(id)!],
                        document,
                        new InactiveCode(variant.Label),
                        cancellationToken
                    )
                );
            }
        }

        foreach (var site in left)
        {
            unbound.AddRange(await InactiveUses.LocateAsync(site, removed, cancellationToken));
        }

        return (errors, unbound, checkedVariants);
    }

    // Checks newly added #if branches in modified files and inactive code in created files
    private static async Task<IReadOnlyList<BrokenCode>> EditedInactiveErrorsAsync(
        Solution solution,
        IReadOnlyDictionary<string, SourceText?> texts,
        IReadOnlySet<(DocumentId Id, string Label)> checkedVariants,
        CancellationToken cancellationToken
    )
    {
        var errors = new List<BrokenCode>();
        var after = solution.WithTexts(texts);
        var branches = await InactiveSitesAsync(after, texts.Keys, cancellationToken);
        if (branches.Count == 0)
            return errors;

        var (variants, _) = await InactiveBranches.CompileAsync(
            after,
            branches,
            cache: null,
            cancellationToken,
            skip: checkedVariants
        );
        foreach (var variant in variants)
        {
            var before = InactiveBranches.WithSymbols(
                solution,
                InactiveBranches.ProjectsOf(variant.Sites),
                variant.Changes
            );
            foreach (
                var document in variant
                    .Sites.SelectMany(site => site.Documents)
                    .DistinctBy(document => document.Id)
            )
            {
                errors.AddRange(
                    await EditErrors.NewErrorsAsync(
                        BeforeDocuments(before, texts, document),
                        variant.Solution.GetDocument(document.Id)!,
                        new InactiveCode(variant.Label),
                        cancellationToken
                    )
                );
            }
        }

        return errors;
    }

    private static IEnumerable<Document> BeforeDocuments(
        Solution before,
        IReadOnlyDictionary<string, SourceText?> texts,
        Document document
    ) =>
        before.GetDocument(document.Id) is { } existing
            ? [existing]
            : texts
                .Keys.SelectMany(before.DocumentsAt)
                .Where(other => other.Project.Id == document.Project.Id);

    private static async Task<List<InactiveSites>> InactiveSitesAsync(
        Solution solution,
        IEnumerable<string> paths,
        CancellationToken cancellationToken
    )
    {
        var branches = new List<InactiveSites>();
        foreach (var path in paths)
        {
            List<Document> documents = [.. solution.DocumentsAt(path)];
            var spans = await InactiveBranches.SpansAsync(documents, cancellationToken);
            if (spans.Count > 0)
                branches.Add(new InactiveSites(documents, [.. spans.Select(span => span.Start)]));
        }

        return branches;
    }

    private static async Task<IReadOnlyList<BrokenCode>> GeneratedErrorsAsync(
        Solution solution,
        IReadOnlyDictionary<string, SourceText?> texts,
        IReadOnlyList<LostDeclarations> lost,
        CancellationToken cancellationToken
    )
    {
        var errors = new List<BrokenCode>();
        if (lost.Count == 0)
            return errors;

        var after = solution.WithTexts(texts);
        foreach (var declarations in lost)
        {
            string[] lostNames = [.. declarations.Names, .. declarations.Parameters];
            foreach (var project in solution.ProjectsThatSee(declarations.Project))
            {
                var users = await GeneratedUsersAsync(project, lostNames, cancellationToken);
                if (users.Count == 0)
                    continue;

                // The generators run again, so generated code that follows the edit adds no error
                var generated = (
                    await after
                        .GetProject(project.Id)!
                        .GetSourceGeneratedDocumentsAsync(cancellationToken)
                )
                    .Where(document => !document.IsRazor)
                    .ToList();
                foreach (var document in generated)
                {
                    if (users.TryGetValue(document.HintName, out var before))
                    {
                        errors.AddRange(
                            await EditErrors.NewErrorsAsync(
                                [before],
                                document,
                                new GeneratedCode(),
                                cancellationToken
                            )
                        );
                    }
                }

                var names = await LostDeclarations.NamesAsync(
                    users.Values,
                    generated,
                    cancellationToken
                );
                errors.AddRange(await SourceErrorsAsync(project, after, names, cancellationToken));
            }
        }

        return errors;
    }

    private static async Task<
        IReadOnlyDictionary<string, SourceGeneratedDocument>
    > GeneratedUsersAsync(
        Project project,
        IReadOnlyCollection<string> names,
        CancellationToken cancellationToken
    )
    {
        var users = new Dictionary<string, SourceGeneratedDocument>(StringComparer.Ordinal);
        foreach (var document in await project.GetSourceGeneratedDocumentsAsync(cancellationToken))
        {
            if (!document.IsRazor && await document.NamesAnyAsync(names, cancellationToken))
                users.TryAdd(document.HintName, document);
        }

        return users;
    }

    // A generator names its members after the types it reads, so a rename also removes generated members
    private static async Task<IReadOnlyList<BrokenCode>> SourceErrorsAsync(
        Project generating,
        Solution after,
        IReadOnlyCollection<string> lost,
        CancellationToken cancellationToken
    )
    {
        var errors = new List<BrokenCode>();
        if (lost.Count == 0)
            return errors;

        foreach (
            var document in generating
                .Solution.ProjectsThatSee(generating)
                .SelectMany(project => project.Documents)
        )
        {
            if (
                after.GetDocument(document.Id) is { } edited
                && await edited.NamesAnyAsync(lost, cancellationToken)
            )
            {
                errors.AddRange(
                    await EditErrors.NewErrorsAsync(
                        [document],
                        edited,
                        new GeneratedCodeUse(),
                        cancellationToken
                    )
                );
            }
        }

        return errors;
    }
}
