// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;
using static RoslynBridge.Contracts.ResultText;

namespace RoslynBridge.Features.Navigate;

internal sealed record HoverText(string Text) : ToolResult
{
    public override bool IsEmpty => Text.Length == 0;

    internal override void Write(StringBuilder text, int budget) => text.Append(Text);
}

internal sealed record NoExpression : ToolResult
{
    public override bool IsEmpty => true;

    internal override void Write(StringBuilder text, int budget) => text.Append("no expression\n");
}

/// <param name="Text">The expression, or the declared name.</param>
/// <param name="Kind">The syntax kind of the expression, or of the declaration.</param>
/// <param name="Declaration">True when the position is on the name that a declaration introduces.</param>
/// <param name="Symbol">The bound or declared symbol.</param>
/// <param name="Instantiation">The constructed generic or reduced extension method that the code uses.</param>
/// <param name="UnboundReason">Why the expression binds to no symbol, with the <paramref name="Candidates"/> it could mean.</param>
/// <remarks>
/// Each fact that the compiler does not give is null and has no line.
/// </remarks>
internal sealed record ExpressionFacts(
    string Text,
    string Kind,
    bool Declaration,
    string? Type,
    string? ConvertedType,
    string? Nullability,
    string? Conversion,
    string? Constant,
    SymbolItem? Symbol,
    string? Instantiation,
    string? UnboundReason,
    IReadOnlyList<SymbolItem> Candidates,
    string? Documentation
) : ToolResult
{
    internal override void Write(StringBuilder text, int budget)
    {
        text.Append(Declaration ? "declaration " : "expression ").Append(Text).Append('\n');
        AppendFact(text, "kind", Kind);
        AppendFact(text, "type", Type);
        AppendFact(text, "converted", ConvertedType);
        AppendFact(text, "nullability", Nullability);
        AppendFact(text, "conversion", Conversion);
        AppendFact(text, "constant", Constant);
        if (Symbol is { } symbol)
        {
            AppendSymbol(text, symbol, indent: string.Empty);
            AppendFact(text, "instantiation", Instantiation, INDENT);
            AppendFact(text, "doc", Documentation, INDENT);
        }

        if (UnboundReason is null)
            return;

        text.Append("no symbol: ").Append(UnboundReason).Append('\n');
        foreach (var candidate in Candidates)
        {
            AppendSymbol(text, candidate, INDENT);
        }
    }

    private static void AppendFact(
        StringBuilder text,
        string name,
        string? value,
        string indent = ""
    )
    {
        if (value is not null)
            text.Append(indent).Append(name).Append(' ').Append(value).Append('\n');
    }
}

internal sealed record FileLocations(
    LocationFile File,
    IReadOnlyList<SourcePosition> Positions,
    IReadOnlyDictionary<int, string>? Lines = null
);

/// <param name="Generated">Source-generated occurrences left out.</param>
/// <param name="Access">Reads or Writes when the references are filtered to that access.</param>
internal sealed record Locations(
    IReadOnlyList<FileLocations> Files,
    int Total,
    int? NextOffset,
    int Generated,
    LspAction? Access = null
) : ToolResult
{
    /// <summary>
    /// The places in inactive code that hold the name, but where Roslyn finds no symbol.
    /// </summary>
    public IReadOnlyList<string> Unresolved { get; init; } = [];

    public override bool IsEmpty => this is { Total: 0, Generated: 0, Unresolved: [] };

    internal override void Write(StringBuilder text, int budget)
    {
        foreach (var file in Files)
        {
            text.Append(file.File.Text);
            if (file.Lines is { } lines)
            {
                text.Append('\n');
                AppendSourceLines(text, file.Positions, lines);
                continue;
            }

            text.Append(' ').AppendJoin(' ', file.Positions.Select(Position)).Append('\n');
        }

        if (this is { Total: 0, Access: { } access })
            text.Append("no ").Append(access.Name).Append('\n');
        else
            AppendPageEnd(text, Total, Files.Count == 0, NextOffset, "locations");

        AppendGenerated(text, Generated);
        AppendUnresolved(text, Unresolved, budget);
    }
}

