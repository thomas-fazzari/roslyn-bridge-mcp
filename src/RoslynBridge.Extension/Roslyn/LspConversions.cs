// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Extensions;
using Microsoft.CodeAnalysis.Text;

namespace RoslynBridge.Extension;

internal static class LspConversions
{
    private static readonly SymbolDisplayFormat _memberFormat = new(
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypes,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        memberOptions: SymbolDisplayMemberOptions.IncludeContainingType
            | SymbolDisplayMemberOptions.IncludeParameters,
        parameterOptions: SymbolDisplayParameterOptions.IncludeType,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes
    );

    extension(ExtensionDocumentMessageContext context)
    {
        /// <returns>
        /// Null when the solution lacks the document, or the position is past the end of its line or of the document.
        /// </returns>
        public async Task<(Document Document, int Position)?> FindPositionAsync(
            int line,
            int character,
            CancellationToken cancellationToken
        )
        {
            if (context.Solution.GetDocument(context.TextDocument.Id) is not { } document)
                return null;

            var text = await document.GetTextAsync(cancellationToken);
            if (line >= text.Lines.Count)
                return null;

            var span = text.Lines[line].Span;
            return character > span.Length ? null : (document, span.Start + character);
        }
    }

    extension(Location location)
    {
        public LspRange ToLspRange()
        {
            var span = location.GetLineSpan().Span;
            return new LspRange(
                new LspPosition(span.Start.Line, span.Start.Character),
                new LspPosition(span.End.Line, span.End.Character)
            );
        }
    }

    extension(LinePosition position)
    {
        public LspPosition ToLspPosition() => new(position.Line, position.Character);
    }

    extension(TextLineCollection lines)
    {
        public LspRange ToLspRange(TextSpan span) =>
            new(
                lines.GetLinePosition(span.Start).ToLspPosition(),
                lines.GetLinePosition(span.End).ToLspPosition()
            );
    }

    extension(string filePath)
    {
        public string ToLspUri() => new Uri(filePath).AbsoluteUri;
    }

    extension(ISymbol symbol)
    {
        public string MemberName =>
            symbol is ILocalSymbol or IParameterSymbol or IRangeVariableSymbol
                ? symbol.Name
                : symbol.ToDisplayString(_memberFormat);

        /// <summary>
        /// The LSP SymbolKind of a symbol.
        /// </summary>
        public int LspKind =>
            (int)(
                symbol switch
                {
                    IMethodSymbol
                    {
                        MethodKind: MethodKind.Constructor or MethodKind.StaticConstructor,
                    } => LspSymbolKind.Constructor,
                    IMethodSymbol
                    {
                        MethodKind: MethodKind.UserDefinedOperator or MethodKind.Conversion,
                    } => LspSymbolKind.Operator,
                    IMethodSymbol { MethodKind: MethodKind.LocalFunction } =>
                        LspSymbolKind.Function,
                    IMethodSymbol => LspSymbolKind.Method,
                    IPropertySymbol => LspSymbolKind.Property,
                    IFieldSymbol { IsConst: true } => LspSymbolKind.Constant,
                    IFieldSymbol { ContainingType.TypeKind: TypeKind.Enum } =>
                        LspSymbolKind.EnumMember,
                    IFieldSymbol => LspSymbolKind.Field,
                    IEventSymbol => LspSymbolKind.Event,
                    ILocalSymbol or IParameterSymbol or IRangeVariableSymbol =>
                        LspSymbolKind.Variable,
                    ITypeParameterSymbol => LspSymbolKind.TypeParameter,
                    INamespaceSymbol => LspSymbolKind.Namespace,
                    INamedTypeSymbol { TypeKind: TypeKind.Interface } => LspSymbolKind.Interface,
                    INamedTypeSymbol { TypeKind: TypeKind.Struct } => LspSymbolKind.Struct,
                    INamedTypeSymbol { TypeKind: TypeKind.Enum } => LspSymbolKind.Enum,
                    _ => LspSymbolKind.Class,
                }
            );
    }

    private enum LspSymbolKind
    {
        Namespace = 3,
        Class = 5,
        Method = 6,
        Property = 7,
        Field = 8,
        Constructor = 9,
        Enum = 10,
        Interface = 11,
        Function = 12,
        Variable = 13,
        Constant = 14,
        EnumMember = 22,
        Struct = 23,
        Event = 24,
        Operator = 25,
        TypeParameter = 26,
    }
}
