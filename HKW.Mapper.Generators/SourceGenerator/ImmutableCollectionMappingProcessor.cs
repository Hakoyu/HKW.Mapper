using System;
using System.Collections.Generic;
using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;

namespace HKW.Mapper.SourceGenerator;

internal sealed class ImmutableCollectionMappingProcessor
{
    private readonly MapperGenerationContext _context;
    private readonly CollectionElementResolver _elementResolver;
    private readonly CollectionMappingProcessor _collections;

    internal ImmutableCollectionMappingProcessor(
        MapperGenerationContext context,
        CollectionElementResolver elementResolver,
        CollectionMappingProcessor collections
    )
    {
        _context = context;
        _elementResolver = elementResolver;
        _collections = collections;
    }

    internal bool TryMapImmutableCollectionProperty(
        MapTargetInfo mapTarget,
        MapMemberInfo sourceProperty,
        MapMemberInfo targetProperty,
        ITypeSymbol sourceType,
        ITypeSymbol targetType,
        MapDirections direction
    )
    {
        var sourceKind = GetImmutableCollectionKind(sourceType);
        var targetKind = GetImmutableCollectionKind(targetType);
        if (sourceKind is null && targetKind is null)
            return false;

        var sourceExpression =
            $"{MapTargetInfo.SourceParamName}.{sourceProperty.EscapedAccessPath}";
        var targetExpression =
            $"{MapTargetInfo.TargetParamName}.{targetProperty.EscapedAccessPath}";
        if (IsDictionaryKind(sourceKind) || IsDictionaryKind(targetKind))
        {
            if (
                TryGetDictionaryTypes(sourceType, out var sourceKey, out var sourceValue) is false
                || TryGetDictionaryTypes(targetType, out var targetKey, out var targetValue)
                    is false
                || _elementResolver.TryGetElementMapping(sourceKey, targetKey, out var keyMap)
                    is false
                || _elementResolver.TryGetElementMapping(sourceValue, targetValue, out var valueMap)
                    is false
            )
                return false;

            if (keyMap.CanMapTo && valueMap.CanMapTo && direction.HasFlag(MapDirections.To))
            {
                if (
                    AppendDictionaryMapping(
                        mapTarget.MapToMethod.Contents,
                        sourceExpression,
                        targetExpression,
                        sourceProperty,
                        targetProperty,
                        targetType,
                        targetKind,
                        targetKey,
                        targetValue,
                        keyMap.ToTarget!,
                        valueMap.ToTarget!
                    )
                    is false
                )
                    _collections.ReportUnsupportedOutput(mapTarget, sourceProperty, targetProperty);
            }
            if (keyMap.CanMapFrom && valueMap.CanMapFrom && direction.HasFlag(MapDirections.From))
            {
                if (
                    AppendDictionaryMapping(
                        mapTarget.MapFromMethod.Contents,
                        targetExpression,
                        sourceExpression,
                        targetProperty,
                        sourceProperty,
                        sourceType,
                        sourceKind,
                        sourceKey,
                        sourceValue,
                        keyMap.ToSource!,
                        valueMap.ToSource!
                    )
                    is false
                )
                    _collections.ReportUnsupportedOutput(mapTarget, sourceProperty, targetProperty);
            }
            return true;
        }

        if (
            TryGetEnumerableElementType(sourceType, out var sourceElement) is false
            || TryGetEnumerableElementType(targetType, out var targetElement) is false
            || _elementResolver.TryGetElementMapping(sourceElement, targetElement, out var map)
                is false
        )
            return false;
        if (map.CanMapTo && direction.HasFlag(MapDirections.To))
        {
            if (
                AppendCollectionMapping(
                    mapTarget.MapToMethod.Contents,
                    sourceExpression,
                    targetExpression,
                    sourceProperty,
                    targetProperty,
                    targetType,
                    targetKind,
                    targetElement,
                    map.ToTarget!
                )
                is false
            )
                _collections.ReportUnsupportedOutput(mapTarget, sourceProperty, targetProperty);
        }
        if (map.CanMapFrom && direction.HasFlag(MapDirections.From))
        {
            if (
                AppendCollectionMapping(
                    mapTarget.MapFromMethod.Contents,
                    targetExpression,
                    sourceExpression,
                    targetProperty,
                    sourceProperty,
                    sourceType,
                    sourceKind,
                    sourceElement,
                    map.ToSource!
                )
                is false
            )
                _collections.ReportUnsupportedOutput(mapTarget, sourceProperty, targetProperty);
        }
        return true;
    }

