using System;
using System.Collections.Generic;
using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;

namespace HKW.Mapper.SourceGenerator;

internal sealed class CollectionMappingProcessor
{
    private readonly MapperGenerationContext _context;
    private readonly CollectionElementResolver _elementResolver;
    private readonly ImmutableCollectionMappingProcessor _immutableProcessor;

    internal CollectionMappingProcessor(MapperGenerationContext context)
    {
        _context = context;
        _elementResolver = new CollectionElementResolver(context);
        _immutableProcessor = new ImmutableCollectionMappingProcessor(
            context,
            _elementResolver,
            this
        );
    }

    internal CollectionElementResolver ElementResolver => _elementResolver;

    internal bool TryMapComplexProperty(
        MapTargetInfo mapTarget,
        MapMemberInfo sourceProperty,
        MapMemberInfo targetProperty,
        MapDirections direction,
        out bool reportedDiagnostic
    )
    {
        reportedDiagnostic = false;
        var sourceType = sourceProperty.Type.UnwrapNullable();
        var targetType = targetProperty.Type.UnwrapNullable();
        var diagLoc = sourceProperty.GetSafeLocation(mapTarget.MapTargetLocation);

        if (
            _immutableProcessor.TryMapImmutableCollectionProperty(
                mapTarget,
                sourceProperty,
                targetProperty,
                sourceType,
                targetType,
                direction,
                diagLoc,
                out reportedDiagnostic
            )
        )
            return true;
        if (reportedDiagnostic)
            return false;

        if (
            sourceType is IArrayTypeSymbol { Rank: 1 } sourceArray
            && targetType is IArrayTypeSymbol { Rank: 1 } targetArray
        )
        {
            if (
                _elementResolver.TryGetElementMapping(
                    sourceArray.ElementType,
                    targetArray.ElementType,
                    out var map,
                    diagLoc
                )
                is false
            )
            {
                reportedDiagnostic = map.ReportedDiagnostic;
                return false;
            }
            var source = $"{MapTargetInfo.SourceParamName}.{sourceProperty.EscapedAccessPath}";
            var target = $"{MapTargetInfo.TargetParamName}.{targetProperty.EscapedAccessPath}";
            if (map.CanMapTo && direction.HasFlag(MapDirections.To))
            {
                if (
                    AppendNullCollectionHandling(
                        mapTarget.MapToMethod.Contents,
                        source,
                        target,
                        sourceProperty,
                        targetProperty
                    )
                )
                {
                    var idx = $"__i{_elementResolver.NextVariableId()}";
                    mapTarget.MapToMethod.Contents.Add("{");
                    mapTarget.MapToMethod.Contents.Add(
                        $"    {target} = new {BuildArrayAllocationType(targetArray.ElementType, $"{source}.Length")};"
                    );
                    mapTarget.MapToMethod.Contents.Add(
                        $"    for (var {idx} = 0; {idx} < {source}.Length; {idx}++)"
                    );
                    mapTarget.MapToMethod.Contents.Add(
                        $"        {target}[{idx}] = {map.ToTarget!($"{source}[{idx}]")};"
                    );
                    mapTarget.MapToMethod.Contents.Add("}");
                }
            }

            if (map.CanMapFrom && direction.HasFlag(MapDirections.From))
            {
                if (
                    AppendNullCollectionHandling(
                        mapTarget.MapFromMethod.Contents,
                        target,
                        source,
                        targetProperty,
                        sourceProperty
                    )
                )
                {
                    var idx = $"__i{_elementResolver.NextVariableId()}";
                    mapTarget.MapFromMethod.Contents.Add("{");
                    mapTarget.MapFromMethod.Contents.Add(
                        $"    {source} = new {BuildArrayAllocationType(sourceArray.ElementType, $"{target}.Length")};"
                    );
                    mapTarget.MapFromMethod.Contents.Add(
                        $"    for (var {idx} = 0; {idx} < {target}.Length; {idx}++)"
                    );
                    mapTarget.MapFromMethod.Contents.Add(
                        $"        {source}[{idx}] = {map.ToSource!($"{target}[{idx}]")};"
                    );
                    mapTarget.MapFromMethod.Contents.Add("}");
                }
            }
            return map.CanMapTo || map.CanMapFrom;
        }

        if (
            TryMapDictionaryProperty(
                mapTarget,
                sourceProperty,
                targetProperty,
                sourceType,
                targetType,
                direction,
                diagLoc,
                out reportedDiagnostic
            )
        )
            return true;
        if (reportedDiagnostic)
            return false;

        if (
            TryMapCollectionProperty(
                mapTarget,
                sourceProperty,
                targetProperty,
                sourceType,
                targetType,
                direction,
                diagLoc,
                out reportedDiagnostic
            )
        )
            return true;

        return false;
    }

