// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using Fastenshtein;
using RoslynBridge.Lsp.Protocol;

namespace RoslynBridge.Symbols;

// Explains a name that matches no declaration, with the nearest candidates
internal sealed partial class SymbolResolver
{
    private const int MAXIMUM_SUGGESTIONS = 10;
    private const int MAXIMUM_TYPO_DISTANCE = 3;

    // One shared word, such as Get, matches too many members
    private const int MINIMUM_SHARED_WORDS = 2;

    private static readonly Result<ContainerLookup> _noContainer = (ContainerLookup)
        NoContainer.Instance;

    // An unreadable candidate file must not hide the error that the suggestions explain
    // A failed Roslyn request has an RPC code, so it reaches the caller
    private static bool IsUnreadable(ToolError error) =>
        error
            is { Code: ErrorCodes.IO or ErrorCodes.INVALID_REQUEST }
                or { Code: ErrorCodes.LSP }
                and not RpcError;

    /// <summary>
    /// Returns the error of a failed Roslyn request in place of the missing symbol.
    /// </summary>
    private async Task<ToolError> NotFoundAsync(
        string text,
        SymbolName requested,
        string name,
        List<WorkspaceMatch>? matches,
        CancellationToken cancellationToken
    )
    {
        if (matches is null)
        {
            var workspaceMatches = await WorkspaceMatchesAsync(name, cancellationToken);
            if (workspaceMatches.IsError(out var matchError, out matches))
                return matchError;
        }

        var containerLookup = await ContainerAsync(requested, name, matches, cancellationToken);
        if (containerLookup.IsError(out var containerError, out var container))
            return containerError;

        var suggested = container switch
        {
            // From other types, only a member with the exact name suggests the caller named the wrong type
            KnownContainer known => await SuggestionsAsync(
                name,
                known.Members,
                [.. matches.Where(match => IsNamed(match, name))],
                cancellationToken
            ),
            UnknownContainer or NoContainer => await SuggestionsAsync(
                name,
                [],
                matches,
                cancellationToken
            ),
        };
        if (suggested.IsError(out var suggestionsError, out var suggestions))
            return suggestionsError;

        return container switch
        {
            // When only the parameters differ, the type has the member
            KnownContainer known when !known.Members.Exists(member => IsNamed(member, name)) =>
                MissingMember(text, known, name, suggestions),
            UnknownContainer unknown
                when suggestions.Count > 0
                    && !suggestions.Exists(suggestion => IsInside(suggestion, unknown.Name)) =>
                MissingType(text, unknown),
            KnownContainer or UnknownContainer or NoContainer => new SymbolError(
                ErrorCodes.SYMBOL_NOT_FOUND,
                suggestions.Count == 0
                    ? $"No declaration matches '{text}'. Use symbols to search by name."
                    : $"No declaration matches '{text}'. Send one candidate symbol instead.",
                suggestions
            ),
        };
    }

    private static SymbolError MissingMember(
        string text,
        KnownContainer container,
        string name,
        List<SymbolItem> suggestions
    )
    {
        var display = DisplayName(container.Name);
        return new SymbolError(
            ErrorCodes.SYMBOL_NOT_FOUND,
            suggestions.Count == 0
                ? $"No declaration matches '{text}' because '{display}' has no member '{name}'. Use members to list its members."
                : $"No declaration matches '{text}' because '{display}' has no member '{name}'. Send one candidate symbol instead.",
            suggestions
        );
    }

    private static PlainError MissingType(string text, UnknownContainer container)
    {
        var similar = container.SimilarTypes;
        var types =
            similar.Count == 0
                ? string.Empty
                : $" Similar types: {string.Join(", ", similar.Select(type => type.Name).Distinct(StringComparer.Ordinal))}.";
        return new PlainError(
            ErrorCodes.SYMBOL_NOT_FOUND,
            $"No declaration matches '{text}' because no type matches '{DisplayName(container.Name)}'.{types} Use symbols to search by name."
        );
    }

    private static string DisplayName(SymbolName name) =>
        string.Join('.', name.Segments.Select(SymbolName.BaseName));

    private async Task<Result<ContainerLookup>> ContainerAsync(
        SymbolName requested,
        string name,
        List<WorkspaceMatch> matches,
        CancellationToken cancellationToken
    )
    {
        if (requested.Segments.Length == 1)
            return _noContainer;

        var container = new SymbolName([.. requested.Segments[..^1]], Parameters: null);
        var containerName = SymbolName.BaseName(container.Segments[^1]);
        var candidateLookup = await WorkspaceMatchesAsync(containerName, cancellationToken);
        if (candidateLookup.IsError(out var error, out var candidates))
            return error;

        var symbolFiles = await DocumentSymbolsAsync(
            FilesNamed(candidates, containerName),
            cancellationToken
        );
        if (symbolFiles.IsError(out var documentsError, out var documents))
            return IsUnreadable(documentsError) ? _noContainer : documentsError;

        var types = FindDeclarations(documents, container).ToList();
        if (types.Count > 0)
        {
            var memberLookup = await MemberMatchesAsync(types, cancellationToken);
            if (memberLookup.IsError(out var membersError, out var members))
                return IsUnreadable(membersError) ? _noContainer : membersError;

            return (ContainerLookup)new KnownContainer(container, members);
        }

        // The container may be a namespace, which declares no members of its own
        if (matches.Exists(match => IsNamed(match, name)))
            return _noContainer;

        return (
            await SuggestionsAsync(
                containerName,
                [],
                [.. candidates.Where(match => LspSymbolKinds.IsType(match.Kind))],
                cancellationToken
            )
        ).Map<ContainerLookup>(similar => new UnknownContainer(container, similar));
    }

