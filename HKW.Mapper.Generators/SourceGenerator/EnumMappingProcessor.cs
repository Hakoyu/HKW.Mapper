using System;
using System.Linq;
using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;

namespace HKW.Mapper.SourceGenerator;

internal static class EnumMappingProcessor
{
    private const string FlagsAttributeFullName = "global::System.FlagsAttribute";

    internal static bool AreDistinctEnums(
        ITypeSymbol unwrappedSource,
        ITypeSymbol unwrappedTarget,
        out INamedTypeSymbol sourceEnum,
        out INamedTypeSymbol targetEnum
    )
    {
        if (
            unwrappedSource is INamedTypeSymbol { TypeKind: TypeKind.Enum } sEnum
            && unwrappedTarget is INamedTypeSymbol { TypeKind: TypeKind.Enum } tEnum
            && sEnum.SymbolEquals(tEnum) is false
        )
        {
            sourceEnum = sEnum;
            targetEnum = tEnum;
            return true;
        }
        sourceEnum = null!;
        targetEnum = null!;
        return false;
    }

    internal static bool HaveIdenticalDefinitions(
        INamedTypeSymbol sourceEnum,
        INamedTypeSymbol targetEnum
    )
    {
        if (
            sourceEnum.EnumUnderlyingType is null
            || targetEnum.EnumUnderlyingType is null
            || sourceEnum.EnumUnderlyingType.SpecialType
                != targetEnum.EnumUnderlyingType.SpecialType
        )
            return false;

        if (
            sourceEnum.HasAttribute(FlagsAttributeFullName)
            != targetEnum.HasAttribute(FlagsAttributeFullName)
        )
            return false;

        var sourceFields = sourceEnum
            .GetMembers()
            .OfType<IFieldSymbol>()
            .Where(static f => f.IsConst && f.HasConstantValue)
            .OrderBy(static f => f.Name, StringComparer.Ordinal)
            .ToArray();
        var targetFields = targetEnum
            .GetMembers()
            .OfType<IFieldSymbol>()
            .Where(static f => f.IsConst && f.HasConstantValue)
            .OrderBy(static f => f.Name, StringComparer.Ordinal)
            .ToArray();

        if (sourceFields.Length != targetFields.Length)
            return false;

        for (var i = 0; i < sourceFields.Length; i++)
        {
            if (
                string.Equals(sourceFields[i].Name, targetFields[i].Name, StringComparison.Ordinal)
                is false
            )
                return false;
            if (Equals(sourceFields[i].ConstantValue, targetFields[i].ConstantValue) is false)
                return false;
        }
        return true;
    }

    internal static string BuildEnumCastExpression(
        string valueExpression,
        ITypeSymbol inputType,
        ITypeSymbol outputType,
        INamedTypeSymbol outputEnum
    )
    {
        var outputEnumName = outputEnum.GetGlobalFullName(includeNullability: false);
        var inputNullable = inputType.IsNullableType();
        var outputNullable = outputType.IsNullableType();

        if (inputNullable is false)
        {
            var cast = $"({outputEnumName})({valueExpression})";
            return outputNullable ? $"({outputEnumName}?){cast}" : cast;
        }

        var innerCast = $"({outputEnumName})({valueExpression}.GetValueOrDefault())";
        var nullFallback = outputNullable ? $"({outputEnumName}?)null" : "default";
        return $"({valueExpression} is null ? {nullFallback} : {innerCast})";
    }
}