    internal static string BuildArrayAllocationType(ITypeSymbol elementType, string lengthExpr)
    {
        if (elementType is IArrayTypeSymbol innerArray)
        {
            ITypeSymbol innermost = innerArray;
            var trailingRanks = string.Empty;
            while (innermost is IArrayTypeSymbol arr)
            {
                trailingRanks += arr.Rank == 1 ? "[]" : $"[{new string(',', arr.Rank - 1)}]";
                innermost = arr.ElementType;
            }
            return $"{innermost.GetGlobalFullName(includeNullability: true)}[{lengthExpr}]{trailingRanks}";
        }
        return $"{elementType.GetGlobalFullName(includeNullability: true)}[{lengthExpr}]";
    }

    private bool TryMapCollectionProperty(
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
        if (
            sourceType.TryGetGenericTypeArguments(TypeFullNames.ICollectionT, out var sourceArgs)
                is false
            || targetType.TryGetGenericTypeArguments(TypeFullNames.ICollectionT, out var targetArgs)
                is false
        )
            return false;
        var sourceElement = sourceArgs[0];
        var targetElement = targetArgs[0];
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
        var source = $"{MapTargetInfo.SourceParamName}.{sourceProperty.EscapedAccessPath}";
        var target = $"{MapTargetInfo.TargetParamName}.{targetProperty.EscapedAccessPath}";
        if (map.CanMapTo && direction.HasFlag(MapDirections.To))
        {
            if (
                AppendMutableCollectionMapping(
                    mapTarget.MapToMethod.Contents,
                    source,
                    target,
                    sourceProperty,
                    targetProperty,
                    sourceType,
                    targetType,
                    targetElement,
                    map.ToTarget!
                )
                is false
            )
                ReportUnsupportedOutput(mapTarget, sourceProperty, targetProperty);
        }
        if (map.CanMapFrom && direction.HasFlag(MapDirections.From))
        {
            if (
                AppendMutableCollectionMapping(
                    mapTarget.MapFromMethod.Contents,
                    target,
                    source,
                    targetProperty,
                    sourceProperty,
                    targetType,
                    sourceType,
                    sourceElement,
                    map.ToSource!
                )
                is false
            )
                ReportUnsupportedOutput(mapTarget, sourceProperty, targetProperty);
        }
        return map.CanMapTo || map.CanMapFrom;
    }

    private bool TryMapDictionaryProperty(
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
        if (
            sourceType.TryGetGenericTypeArguments(TypeFullNames.IDictionaryT, out var sourceArgs)
                is false
            || targetType.TryGetGenericTypeArguments(TypeFullNames.IDictionaryT, out var targetArgs)
                is false
        )
            return false;
        var sourceKey = sourceArgs[0];
        var targetKey = targetArgs[0];
        var sourceValue = sourceArgs[1];
        var targetValue = targetArgs[1];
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
        var source = $"{MapTargetInfo.SourceParamName}.{sourceProperty.EscapedAccessPath}";
        var target = $"{MapTargetInfo.TargetParamName}.{targetProperty.EscapedAccessPath}";
        if (keyMap.CanMapTo && valueMap.CanMapTo && direction.HasFlag(MapDirections.To))
        {
            if (
                AppendMutableDictionaryMapping(
                    mapTarget.MapToMethod.Contents,
                    source,
                    target,
                    sourceProperty,
                    targetProperty,
                    sourceType,
                    targetType,
                    targetKey,
                    targetValue,
                    keyMap.ToTarget!,
                    valueMap.ToTarget!
                )
                is false
            )
                ReportUnsupportedOutput(mapTarget, sourceProperty, targetProperty);
        }
        if (keyMap.CanMapFrom && valueMap.CanMapFrom && direction.HasFlag(MapDirections.From))
        {
            if (
                AppendMutableDictionaryMapping(
                    mapTarget.MapFromMethod.Contents,
                    target,
                    source,
                    targetProperty,
                    sourceProperty,
                    targetType,
                    sourceType,
                    sourceKey,
                    sourceValue,
                    keyMap.ToSource!,
                    valueMap.ToSource!
                )
                is false
            )
                ReportUnsupportedOutput(mapTarget, sourceProperty, targetProperty);
        }
        return (keyMap.CanMapTo && valueMap.CanMapTo) || (keyMap.CanMapFrom && valueMap.CanMapFrom);
    }

