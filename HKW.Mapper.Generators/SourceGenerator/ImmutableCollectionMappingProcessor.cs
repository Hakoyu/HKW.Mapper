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
        MapDirections direction,
        Location diagLoc,
        out bool reportedDiagnostic
    )
    {
        reportedDiagnostic = false;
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
            )
                return false;
            CollectionElementMapping valueMap = default;
            if (
                _elementResolver.TryGetElementMapping(sourceKey, targetKey, out var keyMap, diagLoc)
                    is false
                || _elementResolver.TryGetElementMapping(
                    sourceValue,
                    targetValue,
                    out valueMap,
                    diagLoc
                )
                    is false
            )
            {
                reportedDiagnostic = keyMap.ReportedDiagnostic || valueMap.ReportedDiagnostic;
                return false;
            }

            if (keyMap.CanMapTo && valueMap.CanMapTo && direction.HasFlag(MapDirections.To))
            {
                if (
                    AppendDictionaryMapping(
                        mapTarget.MapToMethod.Contents,
                        sourceExpression,
                        targetExpression,
                        sourceProperty,
                        targetProperty,
                        sourceType,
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
                        targetType,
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
            return (keyMap.CanMapTo && valueMap.CanMapTo)
                || (keyMap.CanMapFrom && valueMap.CanMapFrom);
        }

        if (
            TryGetEnumerableElementType(sourceType, out var sourceElement) is false
            || TryGetEnumerableElementType(targetType, out var targetElement) is false
        )
            return false;
        if (
            _elementResolver.TryGetElementMapping(
                sourceElement,
                targetElement,
                out var map,
                diagLoc
            )
            is false
        )
        {
            reportedDiagnostic = map.ReportedDiagnostic;
            return false;
        }
        if (map.CanMapTo && direction.HasFlag(MapDirections.To))
        {
            var canStaySingleLine = targetProperty.IsInitOnly || targetProperty.IsRequired;
            if (
                AppendCollectionMapping(
                    mapTarget.MapToMethod.Contents,
                    sourceExpression,
                    targetExpression,
                    sourceProperty,
                    targetProperty,
                    sourceType,
                    targetType,
                    targetKind,
                    targetElement,
                    map.ToTarget!,
                    canStaySingleLine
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
                    targetType,
                    sourceType,
                    sourceKind,
                    sourceElement,
                    map.ToSource!,
                    forceSingleExpression: false
                )
                is false
            )
                _collections.ReportUnsupportedOutput(mapTarget, sourceProperty, targetProperty);
        }
        return map.CanMapTo || map.CanMapFrom;
    }

    private bool AppendCollectionMapping(
        List<string> contents,
        string input,
        string output,
        MapMemberInfo inputMember,
        MapMemberInfo outputMember,
        ITypeSymbol inputType,
        ITypeSymbol outputType,
        string? outputKind,
        ITypeSymbol outputElement,
        Func<string, string> convert,
        bool forceSingleExpression
    )
    {
        var values = inputMember.Type.IsNullableValueType() ? $"{input}.Value" : input;
        var sourceKind = GetImmutableCollectionKind(inputType);
        var isImmutableArrayInput = sourceKind == "ImmutableArray";
        var elemTypeName = outputElement.GetGlobalFullName(includeNullability: true);

        if (outputKind is not null)
        {
            if (ValidateNullability(inputMember, outputMember) is false)
                return true;

            if (outputKind == "ImmutableArray" && forceSingleExpression is false)
            {
                var knownLen = CollectionElementResolver.TryGetKnownCountOrLengthExpression(
                    inputType,
                    values
                );
                if (knownLen is not null)
                {
                    AppendImmutableArrayBuilderStatements(
                        contents,
                        input,
                        values,
                        output,
                        inputMember,
                        outputMember,
                        inputType,
                        elemTypeName,
                        isImmutableArrayInput,
                        convert
                    );
                    return true;
                }
            }

            var id = _elementResolver.NextVariableId();
            var itemVar = $"__item{id}";
            string factory;
            if (isImmutableArrayInput && forceSingleExpression is false)
            {
                var idxVar = $"__i{id}";
                var arrVar = $"__arr{id}";
                var outTypeName = outputType.GetGlobalFullName(includeNullability: false);
                var emptyFactory = BuildImmutableCollectionFactory(
                    outputKind,
                    elemTypeName,
                    $"global::System.Array.Empty<{elemTypeName}>()"
                );
                var arrayFactory = BuildImmutableCollectionFactory(
                    outputKind,
                    elemTypeName,
                    arrVar
                );
                factory =
                    $"((global::System.Func<{outTypeName}>)(() => {{ if ({values}.IsDefault) return {emptyFactory}; var {arrVar} = new {CollectionMappingProcessor.BuildArrayAllocationType(outputElement, $"{values}.Length")}; for (var {idxVar} = 0; {idxVar} < {values}.Length; {idxVar}++) {arrVar}[{idxVar}] = ({elemTypeName})({convert($"{values}[{idxVar}]")}); return {arrayFactory}; }}))()";
            }
            else
            {
                var selected = BuildSelectExpression(values, elemTypeName, itemVar, convert);
                factory = BuildImmutableCollectionFactory(outputKind, elemTypeName, selected);
                if (isImmutableArrayInput)
                {
                    var emptyValues = $"global::System.Linq.Enumerable.Empty<{elemTypeName}>()";
                    var emptyFactory = BuildImmutableCollectionFactory(
                        outputKind,
                        elemTypeName,
                        emptyValues
                    );
                    factory = $"{values}.IsDefault ? {emptyFactory} : {factory}";
                }
            }

            var value =
                inputMember.Type.IsNullableType() && outputMember.Type.IsNullableType()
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
            var id = _elementResolver.NextVariableId();
            if (isImmutableArrayInput && forceSingleExpression is false)
            {
                var idxVar = $"__i{id}";
                if (inputMember.Type.IsNullableType() && outputMember.Type.IsNullableType())
                {
                    contents.Add($"if ({input} is null)");
                    contents.Add("{");
                    contents.Add($"    {output} = null;");
                    contents.Add("}");
                    contents.Add("else");
                }
                contents.Add("{");
                contents.Add(
                    $"    if ({values}.IsDefault) {output} = global::System.Array.Empty<{outputElementName}>();"
                );
                contents.Add("    else");
                contents.Add("    {");
                contents.Add(
                    $"        {output} = new {CollectionMappingProcessor.BuildArrayAllocationType(outputArray.ElementType, $"{values}.Length")};"
                );
                contents.Add(
                    $"        for (var {idxVar} = 0; {idxVar} < {values}.Length; {idxVar}++)"
                );
                contents.Add($"            {output}[{idxVar}] = {convert($"{values}[{idxVar}]")};");
                contents.Add("    }");
                contents.Add("}");
                return true;
            }

            var itemVar = $"__item{id}";
            var selected =
                $"global::System.Linq.Enumerable.Select({values}, {itemVar} => {convert(itemVar)})";
            if (isImmutableArrayInput)
            {
                selected =
                    $"{values}.IsDefault ? global::System.Linq.Enumerable.Empty<{outputElementName}>() : {selected}";
            }
            var array = $"global::System.Linq.Enumerable.ToArray({selected})";
            var value =
                inputMember.Type.IsNullableType() && outputMember.Type.IsNullableType()
                    ? $"{input} is null ? null : {array}"
                    : array;
            contents.Add($"{output} = {value};");
            return true;
        }

        if (outputType.TryGetGenericTypeArguments(TypeFullNames.ICollectionT, out _) is false)
            return false;
        var capacityExpr = CollectionElementResolver.TryGetKnownCountOrLengthExpression(
            inputType,
            values
        );
        var creation = _collections.BuildCollectionCreationExpression(
            outputType,
            outputElement,
            capacityExpr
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
        var loopId = _elementResolver.NextVariableId();
        contents.Add("{");
        contents.Add($"    if ({output} is null) {output} = {creation}; else {output}.Clear();");
        if (isImmutableArrayInput)
        {
            var idxVar = $"__i{loopId}";
            contents.Add($"    if ({values}.IsDefault is false)");
            contents.Add("    {");
            contents.Add($"        for (var {idxVar} = 0; {idxVar} < {values}.Length; {idxVar}++)");
            contents.Add($"            {output}.Add({convert($"{values}[{idxVar}]")});");
            contents.Add("    }");
        }
        else
        {
            var itemVar = $"__item{loopId}";
            contents.Add(
                $"    foreach (var {itemVar} in {values}) {output}.Add({convert(itemVar)});"
            );
        }
        contents.Add("}");
        return true;
    }

    private void AppendImmutableArrayBuilderStatements(
        List<string> contents,
        string input,
        string values,
        string output,
        MapMemberInfo inputMember,
        MapMemberInfo outputMember,
        ITypeSymbol inputType,
        string elemTypeName,
        bool isImmutableArrayInput,
        Func<string, string> convert
    )
    {
        var id = _elementResolver.NextVariableId();
        var builderVar = $"__builder{id}";
        var idxVar = $"__i{id}";
        var itemVar = $"__item{id}";

        if (inputMember.Type.IsNullableType() && outputMember.Type.IsNullableType())
        {
            contents.Add($"if ({input} is null)");
            contents.Add("{");
            contents.Add($"    {output} = null;");
            contents.Add("}");
            contents.Add("else");
        }

        contents.Add("{");
        if (isImmutableArrayInput)
        {
            contents.Add(
                $"    if ({values}.IsDefault) {output} = global::System.Collections.Immutable.ImmutableArray<{elemTypeName}>.Empty;"
            );
            contents.Add("    else");
            contents.Add("    {");
            contents.Add(
                $"        var {builderVar} = global::System.Collections.Immutable.ImmutableArray.CreateBuilder<{elemTypeName}>({values}.Length);"
            );
            contents.Add($"        for (var {idxVar} = 0; {idxVar} < {values}.Length; {idxVar}++)");
            contents.Add(
                $"            {builderVar}.Add(({elemTypeName})({convert($"{values}[{idxVar}]")}));"
            );
            contents.Add($"        {output} = {builderVar}.MoveToImmutable();");
            contents.Add("    }");
        }
        else if (inputType is IArrayTypeSymbol { Rank: 1 })
        {
            contents.Add(
                $"    var {builderVar} = global::System.Collections.Immutable.ImmutableArray.CreateBuilder<{elemTypeName}>({values}.Length);"
            );
            contents.Add($"    for (var {idxVar} = 0; {idxVar} < {values}.Length; {idxVar}++)");
            contents.Add(
                $"        {builderVar}.Add(({elemTypeName})({convert($"{values}[{idxVar}]")}));"
            );
            contents.Add($"    {output} = {builderVar}.MoveToImmutable();");
        }
        else
        {
            var lenExpr = CollectionElementResolver.TryGetKnownCountOrLengthExpression(
                inputType,
                values
            )!;
            contents.Add(
                $"    var {builderVar} = global::System.Collections.Immutable.ImmutableArray.CreateBuilder<{elemTypeName}>({lenExpr});"
            );
            contents.Add($"    foreach (var {itemVar} in {values})");
            contents.Add($"        {builderVar}.Add(({elemTypeName})({convert(itemVar)}));");
            contents.Add($"    {output} = {builderVar}.MoveToImmutable();");
        }
        contents.Add("}");
    }

    private bool AppendDictionaryMapping(
        List<string> contents,
        string input,
        string output,
        MapMemberInfo inputMember,
        MapMemberInfo outputMember,
        ITypeSymbol inputType,
        ITypeSymbol outputType,
        string? outputKind,
        ITypeSymbol outputKey,
        ITypeSymbol outputValue,
        Func<string, string> convertKey,
        Func<string, string> convertValue
    )
    {
        var itemVar = $"__kv{_elementResolver.NextVariableId()}";
        if (outputKind is not null)
        {
            if (ValidateNullability(inputMember, outputMember) is false)
                return true;
            var keyName = outputKey.GetGlobalFullName(includeNullability: true);
            var valueName = outputValue.GetGlobalFullName(includeNullability: true);
            var pairType =
                $"global::System.Collections.Generic.KeyValuePair<{keyName}, {valueName}>";
            var selected =
                $"global::System.Linq.Enumerable.Select({input}, {itemVar} => new {pairType}({convertKey($"{itemVar}.Key")}, {convertValue($"{itemVar}.Value")}))";
            var factory = BuildImmutableDictionaryFactory(outputKind, keyName, valueName, selected);
            var value =
                inputMember.Type.IsNullableType() && outputMember.Type.IsNullableType()
                    ? $"{input} is null ? null : {factory}"
                    : factory;
            contents.Add($"{output} = {value};");
            return true;
        }

        if (outputType.TryGetGenericTypeArguments(TypeFullNames.IDictionaryT, out _) is false)
            return false;
        var capacityExpr = CollectionElementResolver.TryGetKnownCountOrLengthExpression(
            inputType,
            input
        );
        var creation = _collections.BuildDictionaryCreationExpression(
            outputType,
            outputKey,
            outputValue,
            capacityExpr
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
            $"    foreach (var {itemVar} in {input}) {output}.Add({convertKey($"{itemVar}.Key")}, {convertValue($"{itemVar}.Value")});"
        );
        contents.Add("}");
        return true;
    }

    private bool ValidateNullability(MapMemberInfo inputMember, MapMemberInfo outputMember)
    {
        if (inputMember.Type.IsNullableType() && outputMember.Type.IsNullableType() is false)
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
        string itemVar,
        Func<string, string> convert
    ) =>
        $"global::System.Linq.Enumerable.Select({input}, {itemVar} => ({outputElementTypeName})({convert(itemVar)}))";

    internal static string BuildImmutableCollectionFactory(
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

    internal static string BuildImmutableDictionaryFactory(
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

    private static bool TryGetEnumerableElementType(ITypeSymbol type, out ITypeSymbol element)
    {
        if (type is IArrayTypeSymbol { Rank: 1 } array)
        {
            element = array.ElementType;
            return true;
        }
        if (
            type is INamedTypeSymbol named
            && GetImmutableCollectionKind(type) is not null
            && IsDictionaryKind(GetImmutableCollectionKind(type)) is false
        )
        {
            element = named.TypeArguments[0];
            return true;
        }
        if (
            type.TryGetGenericTypeArguments(
                "System.Collections.Generic.IEnumerable<T>",
                out var args
            )
        )
        {
            element = args[0];
            return true;
        }
        element = null!;
        return false;
    }

    private static bool TryGetDictionaryTypes(
        ITypeSymbol type,
        out ITypeSymbol key,
        out ITypeSymbol value
    )
    {
        if (type is INamedTypeSymbol named && IsDictionaryKind(GetImmutableCollectionKind(type)))
        {
            key = named.TypeArguments[0];
            value = named.TypeArguments[1];
            return true;
        }
        if (
            type.TryGetGenericTypeArguments(TypeFullNames.IDictionaryT, out var args)
            || type.TryGetGenericTypeArguments(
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

    internal static string? GetImmutableCollectionKind(ITypeSymbol type)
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

    internal static bool IsDictionaryKind(string? kind) =>
        kind is "ImmutableDictionary" or "FrozenDictionary";
}
