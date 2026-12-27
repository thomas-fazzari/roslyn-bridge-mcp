// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Frozen;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;

namespace RoslynBridge.Extension;

internal static partial class SymbolExtensions
{
    internal const string ATTRIBUTE_SUFFIX = "Attribute";
    private const string DEBUGGER_DISPLAY_NAME = "System.Diagnostics.DebuggerDisplayAttribute";
    private const string STRUCT_LAYOUT_NAME =
        "System.Runtime.InteropServices.StructLayoutAttribute";

    // Any other attribute may be how a framework finds the declaration, as test and serializer attributes are
    private static readonly FrozenSet<string> _neutralAttributes = new[]
    {
        "System.AttributeUsageAttribute",
        "System.CLSCompliantAttribute",
        "System.ComponentModel.EditorBrowsableAttribute",
        "System.Diagnostics.CodeAnalysis.DoesNotReturnAttribute",
        "System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverageAttribute",
        "System.Diagnostics.CodeAnalysis.ExperimentalAttribute",
        "System.Diagnostics.CodeAnalysis.MemberNotNullAttribute",
        "System.Diagnostics.CodeAnalysis.MemberNotNullWhenAttribute",
        "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute",
        "System.Diagnostics.CodeAnalysis.SuppressMessageAttribute",
        "System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessageAttribute",
        "System.Diagnostics.ConditionalAttribute",
        "System.Diagnostics.Contracts.PureAttribute",
        "System.Diagnostics.DebuggerBrowsableAttribute",
        DEBUGGER_DISPLAY_NAME,
        "System.Diagnostics.DebuggerHiddenAttribute",
        "System.Diagnostics.DebuggerNonUserCodeAttribute",
        "System.Diagnostics.DebuggerStepThroughAttribute",
        "System.Diagnostics.DebuggerTypeProxyAttribute",
        "System.Diagnostics.StackTraceHiddenAttribute",
        "System.FlagsAttribute",
        "System.ObsoleteAttribute",
        "System.Runtime.CompilerServices.MethodImplAttribute",
        "System.Runtime.CompilerServices.OverloadResolutionPriorityAttribute",
        "System.Runtime.CompilerServices.SkipLocalsInitAttribute",
        STRUCT_LAYOUT_NAME,
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>
    /// The names that code can write for a declared name. An attribute also goes without its suffix.
    /// </summary>
    public static IEnumerable<string> WrittenAs(string name)
    {
        // An anonymous type and an extension block have an empty name
        if (name.Length == 0)
            return [];

        return
            name.EndsWith(ATTRIBUTE_SUFFIX, StringComparison.Ordinal)
            && name.Length > ATTRIBUTE_SUFFIX.Length
            ? [name, name[..^ATTRIBUTE_SUFFIX.Length]]
            : [name];
    }

    extension(INamedTypeSymbol type)
    {
        /// <summary>
        /// The base classes and every interface, nearest base first.
        /// </summary>
        public IEnumerable<INamedTypeSymbol> Supertypes
        {
            get
            {
                for (
                    var baseType = type.BaseType;
                    baseType is not null;
                    baseType = baseType.BaseType
                )
                {
                    yield return baseType;
                }

                foreach (var contract in type.AllInterfaces)
                {
                    yield return contract;
                }
            }
        }
    }

    extension(ISymbol symbol)
    {
        public IEnumerable<string> WrittenNames =>
            WrittenAs(
                symbol
                    is IMethodSymbol
                    {
                        MethodKind: MethodKind.Constructor
                            or MethodKind.StaticConstructor
                            or MethodKind.Destructor,
                    }
                    ? symbol.ContainingType.Name
                    // An explicit implementation has the interface in its name
                    : symbol.Name[(symbol.Name.LastIndexOf('.') + 1)..]
            );

        /// <summary>
        /// The members that this one overrides or implements.
        /// </summary>
        public IEnumerable<ISymbol> BaseMembers
        {
            get
            {
                for (var member = symbol; member is not null; member = member.OverriddenMember)
                {
                    if (!SymbolEqualityComparer.Default.Equals(member, symbol))
                        yield return member;

                    foreach (var contract in member.ImplementedMembers)
                    {
                        yield return contract;
                    }
                }
            }
        }

        private ISymbol? OverriddenMember =>
            symbol switch
            {
                IMethodSymbol method => method.OverriddenMethod,
                IPropertySymbol property => property.OverriddenProperty,
                IEventSymbol member => member.OverriddenEvent,
                _ => null,
            };

        /// <summary>
        /// The interface members that this member implements on <paramref name="type"/>.
        /// </summary>
        public IEnumerable<ISymbol> ImplementedMembersOn(INamedTypeSymbol type)
        {
            if (symbol is not (IMethodSymbol or IPropertySymbol or IEventSymbol))
                return [];

            var target = symbol.OriginalDefinition.Definition;
            return type
                .AllInterfaces.SelectMany(contract =>
                    symbol.WrittenNames.SelectMany(name => contract.GetMembers(name))
                )
                .Where(member =>
                    type.FindImplementationForInterfaceMember(member) is { } implementation
                    && implementation.OriginalDefinition.Definition.IsSameMember(target)
                );
        }

        private IEnumerable<ISymbol> ImplementedMembers =>
            symbol.ContainingType is { } type ? symbol.ImplementedMembersOn(type) : [];

        /// <summary>
        /// The defining part of a partial member, which stands for all its parts.
        /// </summary>
        public ISymbol Definition =>
            symbol switch
            {
                IMethodSymbol { PartialDefinitionPart: { } definition } => definition,
                IPropertySymbol { PartialDefinitionPart: { } definition } => definition,
                IEventSymbol { PartialDefinitionPart: { } definition } => definition,
                _ => symbol,
            };

        /// <summary>
        /// The implementing part of a partial member, or null when there is none.
        /// </summary>
        public ISymbol? Implementation =>
            symbol.OriginalDefinition switch
            {
                IMethodSymbol { PartialImplementationPart: { } implementation } => implementation,
                IPropertySymbol { PartialImplementationPart: { } implementation } => implementation,
                IEventSymbol { PartialImplementationPart: { } implementation } => implementation,
                _ => null,
            };

        // Symbols of different compilations are never equal, so they are matched by their documentation ID
        // That also matches a type that an assembly forwards, such as one of netstandard and System.Collections
        public bool IsSameMember(ISymbol other) =>
            SymbolEqualityComparer.Default.Equals(symbol, other)
            || (
                symbol.GetDocumentationCommentId() is { } id
                && string.Equals(id, other.GetDocumentationCommentId(), StringComparison.Ordinal)
            );

        /// <summary>
        /// The first part in path order, so every project that compiles a part agrees on it.
        /// </summary>
        public DeclarationKey? DeclarationKey =>
            symbol
                .Locations.Where(location => location.SourceTree?.FilePath is { Length: > 0 })
                .Select(location => new DeclarationKey(
                    location.SourceTree!.FilePath,
                    location.SourceSpan.Start
                ))
                .OrderBy(key => key.Path, StringComparer.Ordinal)
                .ThenBy(key => key.Start)
                .Cast<DeclarationKey?>()
                .FirstOrDefault();

        /// <summary>
        /// The declarations of the containing types, innermost first.
        /// </summary>
        public IEnumerable<DeclarationKey> ContainingTypeKeys =>
            symbol.ContainingTypes.Select(type => type.DeclarationKey).OfType<DeclarationKey>();

        /// <summary>
        /// False for the declarations that a contract or a framework reaches without a reference,
        /// such as overrides, interface implementations, constructors and operators.
        /// </summary>
        public bool CanBeUnused =>
            symbol
                is {
                    IsImplicitlyDeclared: false,
                    IsOverride: false,
                    ImplementsInterfaceMember: false,
                    IsNamedByDebuggerDisplay: false,
                }
            && symbol switch
            {
                INamedTypeSymbol type => type.TypeKind
                    is TypeKind.Class
                        or TypeKind.Struct
                        or TypeKind.Interface
                        or TypeKind.Enum
                        or TypeKind.Delegate,
                // The synthesized ToString of a record calls PrintMembers
                IMethodSymbol { Name: "PrintMembers", ContainingType.IsRecord: true } => false,
                IMethodSymbol method => method.MethodKind is MethodKind.Ordinary,
                IFieldSymbol => !symbol.IsInFixedLayout,
                IPropertySymbol or IEventSymbol => true,
                _ => false,
            };

        /// <summary>
        /// True for a declaration that a framework may reach by reflection: one with a framework attribute,
        /// a type with a framework base, a public member of such a type, or a public settable property.
        /// </summary>
        public bool IsReachedByFramework =>
            symbol.IsFrameworkType
            || symbol
                is IPropertySymbol
                {
                    DeclaredAccessibility: Accessibility.Public,
                    SetMethod.DeclaredAccessibility: Accessibility.Public,
                }
            || (
                symbol.DeclaredAccessibility is Accessibility.Public
                && symbol.ContainingTypes.Any(type => type.IsFrameworkType)
            );

        public bool ImplementsInterfaceMember => symbol.ImplementedMembers.Any();

        public bool HasFrameworkAttribute =>
            symbol
                .GetAttributes()
                .Any(attribute =>
                    attribute.AttributeClass is not { } type
                    || !_neutralAttributes.Contains(type.ToDisplayString())
                );

        private bool IsInFixedLayout =>
            symbol is IFieldSymbol { IsStatic: false, IsConst: false }
            && symbol.ContainingType is { } type
            && type.GetAttributes()
                .Any(attribute =>
                    attribute.AttributeClass?.ToDisplayString() is STRUCT_LAYOUT_NAME
                    && attribute.ConstructorArguments
                        is [{ Value: (int)LayoutKind.Sequential or (int)LayoutKind.Explicit }, ..]
                );

        private bool IsNamedByDebuggerDisplay =>
            symbol is IPropertySymbol or IFieldSymbol or IMethodSymbol
            && symbol.ContainingType is { } type
            && type.GetAttributes()
                .Where(attribute =>
                    attribute.AttributeClass?.ToDisplayString() is DEBUGGER_DISPLAY_NAME
                )
                .SelectMany(DisplayedNames)
                .Contains(symbol.Name, StringComparer.Ordinal);

        private IEnumerable<INamedTypeSymbol> ContainingTypes
        {
            get
            {
                for (var type = symbol.ContainingType; type is not null; type = type.ContainingType)
                {
                    yield return type;
                }
            }
        }

        private bool IsFrameworkType =>
            symbol.HasFrameworkAttribute
            || (
                symbol
                    is INamedTypeSymbol
                    {
                        TypeKind: TypeKind.Class,
                        IsAbstract: false,
                        IsStatic: false,
                    } type
                && type.Supertypes.Any(supertype => supertype.IsFromFramework)
            );

        // An assembly outside the base class library, as a host, web or plugin framework ships
        private bool IsFromFramework =>
            !symbol.Locations.Any(location => location.IsInSource)
            && symbol.ContainingAssembly?.Name
                is { } name
                    and not ("mscorlib" or "netstandard" or "System")
            && !name.StartsWith("System.", StringComparison.Ordinal);

        /// <summary>
        /// Null for a symbol without a declaration in a file. Prefers a part in <paramref name="files"/>.
        /// </summary>
        public CallItem? ToDeclarationItem(
            IReadOnlySet<string> files,
            CancellationToken cancellationToken
        )
        {
            var references = symbol.DeclaringSyntaxReferences;
            if (
                (
                    references.FirstOrDefault(reference =>
                        files.Contains(reference.SyntaxTree.FilePath)
                    ) ?? references.FirstOrDefault()
                )
                    is not { } reference
                || reference.SyntaxTree.FilePath is not { Length: > 0 } path
            )
            {
                return null;
            }

            var declaration = reference.GetSyntax(cancellationToken).WholeDeclaration;
            return symbol.ItemAt(declaration, path, shown: symbol);
        }

        /// <summary>
        /// An item that names <paramref name="shown"/> and has the location of <paramref name="declaration"/>,
        /// which declares this symbol.
        /// </summary>
        public CallItem ItemAt(SyntaxNode declaration, string path, ISymbol shown)
        {
            var whole = declaration.GetLocation();
            var name = symbol.Locations.FirstOrDefault(location =>
                location.SourceTree == declaration.SyntaxTree
                && declaration.Span.Contains(location.SourceSpan)
            );
            return new CallItem(
                shown.MemberName,
                shown.LspKind,
                path.ToLspUri(),
                whole.ToLspRange(),
                (name ?? whole).ToLspRange()
            );
        }
    }

    private static IEnumerable<string> DisplayedNames(AttributeData attribute) =>
        attribute
            .ConstructorArguments.Concat(attribute.NamedArguments.Select(pair => pair.Value))
            .Select(argument => argument.Value as string)
            .OfType<string>()
            .SelectMany(format =>
                LeadingIdentifier().Matches(format).Select(match => match.Groups["name"].Value)
            );

    // The first identifier of each brace expression, such as Inner in "{Inner.Name,nq}"
    [GeneratedRegex(@"\{(?<name>\w+)", RegexOptions.NonBacktracking)]
    private static partial Regex LeadingIdentifier();
}
