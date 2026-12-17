using System;
using System.Collections.Generic;
using System.Linq;
using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;

namespace HKW.Mapper.SourceGenerator;

internal sealed class CollectionMappingProcessor
{
    private readonly MapperGenerationContext _context;

    internal CollectionMappingProcessor(MapperGenerationContext context)
    {
        _context = context;
    }

    private readonly struct ElementMapping
    {
        public ElementMapping(
            Func<string, string>? toTarget,
            Func<string, string>? toSource,
            bool canMapTo,
            bool canMapFrom
        )
        {
            ToTarget = toTarget;
            ToSource = toSource;
            CanMapTo = canMapTo;
            CanMapFrom = canMapFrom;
        }

        public Func<string, string>? ToTarget { get; }
        public Func<string, string>? ToSource { get; }
        public bool CanMapTo { get; }
        public bool CanMapFrom { get; }
    }

    internal bool TryMapComplexProperty(
        MapTargetInfo mapTarget,
        MapMemberInfo sourceProperty,
        MapMemberInfo targetProperty
    )
    {
        var sourceType = ConverterMappingProcessor.UnwrapNullable(sourceProperty.Type);
        var targetType = ConverterMappingProcessor.UnwrapNullable(targetProperty.Type);

        if (
            TryMapImmutableCollectionProperty(
                mapTarget,
                sourceProperty,
                targetProperty,
                sourceType,
                targetType
            )
        )
            return true;

        if (
            sourceType is IArrayTypeSymbol sourceArray
            && targetType is IArrayTypeSymbol targetArray
            && sourceArray.ElementType is INamedTypeSymbol sourceArrayElem
            && targetArray.ElementType is INamedTypeSymbol targetArrayElem
        )
        {
            if (TryGetElementMapping(sourceArrayElem, targetArrayElem, out var map) is false)
                return false;
            var source = $"{MapTargetInfo.SourceParamName}.{sourceProperty.EscapedAccessPath}";
            var target = $"{MapTargetInfo.TargetParamName}.{targetProperty.EscapedAccessPath}";
            if (map.CanMapTo)
            {
                AppendNullCollectionHandling(
                    mapTarget.MapToMethod.Contents,
                    source,
                    target,
                    sourceProperty,
                    targetProperty
                );
                mapTarget.MapToMethod.Contents.Add("{");
                mapTarget.MapToMethod.Contents.Add(
                    $"{target} = new {targetArrayElem.GetGlobalFullName(includeNullability: false)}[{source}.Length];"
                );
                mapTarget.MapToMethod.Contents.Add($"for (var i = 0; i < {source}.Length; i++)");
                mapTarget.MapToMethod.Contents.Add(
                    $"    {target}[i] = {map.ToTarget!($"{source}[i]")};"
                );
                mapTarget.MapToMethod.Contents.Add("}");
            }

            if (map.CanMapFrom)
            {
                AppendNullCollectionHandling(
                    mapTarget.MapFromMethod.Contents,
                    target,
                    source,
                    targetProperty,
                    sourceProperty
                );
                mapTarget.MapFromMethod.Contents.Add("{");
                mapTarget.MapFromMethod.Contents.Add(
                    $"{source} = new {sourceArrayElem.GetGlobalFullName(includeNullability: false)}[{target}.Length];"
                );
                mapTarget.MapFromMethod.Contents.Add($"for (var i = 0; i < {target}.Length; i++)");
                mapTarget.MapFromMethod.Contents.Add(
                    $"    {source}[i] = {map.ToSource!($"{target}[i]")};"
                );
                mapTarget.MapFromMethod.Contents.Add("}");
            }
            return true;
        }

        if (
            TryMapDictionaryProperty(
                mapTarget,
                sourceProperty,
                targetProperty,
                sourceType,
                targetType
            )
        )
            return true;

        if (
            TryMapCollectionProperty(
                mapTarget,
                sourceProperty,
                targetProperty,
                sourceType,
                targetType
            )
        )
            return true;

        return false;
    }

    private bool TryMapImmutableCollectionProperty(
        MapTargetInfo mapTarget,
        MapMemberInfo sourceProperty,
        MapMemberInfo targetProperty,
        ITypeSymbol sourceType,
        ITypeSymbol targetType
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
                || TryGetElementMapping(sourceKey, targetKey, out var keyMap) is false
                || TryGetElementMapping(sourceValue, targetValue, out var valueMap) is false
            )
                return false;

