// SPDX-FileCopyrightText: 2026 Thomas Fazzari
// SPDX-License-Identifier: AGPL-3.0-or-later

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Operations;

namespace RoslynBridge.Extension;

/// <summary>
/// Filters calls through base or interface members whose static receiver type cannot hold the target type.
/// </summary>
internal static class ReceiverFilter
{
    /// <returns>True unless the static type of the receiver at <paramref name="location"/> cannot hold a <paramref name="target"/>.</returns>
    public static async Task<bool> MayHoldAsync(
        Location location,
        INamedTypeSymbol target,
        Solution solution,
        CancellationToken cancellationToken
    )
    {
        if (
            location.SourceTree is not { } tree
            || solution.GetDocument(tree) is not { } document
            || await document.GetSemanticModelAsync(cancellationToken) is not { } model
        )
        {
            return true;
        }

        var root = await tree.GetRootAsync(cancellationToken);
        var node = root.FindNode(location.SourceSpan, getInnermostNodeForTie: true);
        return await MayHoldAsync(
            ReceiverType(model, node, cancellationToken),
            target,
            model.Compilation,
            solution,
            cancellationToken
        );
    }

    /// <returns>True unless <paramref name="receiver"/> cannot hold a <paramref name="target"/>.</returns>
    public static async Task<bool> MayHoldAsync(
        ITypeSymbol? receiver,
        INamedTypeSymbol target,
        Compilation compilation,
        Solution solution,
        CancellationToken cancellationToken
    )
    {
        if (
            receiver is INamedTypeSymbol
            {
                OriginalDefinition.SpecialType: SpecialType.System_Nullable_T,
                TypeArguments: [var underlying],
            }
        )
        {
            receiver = underlying;
        }

        if (
            receiver
            is not { TypeKind: not (TypeKind.TypeParameter or TypeKind.Dynamic or TypeKind.Error) }
        )
        {
            return true;
        }

        if (TryCanHold(receiver, target, compilation, cancellationToken) is { } inCallerProject)
            return inCallerProject;

        // A call through a base member can live in a project that does not reference target's project
        if (
            solution.GetProject(target.ContainingAssembly, cancellationToken)
                is not { } targetProject
            || await targetProject.GetCompilationAsync(cancellationToken)
                is not { } targetCompilation
        )
        {
            return true;
        }

        return TryCanHold(receiver, target, targetCompilation, cancellationToken) ?? true;
    }

    private static bool? TryCanHold(
        ITypeSymbol receiver,
        INamedTypeSymbol target,
        Compilation compilation,
        CancellationToken cancellationToken
    )
    {
        if (
            SymbolFinder.FindSimilarSymbols(target, compilation, cancellationToken).FirstOrDefault()
                is not { } held
            || SymbolFinder
                .FindSimilarSymbols(receiver, compilation, cancellationToken)
                .FirstOrDefault()
                is not { } mappedReceiver
        )
        {
            return null;
        }

        return CanHold(held, mappedReceiver, compilation);
    }

    private static bool CanHold(
        INamedTypeSymbol held,
        ITypeSymbol receiver,
        Compilation compilation
    )
    {
        if (held.Supertypes.Prepend(held).Any(type => TypeMatches(type, receiver)))
            return true;

        return compilation.ClassifyCommonConversion(held, receiver).Exists;
    }

    private static bool TypeMatches(ITypeSymbol pattern, ITypeSymbol concrete)
    {
        if (pattern is ITypeParameterSymbol || concrete is ITypeParameterSymbol)
            return true;

        if (
            pattern is INamedTypeSymbol namedPattern
            && concrete is INamedTypeSymbol namedConcrete
            && SymbolEqualityComparer.Default.Equals(
                namedPattern.OriginalDefinition,
                namedConcrete.OriginalDefinition
            )
        )
        {
            if (
                namedPattern.ContainingType is { } patternContainer
                && namedConcrete.ContainingType is { } concreteContainer
                && !TypeMatches(patternContainer, concreteContainer)
            )
            {
                return false;
            }

            if (namedPattern.TypeArguments.Length != namedConcrete.TypeArguments.Length)
                return false;

            var parameters = namedPattern.OriginalDefinition.TypeParameters;
            for (var index = 0; index < namedPattern.TypeArguments.Length; index++)
            {
                var variance =
                    index < parameters.Length ? parameters[index].Variance : VarianceKind.None;
                if (
                    !ArgumentMatches(
                        namedPattern.TypeArguments[index],
                        namedConcrete.TypeArguments[index],
                        variance
                    )
                )
                {
                    return false;
                }
            }

            return true;
        }

        if (pattern is IArrayTypeSymbol arrayPattern && concrete is IArrayTypeSymbol arrayConcrete)
        {
            return arrayPattern.Rank == arrayConcrete.Rank
                && TypeMatches(arrayPattern.ElementType, arrayConcrete.ElementType);
        }

        return SymbolEqualityComparer.Default.Equals(pattern, concrete);
    }

    private static bool ArgumentMatches(
        ITypeSymbol pattern,
        ITypeSymbol concrete,
        VarianceKind variance
    )
    {
        if (TypeMatches(pattern, concrete))
            return true;

        return variance switch
        {
            VarianceKind.Out => pattern is INamedTypeSymbol named
                && named.Supertypes.Any(supertype => TypeMatches(supertype, concrete)),
            VarianceKind.In => concrete is INamedTypeSymbol named
                && named.Supertypes.Any(supertype => TypeMatches(pattern, supertype)),
            _ => false,
        };
    }

    // Roslyn also reports a local declaration of a disposable type as a call of Dispose
    private static ITypeSymbol? ReceiverType(
        SemanticModel model,
        SyntaxNode node,
        CancellationToken cancellationToken
    )
    {
        for (var current = node; current is not null; current = current.Parent)
        {
            if (model.GetOperation(current, cancellationToken) is { } operation)
            {
                return operation switch
                {
                    IInvocationOperation invocation => invocation.Instance?.Type,
                    IMemberReferenceOperation reference => reference.Instance?.Type,
                    IAwaitOperation awaited => awaited.Operation.Type,
                    IImplicitIndexerReferenceOperation indexer => indexer.Instance.Type,
                    IVariableDeclaratorOperation declarator => declarator.Symbol.Type,
                    IVariableDeclarationOperation declaration => declaration
                        .GetDeclaredVariables()
                        .FirstOrDefault()
                        ?.Type,
                    IVariableDeclarationGroupOperation group => group
                        .Declarations.SelectMany(declaration => declaration.GetDeclaredVariables())
                        .FirstOrDefault()
                        ?.Type,
                    _ => null,
                };
            }

            if (current is StatementSyntax or ArgumentSyntax)
                return null;
        }

        return null;
    }
}
