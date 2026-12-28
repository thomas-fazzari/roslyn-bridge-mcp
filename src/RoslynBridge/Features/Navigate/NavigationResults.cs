// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using RoslynBridge.Contracts;
using RoslynBridge.Lsp.Protocol;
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

internal sealed record BoundSymbol(SymbolItem Symbol, string? Instantiation, string? Documentation);

internal sealed record UnboundSymbol(string Reason, IReadOnlyList<SymbolItem> Candidates);

internal sealed record NoSymbol
{
    private NoSymbol() { }

    public static NoSymbol Instance { get; } = new();
}

internal readonly union SymbolBinding(BoundSymbol, UnboundSymbol, NoSymbol);

/// <remarks>
/// Each fact that the compiler does not give is null and has no line.
/// </remarks>
internal sealed record ExpressionFacts(DescribedCode Code, SymbolBinding Binding) : ToolResult
{
    internal override void Write(StringBuilder text, int budget)
    {
        var use = Code as DescribedUse;
        text.Append(
                Code switch
                {
                    DescribedDeclaration => "declaration ",
                    DescribedUse => "expression ",
                }
            )
            .Append(Code.Text)
            .Append('\n');
        AppendFact(text, "kind", Code.SyntaxKind);
        AppendFact(text, "type", Code.Type);
        AppendFact(text, "converted", use?.ConvertedType);
        AppendFact(text, "nullability", Code.Nullability);
        AppendFact(text, "conversion", use?.Conversion);
        AppendFact(text, "constant", Code.Constant);
        text.Append(
            Binding switch
            {
                BoundSymbol bound => Lines(bound),
                UnboundSymbol unbound => Lines(unbound),
                NoSymbol => string.Empty,
            }
        );
    }

    private static string Lines(BoundSymbol bound)
    {
        var text = new StringBuilder();
        AppendSymbol(text, bound.Symbol, indent: string.Empty);
        AppendFact(text, "instantiation", bound.Instantiation, INDENT);
        AppendFact(text, "doc", bound.Documentation, INDENT);
        return text.ToString();
    }

    private static string Lines(UnboundSymbol unbound)
    {
        var text = new StringBuilder("no symbol: ").Append(unbound.Reason).Append('\n');
        foreach (var candidate in unbound.Candidates)
        {
            AppendSymbol(text, candidate, INDENT);
        }

        return text.ToString();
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
internal sealed record Locations(
    IReadOnlyList<FileLocations> Files,
    int Total,
    int? NextOffset,
    int Generated,
    AccessFilter? Access = null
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
            text.Append(NoAccess(access));
        else
            AppendPageEnd(text, Total, Files.Count == 0, NextOffset, "locations");

        AppendGenerated(text, Generated);
        AppendUnresolved(text, Unresolved, budget);
    }

    private static string NoAccess(AccessFilter access) =>
        access switch
        {
            AccessFilter.Reads => "no reads\n",
            AccessFilter.Writes => "no writes\n",
        };
}

internal enum AccessFilter
{
    Reads = 0,
    Writes = 1,
}

internal sealed record NoHierarchy : ToolResult
{
    public override bool IsEmpty => true;

    internal override void Write(StringBuilder text, int budget) => text.Append("no symbols\n");
}

internal sealed record SymbolPage(IReadOnlyList<SymbolItem> Items, int Total, int? NextOffset);

internal closed record RelatedSymbols(SymbolPage Page) : ToolResult
{
    protected void AppendPage(StringBuilder text)
    {
        var (items, total, nextOffset) = Page;
        foreach (var symbol in items)
        {
            AppendSymbolTree(text, symbol, indent: string.Empty);
        }

        if (total > 0)
            AppendPageEnd(text, total, items.Count == 0, nextOffset, "symbols");
    }
}

/// <param name="CompilerCallsMissing">True when the list comes from callHierarchy, which misses the calls that the compiler inserts.</param>
internal sealed record CallerSymbols(
    SymbolPage Page,
    int Generated,
    IReadOnlyList<string> Unresolved,
    bool CompilerCallsMissing
) : RelatedSymbols(Page)
{
    private bool HasNoCaller => this is { Page.Total: 0, Generated: 0, Unresolved: [] };

    public override bool IsEmpty => HasNoCaller && !CompilerCallsMissing;

    internal override void Write(StringBuilder text, int budget)
    {
        AppendPage(text);
        if (HasNoCaller)
        {
            text.Append("no callers\n")
                .Append("reflection or code outside the workspace may still call the member\n");
        }

        AppendGenerated(text, Generated);
        AppendUnresolved(text, Unresolved, budget);
        if (CompilerCallsMissing)
        {
            text.Append(
                "calls through base or interface members and compiler-inserted calls not included\n"
            );
        }
    }
}

/// <param name="Accesses">Property, field and constant accesses left out of callees.</param>
/// <param name="External">The number of methods outside the workspace left out of callees.</param>
internal sealed record CalleeSymbols(
    SymbolPage Page,
    int Accesses,
    int External,
    string? CallSiteFile,
    bool CompilerCallsMissing
) : RelatedSymbols(Page)
{
    public override bool IsEmpty =>
        this is { Page.Total: 0, Accesses: 0, External: 0, CompilerCallsMissing: false };

    internal override void Write(StringBuilder text, int budget)
    {
        if (CallSiteFile is { } callSiteFile && Page.Items.Any(item => item.Calls.Count > 0))
            text.Append("call sites in ").Append(callSiteFile).Append('\n');

        AppendPage(text);
        if (Page.Total == 0)
            text.Append("no callees\n");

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

        if (CompilerCallsMissing)
            text.Append("compiler-inserted calls not included\n");
    }
}

internal enum TypeDirection
{
    Supertypes = 0,
    Subtypes = 1,
}

internal sealed record RelatedTypes(SymbolPage Page, TypeDirection Direction) : RelatedSymbols(Page)
{
    public override bool IsEmpty => Page.Total == 0;

    internal override void Write(StringBuilder text, int budget)
    {
        AppendPage(text);
        if (IsEmpty)
            text.Append(NoTypes(Direction));
    }

    private static string NoTypes(TypeDirection direction) =>
        direction switch
        {
            TypeDirection.Supertypes => "no supertypes\n",
            TypeDirection.Subtypes => "no subtypes\n",
        };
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

            if (!Nullable.Equals(member.File, file))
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
