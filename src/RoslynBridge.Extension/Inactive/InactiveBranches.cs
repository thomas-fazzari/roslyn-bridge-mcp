// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Concurrent;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace RoslynBridge.Extension;

/// <summary>
/// The documents of a file, one per framework or project that compiles it, and places in its inactive code.
/// </summary>
internal sealed record InactiveSites(
    IReadOnlyList<Document> Documents,
    IReadOnlyList<int> Positions
);

/// <summary>
/// The solution with other preprocessor symbols, which compile <c>#if</c> branches that no loaded framework does.
/// </summary>
/// <param name="Label">The preprocessor symbols that the branch needs, such as <c>!DEBUG</c>.</param>
internal sealed record Variant(
    Solution Solution,
    string Label,
    IReadOnlyDictionary<string, bool> Changes,
    IReadOnlyList<InactiveSites> Sites
);

/// <summary>
/// The compiled variants of one solution, so that the searches of one call share them.
/// </summary>
internal sealed class VariantCache
{
    private readonly ConcurrentDictionary<string, Lazy<Solution>> _solutions = new(
        StringComparer.Ordinal
    );

    public Solution GetOrAdd(string key, Func<Solution> create) =>
        _solutions.GetOrAdd(key, _ => new Lazy<Solution>(create)).Value;
}

/// <summary>
/// Code of <c>#if</c> branches that no loaded framework compiles, which Roslyn keeps as plain text.
/// </summary>
internal static class InactiveBranches
{
    // Each variant compiles its projects again
    private const int MAXIMUM_VARIANTS = 8;

    /// <summary>
    /// The places in the inactive code of <paramref name="projects"/> that hold one of <paramref name="names"/>.
    /// </summary>
    public static async Task<IReadOnlyList<InactiveSites>> NamingAsync(
        IReadOnlyCollection<string> names,
        IEnumerable<Project> projects,
        CancellationToken cancellationToken
    )
    {
        var found = new List<InactiveSites>();
        if (names.Count == 0)
            return found;

        var files = projects
            .SelectMany(project => project.Documents)
            .Where(document => document.FilePath is not null)
            .GroupBy(document => document.FilePath!, StringComparer.Ordinal);
        foreach (var file in files)
        {
            var text = (await file.First().GetTextAsync(cancellationToken)).ToString();
            if (!names.Any(name => text.Contains(name, StringComparison.Ordinal)))
                continue;

            var documents = file.ToList();
            var positions = (await SpansAsync(documents, cancellationToken))
                .SelectMany(span => names.SelectMany(name => Words(text, span, name)))
                .ToList();
            if (positions.Count > 0)
                found.Add(new InactiveSites(documents, positions));
        }

        return found;
    }

    /// <summary>
    /// The spans of a file that none of its documents compiles.
    /// </summary>
    public static async Task<IReadOnlyList<TextSpan>> SpansAsync(
        IReadOnlyList<Document> documents,
        CancellationToken cancellationToken
    )
    {
        IReadOnlyList<TextSpan>? common = null;
        foreach (var document in documents)
        {
            var root = await document.GetSyntaxRootAsync(cancellationToken);
            if (root?.ContainsDirectives is not true)
                return [];

            var disabled = root.DescendantTrivia(node => node.ContainsDirectives)
                .Where(trivia => trivia.IsKind(SyntaxKind.DisabledTextTrivia))
                .Select(trivia => trivia.Span)
                .ToList();
            common = common is null
                ? disabled
                :
                [
                    .. common.SelectMany(span =>
                        disabled.Select(other => span.Intersection(other)).OfType<TextSpan>()
                    ),
                ];
        }

        return [.. (common ?? []).Where(span => !span.IsEmpty)];
    }

