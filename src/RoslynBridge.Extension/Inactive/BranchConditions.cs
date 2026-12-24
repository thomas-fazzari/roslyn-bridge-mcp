// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace RoslynBridge.Extension;

/// <summary>
/// The preprocessor symbols to define or undefine so that Roslyn compiles an <c>#if</c> branch.
/// </summary>
internal static partial class BranchConditions
{
    private const string DEBUG = "DEBUG";
    private const string RELEASE = "RELEASE";

    // Bounds the 2^n assignments that a search tries
    private const int MAXIMUM_SYMBOLS = 10;

    /// <returns>The smallest change of <paramref name="defined"/>, or null when none compiles the branch.</returns>
    public static IReadOnlyDictionary<string, bool>? Activate(
        SyntaxNode root,
        int position,
        IReadOnlySet<string> defined
    )
    {
        var conditions = Enclosing(root, position).ToList();
        string[] names =
        [
            .. conditions
                .SelectMany(condition => condition.Expression.DescendantNodesAndSelf())
                .OfType<IdentifierNameSyntax>()
                .Select(name => name.Identifier.ValueText)
                .Distinct(StringComparer.Ordinal),
        ];
        if (names.Length > MAXIMUM_SYMBOLS)
            return null;

        foreach (var flips in Enumerable.Range(0, 1 << names.Length).OrderBy(int.PopCount))
        {
            var changes = names
                .Where((_, index) => (flips & (1 << index)) != 0)
                .ToDictionary(
                    name => name,
                    name => !defined.Contains(name),
                    StringComparer.Ordinal
                );
            if (
                conditions.All(condition =>
                    Evaluate(condition.Expression, name =>
                        changes.TryGetValue(name, out var on) ? on : defined.Contains(name)
                    ) == condition.Expected
                )
            )
            {
                return changes;
            }
        }

        return null;
    }

    /// <summary>
    /// The symbols that no build has together with <paramref name="changes"/>, with the value to give them:
    /// DEBUG and RELEASE exclude each other, as do the symbols of .NET, .NET Framework and .NET Standard.
    /// </summary>
    public static IEnumerable<KeyValuePair<string, bool>> Implied(
        IReadOnlyDictionary<string, bool> changes,
        IReadOnlySet<string> defined
    )
    {
        var implied = new Dictionary<string, bool>(StringComparer.Ordinal);
        if (changes.TryGetValue(DEBUG, out var isDebug))
            implied[RELEASE] = !isDebug;
        else if (changes.TryGetValue(RELEASE, out var isRelease))
            implied[DEBUG] = !isRelease;

        var platforms = changes
            .Where(change => change.Value)
            .Select(change => Platform(change.Key))
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
        if (platforms.Count > 0)
        {
            foreach (var name in defined)
            {
                if (Platform(name) is { } platform && !platforms.Contains(platform))
                    implied[name] = false;
            }
        }

        return implied.Where(symbol => !changes.ContainsKey(symbol.Key));
    }

    private static string? Platform(string symbol) =>
        PlatformSymbol().Match(symbol) is { Success: true } match
            ? match.Groups.Values.Skip(1).First(group => group.Success).Name
            : null;

    [GeneratedRegex(
        @"^(?:(?<standard>NETSTANDARD\w*)|(?<framework>NETFRAMEWORK|NET[1-4]\d{1,2}(?:_OR_GREATER)?)|(?<core>NET|NETCOREAPP\w*|NET\d+_\d+(?:_OR_GREATER)?))$",
        RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 1000
    )]
    private static partial Regex PlatformSymbol();

    // A branch compiles when its own condition holds and those of the earlier branches do not
    private static IEnumerable<Condition> Enclosing(SyntaxNode root, int position)
    {
        for (
            var directive = root.GetFirstDirective(node => node is IfDirectiveTriviaSyntax);
            directive is not null && directive.SpanStart < position;
            directive = directive.GetNextDirective(node => node is IfDirectiveTriviaSyntax)
        )
        {
            var before = directive
                .GetRelatedDirectives()
                .TakeWhile(branch => branch.SpanStart < position)
                .ToList();
            if (before[^1] is EndIfDirectiveTriviaSyntax)
                continue;

            for (var index = 0; index < before.Count; index++)
            {
                if (before[index] is ConditionalDirectiveTriviaSyntax { Condition: var condition })
                    yield return new Condition(condition, Expected: index == before.Count - 1);
            }
        }
    }

    private static bool Evaluate(ExpressionSyntax expression, Func<string, bool> isDefined) =>
        expression switch
        {
            ParenthesizedExpressionSyntax inner => Evaluate(inner.Expression, isDefined),
            PrefixUnaryExpressionSyntax not => !Evaluate(not.Operand, isDefined),
            BinaryExpressionSyntax binary => (
                binary.Kind(),
                Evaluate(binary.Left, isDefined),
                Evaluate(binary.Right, isDefined)
            ) switch
            {
                (SyntaxKind.LogicalAndExpression, var left, var right) => left && right,
                (SyntaxKind.LogicalOrExpression, var left, var right) => left || right,
                (SyntaxKind.EqualsExpression, var left, var right) => left == right,
                (_, var left, var right) => left != right,
            },
            IdentifierNameSyntax name => isDefined(name.Identifier.ValueText),
            _ => expression.IsKind(SyntaxKind.TrueLiteralExpression),
        };

    private readonly record struct Condition(ExpressionSyntax Expression, bool Expected);
}