    private bool AppendCollectionMapping(
        List<string> contents,
        string input,
        string output,
        MapMemberInfo inputMember,
        MapMemberInfo outputMember,
        ITypeSymbol outputType,
        string? outputKind,
        INamedTypeSymbol outputElement,
        Func<string, string> convert
    )
    {
        var values =
            inputMember.Type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
                ? $"{input}.Value"
                : input;
        if (outputKind is not null)
        {
            if (ValidateNullability(inputMember, outputMember) is false)
                return true;
            var elemTypeName = outputElement.GetGlobalFullName(includeNullability: true);
            var selected = BuildSelectExpression(values, elemTypeName, convert);
            var factory = BuildImmutableCollectionFactory(outputKind, elemTypeName, selected);
            var sourceKind = GetImmutableCollectionKind(
                ConverterMappingProcessor.UnwrapNullable(inputMember.Type)
            );
            if (sourceKind == "ImmutableArray")
            {
                var emptyValues = $"global::System.Linq.Enumerable.Empty<{elemTypeName}>()";
                var emptyFactory = BuildImmutableCollectionFactory(
                    outputKind,
                    elemTypeName,
                    emptyValues
                );
                factory = $"{values}.IsDefault ? {emptyFactory} : {factory}";
            }
            var value =
                ConverterMappingProcessor.IsNullable(inputMember.Type)
                && ConverterMappingProcessor.IsNullable(outputMember.Type)
                    ? $"{input} is null ? null : {factory}"
                    : factory;
            contents.Add($"{output} = {value};");
            return true;
        }

        if (outputType is IArrayTypeSymbol { Rank: 1 } outputArray)
        {
            if (ValidateNullability(inputMember, outputMember) is false)
                return true;
            var outputElementName = outputArray.ElementType.GetGlobalFullName(
                includeNullability: true
            );
            var selected =
                $"global::System.Linq.Enumerable.Select({values}, item => {convert("item")})";
            if (
                GetImmutableCollectionKind(
                    ConverterMappingProcessor.UnwrapNullable(inputMember.Type)
                ) == "ImmutableArray"
            )
            {
                selected =
                    $"{values}.IsDefault ? global::System.Linq.Enumerable.Empty<{outputElementName}>() : {selected}";
            }
            var array = $"global::System.Linq.Enumerable.ToArray({selected})";
            var value =
                ConverterMappingProcessor.IsNullable(inputMember.Type)
                && ConverterMappingProcessor.IsNullable(outputMember.Type)
                    ? $"{input} is null ? null : {array}"
                    : array;
            contents.Add($"{output} = {value};");
            return true;
        }

        if (
            CollectionElementResolver.TryGetGeneric(outputType, TypeFullNames.ICollectionT, out _)
            is false
        )
            return false;
        var creation = _collections.BuildCollectionCreationExpression(outputType, outputElement);
        if (creation is null)
            return false;
        if (
            _collections.AppendNullCollectionHandling(
                contents,
                input,
                output,
                inputMember,
                outputMember
            )
            is false
        )
            return true;
        var isImmutableArrayInput =
            GetImmutableCollectionKind(ConverterMappingProcessor.UnwrapNullable(inputMember.Type))
            == "ImmutableArray";
        contents.Add("{");
        contents.Add($"    if ({output} is null) {output} = {creation}; else {output}.Clear();");
        if (isImmutableArrayInput)
        {
            contents.Add($"    if ({values}.IsDefault is false)");
            contents.Add("    {");
            contents.Add(
                $"        foreach (var item in {values}) {output}.Add({convert("item")});"
            );
            contents.Add("    }");
        }
        else
        {
            contents.Add($"    foreach (var item in {values}) {output}.Add({convert("item")});");
        }
        contents.Add("}");
        return true;
    }

