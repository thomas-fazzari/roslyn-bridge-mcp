// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;
using RoslynBridge.Lsp;
using RoslynBridge.Lsp.Protocol;
using RoslynBridge.Workspace;

namespace RoslynBridge.Symbols;

internal sealed class SymbolLocator(
    RoslynSession session,
    WorkspacePaths paths,
    SymbolResolver resolver
)
{
    // Each candidate costs a hover request
    private const int MAXIMUM_NEARBY_NAMES = 4;
    private const string NO_NEAREST_HINT = " Check the line and character, which start at 1.";

    public async Task<Result<DocumentPosition>> PositionAsync(
        SymbolTarget target,
        SymbolLookup lookup,
        CancellationToken cancellationToken
    )
    {
        var located = await LocateAsync(target, lookup, cancellationToken);
        return located.IsError(out var error, out var location)
            ? error
            : await DocumentPositionAsync(location, cancellationToken);
    }

    public async Task<Result<SourceLocation>> LocateAsync(
        SymbolTarget target,
        SymbolLookup lookup,
        CancellationToken cancellationToken
    ) =>
        target switch
        {
            NamedSymbol named => (
                await resolver.ResolveAsync(
                    named.Symbol,
                    named.File,
                    lookup.PrefersTypes,
                    cancellationToken
                )
            ).Map(found => found[0].Location),
            SymbolAt at => await LocateAtAsync(at, lookup, cancellationToken),
            ResolvedAt resolved when lookup.ToDeclaration => await DeclarationOfAsync(
                resolved.Location,
                cancellationToken
            ),
            ResolvedAt resolved => resolved.Location,
            DeclarationLine => throw new UnreachableException(
                "Only source and members take a declaration line."
            ),
        };

    public async Task<Result<DocumentPosition>> DocumentPositionAsync(
        SourceLocation location,
        CancellationToken cancellationToken
    )
    {
        var (file, position) = location;
        if (file.WorkspaceFile is not { } path)
            return ToolError.InvalidRequest($"Only a workspace file has a position: {file.Text}");

        var opened = await session.Connection.Documents.OpenAsync(path, cancellationToken);
        if (opened.IsError(out var openError, out var uri))
            return openError;

        if (SourceLines.ReadLines(path).IsError(out var readError, out var lines))
            return readError;

        return !lines.Contains(position.Line)
            ? ToolError.InvalidRequest(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Line {position.Line} is past the end of {path.RelativePath}, which has {lines.Count} lines."
                )
            )
            : new DocumentPosition(uri, LspPosition.From(position));
    }

    /// <summary>
    /// The error for a position that touches no symbol, such as white space or punctuation beside a name.
    /// It names the nearest symbol on the line. Null when the position touches a symbol.
    /// A failed Roslyn request returns the error of that request.
    /// </summary>
    public async Task<ToolError?> MissingSymbolAsync(
        DocumentPosition target,
        CancellationToken cancellationToken
    )
    {
        var symbolCheck = await HasSymbolAsync(target, cancellationToken);
        if (symbolCheck.IsError(out var error, out var hasSymbol))
            return error;

        if (hasSymbol)
            return null;

        var (uri, position) = target;
        var file = paths.TryGetWorkspaceFile(uri);
        var requested = position.OneBased;
        var message = string.Create(
            CultureInfo.InvariantCulture,
            $"No symbol at {requested.Line}:{requested.Character} of {(file is null ? uri : file.RelativePath)}."
        );
        var nearest = await NearestSymbolHintAsync(uri, file, position, cancellationToken);
        return nearest.IsError(out var hintError, out var hint)
            ? hintError
            : new ToolError(ErrorCodes.SYMBOL_NOT_FOUND, message + hint);
    }

    private async Task<Result<SourceLocation>> LocateAtAsync(
        SymbolAt at,
        SymbolLookup lookup,
        CancellationToken cancellationToken
    )
    {
        if (paths.Resolve(at.File).IsError(out var error, out var file))
            return error;

        var location = new SourceLocation(new LocationFile.Workspace(file), at.Position);
        return lookup.ToDeclaration
            ? await DeclarationOfAsync(location, cancellationToken)
            : location;
    }

    /// <summary>
    /// Roslyn prepares no call hierarchy at a member access such as <c>value.Method()</c>.
    /// </summary>
    /// <returns>The single workspace declaration, or the position itself.</returns>
    private async Task<Result<SourceLocation>> DeclarationOfAsync(
        SourceLocation location,
        CancellationToken cancellationToken
    )
    {
        var positioned = await DocumentPositionAsync(location, cancellationToken);
        if (positioned.IsError(out var error, out var parameters))
            return error;

        var response = await session.Connection.DefinitionAsync(parameters, cancellationToken);
        if (response.IsError(out var requestError, out var definition))
            return requestError;

        var found = definition.FindLocations(paths, skipGenerated: false);
        if (found.IsError(out var invalid, out var locations))
            return invalid;

        return locations.Positions is [{ File: LocationFile.Workspace } declaration]
            ? declaration
            : location;
    }

    private async Task<Result<bool>> HasSymbolAsync(
        DocumentPosition position,
        CancellationToken cancellationToken
    ) =>
        (await session.Connection.HoverAsync(position, cancellationToken)).Map(hover =>
            hover.Length > 0
        );

    private async Task<Result<string>> NearestSymbolHintAsync(
        string uri,
        WorkspaceFilePath? file,
        LspPosition position,
        CancellationToken cancellationToken
    )
    {
        var lines = SourceLines.TryReadLines(file);
        var oneBasedLine = position.OneBased.Line;
        if (lines?.Contains(oneBasedLine) is not true)
            return NO_NEAREST_HINT;

        var line = lines[oneBasedLine].ToString();
        var candidates = Names(line)
            .OrderBy(name => Distance(name, position.Character))
            .Take(MAXIMUM_NEARBY_NAMES);
        foreach (var (start, length) in candidates)
        {
            var candidate = new DocumentPosition(uri, new LspPosition(position.Line, start));
            var symbolCheck = await HasSymbolAsync(candidate, cancellationToken);
            if (symbolCheck.IsError(out var error, out var hasSymbol))
                return error;

            if (hasSymbol)
            {
                var found = new LspPosition(position.Line, start).OneBased;
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $" The nearest symbol on the line is {line.AsSpan(start, length)} at {found.Line}:{found.Character}."
                );
            }
        }

        return NO_NEAREST_HINT;
    }

    // Keywords and words in comments also match, and the hover check leaves them out
    private static IEnumerable<(int Start, int Length)> Names(string line)
    {
        for (var index = 0; index < line.Length; index++)
        {
            if (!IsNameStart(line[index]))
                continue;

            var start = index;
            while (index + 1 < line.Length && IsNamePart(line[index + 1]))
            {
                index++;
            }

            yield return (start, index - start + 1);
        }
    }

    private static int Distance((int Start, int Length) name, int character)
    {
        if (character < name.Start)
            return name.Start - character;

        var last = name.Start + name.Length - 1;
        return character > last ? character - last : 0;
    }

    private static bool IsNameStart(char character) => char.IsLetter(character) || character is '_';

    private static bool IsNamePart(char character) =>
        char.IsLetterOrDigit(character) || character is '_';
}