    private bool AppendMutableCollectionMapping(
        List<string> contents,
        string input,
        string output,
        MapMemberInfo inputMember,
        MapMemberInfo outputMember,
        ITypeSymbol inputType,
        ITypeSymbol outputType,
        ITypeSymbol outputElement,
        Func<string, string> convert
    )
    {
        var capacityExpr = CollectionElementResolver.TryGetKnownCountOrLengthExpression(
            inputType,
            input
        );
        var creation = BuildCollectionCreationExpression(outputType, outputElement, capacityExpr);
        if (creation is null && outputType is not IArrayTypeSymbol { Rank: 1 })
            return false;
        if (
            AppendNullCollectionHandling(contents, input, output, inputMember, outputMember)
            is false
        )
            return true;

        var itemVar = $"__item{_elementResolver.NextVariableId()}";
        if (outputType is IArrayTypeSymbol { Rank: 1 } outputArray)
        {
            if (capacityExpr is not null)
            {
                var idxVar = $"__i{_elementResolver.NextVariableId()}";
                contents.Add("{");
                contents.Add(
                    $"    {output} = new {BuildArrayAllocationType(outputArray.ElementType, capacityExpr)};"
                );
                contents.Add($"    var {idxVar} = 0;");
                contents.Add($"    foreach (var {itemVar} in {input})");
                contents.Add($"        {output}[{idxVar}++] = {convert(itemVar)};");
                contents.Add("}");
            }
            else
            {
                contents.Add(
                    $"{output} = global::System.Linq.Enumerable.ToArray<"
                        + $"{outputArray.ElementType.GetGlobalFullName(includeNullability: true)}>("
                        + $"global::System.Linq.Enumerable.Select({input}, {itemVar} => {convert(itemVar)}));"
                );
            }
            return true;
        }

        contents.Add("{");
        contents.Add($"    if ({output} is null) {output} = {creation}; else {output}.Clear();");
        contents.Add($"    foreach (var {itemVar} in {input})");
        contents.Add($"        {output}.Add({convert(itemVar)});");
        contents.Add("}");
        return true;
    }

    private bool AppendMutableDictionaryMapping(
        List<string> contents,
        string input,
        string output,
        MapMemberInfo inputMember,
        MapMemberInfo outputMember,
        ITypeSymbol inputType,
        ITypeSymbol outputType,
        ITypeSymbol outputKey,
        ITypeSymbol outputValue,
        Func<string, string> convertKey,
        Func<string, string> convertValue
    )
    {
        var capacityExpr = CollectionElementResolver.TryGetKnownCountOrLengthExpression(
            inputType,
            input
        );
        var creation = BuildDictionaryCreationExpression(
            outputType,
            outputKey,
            outputValue,
            capacityExpr
        );
        if (creation is null)
            return false;
        if (
            AppendNullCollectionHandling(contents, input, output, inputMember, outputMember)
            is false
        )
            return true;
        var itemVar = $"__kv{_elementResolver.NextVariableId()}";
        contents.Add("{");
        contents.Add($"    if ({output} is null) {output} = {creation}; else {output}.Clear();");
        contents.Add($"    foreach (var {itemVar} in {input})");
        contents.Add(
            $"        {output}.Add({convertKey($"{itemVar}.Key")}, {convertValue($"{itemVar}.Value")});"
        );
        contents.Add("}");
        return true;
    }

    internal void ReportUnsupportedOutput(
        MapTargetInfo mapTarget,
        MapMemberInfo source,
        MapMemberInfo target
    )
    {
        _context.ClassInfo.Diagnostics.Report(
            Descriptors.TargetMemberTypeIncompatible,
            source.GetSafeLocation(mapTarget.MapTargetLocation),
            target.ToString()
        );
    }

