using System;
using System.Collections.Generic;
using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;

namespace HKW.Mapper.SourceGenerator;

internal sealed class MemberMappingProcessor
{
    private readonly MapperGenerationContext _context;
    private readonly MappingActionBuilder _actions;
    private readonly CollectionMappingProcessor _collections;
    private readonly CompositeMappingProcessor _composites;
    private readonly ConverterMappingProcessor _converters;
    private readonly MemberPathResolver _resolver;

    internal MemberMappingProcessor(
        MapperGenerationContext context,
        MappingActionBuilder actions,
        CollectionMappingProcessor collections,
        CompositeMappingProcessor composites,
        ConverterMappingProcessor converters,
        MemberPathResolver resolver
    )
    {
        _context = context;
        _actions = actions;
        _collections = collections;
        _composites = composites;
        _converters = converters;
        _resolver = resolver;
    }

    internal void ParseProperty(MapTargetInfo mapTarget, MapMemberInfo propertySymbol)
    {
        var isField = propertySymbol.IsField;
        var ignoredByList = (
            isField ? mapTarget.IgnoreFields : mapTarget.IgnoreProperties
        ).Contains(propertySymbol.Name);
        var ignoreAttributeName = isField
            ? TypeFullNames.MapIgnoreFieldAttribute
            : TypeFullNames.MapIgnorePropertyAttribute;
        var compositeAttributeName = isField
            ? TypeFullNames.MapCompositeFieldAttribute
            : TypeFullNames.MapCompositePropertyAttribute;
        var memberAttributeName = isField
            ? TypeFullNames.MapFieldAttribute
            : TypeFullNames.MapPropertyAttribute;
        var ignoreAttribute = propertySymbol.Symbol.GetFirstAttribute(ignoreAttributeName);
        var compositeAttributes = propertySymbol
            .Symbol.GetAttributes(compositeAttributeName)
            .ToArray();
        var propertyAttributes = propertySymbol.Symbol.GetAttributes(memberAttributeName).ToArray();
        var targetCompositeAttributes = compositeAttributes
            .Where(attribute =>
                _actions.GetCompositePropertyTargetName(attribute) == mapTarget.TargetName
            )
            .ToArray();
        var matchingAttributes = new List<AttributeData>();
        foreach (var attribute in propertyAttributes)
        {
            var targetName = _actions.GetMapPropertyTargetName(attribute);
            if (mapTarget.TargetName == targetName)
            {
                matchingAttributes.Add(attribute);
            }
            else if (
                ignoreAttribute is null
                && _context.ClassInfo.MapTargets.All(x => x.TargetName != targetName)
            )
            {
                _context.ClassInfo.Diagnostics.Report(
                    Descriptors.MemberMappingTargetNotFound,
                    attribute.GetSafeLocation(
                        propertySymbol.GetSafeLocation(mapTarget.MapTargetLocation)
                    ),
                    targetName
                );
            }
        }

        var memberIgnoreAttribute = matchingAttributes.FirstOrDefault(IsMemberIgnoreAttribute);
        if (ignoreAttribute is not null || ignoredByList || memberIgnoreAttribute is not null)
        {
            TrackIgnoredRequiredTargetMember(mapTarget, propertySymbol, matchingAttributes);
            var hasMappingConflict =
                targetCompositeAttributes.Length > 0
                || matchingAttributes.Any(x => x != memberIgnoreAttribute)
                || memberIgnoreAttribute is not null
                    && HasMappingOptionsBesidesIgnore(memberIgnoreAttribute)
                || HasConfigMapping(mapTarget, propertySymbol);
            if (hasMappingConflict)
            {
                var location = ignoreAttribute?.GetSafeLocation()
                    ?? memberIgnoreAttribute?.GetSafeLocation()
                    ?? GetListIgnoreLocation(mapTarget, propertySymbol);
                if (location == Location.None)
                    location = GetListIgnoreLocation(mapTarget, propertySymbol);
                var conflictKey =
                    $"{mapTarget.TargetName}:{propertySymbol.IsField}:{propertySymbol.Name}";
                if (_context.ReportedIgnoreConflicts.Add(conflictKey))
                {
                    _context.ClassInfo.Diagnostics.Report(
                        Descriptors.MapIgnoreOverridesMappingAttributes,
                        location,
                        propertySymbol.Name,
                        mapTarget.TargetName
                    );
                }
            }
            return;
        }
        if (
            targetCompositeAttributes.Length == 1
            && propertyAttributes.Any(attribute =>
                _actions.GetMapPropertyTargetName(attribute) == mapTarget.TargetName
            )
        )
        {
            _context.ClassInfo.Diagnostics.Report(
                Descriptors.CompositeMappingOverridesRegularMapping,
                targetCompositeAttributes[0]
                    .GetSafeLocation(propertySymbol.GetSafeLocation(mapTarget.MapTargetLocation))
            );
        }
        if (
            _composites.TryUseConfigCompositeMemberConverter(
                mapTarget,
                propertySymbol,
                targetCompositeAttributes.Length == 1
                    ? new AttributeInfo(targetCompositeAttributes[0])
                    : null,
                targetCompositeAttributes.Length == 1 ? targetCompositeAttributes[0] : null
            )
        )
        {
            foreach (var attribute in compositeAttributes)
            {
                if (_actions.GetCompositePropertyTargetName(attribute) == mapTarget.TargetName)
                    _actions.ReportConfigConverterOverridesAttribute(
                        attribute,
                        propertySymbol.GetSafeLocation(mapTarget.MapTargetLocation)
                    );
            }
            return;
        }
        var matchingCompositeAttributes = _actions.GetMatchingAttributes(
            mapTarget,
            propertySymbol,
            compositeAttributes,
            _actions.GetCompositePropertyTargetName
        );
        if (matchingCompositeAttributes is null)
            return;
        if (matchingCompositeAttributes.Count == 1)
        {
            _composites.MapCompositeProperty(
                mapTarget,
                propertySymbol,
                matchingCompositeAttributes[0]
            );
            return;
        }

        if (matchingAttributes.Count > 1)
        {
            _context.ClassInfo.Diagnostics.Report(
                Descriptors.MemberMappingTargetAmbiguous,
                propertySymbol.GetSafeLocation(mapTarget.MapTargetLocation),
                propertySymbol.Name
            );
            return;
        }
        var attributeData = matchingAttributes.FirstOrDefault();

        var attributeInfo = attributeData is null ? null : new AttributeInfo(attributeData);

        var targetMemberParameter = isField ? "FieldName" : "PropertyName";
        string? configuredTargetName = null;
        var hasExplicitAttributeTargetName =
            attributeInfo?.TryGetParam<string>(targetMemberParameter, out configuredTargetName)
                is true
            && string.IsNullOrWhiteSpace(configuredTargetName) is false;
        var targetPropertyName = hasExplicitAttributeTargetName
            ? configuredTargetName!
            : propertySymbol.Name;
        var hasConfigConverter = false;
        if (
            mapTarget.ConfigInfo?.Converters.TryGetValue(propertySymbol.Name, out var configData)
            is true
        )
        {
            targetPropertyName = configData.TargetName;
            hasConfigConverter = true;
        }

        var direction = _actions.GetEffectiveDirection(
            mapTarget,
            attributeInfo,
            attributeData,
            "Direction"
        );
        if (direction == 0)
            return;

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
                return;
        }
        var hasAttributeConverter =
            attributeInfo?.TryGetParam<INamedTypeSymbol>(
                "ConverterType",
                out var attributeConverterType
            )
                is true
            && attributeConverterType is not null;
        var hasAttributeMapType =
            attributeInfo?.TryGetParam<MapPropertyType>("MapType", out var configuredMapType)
                is true
            && configuredMapType != MapPropertyType.None;

