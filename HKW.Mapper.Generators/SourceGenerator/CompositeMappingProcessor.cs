using System;
using System.Collections.Generic;
using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;

namespace HKW.Mapper.SourceGenerator;

internal sealed class CompositeMappingProcessor
{
    private readonly MapperGenerationContext _context;
    private readonly MappingActionBuilder _actions;
    private readonly ConverterMappingProcessor _converters;
    private readonly MemberPathResolver _resolver;

    internal CompositeMappingProcessor(
        MapperGenerationContext context,
        MappingActionBuilder actions,
        ConverterMappingProcessor converters,
        MemberPathResolver resolver
    )
    {
        _context = context;
        _actions = actions;
        _converters = converters;
        _resolver = resolver;
    }

    internal bool TryUseConfigCompositeMemberConverter(
        MapTargetInfo mapTarget,
        MapMemberInfo propertySymbol,
        AttributeInfo? attributeInfo,
        AttributeData? attributeData
    )
    {
        if (
            mapTarget.ConfigInfo?.CompositeConverters.TryGetValue(propertySymbol.Name, out var data)
            is not true
        )
            return false;

        if (_context.ClassInfo.IsSymbolAccessible(data.Property) is false)
        {
            _context.ClassInfo.Diagnostics.Report(
                Descriptors.MapConfigActionMethodInaccessible,
                data.Property.GetSafeLocation(mapTarget.MapTargetLocation)
            );
            return true;
        }

        var direction = _actions.GetEffectiveDirection(
            mapTarget,
            attributeInfo,
            attributeData,
            "Direction"
        );
        if (direction == 0)
            return true;

        var sourceProperty = propertySymbol;
        if (attributeInfo?.TryGetParam<string>("SourcePath", out var sourcePath) is true)
        {
            sourceProperty = _resolver.ResolveSourcePath(
                mapTarget,
                propertySymbol,
                sourcePath,
                direction
            );
            if (sourceProperty is null)
                return true;
        }

        var converterType = (INamedTypeSymbol)data.Property.Type;
        var isTypedArgs = converterType.TypeArguments.Length == 4;
        var location = data.Property.GetSafeLocation(mapTarget.MapTargetLocation);
        if (isTypedArgs)
        {
            if (
                _converters.AreConverterTypesCompatible(
                    converterType.TypeArguments[0],
                    mapTarget.SourceType
                )
                    is false
                || _converters.AreConverterTypesCompatible(
                    converterType.TypeArguments[1],
                    mapTarget.TargetType
                )
                    is false
            )
            {
                _context.ClassInfo.Diagnostics.Report(
                    Descriptors.ConverterGenericTypeMismatch,
                    location,
                    converterType.TypeArguments[0].GetName(),
                    converterType.TypeArguments[1].GetName(),
                    mapTarget.SourceType.GetName(),
                    mapTarget.TargetType.GetName()
                );
                return true;
            }
        }

        var converterSourceType = isTypedArgs
            ? converterType.TypeArguments[2]
            : converterType.TypeArguments[0];
        var rawTupleArg = isTypedArgs
            ? converterType.TypeArguments[3]
            : converterType.TypeArguments[1];
        if (
            _converters.AreConverterTypesCompatible(converterSourceType, sourceProperty.Type)
            is false
        )
        {
            _context.ClassInfo.Diagnostics.Report(
                Descriptors.CompositeSourceTypeMismatch,
                location,
                converterSourceType.GetName(),
                sourceProperty.Type.GetName()
            );
            return true;
        }
        if (rawTupleArg is not INamedTypeSymbol tupleType || tupleType.IsTupleType is false)
        {
            _context.ClassInfo.Diagnostics.Report(
                Descriptors.CompositeConverterRequiresTuple,
                location,
                converterType.GetName()
            );
            return true;
        }

        var receiver = data.Property.IsStatic
            ? data.Property.ContainingType.GetGlobalFullName(includeNullability: false)
            : MapConfigInfo.ConfigName;
        GenerateCompositeMapping(
            mapTarget,
            sourceProperty,
            propertySymbol,
            converterSourceType,
            data.TargetNames,
            tupleType,
            $"{receiver}.{data.Property.Name.EscapeIdentifier()}",
            location,
            direction,
            attributeInfo,
            isTypedArgs ? (converterType.TypeArguments[0], converterType.TypeArguments[1]) : null
        );
        return true;
    }

