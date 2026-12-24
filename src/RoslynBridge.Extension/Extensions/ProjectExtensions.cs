// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using Microsoft.CodeAnalysis;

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
        /// The projects that Roslyn makes of one project file, one per target framework.
        /// </summary>
        public IEnumerable<Project> FrameworksOf(Project project) =>
            project.FilePath is { } path
                ? solution.Projects.Where(other =>
                    string.Equals(other.FilePath, path, StringComparison.Ordinal)
                )
                : [project];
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
        /// True for a file named like generated code, such as Form1.Designer.cs.
        /// </summary>
        public bool HasGeneratedName =>
            document.FilePath is { } path
            && _generatedSuffixes.Any(suffix =>
                path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
            );
    }
}
