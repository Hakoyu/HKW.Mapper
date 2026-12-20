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

    internal bool TryMapComplexProperty(
        MapTargetInfo mapTarget,
        MapMemberInfo sourceProperty,
        MapMemberInfo targetProperty,
        MapDirections direction
    )
    {
        var sourceType = ConverterMappingProcessor.UnwrapNullable(sourceProperty.Type);
        var targetType = ConverterMappingProcessor.UnwrapNullable(targetProperty.Type);

        if (
            _immutableProcessor.TryMapImmutableCollectionProperty(
                mapTarget,
                sourceProperty,
                targetProperty,
                sourceType,
                targetType,
                direction
            )
        )
            return true;

        if (
            sourceType is IArrayTypeSymbol { Rank: 1 } sourceArray
            && targetType is IArrayTypeSymbol { Rank: 1 } targetArray
            && sourceArray.ElementType is INamedTypeSymbol sourceArrayElem
            && targetArray.ElementType is INamedTypeSymbol targetArrayElem
        )
        {
            if (
                _elementResolver.TryGetElementMapping(sourceArrayElem, targetArrayElem, out var map)
                is false
            )
                return false;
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
                    mapTarget.MapToMethod.Contents.Add("{");
                    mapTarget.MapToMethod.Contents.Add(
                        $"    {target} = new {targetArrayElem.GetGlobalFullName(includeNullability: true)}[{source}.Length];"
                    );
                    mapTarget.MapToMethod.Contents.Add(
                        $"    for (var i = 0; i < {source}.Length; i++)"
                    );
                    mapTarget.MapToMethod.Contents.Add(
                        $"        {target}[i] = {map.ToTarget!($"{source}[i]")};"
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
                    mapTarget.MapFromMethod.Contents.Add("{");
                    mapTarget.MapFromMethod.Contents.Add(
                        $"    {source} = new {sourceArrayElem.GetGlobalFullName(includeNullability: true)}[{target}.Length];"
                    );
                    mapTarget.MapFromMethod.Contents.Add(
                        $"    for (var i = 0; i < {target}.Length; i++)"
                    );
                    mapTarget.MapFromMethod.Contents.Add(
                        $"        {source}[i] = {map.ToSource!($"{target}[i]")};"
                    );
                    mapTarget.MapFromMethod.Contents.Add("}");
                }
            }
            return true;
        }

        if (
            TryMapDictionaryProperty(
                mapTarget,
                sourceProperty,
                targetProperty,
                sourceType,
                targetType,
                direction
            )
        )
            return true;

        if (
            TryMapCollectionProperty(
                mapTarget,
                sourceProperty,
                targetProperty,
                sourceType,
                targetType,
                direction
            )
        )
            return true;

        return false;
    }

    private bool TryMapCollectionProperty(
        MapTargetInfo mapTarget,
        MapMemberInfo sourceProperty,
        MapMemberInfo targetProperty,
        ITypeSymbol sourceType,
        ITypeSymbol targetType,
        MapDirections direction
    )
    {
        if (
            CollectionElementResolver.TryGetGeneric(
                sourceType,
                TypeFullNames.ICollectionT,
                out var sourceArgs
            )
                is false
            || CollectionElementResolver.TryGetGeneric(
                targetType,
                TypeFullNames.ICollectionT,
                out var targetArgs
            )
                is false
            || sourceArgs[0] is not INamedTypeSymbol sourceElement
            || targetArgs[0] is not INamedTypeSymbol targetElement
            || _elementResolver.TryGetElementMapping(sourceElement, targetElement, out var map)
                is false
        )
            return false;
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
                    sourceType,
                    sourceElement,
                    map.ToSource!
                )
                is false
            )
                ReportUnsupportedOutput(mapTarget, sourceProperty, targetProperty);
        }
        return true;
    }

    private bool TryMapDictionaryProperty(
        MapTargetInfo mapTarget,
        MapMemberInfo sourceProperty,
        MapMemberInfo targetProperty,
        ITypeSymbol sourceType,
        ITypeSymbol targetType,
        MapDirections direction
    )
    {
        if (
            CollectionElementResolver.TryGetGeneric(
                sourceType,
                TypeFullNames.IDictionaryT,
                out var sourceArgs
            )
                is false
            || CollectionElementResolver.TryGetGeneric(
                targetType,
                TypeFullNames.IDictionaryT,
                out var targetArgs
            )
                is false
            || sourceArgs[0] is not INamedTypeSymbol sourceKey
            || targetArgs[0] is not INamedTypeSymbol targetKey
            || sourceArgs[1] is not INamedTypeSymbol sourceValue
            || targetArgs[1] is not INamedTypeSymbol targetValue
            || _elementResolver.TryGetElementMapping(sourceKey, targetKey, out var keyMap) is false
            || _elementResolver.TryGetElementMapping(sourceValue, targetValue, out var valueMap)
                is false
        )
            return false;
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
        ITypeSymbol outputType,
        INamedTypeSymbol outputElement,
        Func<string, string> convert
    )
    {
        var creation = BuildCollectionCreationExpression(outputType, outputElement);
        if (creation is null && outputType is not IArrayTypeSymbol { Rank: 1 })
            return false;
        if (
            AppendNullCollectionHandling(contents, input, output, inputMember, outputMember)
            is false
        )
            return true;

        if (outputType is IArrayTypeSymbol { Rank: 1 } outputArray)
        {
            contents.Add(
                $"{output} = global::System.Linq.Enumerable.ToArray<"
                    + $"{outputArray.ElementType.GetGlobalFullName(includeNullability: true)}>("
                    + $"global::System.Linq.Enumerable.Select({input}, item => {convert("item")}));"
            );
            return true;
        }

        contents.Add("{");
        contents.Add($"    if ({output} is null) {output} = {creation}; else {output}.Clear();");
        contents.Add($"    foreach (var item in {input})");
        contents.Add($"        {output}.Add({convert("item")});");
        contents.Add("}");
        return true;
    }

    private bool AppendMutableDictionaryMapping(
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
            return false;
        if (
            AppendNullCollectionHandling(contents, input, output, inputMember, outputMember)
            is false
        )
            return true;
        contents.Add("{");
        contents.Add($"    if ({output} is null) {output} = {creation}; else {output}.Clear();");
        contents.Add($"    foreach (var item in {input})");
        contents.Add(
            $"        {output}.Add({convertKey("item.Key")}, {convertValue("item.Value")});"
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
        var inputNullable = ConverterMappingProcessor.IsNullable(inputMember.Type);
        var outputNullable = ConverterMappingProcessor.IsNullable(outputMember.Type);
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
        INamedTypeSymbol outputElement
    )
    {
        if (
            outputType is INamedTypeSymbol named
            && named.TypeKind != TypeKind.Interface
            && named.IsAbstract is false
        )
        {
            return named.IsInstantiableWithParameterlessConstructor(_context.ClassInfo.Compilation)
                ? "new()"
                : null;
        }

        if (outputType is not INamedTypeSymbol interfaceType)
            return null;
        var originalName =
            $"{interfaceType.OriginalDefinition.ContainingNamespace}.{interfaceType.OriginalDefinition.MetadataName}";
        var element = outputElement.GetGlobalFullName(includeNullability: true);
        return originalName switch
        {
            "System.Collections.Generic.ISet`1" =>
                $"new global::System.Collections.Generic.HashSet<{element}>()",
            "System.Collections.Generic.IList`1" or "System.Collections.Generic.ICollection`1" =>
                $"new global::System.Collections.Generic.List<{element}>()",
            _ => null,
        };
    }

    internal string? BuildDictionaryCreationExpression(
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
        {
            return named.IsInstantiableWithParameterlessConstructor(_context.ClassInfo.Compilation)
                ? "new()"
                : null;
        }
        if (outputType is not INamedTypeSymbol interfaceType)
            return null;
        var originalName =
            $"{interfaceType.OriginalDefinition.ContainingNamespace}.{interfaceType.OriginalDefinition.MetadataName}";
        if (originalName != "System.Collections.Generic.IDictionary`2")
            return null;
        var key = outputKey.GetGlobalFullName(includeNullability: true);
        var value = outputValue.GetGlobalFullName(includeNullability: true);
        return $"new global::System.Collections.Generic.Dictionary<{key}, {value}>()";
    }
}
