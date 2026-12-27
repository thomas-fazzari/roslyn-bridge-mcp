// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace RoslynBridge.Extension;

internal static class ProjectExtensions
{
    // A project that references one of these assemblies holds tests
    private static readonly string[] _testFrameworks =
    [
        "xunit.",
        "nunit.framework",
        "MSTest.TestFramework",
        "Microsoft.VisualStudio.TestPlatform.TestFramework",
        "TUnit.Core",
    ];

    private static readonly string[] _generatedSuffixes =
    [
        ".g.cs",
        ".g.i.cs",
        ".designer.cs",
        ".generated.cs",
    ];

    extension(Solution solution)
    {
        /// <summary>
        /// The C# projects that can use what a project declares: the project, once per target framework,
        /// and its dependents. All of them when the declaration is outside the solution.
        /// </summary>
        public IEnumerable<Project> ProjectsThatSee(Project? declaring)
        {
            if (declaring is null)
                return solution.Projects.Where(project => project.IsCSharp);

            var graph = solution.GetProjectDependencyGraph();
            return solution
                .FrameworksOf(declaring)
                .SelectMany(framework =>
                    graph
                        .GetProjectsThatTransitivelyDependOnThisProject(framework.Id)
                        .Prepend(framework.Id)
                )
                .Distinct()
                .Select(id => solution.GetProject(id)!)
                .Where(project => project.IsCSharp);
        }

        /// <summary>
        /// The C# projects that can see any of <paramref name="members"/>.
        /// </summary>
        public IEnumerable<Project> ProjectsThatSee(
            IEnumerable<ISymbol> members,
            CancellationToken cancellationToken,
            bool includeExternal = true
        ) =>
            members
                .Select(member => solution.GetProject(member.ContainingAssembly, cancellationToken))
                .Where(project => includeExternal || project is not null)
                .DistinctBy(project => project?.Id)
                .SelectMany(solution.ProjectsThatSee)
                .DistinctBy(project => project.Id);

        /// <summary>
        /// The projects that Roslyn makes of one project file, one per target framework.
        /// </summary>
        public IEnumerable<Project> FrameworksOf(Project project) =>
            project.FilePath is { } path
                ? solution.Projects.Where(other =>
                    string.Equals(other.FilePath, path, StringComparison.Ordinal)
                )
                : [project];

        public bool IsGenerated(SyntaxReference reference) =>
            solution.GetDocument(reference.SyntaxTree) is SourceGeneratedDocument;

        public IEnumerable<Document> DocumentsAt(string path) =>
            solution
                .GetDocumentIdsWithFilePath(path)
                .Select(id => solution.GetDocument(id))
                .OfType<Document>();

        /// <summary>
        /// The solution with the new texts of some files. A file without a text is removed,
        /// and a new file joins the projects that compile the other ones.
        /// </summary>
        public Solution WithTexts(IReadOnlyDictionary<string, SourceText?> texts)
        {
            List<ProjectId> projects =
            [
                .. texts
                    .Keys.SelectMany(solution.DocumentsAt)
                    .Select(document => document.Project.Id)
                    .Distinct(),
            ];
            var changed = solution;
            foreach (var (path, text) in texts)
            {
                List<DocumentId> documents =
                [
                    .. changed.DocumentsAt(path).Select(document => document.Id),
                ];
                if (text is null)
                {
                    changed = changed.RemoveDocuments([.. documents]);
                    continue;
                }

                foreach (var id in documents)
                {
                    changed = changed.WithDocumentText(id, text);
                }

                foreach (var project in documents.Count == 0 ? projects : [])
                {
                    changed = changed.AddDocument(
                        DocumentId.CreateNewId(project),
                        Path.GetFileName(path),
                        text,
                        filePath: path
                    );
                }
            }

            return changed;
        }
    }

    extension(Project project)
    {
        public bool IsCSharp =>
            string.Equals(project.Language, LanguageNames.CSharp, StringComparison.Ordinal);

        public bool IsTestProject =>
            project
                .MetadataReferences.OfType<PortableExecutableReference>()
                .Any(reference =>
                    Path.GetFileName(reference.FilePath) is { } name
                    && _testFrameworks.Any(framework =>
                        name.StartsWith(framework, StringComparison.OrdinalIgnoreCase)
                    )
                );
    }

    extension(Document document)
    {
        public bool IsRazor =>
            document is SourceGeneratedDocument
            && document.FilePath?.Contains("RazorSourceGenerator", StringComparison.Ordinal)
                == true;

        /// <summary>
        /// Whether the text holds one of <paramref name="names"/>, also inside a longer word.
        /// </summary>
        public async Task<bool> NamesAnyAsync(
            IReadOnlyCollection<string> names,
            CancellationToken cancellationToken
        )
        {
            var text = (await document.GetTextAsync(cancellationToken)).ToString();
            return names.Any(name => text.Contains(name, StringComparison.Ordinal));
        }

        /// <summary>
        /// True for a file named like generated code, such as Form1.Designer.cs.
        /// </summary>
        public bool HasGeneratedName =>
            document.FilePath is { } path
            && _generatedSuffixes.Any(suffix =>
                path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
            );
    }
}
