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
            var source = $"{MapTargetInfo.SourceParamName}.{sourceProperty.AccessPath}";
            var target = $"{MapTargetInfo.TargetParamName}.{targetProperty.AccessPath}";
            if (map.CanMapTo)
            {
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

        var sourceExpression = $"{MapTargetInfo.SourceParamName}.{sourceProperty.AccessPath}";
        var targetExpression = $"{MapTargetInfo.TargetParamName}.{targetProperty.AccessPath}";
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
                    inputMember.Locations[0],
                    inputMember.AccessPath,
                    outputMember.AccessPath
                );
                return;
            }
            var elemTypeName = outputElement.GetGlobalFullName(includeNullability: false);
            var selected = BuildSelectExpression(input, elemTypeName, convert);
            var factory = BuildImmutableCollectionFactory(outputKind, elemTypeName, selected);
            var value =
                ConverterMappingProcessor.IsNullable(inputMember.Type)
                && ConverterMappingProcessor.IsNullable(outputMember.Type)
                    ? $"{input} is null ? null : {factory}"
                    : factory;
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
                inputMember.Locations[0],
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
                    inputMember.Locations[0],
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
                inputMember.Locations[0],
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
        if (TryGetGeneric(type, "System.Collections.Generic.IEnumerable<T>", out var args))
        {
            element = args[0];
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
            key = args[0];
            value = args[1];
            return true;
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
            || TryGetElementMapping(sourceArgs[0], targetArgs[0], out var map) is false
        )
            return false;
        var source = $"{MapTargetInfo.SourceParamName}.{sourceProperty.AccessPath}";
        var target = $"{MapTargetInfo.TargetParamName}.{targetProperty.AccessPath}";
        if (map.CanMapTo)
        {
            mapTarget.MapToMethod.Contents.Add("{");
            var targetItem = map.ToTarget!("item");
            mapTarget.MapToMethod.Contents.Add(
                $"if ({target} is null) {target} = new(); else {target}.Clear();"
            );
            mapTarget.MapToMethod.Contents.Add(
                $"foreach (var item in {source}) {target}.Add({targetItem});"
            );
            mapTarget.MapToMethod.Contents.Add("}");
        }
        if (map.CanMapFrom)
        {
            mapTarget.MapFromMethod.Contents.Add("{");
            var sourceItem = map.ToSource!("item");
            mapTarget.MapFromMethod.Contents.Add(
                $"if ({source} is null) {source} = new(); else {source}.Clear();"
            );
            mapTarget.MapFromMethod.Contents.Add(
                $"foreach (var item in {target}) {source}.Add({sourceItem});"
            );
            mapTarget.MapFromMethod.Contents.Add("}");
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
            || TryGetElementMapping(sourceArgs[0], targetArgs[0], out var keyMap) is false
            || TryGetElementMapping(sourceArgs[1], targetArgs[1], out var valueMap) is false
        )
            return false;
        var source = $"{MapTargetInfo.SourceParamName}.{sourceProperty.AccessPath}";
        var target = $"{MapTargetInfo.TargetParamName}.{targetProperty.AccessPath}";
        mapTarget.MapToMethod.Contents.Add("{");
        if (keyMap.CanMapTo && valueMap.CanMapTo)
        {
            var targetKey = keyMap.ToTarget!("item.Key");
            var targetValue = valueMap.ToTarget!("item.Value");
            mapTarget.MapToMethod.Contents.Add(
                $"if ({target} is null) {target} = new(); else {target}.Clear();"
            );
            mapTarget.MapToMethod.Contents.Add(
                $"foreach (var item in {source}) {target}.Add({targetKey}, {targetValue});"
            );
        }
        mapTarget.MapToMethod.Contents.Add("}");
        mapTarget.MapFromMethod.Contents.Add("{");
        if (keyMap.CanMapFrom && valueMap.CanMapFrom)
        {
            var sourceKey = keyMap.ToSource!("item.Key");
            var sourceValue = valueMap.ToSource!("item.Value");
            mapTarget.MapFromMethod.Contents.Add(
                $"if ({source} is null) {source} = new(); else {source}.Clear();"
            );
            mapTarget.MapFromMethod.Contents.Add(
                $"foreach (var item in {target}) {source}.Add({sourceKey}, {sourceValue});"
            );
        }
        mapTarget.MapFromMethod.Contents.Add("}");
        return true;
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
        var canMapFrom = nested.Direction.HasFlag(MapDirections.From);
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
                    $"{captured.ExtensionClassFullName}.{captured.MapFromName}(new {sourceTypeName}(), {value})"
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
                $"global::HKW.Mapper.{sourceType.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat).Replace('.', '_')}MapExtensions";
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
        if (_context.ExternalMapSources.TryGetValue(sourceType, out var externalTargets))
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
            && configType.InheritedFrom(TypeFullNames.MapConfigClass)
        )
        {
            foreach (var method in configType.GetMembers().OfType<IMethodSymbol>())
            {
                if (method.ReturnType.IsTaskLike() is false)
                    continue;
                if (method.HasAttribute(TypeFullNames.MapToConfigActionAttribute))
                    isAsyncTo = true;
                if (method.HasAttribute(TypeFullNames.MapFromConfigActionAttribute))
                    isAsyncFrom = true;
            }
        }

        var suffix = targetName == targetType.Name ? string.Empty : targetName;
        var mapToName = $"MapTo{suffix}{(isAsyncTo ? "Async" : string.Empty)}";
        var mapFromName = $"MapFrom{suffix}{(isAsyncFrom ? "Async" : string.Empty)}";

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
        out INamedTypeSymbol[] arguments
    )
    {
        arguments = [];
        if (type is not INamedTypeSymbol named)
            return false;
        var matchingInterface = named.GetInterface(metadataShape);
        if (matchingInterface is null)
            return false;
        arguments = matchingInterface.TypeArguments.Cast<INamedTypeSymbol>().ToArray();
        return true;
    }
}
