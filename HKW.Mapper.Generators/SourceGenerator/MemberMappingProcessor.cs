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
        var atts = propertySymbol.GetAttributes();
        var ignoreAttributeName = isField
            ? TypeFullNames.MapIgnoreFieldAttribute
            : TypeFullNames.MapIgnorePropertyAttribute;
        var compositeAttributeName = isField
            ? TypeFullNames.MapCompositeFieldAttribute
            : TypeFullNames.MapCompositePropertyAttribute;
        var memberAttributeName = isField
            ? TypeFullNames.MapFieldAttribute
            : TypeFullNames.MapPropertyAttribute;
        var ignoreAttribute = atts.FirstOrDefault(a =>
            a.AttributeClass!.IsName(ignoreAttributeName)
        );
        var compositeAttributes = atts.Where(a => a.AttributeClass!.IsName(compositeAttributeName))
            .ToArray();
        var propertyAttributes = atts.Where(a => a.AttributeClass!.IsName(memberAttributeName))
            .ToArray();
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
                    : null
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
        if (
            attributeInfo?.TryGetParam<string>(targetMemberParameter, out var targetPropertyName)
            is not true
        )
            targetPropertyName = propertySymbol.Name;
        var hasConfigConverter = false;
        if (
            mapTarget.ConfigInfo?.Converters.TryGetValue(propertySymbol.Name, out var configData)
            is true
        )
        {
            targetPropertyName = configData.TargetName;
            hasConfigConverter = true;
        }

        var direction = hasConfigConverter
            ? mapTarget.Direction
            : _actions.GetEffectiveDirection(mapTarget, attributeInfo, attributeData, "Direction");
        if (direction == 0)
            return;

        var sourceProperty = propertySymbol;
        if (
            hasConfigConverter is false
            && attributeInfo?.TryGetParam<string>("SourcePath", out var sourcePath) is true
        )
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

        var targetProperty = _resolver.GetTargetProperty(
            mapTarget,
            sourceProperty,
            targetPropertyName,
            direction,
            allowPath: true
        );
        if (targetProperty is null)
            return;

        var mapToCondition = hasConfigConverter
            ? MapMemberCondition.None
            : MemberConditionBuilder.GetCondition(attributeInfo, "MapToCondition");
        var mapFromCondition = hasConfigConverter
            ? MapMemberCondition.None
            : MemberConditionBuilder.GetCondition(attributeInfo, "MapFromCondition");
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
        if (_converters.TryUseConfigMemberConverter(mapTarget, sourceProperty, targetProperty))
        {
            if (
                attributeData is not null
                && (
                    hasAttributeConverter
                    || MemberConditionBuilder.GetCondition(attributeInfo, "MapToCondition")
                        is not MapMemberCondition.None
                    || MemberConditionBuilder.GetCondition(attributeInfo, "MapFromCondition")
                        is not MapMemberCondition.None
                )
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

        if (
            _collections.TryMapComplexProperty(mapTarget, propertySymbol, targetProperty, direction)
        )
            return;

        var sourceType = ConverterMappingProcessor.UnwrapNullable(propertySymbol.Type);
        var targetType = ConverterMappingProcessor.UnwrapNullable(targetProperty.Type);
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
        var sourceNullable = ConverterMappingProcessor.IsNullable(propertySymbol.Type);
        var targetNullable = ConverterMappingProcessor.IsNullable(targetProperty.Type);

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

    private static string BuildCloneExpression(
        string sourceExpression,
        ITypeSymbol sourceMemberType,
        ITypeSymbol targetMemberType,
        bool sourceNullable,
        bool targetNullable
    )
    {
        var unwrappedTypeName = ConverterMappingProcessor
            .UnwrapNullable(targetMemberType)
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