    private void GenerateCompositeMapping(
        MapTargetInfo mapTarget,
        MapMemberInfo propertySymbol,
        MapMemberInfo actionProperty,
        ITypeSymbol converterSourceType,
        string[] targetPropertyNames,
        INamedTypeSymbol tupleType,
        string converterExpression,
        Location location,
        MapDirections direction,
        AttributeInfo? attributeInfo,
        (ITypeSymbol SourceHostType, ITypeSymbol TargetHostType)? typedHostTypes = null
    )
    {
        var tupleElements = tupleType.TupleElements;
        if (tupleElements.Length != targetPropertyNames.Length)
        {
            _context.ClassInfo.Diagnostics.Report(
                Descriptors.CompositeTargetMemberCountMismatch,
                location,
                targetPropertyNames.Length,
                tupleElements.Length
            );
            return;
        }

        var targetProperties = new List<MapMemberInfo>(targetPropertyNames.Length);
        for (var i = 0; i < targetPropertyNames.Length; i++)
        {
            var targetProperty = _resolver.GetTargetProperty(
                mapTarget,
                propertySymbol,
                targetPropertyNames[i],
                direction
            );
            if (targetProperty is null)
                return;
            if (
                _converters.AreConverterTypesCompatible(tupleElements[i].Type, targetProperty.Type)
                is false
            )
            {
                _context.ClassInfo.Diagnostics.Report(
                    Descriptors.CompositeTargetMemberTypeMismatch,
                    location,
                    targetProperty.Name,
                    targetProperty.Type.GetName(),
                    i + 1,
                    tupleElements[i].Type.GetName()
                );
                return;
            }
            targetProperties.Add(targetProperty);
        }

        var mapToCondition = MemberConditionBuilder.GetCondition(attributeInfo, "MapToCondition");
        var mapFromCondition = MemberConditionBuilder.GetCondition(
            attributeInfo,
            "MapFromCondition"
        );
        if (mapToCondition is not MapMemberCondition.None && direction.HasFlag(MapDirections.To))
        {
            var unsupportedTargets = targetProperties
                .Where(x => x.IsInitOnly || x.IsRequired)
                .ToArray();
            if (unsupportedTargets.Length > 0)
            {
                foreach (var targetProperty in unsupportedTargets)
                {
                    _context.ClassInfo.Diagnostics.Report(
                        Descriptors.ConditionalTargetMemberCannotBeInitialized,
                        location,
                        targetProperty.LogicalPath
                    );
                }
                direction &= ~MapDirections.To;
            }
        }
        if (direction == 0)
            return;
        if (
            _actions.TryReserveTargetProperties(
                mapTarget,
                propertySymbol,
                targetProperties,
                direction
            )
            is false
        )
            return;

        var mapToContentStart = mapTarget.MapToMethod.Contents.Count;
        var mapFromContentStart = mapTarget.MapFromMethod.Contents.Count;
        _actions.AddBeforePropertyAction(mapTarget, actionProperty);
        var mapToBodyStart = mapTarget.MapToMethod.Contents.Count;
        var mapFromBodyStart = mapTarget.MapFromMethod.Contents.Count;
        var sourceValue = _converters.ConvertExpression(
            $"{MapTargetInfo.SourceParamName}.{propertySymbol.EscapedAccessPath}",
            propertySymbol.Type,
            converterSourceType
        );
        var targetPropertyNamesField = _context.ClassInfo.AddCompositeTargetNamesField(
            targetProperties.Select(x => x.Name).ToArray()
        );
        string convertArgs;
        if (typedHostTypes.HasValue)
        {
            var srcHostName = typedHostTypes.Value.SourceHostType.GetGlobalFullName();
            var dstHostName = typedHostTypes.Value.TargetHostType.GetGlobalFullName();
            var srcHostExpr = _converters.ConvertExpression(
                MapTargetInfo.SourceParamName,
                mapTarget.SourceType,
                typedHostTypes.Value.SourceHostType
            );
            var dstHostExpr = _converters.ConvertExpression(
                MapTargetInfo.TargetParamName,
                mapTarget.TargetType,
                typedHostTypes.Value.TargetHostType
            );
            convertArgs =
                $"new global::HKW.Mapper.MapCompositeConvertArgs<{srcHostName}, {dstHostName}>({srcHostExpr}, {dstHostExpr}, \"{propertySymbol.LogicalPath}\", {targetPropertyNamesField})";
        }
        else
        {
            convertArgs =
                $"new global::HKW.Mapper.MapCompositeConvertArgs({MapTargetInfo.SourceParamName}, {MapTargetInfo.TargetParamName}, \"{propertySymbol.LogicalPath}\", {targetPropertyNamesField})";
        }
        var needsInnerScope = mapToCondition is MapMemberCondition.None;
        if (needsInnerScope)
            mapTarget.MapToMethod.Contents.Add("{");
        var indent = needsInnerScope ? "    " : string.Empty;
        mapTarget.MapToMethod.Contents.Add(
            $"{indent}var result = {converterExpression}.Convert({sourceValue}, {convertArgs});"
        );
        for (var i = 0; i < targetProperties.Count; i++)
        {
            var targetProperty = targetProperties[i];
            var convertedValue = _converters.ConvertExpression(
                $"result.Item{i + 1}",
                tupleElements[i].Type,
                targetProperty.Type
            );
            mapTarget.MapToMethod.Contents.Add(
                $"{indent}{MapTargetInfo.TargetParamName}.{targetProperty.EscapedName} = {convertedValue};"
            );
        }
        if (needsInnerScope)
            mapTarget.MapToMethod.Contents.Add("}");

        var targetValues = string.Join(
            ", ",
            targetProperties.Select(
                (x, i) =>
                    _converters.ConvertExpression(
                        $"{MapTargetInfo.TargetParamName}.{x.EscapedName}",
                        x.Type,
                        tupleElements[i].Type
                    )
            )
        );
        var convertedSourceValue =
            $"{converterExpression}.ConvertBack(({targetValues}), {convertArgs})";
        mapTarget.MapFromMethod.Contents.Add(
            $"{MapTargetInfo.SourceParamName}.{propertySymbol.EscapedAccessPath} = {_converters.ConvertExpression(convertedSourceValue, converterSourceType, propertySymbol.Type)};"
        );
        _actions.TryReplaceCompositePropertyAction(
            mapTarget,
            actionProperty,
            mapToBodyStart,
            mapFromBodyStart
        );
        _actions.AddAfterPropertyAction(mapTarget, actionProperty);
        MemberConditionBuilder.WrapMapping(
            mapTarget.MapToMethod.Contents,
            mapToContentStart,
            mapToCondition,
            propertySymbol,
            targetProperties
        );
        MemberConditionBuilder.WrapMapping(
            mapTarget.MapFromMethod.Contents,
            mapFromContentStart,
            mapFromCondition,
            propertySymbol,
            targetProperties
        );
        if (direction.HasFlag(MapDirections.To) && targetProperties.Any(x => x.IsInitOnly))
        {
            mapTarget.MapToMethod.Contents.RemoveRange(
                mapToContentStart,
                mapTarget.MapToMethod.Contents.Count - mapToContentStart
            );
            foreach (var targetProperty in targetProperties.Where(x => x.IsInitOnly))
            {
                _context.ClassInfo.Diagnostics.Report(
                    Descriptors.InitTargetMemberCannotBeCreated,
                    location,
                    targetProperty.LogicalPath
                );
            }
        }
        _actions.RemoveInitOnlySourceMapFrom(
            mapTarget,
            propertySymbol,
            direction,
            mapFromContentStart
        );
        _actions.RemoveDisabledDirectionContents(
            mapTarget,
            direction,
            mapToContentStart,
            mapFromContentStart
        );
    }