            if (keyMap.CanMapTo && valueMap.CanMapTo)
            {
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
                );
            }
            if (keyMap.CanMapFrom && valueMap.CanMapFrom)
            {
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
                );
            }
            return true;
        }

        if (
            TryGetEnumerableElementType(sourceType, out var sourceElement) is false
            || TryGetEnumerableElementType(targetType, out var targetElement) is false
            || TryGetElementMapping(sourceElement, targetElement, out var map) is false
        )
            return false;
        if (map.CanMapTo)
        {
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
            );
        }
        if (map.CanMapFrom)
        {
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
            );
        }
        return true;
    }

    private void AppendCollectionMapping(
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
        if (outputKind is not null)
        {
            if (
                ConverterMappingProcessor.IsNullable(inputMember.Type)
                && ConverterMappingProcessor.IsNullable(outputMember.Type) is false
            )
            {
                _context.ClassInfo.Diagnostics.Report(
                    Descriptors.NullableCollectionRequiresNullableTarget,
                    inputMember.GetSafeLocation(),
                    inputMember.AccessPath,
                    outputMember.AccessPath
                );
                return;
            }
            var elemTypeName = outputElement.GetGlobalFullName(includeNullability: false);
            var selected = BuildSelectExpression(input, elemTypeName, convert);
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
                factory = $"{input}.IsDefault ? {emptyFactory} : {factory}";
            }
            var value =
                ConverterMappingProcessor.IsNullable(inputMember.Type)
                && ConverterMappingProcessor.IsNullable(outputMember.Type)
                    ? $"{input} is null ? null : {factory}"
                    : factory;
            contents.Add($"{output} = {value};");
            return;
        }

        if (outputType is IArrayTypeSymbol outputArray)
        {
            if (
                ConverterMappingProcessor.IsNullable(inputMember.Type)
                && ConverterMappingProcessor.IsNullable(outputMember.Type) is false
            )
            {
                _context.ClassInfo.Diagnostics.Report(
                    Descriptors.NullableCollectionRequiresNullableTarget,
                    inputMember.GetSafeLocation(),
                    inputMember.AccessPath,
                    outputMember.AccessPath
                );
                return;
            }
            var outputElementName = outputArray.ElementType.GetGlobalFullName(
                includeNullability: false
            );
            var selected =
                $"global::System.Linq.Enumerable.Select({input}, item => {convert("item")})";
            if (
                GetImmutableCollectionKind(
                    ConverterMappingProcessor.UnwrapNullable(inputMember.Type)
                ) == "ImmutableArray"
            )
            {
                selected =
                    $"{input}.IsDefault ? global::System.Linq.Enumerable.Empty<{outputElementName}>() : {selected}";
            }
            var array = $"global::System.Linq.Enumerable.ToArray({selected})";
            var value =
                ConverterMappingProcessor.IsNullable(inputMember.Type)
                && ConverterMappingProcessor.IsNullable(outputMember.Type)
                    ? $"{input} is null ? null : {array}"
                    : array;
            contents.Add($"{output} = {value};");
            return;
        }

        if (TryGetGeneric(outputType, TypeFullNames.ICollectionT, out _) is false)
            return;
        var inputNullable = ConverterMappingProcessor.IsNullable(inputMember.Type);
        if (inputNullable && ConverterMappingProcessor.IsNullable(outputMember.Type) is false)
        {
            _context.ClassInfo.Diagnostics.Report(
                Descriptors.NullableCollectionRequiresNullableTarget,
                inputMember.GetSafeLocation(),
                inputMember.AccessPath,
                outputMember.AccessPath
            );
            return;
        }
        if (inputNullable)
        {
            contents.Add($"if ({input} is null) {output} = null;");
            contents.Add("else");
        }
        contents.Add("{");
        contents.Add($"if ({output} is null) {output} = new(); else {output}.Clear();");
        contents.Add($"foreach (var item in {input}) {output}.Add({convert("item")});");
        contents.Add("}");
    }

    private void AppendDictionaryMapping(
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
            if (
                ConverterMappingProcessor.IsNullable(inputMember.Type)
                && ConverterMappingProcessor.IsNullable(outputMember.Type) is false
            )
            {
                _context.ClassInfo.Diagnostics.Report(
                    Descriptors.NullableCollectionRequiresNullableTarget,
                    inputMember.GetSafeLocation(),
                    inputMember.AccessPath,
                    outputMember.AccessPath
                );
                return;
            }
            var keyName = outputKey.GetGlobalFullName(includeNullability: false);
            var valueName = outputValue.GetGlobalFullName(includeNullability: false);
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
            return;
        }

        if (TryGetGeneric(outputType, TypeFullNames.IDictionaryT, out _) is false)
            return;
        var inputNullable = ConverterMappingProcessor.IsNullable(inputMember.Type);
        if (inputNullable && ConverterMappingProcessor.IsNullable(outputMember.Type) is false)
        {
            _context.ClassInfo.Diagnostics.Report(
                Descriptors.NullableCollectionRequiresNullableTarget,
                inputMember.GetSafeLocation(),
                inputMember.AccessPath,
                outputMember.AccessPath
            );
            return;
        }
        if (inputNullable)
        {
            contents.Add($"if ({input} is null) {output} = null;");
            contents.Add("else");
        }
        contents.Add("{");
        contents.Add($"if ({output} is null) {output} = new(); else {output}.Clear();");
        contents.Add(
            $"foreach (var item in {input}) {output}.Add({convertKey("item.Key")}, {convertValue("item.Value")});"
        );
        contents.Add("}");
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
        if (type is IArrayTypeSymbol array && array.ElementType is INamedTypeSymbol arrayElement)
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
            TryGetGeneric(type, "System.Collections.Generic.IEnumerable<T>", out var args)
            && args[0] is INamedTypeSymbol namedEnumerableElement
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
            TryGetGeneric(type, TypeFullNames.IDictionaryT, out var args)
            || TryGetGeneric(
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

    private bool TryMapCollectionProperty(
        MapTargetInfo mapTarget,
        MapMemberInfo sourceProperty,
        MapMemberInfo targetProperty,
        ITypeSymbol sourceType,
        ITypeSymbol targetType
    )
    {
        if (
            TryGetGeneric(sourceType, TypeFullNames.ICollectionT, out var sourceArgs) is false
            || TryGetGeneric(targetType, TypeFullNames.ICollectionT, out var targetArgs) is false
            || sourceArgs[0] is not INamedTypeSymbol sourceElement
            || targetArgs[0] is not INamedTypeSymbol targetElement
            || TryGetElementMapping(sourceElement, targetElement, out var map) is false
        )
            return false;
        var source = $"{MapTargetInfo.SourceParamName}.{sourceProperty.EscapedAccessPath}";
        var target = $"{MapTargetInfo.TargetParamName}.{targetProperty.EscapedAccessPath}";
        if (map.CanMapTo)
        {
            AppendMutableCollectionMapping(
                mapTarget.MapToMethod.Contents,
                source,
                target,
                sourceProperty,
                targetProperty,
                targetType,
                targetElement,
                map.ToTarget!
            );
        }
        if (map.CanMapFrom)
        {
            AppendMutableCollectionMapping(
                mapTarget.MapFromMethod.Contents,
                target,
                source,
                targetProperty,
                sourceProperty,
                sourceType,
                sourceElement,
                map.ToSource!
            );
        }
        return true;
    }

    private bool TryMapDictionaryProperty(
        MapTargetInfo mapTarget,
        MapMemberInfo sourceProperty,
        MapMemberInfo targetProperty,
        ITypeSymbol sourceType,
        ITypeSymbol targetType
    )
    {
        if (
            TryGetGeneric(sourceType, TypeFullNames.IDictionaryT, out var sourceArgs) is false
            || TryGetGeneric(targetType, TypeFullNames.IDictionaryT, out var targetArgs) is false
            || sourceArgs[0] is not INamedTypeSymbol sourceKey
            || targetArgs[0] is not INamedTypeSymbol targetKey
            || sourceArgs[1] is not INamedTypeSymbol sourceValue
            || targetArgs[1] is not INamedTypeSymbol targetValue
            || TryGetElementMapping(sourceKey, targetKey, out var keyMap) is false
            || TryGetElementMapping(sourceValue, targetValue, out var valueMap) is false
        )
            return false;
        var source = $"{MapTargetInfo.SourceParamName}.{sourceProperty.EscapedAccessPath}";
        var target = $"{MapTargetInfo.TargetParamName}.{targetProperty.EscapedAccessPath}";
        if (keyMap.CanMapTo && valueMap.CanMapTo)
        {
            AppendMutableDictionaryMapping(
                mapTarget.MapToMethod.Contents,
                source,
                target,
                sourceProperty,
                targetProperty,
                targetType,
                targetKey,
                targetValue,
                keyMap.ToTarget!,
                valueMap.ToTarget!
            );
        }
        if (keyMap.CanMapFrom && valueMap.CanMapFrom)
        {
            AppendMutableDictionaryMapping(
                mapTarget.MapFromMethod.Contents,
                target,
                source,
                targetProperty,
                sourceProperty,
                sourceType,
                sourceKey,
                sourceValue,
                keyMap.ToSource!,
                valueMap.ToSource!
            );
        }
        return (keyMap.CanMapTo && valueMap.CanMapTo) || (keyMap.CanMapFrom && valueMap.CanMapFrom);
    }

    private void AppendMutableCollectionMapping(
        List<string> contents,
        string input,
        string output,
        MapMemberInfo inputMember,
        MapMemberInfo outputMember,
        ITypeSymbol outputType,
        INamedTypeSymbol outputElement,
        Func<string, string> convert
    )
    {
        var creation = BuildCollectionCreationExpression(outputType, outputElement);
        if (creation is null && outputType is not IArrayTypeSymbol)
            return;
        if (
            AppendNullCollectionHandling(contents, input, output, inputMember, outputMember)
            is false
        )
            return;

        if (outputType is IArrayTypeSymbol outputArray)
        {
            contents.Add(
                $"{output} = global::System.Linq.Enumerable.ToArray<"
                    + $"{outputArray.ElementType.GetGlobalFullName(includeNullability: false)}>("
                    + $"global::System.Linq.Enumerable.Select({input}, item => {convert("item")}));"
            );
            return;
        }

        contents.Add("{");
        contents.Add($"    if ({output} is null) {output} = {creation}; else {output}.Clear();");
        contents.Add($"    foreach (var item in {input})");
        contents.Add($"        {output}.Add({convert("item")});");
        contents.Add("}");
    }

    private void AppendMutableDictionaryMapping(
        List<string> contents,
        string input,
        string output,
        MapMemberInfo inputMember,
        MapMemberInfo outputMember,
        ITypeSymbol outputType,
        INamedTypeSymbol outputKey,
        INamedTypeSymbol outputValue,
        Func<string, string> convertKey,
        Func<string, string> convertValue
    )
    {
        var creation = BuildDictionaryCreationExpression(outputType, outputKey, outputValue);
        if (creation is null)
            return;
        if (
            AppendNullCollectionHandling(contents, input, output, inputMember, outputMember)
            is false
        )
            return;
        contents.Add("{");
        contents.Add($"    if ({output} is null) {output} = {creation}; else {output}.Clear();");
        contents.Add($"    foreach (var item in {input})");
        contents.Add(
            $"        {output}.Add({convertKey("item.Key")}, {convertValue("item.Value")});"
        );
        contents.Add("}");
    }

    private bool AppendNullCollectionHandling(
        List<string> contents,
        string input,
        string output,
        MapMemberInfo inputMember,
        MapMemberInfo outputMember
    )
    {
        var inputNullable = ConverterMappingProcessor.IsNullable(inputMember.Type);
        var outputNullable = ConverterMappingProcessor.IsNullable(outputMember.Type);
        if (inputNullable is false)
            return true;
        if (outputNullable is false)
        {
            _context.ClassInfo.Diagnostics.Report(
                Descriptors.NullableCollectionRequiresNullableTarget,
                inputMember.GetSafeLocation(),
                inputMember.AccessPath,
                outputMember.AccessPath
            );
            return false;
        }
        contents.Add($"if ({input} is null)");
        contents.Add("{");
        contents.Add($"    {output} = null;");
        contents.Add("}");
        contents.Add("else");
        return true;
    }

    private static string? BuildCollectionCreationExpression(
        ITypeSymbol outputType,
        INamedTypeSymbol outputElement
    )
    {
        if (
            outputType is INamedTypeSymbol named
            && named.TypeKind != TypeKind.Interface
            && named.IsAbstract is false
        )
            return "new()";

        if (outputType is not INamedTypeSymbol interfaceType)
            return null;
        var originalName =
            $"{interfaceType.OriginalDefinition.ContainingNamespace}.{interfaceType.OriginalDefinition.MetadataName}";
        var element = outputElement.GetGlobalFullName(includeNullability: false);
        return originalName switch
        {
            "System.Collections.Generic.ISet`1" =>
                $"new global::System.Collections.Generic.HashSet<{element}>()",
            "System.Collections.Generic.IList`1"
            or "System.Collections.Generic.ICollection`1"
            or "System.Collections.Generic.IReadOnlyList`1"
            or "System.Collections.Generic.IReadOnlyCollection`1" =>
                $"new global::System.Collections.Generic.List<{element}>()",
            _ => null,
        };
    }

    private static string? BuildDictionaryCreationExpression(
        ITypeSymbol outputType,
        INamedTypeSymbol outputKey,
        INamedTypeSymbol outputValue
    )
    {
        if (
            outputType is INamedTypeSymbol named
            && named.TypeKind != TypeKind.Interface
            && named.IsAbstract is false
        )
            return "new()";
        if (outputType is not INamedTypeSymbol interfaceType)
            return null;
        var originalName =
            $"{interfaceType.OriginalDefinition.ContainingNamespace}.{interfaceType.OriginalDefinition.MetadataName}";
        if (
            originalName
            is not (
                "System.Collections.Generic.IDictionary`2"
                or "System.Collections.Generic.IReadOnlyDictionary`2"
            )
        )
            return null;
        var key = outputKey.GetGlobalFullName(includeNullability: false);
        var value = outputValue.GetGlobalFullName(includeNullability: false);
        return $"new global::System.Collections.Generic.Dictionary<{key}, {value}>()";
    }

    private bool TryGetElementMapping(
        INamedTypeSymbol sourceType,
        INamedTypeSymbol targetType,
        out ElementMapping mapping
    )
    {
        if (sourceType.SymbolEquals(targetType))
        {
            mapping = new(static value => value, static value => value, true, true);
            return true;
        }
        mapping = default;
        if (
            TryFindNestedTarget(sourceType, targetType, out var nested) is false
            || nested.HasAccessibleParameterlessTargetCtor is false
        )
            return false;

        var canMapTo = nested.Direction.HasFlag(MapDirections.To);
        var canInstantiateSource =
            sourceType.IsValueType
            || sourceType.InstanceConstructors.Any(constructor =>
                constructor.Parameters.Length == 0
                && constructor.IsAccessibleFromCurrentAssembly(_context.ClassInfo.Compilation)
            );
        var canMapFrom = nested.Direction.HasFlag(MapDirections.From) && canInstantiateSource;
        if (canMapTo is false && canMapFrom is false)
            return false;

        var targetTypeName = targetType.GetGlobalFullName(includeNullability: false);
        var sourceTypeName = sourceType.GetGlobalFullName(includeNullability: false);
        var captured = nested;
        mapping = new(
            canMapTo
                ? value =>
                    $"{captured.ExtensionClassFullName}.{captured.MapToName}({value}, new {targetTypeName}())"
                : null,
            canMapFrom
                ? value =>
                    sourceType.IsValueType
                        ? $"((global::System.Func<{sourceTypeName}>)(() => {{ var mapped = new {sourceTypeName}(); {captured.ExtensionClassFullName}.{captured.MapFromName}(ref mapped, {value}); return mapped; }}))()"
                        : $"{captured.ExtensionClassFullName}.{captured.MapFromName}(new {sourceTypeName}(), {value})"
                : null,
            canMapTo,
            canMapFrom
        );
        return true;
    }

    private bool TryFindNestedTarget(
        INamedTypeSymbol sourceType,
        INamedTypeSymbol targetType,
        out NestedElementTargetInfo targetInfo
    )
    {
        var compilation = _context.ClassInfo.Compilation;
        // 1. 优先检查源类型自身的 [MapTarget] 特性
        var mapTargetAttrSymbol = compilation.GetTypeByMetadataName(
            TypeFullNames.MapTargetAttributeFullName
        );
        foreach (var attribute in sourceType.GetAttributes())
        {
            var isMapTarget = mapTargetAttrSymbol is not null
                ? attribute.AttributeClass.SymbolEquals(mapTargetAttrSymbol)
                : attribute.AttributeClass?.GetGlobalFullName(includeNullability: false)
                    == TypeFullNames.MapTargetAttribute;
            if (isMapTarget is false)
                continue;

            var info = attribute.GetInfo();
            if (
                info is null
                || info.TryGetParam<INamedTypeSymbol>("TargetType", out var attrTarget) is false
                || attrTarget.SymbolEquals(targetType) is false
            )
                continue;

            var extensionClass =
                $"global::HKW.Mapper.{ClassSourceWriter.BuildExtensionClassName(sourceType)}";
            targetInfo = BuildNestedTargetInfo(
                compilation,
                sourceType,
                targetType,
                info,
                extensionClass,
                containerSymbol: null
            );
            return true;
        }

        // 2. 查找外部 [MapSource] 容器声明的嵌套映射
        if (
            _context.ExternalMapSources.TryGetValue(
                sourceType.GetGlobalFullName(includeNullability: false),
                out var externalTargets
            )
        )
        {
            var targetKey = targetType.GetGlobalFullName(includeNullability: false);
            for (var i = 0; i < externalTargets.Count; i++)
            {
                if (
                    string.Equals(
                        externalTargets[i].TargetTypeKey,
                        targetKey,
                        StringComparison.Ordinal
                    )
                )
                {
                    targetInfo = externalTargets[i];
                    return true;
                }
            }
        }

        targetInfo = default;
        return false;
    }

    internal static NestedElementTargetInfo BuildNestedTargetInfo(
        Compilation compilation,
        INamedTypeSymbol sourceType,
        INamedTypeSymbol targetType,
        AttributeInfo info,
        string extensionClassFullName,
        INamedTypeSymbol? containerSymbol
    )
    {
        var targetName = info.GetParam<string>("TargetName");
        if (string.IsNullOrWhiteSpace(targetName))
            targetName = targetType.Name;

        var direction = MapDirections.Both;
        if (info.TryGetParam<MapDirections>("Direction", out var explicitDirection))
            direction = explicitDirection;
        if (sourceType.IsValueType && sourceType.IsReadOnly)
            direction &= ~MapDirections.From;

        var isAsyncTo = false;
        var isAsyncFrom = false;
        if (
            info.TryGetParam<INamedTypeSymbol>("Config", out var configType)
            && configType.FindClosedBaseType(TypeFullNames.MapConfigClass) is not null
        )
        {
            for (
                var current = configType;
                current is not null
                    && current.OriginalDefinition.GetGlobalFullName(includeNullability: false)
                        != TypeFullNames.MapConfigClass;
                current = current.BaseType
            )
            {
                foreach (var method in current.GetMembers().OfType<IMethodSymbol>())
                {
                    if (method.ReturnType.IsTaskLike() is false)
                        continue;
                    if (method.HasAttribute(TypeFullNames.MapToConfigActionAttribute))
                        isAsyncTo = true;
                    if (method.HasAttribute(TypeFullNames.MapFromConfigActionAttribute))
                        isAsyncFrom = true;
                }
            }
        }

        var suffix = targetName == targetType.Name ? string.Empty : targetName;
        var mapToName = $"MapTo{suffix}{(isAsyncTo ? "Async" : string.Empty)}";
        var mapFromName = $"MapFrom{suffix}{(isAsyncFrom ? "Async" : string.Empty)}";
        if (isAsyncTo)
            direction &= ~MapDirections.To;
        if (isAsyncFrom)
            direction &= ~MapDirections.From;

        var hasAccessibleCtor = targetType.InstanceConstructors.Any(c =>
            c.Parameters.Length == 0
            && (
                containerSymbol is not null
                    ? compilation.IsSymbolAccessibleWithin(c, containerSymbol)
                    : c.DeclaredAccessibility >= Accessibility.Internal
            )
        );

        return new NestedElementTargetInfo(
            TargetTypeKey: targetType.GetGlobalFullName(includeNullability: false),
            Direction: direction,
            MapToName: mapToName,
            MapFromName: mapFromName,
            ExtensionClassFullName: extensionClassFullName,
            HasAccessibleParameterlessTargetCtor: hasAccessibleCtor
        );
    }

    private static bool TryGetGeneric(
        ITypeSymbol type,
        string metadataShape,
        out ITypeSymbol[] arguments
    )
    {
        arguments = [];
        if (type is not INamedTypeSymbol named)
            return false;
        var genericMarker = metadataShape.IndexOf('<');
        var unqualifiedShape =
            genericMarker >= 0 ? metadataShape.Substring(0, genericMarker) : metadataShape;
        var lastSeparator = unqualifiedShape.LastIndexOf('.');
        var simpleShape = unqualifiedShape.Substring(lastSeparator + 1);
        var matchingInterface =
            named.Name == simpleShape && named.TypeKind == TypeKind.Interface
                ? named
                : named.GetInterface(metadataShape);
        if (matchingInterface is null)
            return false;
        arguments = matchingInterface.TypeArguments.ToArray();
        return true;
    }
}