    private static bool IsInside(SymbolItem suggestion, SymbolName container) =>
        SymbolName.Parse(suggestion.Name) is { } name
        && Enumerable
            .Range(1, name.Segments.Length - 1)
            .Any(length =>
                container.Selects(
                    new SymbolName([.. name.Segments[..length]], Parameters: null),
                    exact: false
                )
            );

    private async Task<Result<List<WorkspaceMatch>>> MemberMatchesAsync(
        List<SymbolDeclaration> types,
        CancellationToken cancellationToken
    )
    {
        var members = new List<WorkspaceMatch>();
        foreach (var type in types.GroupBy(type => type.Name, StringComparer.Ordinal))
        {
            if (
                (await MembersAsync([.. type], cancellationToken)).IsError(
                    out var error,
                    out var declared
                )
            )
            {
                return error;
            }

            members.AddRange(declared.Select(WorkspaceMatch.Of));
        }

        return members;
    }

    private async Task<Result<List<SymbolItem>>> SuggestionsAsync(
        string name,
        IEnumerable<WorkspaceMatch> preferred,
        List<WorkspaceMatch> matches,
        CancellationToken cancellationToken
    )
    {
        var requested = new RequestedName(name);
        var close = Nearest(preferred, requested, byWords: false).ToList();
        // Shared words help only when no member is close in spelling
        var nearest = (close.Count > 0 ? close : Nearest(preferred, requested, byWords: true))
            .Concat(Nearest(matches, requested, byWords: false))
            .Distinct()
            .Take(MAXIMUM_SUGGESTIONS)
            .ToList();
        var lookup = await DeclarationsAtAsync(nearest, cancellationToken);
        if (lookup.IsError(out var error, out var declarations))
            return IsUnreadable(error) ? new List<SymbolItem>() : error;

        return nearest
            .Select(position => declarations.GetValueOrDefault(position))
            .OfType<SymbolDeclaration>()
            .Select(declaration => declaration.ToItem())
            .ToList();
    }

    private static IEnumerable<SourceLocation> Nearest(
        IEnumerable<WorkspaceMatch> matches,
        RequestedName requested,
        bool byWords
    ) =>
        matches
            .DistinctBy(match => match.Location)
            .Select(match => match.Resembling(requested, byWords))
            .OfType<Suggestion>()
            .OrderBy(suggestion => suggestion.Kind)
            .ThenBy(suggestion => suggestion.Distance)
            .ThenBy(suggestion => suggestion.Match.Name, StringComparer.Ordinal)
            .ThenBy(suggestion => suggestion.Match.File, WorkspaceFilePath.Order)
            .ThenBy(suggestion => suggestion.Match.Location, SourceLocation.Order)
            .Select(suggestion => suggestion.Match.Location);

    private enum NameResemblance
    {
        SameName = 0,
        ContainsName = 1,
        Typo = 2,
        SharedWords = 3,
    }

    private readonly record struct WorkspaceMatch(
        string Name,
        WorkspaceFilePath File,
        SourcePosition Position,
        LspSymbolKind Kind
    )
    {
        public SourceLocation Location => new(new WorkspaceLocationFile(File), Position);

        public static WorkspaceMatch Of(SymbolDeclaration declaration) =>
            new(
                SymbolName.BaseName(SymbolName.Parse(declaration.Name)!.Segments[^1]),
                declaration.File,
                declaration.Position,
                declaration.Kind
            );

        /// <param name="byWords">
        /// Also accepts a name that shares most words, such as OnPlaybackStart for ReportPlaybackStart.
        /// </param>
        public Suggestion? Resembling(RequestedName requested, bool byWords)
        {
            var distance = requested.Lowercase.DistanceFrom(Name.ToLowerInvariant());
            if (string.Equals(Name, requested.Name, StringComparison.OrdinalIgnoreCase))
                return new Suggestion(this, NameResemblance.SameName, distance);

            if (Name.Contains(requested.Name, StringComparison.OrdinalIgnoreCase))
                return new Suggestion(this, NameResemblance.ContainsName, distance);

            if (distance <= Math.Min(MAXIMUM_TYPO_DISTANCE, requested.Name.Length / 3))
                return new Suggestion(this, NameResemblance.Typo, distance);

            return byWords && SharesMostWords(requested.Words, Name)
                ? new Suggestion(this, NameResemblance.SharedWords, distance)
                : null;
        }

        private static bool SharesMostWords(HashSet<string> words, string name)
        {
            var shared = words.Count(RequestedName.WordsOf(name).Contains);
            return shared >= MINIMUM_SHARED_WORDS && shared * 2 >= words.Count;
        }
    }

    // Computed once per lookup, as every candidate is compared with it
    private sealed class RequestedName(string name)
    {
        public string Name => name;

        public Levenshtein Lowercase { get; } = new(name.ToLowerInvariant());

        public HashSet<string> Words { get; } = WordsOf(name);

        // PascalCase words
        public static HashSet<string> WordsOf(string name)
        {
            var words = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var start = 0;
            for (var index = 1; index <= name.Length; index++)
            {
                if (index == name.Length || char.IsUpper(name[index]))
                {
                    words.Add(name[start..index]);
                    start = index;
                }
            }

            return words;
        }
    }

    private readonly record struct Suggestion(
        WorkspaceMatch Match,
        NameResemblance Kind,
        int Distance
    );

    private sealed record KnownContainer(SymbolName Name, List<WorkspaceMatch> Members);

    private sealed record UnknownContainer(SymbolName Name, List<SymbolItem> SimilarTypes);

    private sealed record NoContainer
    {
        private NoContainer() { }

        public static NoContainer Instance { get; } = new();
    }

    private readonly union ContainerLookup(KnownContainer, UnknownContainer, NoContainer);
}