    internal bool AppendNullCollectionHandling(
        List<string> contents,
        string input,
        string output,
        MapMemberInfo inputMember,
        MapMemberInfo outputMember
    )
    {
        var inputNullable = inputMember.Type.IsNullableType();
        var outputNullable = outputMember.Type.IsNullableType();
        if (inputNullable is false)
            return true;
        if (outputNullable is false)
        {
            _context.ClassInfo.Diagnostics.Report(
                Descriptors.NullableCollectionRequiresNullableTarget,
                inputMember.GetSafeLocation(),
                inputMember.LogicalPath,
                outputMember.LogicalPath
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

    internal string? BuildCollectionCreationExpression(
        ITypeSymbol outputType,
        ITypeSymbol outputElement,
        string? capacityExpression = null
    )
    {
        if (
            outputType is INamedTypeSymbol named
            && named.TypeKind != TypeKind.Interface
            && named.IsAbstract is false
        )
        {
            if (
                named.HasAccessibleParameterlessConstructorInContext(
                    _context.ClassInfo.Compilation,
                    _context.ClassInfo.OutputContainerSymbol
                )
                is false
            )
                return null;
            if (capacityExpression is not null && HasIntCapacityConstructor(named))
                return $"new({capacityExpression})";
            return "new()";
        }

        if (outputType is not INamedTypeSymbol interfaceType)
            return null;
        var originalName =
            $"{interfaceType.OriginalDefinition.ContainingNamespace}.{interfaceType.OriginalDefinition.MetadataName}";
        var element = outputElement.GetGlobalFullName(includeNullability: true);
        var listCapacityArg = capacityExpression ?? string.Empty;
        var setCapacityArg =
            capacityExpression is not null && SupportsHashSetCapacityConstructor()
                ? capacityExpression
                : string.Empty;
        return originalName switch
        {
            "System.Collections.Generic.ISet`1" =>
                $"new global::System.Collections.Generic.HashSet<{element}>({setCapacityArg})",
            "System.Collections.Generic.IList`1" or "System.Collections.Generic.ICollection`1" =>
                $"new global::System.Collections.Generic.List<{element}>({listCapacityArg})",
            _ => null,
        };
    }

    internal string? BuildDictionaryCreationExpression(
        ITypeSymbol outputType,
        ITypeSymbol outputKey,
        ITypeSymbol outputValue,
        string? capacityExpression = null
    )
    {
        if (
            outputType is INamedTypeSymbol named
            && named.TypeKind != TypeKind.Interface
            && named.IsAbstract is false
        )
        {
            if (
                named.HasAccessibleParameterlessConstructorInContext(
                    _context.ClassInfo.Compilation,
                    _context.ClassInfo.OutputContainerSymbol
                )
                is false
            )
                return null;
            if (capacityExpression is not null && HasIntCapacityConstructor(named))
                return $"new({capacityExpression})";
            return "new()";
        }
        if (outputType is not INamedTypeSymbol interfaceType)
            return null;
        var originalName =
            $"{interfaceType.OriginalDefinition.ContainingNamespace}.{interfaceType.OriginalDefinition.MetadataName}";
        if (originalName != "System.Collections.Generic.IDictionary`2")
            return null;
        var key = outputKey.GetGlobalFullName(includeNullability: true);
        var value = outputValue.GetGlobalFullName(includeNullability: true);
        var capacityArg = capacityExpression ?? string.Empty;
        return $"new global::System.Collections.Generic.Dictionary<{key}, {value}>({capacityArg})";
    }

    private bool HasIntCapacityConstructor(INamedTypeSymbol typeSymbol)
    {
        var meta =
            $"{typeSymbol.OriginalDefinition.ContainingNamespace}.{typeSymbol.OriginalDefinition.MetadataName}";
        if (
            meta
            is not "System.Collections.Generic.List`1"
                and not "System.Collections.Generic.Dictionary`2"
                and not "System.Collections.Generic.HashSet`1"
        )
            return false;
        return typeSymbol.InstanceConstructors.Any(c =>
            c.Parameters.Length == 1
            && c.Parameters[0].Type.SpecialType == SpecialType.System_Int32
            && _context.ClassInfo.IsSymbolAccessible(c)
        );
    }

    private bool SupportsHashSetCapacityConstructor()
    {
        var hashSetDef = _context.ClassInfo.Compilation.GetTypeByMetadataName(
            "System.Collections.Generic.HashSet`1"
        );
        return hashSetDef is not null
            && hashSetDef.InstanceConstructors.Any(c =>
                c.Parameters.Length == 1
                && c.Parameters[0].Type.SpecialType == SpecialType.System_Int32
                && _context.ClassInfo.IsSymbolAccessible(c)
            );
    }
}