    internal void MapCompositeProperty(
        MapTargetInfo mapTarget,
        MapMemberInfo propertySymbol,
        AttributeData attribute
    )
    {
        var location = attribute.GetSafeLocation(
            propertySymbol.GetSafeLocation(mapTarget.MapTargetLocation)
        );
        if (attribute.ConstructorArguments[1].Value is not INamedTypeSymbol converterType)
            return;

        var attributeInfo = new AttributeInfo(attribute);
        var direction = _actions.GetEffectiveDirection(
            mapTarget,
            attributeInfo,
            attribute,
            "Direction"
        );
        if (direction == 0)
            return;

        var sourceProperty = propertySymbol;
        if (attributeInfo.TryGetParam<string>("SourcePath", out var sourcePath))
        {
            sourceProperty = _resolver.ResolveSourcePath(
                mapTarget,
                propertySymbol,
                sourcePath,
                direction
            );
            if (sourceProperty is null)
                return;
        }

        var targetPropertyNames = attribute
            .ConstructorArguments[2]
            .Values.Select(x => x.Value as string ?? string.Empty)
            .ToArray();
        if (
            targetPropertyNames.Length < 2
            || targetPropertyNames.Any(string.IsNullOrWhiteSpace)
            || targetPropertyNames.Distinct(StringComparer.Ordinal).Count()
                != targetPropertyNames.Length
        )
        {
            _context.ClassInfo.Diagnostics.Report(
                Descriptors.InvalidCompositeTargetMemberNames,
                location
            );
            return;
        }

        var typedInterface = FindMatchingTypedCompositeInterface(mapTarget, converterType);
        var untypedInterface = converterType.GetInterface(
            TypeFullNames.MapCompositeConverterInterface
        );
        if (typedInterface is null && untypedInterface is null)
        {
            var anyTyped = converterType.GetInterface(
                TypeFullNames.MapTypedCompositeConverterInterface
            );
            if (anyTyped is not null)
            {
                _context.ClassInfo.Diagnostics.Report(
                    Descriptors.ConverterGenericTypeMismatch,
                    location,
                    anyTyped.TypeArguments[0].GetName(),
                    anyTyped.TypeArguments[1].GetName(),
                    mapTarget.SourceType.GetName(),
                    mapTarget.TargetType.GetName()
                );
                return;
            }

            _context.ClassInfo.Diagnostics.Report(
                Descriptors.ConverterDoesNotImplementIMapCompositeConverter,
                location,
                converterType.GetName()
            );
            return;
        }
        if (
            converterType.HasAccessibleParameterlessConstructorInContext(
                _context.ClassInfo.Compilation,
                _context.ClassInfo.OutputContainerSymbol
            )
            is false
        )
        {
            _context.ClassInfo.Diagnostics.Report(
                Descriptors.ConverterNotInstantiable,
                location,
                converterType.GetName()
            );
            return;
        }
        var isTypedArgs = typedInterface is not null;
        var converterSourceType = isTypedArgs
            ? typedInterface!.TypeArguments[2]
            : untypedInterface!.TypeArguments[0];
        var rawTupleArg = isTypedArgs
            ? typedInterface!.TypeArguments[3]
            : untypedInterface!.TypeArguments[1];
        if (
            _converters.AreConverterTypesCompatible(converterSourceType, sourceProperty.Type)
            is false
        )
        {
            _context.ClassInfo.Diagnostics.Report(
                Descriptors.CompositeSourceTypeMismatch,
                location,
                converterSourceType.GetName(),
                sourceProperty.Type.GetName()
            );
            return;
        }
        if (rawTupleArg is not INamedTypeSymbol tupleType || tupleType.IsTupleType is false)
        {
            _context.ClassInfo.Diagnostics.Report(
                Descriptors.CompositeConverterRequiresTuple,
                location,
                converterType.GetName()
            );
            return;
        }

        _context.ClassInfo.AddConverters(converterType, out var fieldName);
        GenerateCompositeMapping(
            mapTarget,
            sourceProperty,
            propertySymbol,
            converterSourceType,
            targetPropertyNames,
            tupleType,
            fieldName,
            location,
            direction,
            attributeInfo,
            isTypedArgs
                ? (typedInterface!.TypeArguments[0], typedInterface!.TypeArguments[1])
                : null
        );
    }

    private INamedTypeSymbol? FindMatchingTypedCompositeInterface(
        MapTargetInfo mapTarget,
        INamedTypeSymbol converterType
    )
    {
        foreach (var iface in converterType.AllInterfaces)
        {
            if (
                iface.OriginalDefinition.GetGlobalFullName(includeNullability: false)
                != TypeFullNames.MapTypedCompositeConverterInterface
            )
                continue;
            if (
                _converters.AreConverterTypesCompatible(
                    iface.TypeArguments[0],
                    mapTarget.SourceType
                )
                && _converters.AreConverterTypesCompatible(
                    iface.TypeArguments[1],
                    mapTarget.TargetType
                )
            )
                return iface;
        }
        return null;
    }
}