    /// <summary>
    /// Compiles the branches that hold <paramref name="sites"/>, one variant per set of changed symbols.
    /// </summary>
    /// <returns>The variants, and the places whose branch no variant compiles.</returns>
    public static async Task<(
        IReadOnlyList<Variant> Variants,
        IReadOnlyList<InactiveSites> Left
    )> CompileAsync(
        Solution solution,
        IEnumerable<InactiveSites> sites,
        VariantCache? cache,
        CancellationToken cancellationToken,
        IReadOnlySet<(DocumentId Id, string Label)>? skip = null
    )
    {
        var branches = new Dictionary<string, Branches>(StringComparer.Ordinal);
        var left = new List<InactiveSites>();
        foreach (var (documents, positions) in sites)
        {
            var root = (await documents[0].GetSyntaxRootAsync(cancellationToken))!;
            foreach (
                var branch in positions.GroupBy(
                    position => SmallestChange(root, position, documents),
                    ChangeComparer.Instance
                )
            )
            {
                List<Document> target = skip is null
                    ? [.. documents]
                    :
                    [
                        .. documents.Where(document =>
                            !skip.Contains((document.Id, branch.Key.Label))
                        ),
                    ];
                if (target.Count == 0)
                    continue;

                var found = new InactiveSites(target, [.. branch]);
                if (branch.Key.Symbols is not { } changes)
                {
                    left.Add(found);
                    continue;
                }

                if (branches.TryGetValue(branch.Key.Label, out var known))
                    known.Sites.Add(found);
                else if (branches.Count < MAXIMUM_VARIANTS)
                    branches.Add(branch.Key.Label, new Branches(changes, [found]));
                else
                    left.Add(found);
            }
        }

        return (
            [
                .. branches.Select(branch => new Variant(
                    Compile(solution, branch.Key, branch.Value, cache),
                    branch.Key,
                    branch.Value.Changes,
                    branch.Value.Sites
                )),
            ],
            left
        );
    }

    private static Change SmallestChange(
        SyntaxNode root,
        int position,
        IReadOnlyList<Document> documents
    )
    {
        var symbols = documents
            .Select(document =>
                BranchConditions.Activate(root, position, Defined(document.Project))
            )
            .OfType<IReadOnlyDictionary<string, bool>>()
            .MinBy(changes => changes.Count);
        var names = (symbols ?? ImmutableDictionary<string, bool>.Empty)
            .OrderBy(change => change.Key, StringComparer.Ordinal)
            .Select(change => change.Value ? change.Key : $"!{change.Key}");
        return new Change(string.Join(' ', names), symbols);
    }

    private static Solution Compile(
        Solution solution,
        string label,
        Branches branches,
        VariantCache? cache
    )
    {
        List<ProjectId> projects = [.. ProjectsOf(branches.Sites)];
        if (cache is null)
            return WithSymbols(solution, projects, branches.Changes);

        var ids = projects.Select(project => project.Id).Order();
        return cache.GetOrAdd($"{label} {string.Join(' ', ids)}", () =>
            WithSymbols(solution, projects, branches.Changes)
        );
    }

    public static IEnumerable<ProjectId> ProjectsOf(IEnumerable<InactiveSites> sites) =>
        sites.SelectMany(site => site.Documents).Select(document => document.Project.Id).Distinct();

    public static Solution WithSymbols(
        Solution solution,
        IEnumerable<ProjectId> projects,
        IReadOnlyDictionary<string, bool> changes
    )
    {
        foreach (var project in projects.Select(id => solution.GetProject(id)!))
        {
            var defined = Defined(project);
            foreach (
                var (name, isDefined) in changes
                    .Concat(BranchConditions.Implied(changes, defined))
                    .ToList()
            )
            {
                _ = isDefined ? defined.Add(name) : defined.Remove(name);
            }

            solution = solution.WithProjectParseOptions(
                project.Id,
                ((CSharpParseOptions)project.ParseOptions!).WithPreprocessorSymbols(defined)
            );
        }

        return solution;
    }

    private static HashSet<string> Defined(Project project) =>
        [.. project.ParseOptions?.PreprocessorSymbolNames ?? []];

    private static IEnumerable<int> Words(string text, TextSpan within, string name)
    {
        for (
            var start = text.IndexOf(name, within.Start, within.Length, StringComparison.Ordinal);
            start >= 0;
            start = text.IndexOf(
                    name,
                    start + name.Length,
                    within.End - start - name.Length,
                    StringComparison.Ordinal
                )
        )
        {
            var end = start + name.Length;
            if (
                (start == 0 || !SyntaxFacts.IsIdentifierPartCharacter(text[start - 1]))
                && (end == text.Length || !SyntaxFacts.IsIdentifierPartCharacter(text[end]))
            )
            {
                yield return start;
            }
        }
    }

    /// <param name="Symbols">Null when no change compiles the branch.</param>
    private readonly record struct Change(string Label, IReadOnlyDictionary<string, bool>? Symbols);

    private sealed record Branches(
        IReadOnlyDictionary<string, bool> Changes,
        List<InactiveSites> Sites
    );

    private sealed class ChangeComparer : IEqualityComparer<Change>
    {
        public static ChangeComparer Instance { get; } = new();

        public bool Equals(Change x, Change y) =>
            string.Equals(x.Label, y.Label, StringComparison.Ordinal)
            && x.Symbols is null == y.Symbols is null;

        public int GetHashCode(Change obj) => StringComparer.Ordinal.GetHashCode(obj.Label);
    }
}
