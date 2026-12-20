using System;
using System.Linq;
using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace HKW.Mapper.SourceGenerator;

internal static class GeneratorExtensions
{
    public static Location GetSafeLocation(this AttributeData? attribute, Location? fallback = null)
    {
        if (attribute?.ApplicationSyntaxReference is { } syntaxReference)
            return syntaxReference.SyntaxTree.GetLocation(syntaxReference.Span);
        return fallback ?? Location.None;
    }

    public static Location GetSafeLocation(this ISymbol? symbol, Location? fallback = null)
    {
        if (symbol is not null && symbol.Locations.IsDefaultOrEmpty is false)
        {
            var location = symbol.Locations[0];
            if (location is not null && location != Location.None)
                return location;
        }
        return fallback ?? Location.None;
    }

    public static Location GetSafeLocation(this MapMemberInfo? member, Location? fallback = null)
    {
        return member?.Symbol.GetSafeLocation(fallback) ?? fallback ?? Location.None;
    }

    public static string EscapeIdentifier(string identifier)
    {
        if (string.IsNullOrEmpty(identifier))
            return identifier;
        return SyntaxFacts.GetKeywordKind(identifier) != SyntaxKind.None
            ? "@" + identifier
            : identifier;
    }

    public static string EscapeAccessPath(string accessPath)
    {
        if (string.IsNullOrEmpty(accessPath))
            return accessPath;
        if (accessPath.IndexOf('.') < 0)
            return EscapeIdentifier(accessPath);
        return string.Join(
            ".",
            accessPath
                .Split('.')
                .Select(static segment =>
                    segment.EndsWith("!", StringComparison.Ordinal)
                        ? EscapeIdentifier(segment.Substring(0, segment.Length - 1)) + "!"
                        : EscapeIdentifier(segment)
                )
        );
    }

    public static INamedTypeSymbol? FindClosedBaseType(
        this INamedTypeSymbol symbol,
        string globalMetadataName
    )
    {
        for (var current = symbol.BaseType; current is not null; current = current.BaseType)
        {
            if (
                current.OriginalDefinition.GetGlobalFullName(includeNullability: false)
                == globalMetadataName
            )
                return current;
        }
        return null;
    }

    public static Accessibility GetEffectiveAccessibility(this INamedTypeSymbol symbol)
    {
        var accessibility = symbol.DeclaredAccessibility;
        for (
            var containing = symbol.ContainingType;
            containing is not null;
            containing = containing.ContainingType
        )
        {
            if (containing.DeclaredAccessibility < accessibility)
                accessibility = containing.DeclaredAccessibility;
        }
        return accessibility == Accessibility.Public
            ? Accessibility.Public
            : Accessibility.Internal;
    }

    public static bool IsAccessibleFromCurrentAssembly(this ISymbol symbol, Compilation compilation)
    {
        if (IsSingleSymbolAccessible(symbol, compilation) is false)
            return false;
        for (
            var containing = symbol.ContainingType;
            containing is not null;
            containing = containing.ContainingType
        )
        {
            if (IsSingleSymbolAccessible(containing, compilation) is false)
                return false;
        }
        return true;
    }

    private static bool IsSingleSymbolAccessible(ISymbol symbol, Compilation compilation)
    {
        if (symbol.DeclaredAccessibility == Accessibility.Public)
            return true;
        return symbol.DeclaredAccessibility
                is Accessibility.Internal
                    or Accessibility.ProtectedOrInternal
            && symbol.ContainingAssembly.SymbolEquals(compilation.Assembly);
    }

    public static bool IsInstantiableWithParameterlessConstructor(
        this INamedTypeSymbol type,
        Compilation compilation
    )
    {
        if (
            type.IsAbstract
            || type.TypeKind is not (TypeKind.Class or TypeKind.Struct)
            || type.IsAccessibleFromCurrentAssembly(compilation) is false
        )
            return false;

        return type.InstanceConstructors.Any(ctor =>
            ctor.Parameters.Length == 0 && ctor.IsAccessibleFromCurrentAssembly(compilation)
        );
    }

    public static bool IsInstantiableMapConfig(
        this INamedTypeSymbol configType,
        ITypeSymbol sourceType,
        ITypeSymbol targetType,
        Compilation compilation
    )
    {
        if (
            configType.IsAbstract
            || configType.TypeKind != TypeKind.Class
            || configType.IsAccessibleFromCurrentAssembly(compilation) is false
        )
            return false;

        var csharpCompilation = (CSharpCompilation)compilation;
        return configType.InstanceConstructors.Any(ctor =>
        {
            if (
                ctor.Parameters.Length != 2
                || ctor.IsAccessibleFromCurrentAssembly(compilation) is false
            )
                return false;
            var sourceConv = csharpCompilation.ClassifyConversion(
                sourceType,
                ctor.Parameters[0].Type
            );
            var targetConv = csharpCompilation.ClassifyConversion(
                targetType,
                ctor.Parameters[1].Type
            );
            return sourceConv.Exists
                && sourceConv.IsImplicit
                && targetConv.Exists
                && targetConv.IsImplicit;
        });
    }
}