    private bool AppendDictionaryMapping(
        List<string> contents,
        string input,
        string output,
        MapMemberInfo inputMember,
        MapMemberInfo outputMember,
        ITypeSymbol outputType,
        string? outputKind,
        INamedTypeSymbol outputKey,
        INamedTypeSymbol outputValue,
        Func<string, string> convertKey,
        Func<string, string> convertValue
    )
    {
        if (outputKind is not null)
        {
            if (ValidateNullability(inputMember, outputMember) is false)
                return true;
            var keyName = outputKey.GetGlobalFullName(includeNullability: true);
            var valueName = outputValue.GetGlobalFullName(includeNullability: true);
            var pairType =
                $"global::System.Collections.Generic.KeyValuePair<{keyName}, {valueName}>";
            var selected =
                $"global::System.Linq.Enumerable.Select({input}, item => new {pairType}({convertKey("item.Key")}, {convertValue("item.Value")}))";
            var factory = BuildImmutableDictionaryFactory(outputKind, keyName, valueName, selected);
            var value =
                ConverterMappingProcessor.IsNullable(inputMember.Type)
                && ConverterMappingProcessor.IsNullable(outputMember.Type)
                    ? $"{input} is null ? null : {factory}"
                    : factory;
            contents.Add($"{output} = {value};");
            return true;
        }

        if (
            CollectionElementResolver.TryGetGeneric(outputType, TypeFullNames.IDictionaryT, out _)
            is false
        )
            return false;
        var creation = _collections.BuildDictionaryCreationExpression(
            outputType,
            outputKey,
            outputValue
        );
        if (creation is null)
            return false;
        if (
            _collections.AppendNullCollectionHandling(
                contents,
                input,
                output,
                inputMember,
                outputMember
            )
            is false
        )
            return true;
        contents.Add("{");
        contents.Add($"    if ({output} is null) {output} = {creation}; else {output}.Clear();");
        contents.Add(
            $"    foreach (var item in {input}) {output}.Add({convertKey("item.Key")}, {convertValue("item.Value")});"
        );
        contents.Add("}");
        return true;
    }

    private bool ValidateNullability(MapMemberInfo inputMember, MapMemberInfo outputMember)
    {
        if (
            ConverterMappingProcessor.IsNullable(inputMember.Type)
            && ConverterMappingProcessor.IsNullable(outputMember.Type) is false
        )
        {
            _context.ClassInfo.Diagnostics.Report(
                Descriptors.NullableCollectionRequiresNullableTarget,
                inputMember.GetSafeLocation(),
                inputMember.LogicalPath,
                outputMember.LogicalPath
            );
            return false;
        }
        return true;
    }

    private static string BuildSelectExpression(
        string input,
        string outputElementTypeName,
        Func<string, string> convert
    ) =>
        $"global::System.Linq.Enumerable.Select({input}, item => ({outputElementTypeName})({convert("item")}))";

    private static string BuildImmutableCollectionFactory(
        string kind,
        string elementTypeName,
        string values
    ) =>
        kind switch
        {
            "ImmutableArray" =>
                $"global::System.Collections.Immutable.ImmutableArray.CreateRange<{elementTypeName}>({values})",
            "ImmutableList" =>
                $"global::System.Collections.Immutable.ImmutableList.CreateRange<{elementTypeName}>({values})",
            "ImmutableHashSet" =>
                $"global::System.Collections.Immutable.ImmutableHashSet.CreateRange<{elementTypeName}>({values})",
            "FrozenSet" =>
                $"global::System.Collections.Frozen.FrozenSet.ToFrozenSet<{elementTypeName}>({values})",
            _ => throw new InvalidOperationException(),
        };