        var targetProperty = _resolver.GetTargetProperty(
            mapTarget,
            sourceProperty,
            targetPropertyName!,
            direction,
            allowPath: true
        );
        if (targetProperty is null)
            return;

        var mapToCondition = MemberConditionBuilder.GetCondition(attributeInfo, "MapToCondition");
        var mapFromCondition = MemberConditionBuilder.GetCondition(
            attributeInfo,
            "MapFromCondition"
        );
        if (
            mapToCondition is not MapMemberCondition.None
            && direction.HasFlag(MapDirections.To)
            && (targetProperty.IsInitOnly || targetProperty.IsRequired)
        )
        {
            var location = attributeData.GetSafeLocation(
                propertySymbol.GetSafeLocation(mapTarget.MapTargetLocation)
            );
            _context.ClassInfo.Diagnostics.Report(
                Descriptors.ConditionalTargetMemberCannotBeInitialized,
                location,
                targetProperty.LogicalPath
            );
            direction &= ~MapDirections.To;
        }
        if (direction == 0)
            return;
        if (
            hasConfigConverter is false
            && hasAttributeConverter is false
            && _actions.TryReserveTargetProperties(
                mapTarget,
                sourceProperty,
                [targetProperty],
                direction
            )
                is false
        )
            return;
        var mapToContentStart = mapTarget.MapToMethod.Contents.Count;
        var mapFromContentStart = mapTarget.MapFromMethod.Contents.Count;
        _actions.AddBeforePropertyAction(mapTarget, propertySymbol);
        var mapToBodyStart = mapTarget.MapToMethod.Contents.Count;
        var mapFromBodyStart = mapTarget.MapFromMethod.Contents.Count;
        if (
            _converters.TryUseConfigMemberConverter(
                mapTarget,
                propertySymbol,
                sourceProperty,
                targetProperty
            )
        )
        {
            if (
                attributeData is not null
                && (hasAttributeConverter || hasExplicitAttributeTargetName || hasAttributeMapType)
            )
                _actions.ReportConfigConverterOverridesAttribute(
                    attributeData,
                    propertySymbol.GetSafeLocation(mapTarget.MapTargetLocation)
                );
        }
        else if (
            _converters.TryUsePropertyConverter(
                mapTarget,
                sourceProperty,
                attributeInfo,
                targetProperty
            )
            is false
        )
        {
            MapProperty(mapTarget, sourceProperty, attributeInfo, targetProperty, direction);
        }
        _actions.TryReplacePropertyAction(
            mapTarget,
            propertySymbol,
            mapToBodyStart,
            mapFromBodyStart
        );
        _actions.AddAfterPropertyAction(mapTarget, propertySymbol);
        MemberConditionBuilder.WrapMapping(
            mapTarget.MapToMethod.Contents,
            mapToContentStart,
            mapToCondition,
            sourceProperty,
            [targetProperty]
        );
        MemberConditionBuilder.WrapMapping(
            mapTarget.MapFromMethod.Contents,
            mapFromContentStart,
            mapFromCondition,
            sourceProperty,
            [targetProperty]
        );
        if (direction.HasFlag(MapDirections.To))
        {
            _actions.MoveInitOnlyTargetAssignmentToCreation(
                mapTarget,
                targetProperty,
                propertySymbol,
                mapToContentStart,
                _actions.HasToLifecycleActions(mapTarget, propertySymbol)
            );
        }
        _actions.RemoveInitOnlySourceMapFrom(
            mapTarget,
            sourceProperty,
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

    private void MapProperty(
        MapTargetInfo mapTarget,
        MapMemberInfo propertySymbol,
        AttributeInfo? attributeInfo,
        MapMemberInfo targetProperty,
        MapDirections direction
    )
    {
        if (attributeInfo?.TryGetParam<MapPropertyType>("MapType", out var mapType) is not true)
            mapType = default;

        if (mapType is MapPropertyType.ConstructFromSelf)
        {
            mapTarget.MapToMethod.Contents.Add(
                $"{MapTargetInfo.TargetParamName}.{targetProperty.EscapedAccessPath} = new({MapTargetInfo.SourceParamName}.{propertySymbol.EscapedAccessPath});"
            );
            mapTarget.MapFromMethod.Contents.Add(
                $"{MapTargetInfo.SourceParamName}.{propertySymbol.EscapedAccessPath} = new({MapTargetInfo.TargetParamName}.{targetProperty.EscapedAccessPath});"
            );
            return;
        }

        if (mapType is MapPropertyType.Nested)
        {
            MapExplicitNestedProperty(mapTarget, propertySymbol, targetProperty, direction);
            return;
        }

        if (
            _collections.TryMapComplexProperty(
                mapTarget,
                propertySymbol,
                targetProperty,
                direction,
                out var reportedCollectionDiagnostic
            )
        )
            return;
        if (reportedCollectionDiagnostic)
            return;

        var sourceType = propertySymbol.Type.UnwrapNullable();
        var targetType = targetProperty.Type.UnwrapNullable();
        if (
            EnumMappingProcessor.AreDistinctEnums(
                sourceType,
                targetType,
                out var sourceEnum,
                out var targetEnum
            )
        )
        {
            if (EnumMappingProcessor.HaveIdenticalDefinitions(sourceEnum, targetEnum) is false)
            {
                _context.ClassInfo.Diagnostics.Report(
                    Descriptors.EnumDefinitionMismatch,
                    propertySymbol.GetSafeLocation(mapTarget.MapTargetLocation),
                    sourceEnum.GetName(),
                    targetEnum.GetName()
                );
                return;
            }

            var sourceExpr = $"{MapTargetInfo.SourceParamName}.{propertySymbol.EscapedAccessPath}";
            var targetExpr = $"{MapTargetInfo.TargetParamName}.{targetProperty.EscapedAccessPath}";
            mapTarget.MapToMethod.Contents.Add(
                $"{targetExpr} = {EnumMappingProcessor.BuildEnumCastExpression(sourceExpr, propertySymbol.Type, targetProperty.Type, targetEnum)};"
            );
            mapTarget.MapFromMethod.Contents.Add(
                $"{sourceExpr} = {EnumMappingProcessor.BuildEnumCastExpression(targetExpr, targetProperty.Type, propertySymbol.Type, sourceEnum)};"
            );
            return;
        }

        var typesMatchDirectly = propertySymbol.Type.SymbolEquals(targetProperty.Type);
        if (typesMatchDirectly is false && sourceType.SymbolEquals(targetType) is false)
        {
            // 如果当前属性类型与目标属性类型不一样, 则异常
            _context.ClassInfo.Diagnostics.Report(
                Descriptors.TargetMemberTypeIncompatible,
                propertySymbol.GetSafeLocation(mapTarget.MapTargetLocation),
                targetProperty.ToString()
            );
            return;
        }

        var source = $"{MapTargetInfo.SourceParamName}.{propertySymbol.EscapedAccessPath}";
        var target = $"{MapTargetInfo.TargetParamName}.{targetProperty.EscapedAccessPath}";
        var sourceNullable = propertySymbol.Type.IsNullableType();
        var targetNullable = targetProperty.Type.IsNullableType();

        if (sourceType.SpecialType != SpecialType.System_String)
        {
            if (sourceType.HasInterface(TypeFullNames.ICloneable))
            {
                // 如果实现了 ICloneable, 则克隆
                var toClone = BuildCloneExpression(
                    source,
                    propertySymbol.Type,
                    targetProperty.Type,
                    sourceNullable,
                    targetNullable
                );
                var fromClone = BuildCloneExpression(
                    target,
                    targetProperty.Type,
                    propertySymbol.Type,
                    targetNullable,
                    sourceNullable
                );
                mapTarget.MapToMethod.Contents.Add($"{target} = {toClone};");
                mapTarget.MapFromMethod.Contents.Add($"{source} = {fromClone};");
                return;
            }
            if (sourceType.IsReferenceType && mapType is not MapPropertyType.Reference)
            {
                // 如果是引用类型, 则错误
                _context.ClassInfo.Diagnostics.Report(
                    Descriptors.SourceMemberIsReferenceType,
                    propertySymbol.GetSafeLocation(mapTarget.MapTargetLocation),
                    $"{mapTarget.SourceType.Name}.{propertySymbol.Name}"
                );
                return;
            }
        }

        var toExpression =
            sourceNullable && targetNullable is false ? $"{source} ?? default!" : source;
        var fromExpression =
            targetNullable && sourceNullable is false ? $"{target} ?? default!" : target;
        mapTarget.MapToMethod.Contents.Add($"{target} = {toExpression};");
        mapTarget.MapFromMethod.Contents.Add($"{source} = {fromExpression};");
    }

    private void MapExplicitNestedProperty(
        MapTargetInfo mapTarget,
        MapMemberInfo sourceProperty,
        MapMemberInfo targetProperty,
        MapDirections direction
    )
    {
        var diagLocation = sourceProperty.GetSafeLocation(mapTarget.MapTargetLocation);
        var unwrappedSource = sourceProperty.Type.UnwrapNullable();
        var unwrappedTarget = targetProperty.Type.UnwrapNullable();

        if (
            unwrappedSource is not INamedTypeSymbol namedSource
            || unwrappedTarget is not INamedTypeSymbol namedTarget
            || namedSource.SpecialType != SpecialType.None
            || namedTarget.SpecialType != SpecialType.None
            || _collections.ElementResolver.TryFindNestedTarget(
                namedSource,
                namedTarget,
                out var nested
            )
                is false
        )
        {
            _context.ClassInfo.Diagnostics.Report(
                Descriptors.NestedMappingNotFoundOrIncompatible,
                diagLocation,
                sourceProperty.LogicalPath,
                unwrappedSource.GetName(),
                unwrappedTarget.GetName(),
                "no declared [MapTarget] or [MapSource] mapping was found"
            );
            return;
        }

        var sourceExpr = $"{MapTargetInfo.SourceParamName}.{sourceProperty.EscapedAccessPath}";
        var targetExpr = $"{MapTargetInfo.TargetParamName}.{targetProperty.EscapedAccessPath}";
        var sourceNullable = sourceProperty.Type.IsNullableType();
        var targetNullable = targetProperty.Type.IsNullableType();
        var targetTypeName = namedTarget.GetGlobalFullName(includeNullability: false);
        var sourceTypeName = namedSource.GetGlobalFullName(includeNullability: false);

        if (direction.HasFlag(MapDirections.To))
        {
            if (nested.Direction.HasFlag(MapDirections.To) is false)
            {
                _context.ClassInfo.Diagnostics.Report(
                    Descriptors.NestedMappingNotFoundOrIncompatible,
                    diagLocation,
                    sourceProperty.LogicalPath,
                    namedSource.GetName(),
                    namedTarget.GetName(),
                    "nested mapping does not support MapDirections.To"
                );
                return;
            }
            if (nested.IsAsyncTo && mapTarget.MapToMethod.IsAsync is false)
            {
                _context.ClassInfo.Diagnostics.Report(
                    Descriptors.NestedMappingNotFoundOrIncompatible,
                    diagLocation,
                    sourceProperty.LogicalPath,
                    namedSource.GetName(),
                    namedTarget.GetName(),
                    "nested MapTo is asynchronous while the enclosing MapTo is synchronous"
                );
                return;
            }
            if (nested.HasAccessibleParameterlessTargetCtor is false)
            {
                _context.ClassInfo.Diagnostics.Report(
                    Descriptors.NestedMappingNotFoundOrIncompatible,
                    diagLocation,
                    sourceProperty.LogicalPath,
                    namedSource.GetName(),
                    namedTarget.GetName(),
                    "nested target type does not have an accessible parameterless creation path"
                );
                return;
            }
            if (sourceNullable && targetNullable is false && namedTarget.IsReferenceType)
            {
                _context.ClassInfo.Diagnostics.Report(
                    Descriptors.NestedMappingNotFoundOrIncompatible,
                    diagLocation,
                    sourceProperty.LogicalPath,
                    sourceProperty.Type.GetName(),
                    targetProperty.Type.GetName(),
                    "nullable source object cannot map to a non-nullable reference target"
                );
                return;
            }

            var awaitPrefix = nested.IsAsyncTo ? "await " : string.Empty;
            var srcArg =
                namedSource.IsValueType && sourceNullable ? $"{sourceExpr}.Value" : sourceExpr;
            string dstArg;
            if (targetProperty.IsInitOnly || targetProperty.IsRequired)
            {
                dstArg = namedTarget.IsValueType
                    ? $"default({targetTypeName}?)"
                    : $"({targetTypeName}?)null";
            }
            else if (namedTarget.IsValueType)
            {
                dstArg = targetNullable ? targetExpr : $"({targetTypeName}?){targetExpr}";
            }
            else
            {
                dstArg = targetExpr;
            }

            var callExpr =
                $"{awaitPrefix}{nested.ExtensionClassFullName}.{nested.MapToName}({srcArg}, {dstArg})";
            string toRhs;
            if (sourceNullable)
            {
                var fallback = targetNullable
                    ? $"({targetProperty.Type.GetGlobalFullName()})null"
                    : "default";
                toRhs = $"{sourceExpr} is null ? {fallback} : {callExpr}";
            }
            else
            {
                toRhs = callExpr;
            }
            mapTarget.MapToMethod.Contents.Add($"{targetExpr} = {toRhs};");
        }

        if (direction.HasFlag(MapDirections.From))
        {
            if (nested.Direction.HasFlag(MapDirections.From) is false)
            {
                _context.ClassInfo.Diagnostics.Report(
                    Descriptors.NestedMappingNotFoundOrIncompatible,
                    diagLocation,
                    sourceProperty.LogicalPath,
                    namedSource.GetName(),
                    namedTarget.GetName(),
                    "nested mapping does not support MapDirections.From"
                );
                return;
            }
            if (nested.IsAsyncFrom && mapTarget.MapFromMethod.IsAsync is false)
            {
                _context.ClassInfo.Diagnostics.Report(
                    Descriptors.NestedMappingNotFoundOrIncompatible,
                    diagLocation,
                    sourceProperty.LogicalPath,
                    namedSource.GetName(),
                    namedTarget.GetName(),
                    "nested MapFrom is asynchronous while the enclosing MapFrom is synchronous"
                );
                return;
            }
            var canCreateSource = namedSource.HasAccessibleParameterlessConstructorInContext(
                _context.ClassInfo.Compilation,
                _context.ClassInfo.OutputContainerSymbol
            );
            if (canCreateSource is false)
            {
                _context.ClassInfo.Diagnostics.Report(
                    Descriptors.NestedMappingNotFoundOrIncompatible,
                    diagLocation,
                    sourceProperty.LogicalPath,
                    namedSource.GetName(),
                    namedTarget.GetName(),
                    "nested source type does not have an accessible parameterless constructor for MapFrom"
                );
                return;
            }
            if (targetNullable && sourceNullable is false && namedSource.IsReferenceType)
            {
                _context.ClassInfo.Diagnostics.Report(
                    Descriptors.NestedMappingNotFoundOrIncompatible,
                    diagLocation,
                    sourceProperty.LogicalPath,
                    sourceProperty.Type.GetName(),
                    targetProperty.Type.GetName(),
                    "nullable target object cannot map back to a non-nullable reference source"
                );
                return;
            }

            var awaitPrefix = nested.IsAsyncFrom ? "await " : string.Empty;
            var dstVal =
                namedTarget.IsValueType && targetNullable ? $"{targetExpr}.Value" : targetExpr;
            if (namedSource.IsValueType)
            {
                var tmpVar = $"__nested{_collections.ElementResolver.NextVariableId()}";
                if (targetNullable)
                {
                    var fallback = sourceNullable ? $"({sourceTypeName}?)null" : "default";
                    mapTarget.MapFromMethod.Contents.Add($"if ({targetExpr} is null)");
                    mapTarget.MapFromMethod.Contents.Add($"    {sourceExpr} = {fallback};");
                    mapTarget.MapFromMethod.Contents.Add("else");
                }
                mapTarget.MapFromMethod.Contents.Add("{");
                var initTmp = sourceNullable
                    ? $"{sourceExpr} ?? new {sourceTypeName}()"
                    : sourceExpr;
                mapTarget.MapFromMethod.Contents.Add($"    var {tmpVar} = {initTmp};");
                mapTarget.MapFromMethod.Contents.Add(
                    $"    {awaitPrefix}{nested.ExtensionClassFullName}.{nested.MapFromName}(ref {tmpVar}, {dstVal});"
                );
                mapTarget.MapFromMethod.Contents.Add($"    {sourceExpr} = {tmpVar};");
                mapTarget.MapFromMethod.Contents.Add("}");
            }
            else
            {
                var callExpr =
                    $"{awaitPrefix}{nested.ExtensionClassFullName}.{nested.MapFromName}({sourceExpr} ?? new {sourceTypeName}(), {dstVal})";
                var fromRhs = targetNullable
                    ? $"{targetExpr} is null ? null : {callExpr}"
                    : callExpr;
                mapTarget.MapFromMethod.Contents.Add($"{sourceExpr} = {fromRhs};");
            }
        }
    }

    private static string BuildCloneExpression(
        string sourceExpression,
        ITypeSymbol sourceMemberType,
        ITypeSymbol targetMemberType,
        bool sourceNullable,
        bool targetNullable
    )
    {
        var unwrappedTypeName = targetMemberType
            .UnwrapNullable()
            .GetGlobalFullName(includeNullability: false);
        if (sourceMemberType.IsValueType && sourceNullable is false)
        {
            return $"({unwrappedTypeName}){sourceExpression}.{nameof(ICloneable.Clone)}()";
        }
        if (sourceNullable)
        {
            var value = sourceMemberType.IsValueType
                ? $"{sourceExpression}.Value"
                : sourceExpression;
            var fallback = targetNullable ? "null" : "default!";
            return $"{sourceExpression} is null ? {fallback} : ({unwrappedTypeName}){value}.{nameof(ICloneable.Clone)}()";
        }
        return $"({targetMemberType.GetGlobalFullName()}){sourceExpression}?.{nameof(ICloneable.Clone)}()!";
    }

    private static Location GetListIgnoreLocation(
        MapTargetInfo mapTarget,
        MapMemberInfo sourceMember
    )
    {
        if (mapTarget.ConfigInfo is null)
            return mapTarget.MapTargetLocation;
        var configIgnores = sourceMember.IsField
            ? mapTarget.ConfigInfo.IgnoreFields
            : mapTarget.ConfigInfo.IgnoreProperties;
        if (configIgnores.Contains(sourceMember.Name) is false)
            return mapTarget.MapTargetLocation;
        var location = sourceMember.IsField
            ? mapTarget.ConfigInfo.IgnoreFieldsLocation
            : mapTarget.ConfigInfo.IgnorePropertiesLocation;
        return location == Location.None ? mapTarget.MapTargetLocation : location;
    }

    private static bool IsMemberIgnoreAttribute(AttributeData attribute) =>
        attribute.NamedArguments.Any(x => x.Key == "Ignore" && x.Value.Value is true);

    private static bool HasMappingOptionsBesidesIgnore(AttributeData attribute) =>
        attribute.ConstructorArguments.Length > 1
        || attribute.NamedArguments.Any(x => x.Key != "Ignore");

    private static bool HasConfigMapping(MapTargetInfo mapTarget, MapMemberInfo sourceMember)
    {
        if (mapTarget.ConfigInfo is null)
            return false;
        return mapTarget.ConfigInfo.Converters.ContainsKey(sourceMember.Name)
            || mapTarget.ConfigInfo.CompositeConverters.ContainsKey(sourceMember.Name);
    }

    private static void TrackIgnoredRequiredTargetMember(
        MapTargetInfo mapTarget,
        MapMemberInfo sourceMember,
        List<AttributeData> matchingAttributes
    )
    {
        var candidateNames = new HashSet<string>(StringComparer.Ordinal) { sourceMember.Name };
        var targetMemberParameter = sourceMember.IsField ? "FieldName" : "PropertyName";
        foreach (var attribute in matchingAttributes)
        {
            var info = new AttributeInfo(attribute);
            if (
                info.TryGetParam<string>(targetMemberParameter, out var renamedTarget)
                && string.IsNullOrWhiteSpace(renamedTarget) is false
            )
            {
                candidateNames.Add(renamedTarget);
            }
        }

        foreach (var candidateName in candidateNames)
        {
            if (
                mapTarget.MemberByName.TryGetValue(candidateName, out var targetMember)
                && targetMember.IsRequired
            )
            {
                mapTarget.IgnoredRequiredTargetMembers.Add(targetMember.Name);
            }
        }
    }
}
