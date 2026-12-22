using System.Linq;
using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace HKW.Mapper.SourceGenerator;

internal static class GeneratorExtensions
{
    public static Location GetSafeLocation(this MapMemberInfo? member, Location? fallback = null)
    {
        return member?.Symbol.GetSafeLocation(fallback) ?? fallback ?? Location.None;
    }

    public static Accessibility GetGeneratedContainerAccessibility(this INamedTypeSymbol symbol)
    {
        return symbol.GetEffectiveAccessibility() == Accessibility.Public
            ? Accessibility.Public
            : Accessibility.Internal;
    }

    public static bool IsAccessibleInGeneratedContext(
        this ISymbol symbol,
        Compilation compilation,
        INamedTypeSymbol? outputContainerSymbol = null
    )
    {
        return outputContainerSymbol is not null
            ? compilation.IsSymbolAccessibleWithin(symbol, outputContainerSymbol)
            : symbol.IsAccessibleFromAssembly(compilation);
    }

    public static bool HasAccessibleParameterlessConstructorInContext(
        this INamedTypeSymbol typeSymbol,
        Compilation compilation,
        INamedTypeSymbol? outputContainerSymbol = null
    )
    {
        if (
            typeSymbol.IsAbstract
            || typeSymbol.IsAccessibleInGeneratedContext(compilation, outputContainerSymbol)
                is false
        )
            return false;
        if (typeSymbol.IsValueType)
            return true;
        return typeSymbol.InstanceConstructors.Any(ctor =>
            ctor.Parameters.Length == 0
            && ctor.IsAccessibleInGeneratedContext(compilation, outputContainerSymbol)
        );
    }

    public static bool IsInstantiableMapConfig(
        this INamedTypeSymbol configType,
        ITypeSymbol sourceType,
        ITypeSymbol targetType,
        Compilation compilation,
        INamedTypeSymbol? outputContainerSymbol = null
    )
    {
        if (
            configType.IsAbstract
            || configType.TypeKind != TypeKind.Class
            || configType.IsAccessibleInGeneratedContext(compilation, outputContainerSymbol)
                is false
        )
            return false;

        var csharpCompilation = (CSharpCompilation)compilation;
        return configType.InstanceConstructors.Any(ctor =>
        {
            if (
                ctor.Parameters.Length != 2
                || ctor.IsAccessibleInGeneratedContext(compilation, outputContainerSymbol) is false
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