    private static string BuildImmutableDictionaryFactory(
        string kind,
        string keyTypeName,
        string valueTypeName,
        string values
    ) =>
        kind switch
        {
            "ImmutableDictionary" =>
                $"global::System.Collections.Immutable.ImmutableDictionary.CreateRange<{keyTypeName}, {valueTypeName}>({values})",
            "FrozenDictionary" =>
                $"global::System.Collections.Frozen.FrozenDictionary.ToFrozenDictionary<{keyTypeName}, {valueTypeName}>({values})",
            _ => throw new InvalidOperationException(),
        };

    private static bool TryGetEnumerableElementType(ITypeSymbol type, out INamedTypeSymbol element)
    {
        if (
            type is IArrayTypeSymbol { Rank: 1 } array
            && array.ElementType is INamedTypeSymbol arrayElement
        )
        {
            element = arrayElement;
            return true;
        }
        if (
            type is INamedTypeSymbol named
            && GetImmutableCollectionKind(type) is not null
            && IsDictionaryKind(GetImmutableCollectionKind(type)) is false
            && named.TypeArguments[0] is INamedTypeSymbol namedElement
        )
        {
            element = namedElement;
            return true;
        }
        if (
            CollectionElementResolver.TryGetGeneric(
                type,
                "System.Collections.Generic.IEnumerable<T>",
                out var args
            ) && args[0] is INamedTypeSymbol namedEnumerableElement
        )
        {
            element = namedEnumerableElement;
            return true;
        }
        element = null!;
        return false;
    }

    private static bool TryGetDictionaryTypes(
        ITypeSymbol type,
        out INamedTypeSymbol key,
        out INamedTypeSymbol value
    )
    {
        if (
            type is INamedTypeSymbol named
            && IsDictionaryKind(GetImmutableCollectionKind(type))
            && named.TypeArguments[0] is INamedTypeSymbol namedKey
            && named.TypeArguments[1] is INamedTypeSymbol namedValue
        )
        {
            key = namedKey;
            value = namedValue;
            return true;
        }
        if (
            CollectionElementResolver.TryGetGeneric(type, TypeFullNames.IDictionaryT, out var args)
            || CollectionElementResolver.TryGetGeneric(
                type,
                "System.Collections.Generic.IReadOnlyDictionary<TKey, TValue>",
                out args
            )
        )
        {
            if (
                args[0] is INamedTypeSymbol namedDictionaryKey
                && args[1] is INamedTypeSymbol namedDictionaryValue
            )
            {
                key = namedDictionaryKey;
                value = namedDictionaryValue;
                return true;
            }
        }
        key = null!;
        value = null!;
        return false;
    }

    private static string? GetImmutableCollectionKind(ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol named)
            return null;
        var metadataName =
            $"{named.OriginalDefinition.ContainingNamespace}.{named.OriginalDefinition.MetadataName}";
        return metadataName switch
        {
            "System.Collections.Immutable.ImmutableArray`1" => "ImmutableArray",
            "System.Collections.Immutable.ImmutableList`1" => "ImmutableList",
            "System.Collections.Immutable.ImmutableHashSet`1" => "ImmutableHashSet",
            "System.Collections.Immutable.ImmutableDictionary`2" => "ImmutableDictionary",
            "System.Collections.Frozen.FrozenSet`1" => "FrozenSet",
            "System.Collections.Frozen.FrozenDictionary`2" => "FrozenDictionary",
            _ => null,
        };
    }

    private static bool IsDictionaryKind(string? kind) =>
        kind is "ImmutableDictionary" or "FrozenDictionary";
}