/// <param name="Accesses">Property, field and constant accesses left out of callees.</param>
/// <param name="External">The number of methods outside the workspace left out of callees.</param>
/// <param name="Hierarchy">The action, when Roslyn found a symbol to expand.</param>
/// <param name="CompilerCallsMissing">True when the list comes from callHierarchy, which misses the calls that the compiler inserts.</param>
internal sealed record RelatedSymbols(
    IReadOnlyList<SymbolItem> Items,
    int Total,
    int? NextOffset,
    int Accesses = 0,
    int External = 0,
    LspAction? Hierarchy = null,
    bool CompilerCallsMissing = false
) : ToolResult
{
    public int Generated { get; init; }

    public IReadOnlyList<string> Unresolved { get; init; } = [];

    public string? CallSiteFile { get; init; }

    public override bool IsEmpty =>
        this
            is {
                Total: 0,
                Accesses: 0,
                External: 0,
                Generated: 0,
                Unresolved: [],
                CompilerCallsMissing: false,
            };

    internal override void Write(StringBuilder text, int budget)
    {
        if (CallSiteFile is { } callSiteFile && Items.Any(item => item.Calls.Count > 0))
            text.Append("call sites in ").Append(callSiteFile).Append('\n');

        foreach (var symbol in Items)
        {
            AppendSymbolTree(text, symbol, indent: string.Empty);
        }

        if (this is { Total: 0, Generated: 0, Unresolved: [], Hierarchy: { } hierarchy })
            AppendNoRelated(text, hierarchy);
        else if (this is not { Total: 0, Hierarchy: not null })
            AppendPageEnd(text, Total, Items.Count == 0, NextOffset, "symbols");

        if (Accesses > 0)
        {
            text.Append(
                CultureInfo.InvariantCulture,
                $"{Accesses} property, field or constant accesses omitted\n"
            );
        }

        if (External > 0)
        {
            text.Append(
                CultureInfo.InvariantCulture,
                $"{External} callees outside the workspace omitted\n"
            );
        }

        AppendGenerated(text, Generated);
        AppendUnresolved(text, Unresolved, budget);
        if (this is { CompilerCallsMissing: true, Hierarchy: { } action })
            AppendCompilerCallsMissing(text, action);
    }

    private static void AppendCompilerCallsMissing(StringBuilder text, LspAction hierarchy) =>
        text.Append(
            hierarchy is LspAction.Callers
                ? "calls through base or interface members and compiler-inserted calls not included\n"
                : "compiler-inserted calls not included\n"
        );

    private static void AppendNoRelated(StringBuilder text, LspAction hierarchy)
    {
        text.Append("no ").Append(hierarchy.Name).Append('\n');
        if (hierarchy is LspAction.Callers)
            text.Append("reflection or code outside the workspace may still call the member\n");
    }
}

internal sealed record SourcePart(SymbolItem Symbol, int FirstLine, int LastLine, string Text);

/// <param name="OmittedLines">Declaration lines left out to fit the response.</param>
internal sealed record SourceParts(IReadOnlyList<SourcePart> Parts, int OmittedLines) : ToolResult
{
    internal override void Write(StringBuilder text, int budget)
    {
        foreach (var part in Parts)
        {
            text.Append(part.Symbol.File?.Text)
                .Append(CultureInfo.InvariantCulture, $":{part.FirstLine}-{part.LastLine} ")
                .Append(part.Symbol.Kind)
                .Append(' ')
                .Append(part.Symbol.Name)
                .Append('\n')
                .Append(part.Text);
        }

        if (OmittedLines > 0)
        {
            text.Append(
                CultureInfo.InvariantCulture,
                $"truncated: {OmittedLines} lines in declarations too large to show. Use members, then source on one member.\n"
            );
        }
    }
}

/// <param name="Members">Names are relative to the type.</param>
internal sealed record TypeMembers(
    SymbolItem Type,
    IReadOnlyList<SymbolItem> Members,
    int Total,
    int? NextOffset
) : ToolResult
{
    internal override void Write(StringBuilder text, int budget)
    {
        text.Append(Type.Kind).Append(' ').Append(Type.Name).Append('\n');
        LocationFile? file = null;
        string? baseClass = null;
        foreach (var member in Members)
        {
            if (
                member.Container is { } container
                && !string.Equals(container, baseClass, StringComparison.Ordinal)
            )
            {
                baseClass = container;
                file = null;
                text.Append("inherited from ").Append(container).Append('\n');
            }

            if (member.File != file)
            {
                file = member.File;
                text.Append(file?.Text).Append('\n');
            }

            text.Append(INDENT)
                .Append(Position(member.Position!.Value))
                .Append(' ')
                .Append(member.Kind)
                .Append(' ')
                .Append(member.Name)
                .Append('\n');
        }

        AppendPageEnd(text, Total, Members.Count == 0, NextOffset, "members");
    }
}
