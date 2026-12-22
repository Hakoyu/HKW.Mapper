using System;
using System.Collections.Generic;
using System.Linq;
using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;

namespace HKW.Mapper.SourceGenerator;

internal sealed class ProjectionMappingProcessor
{
    private readonly MapperGenerationContext _context;
    private readonly MappingActionBuilder _actions;
    private readonly MemberPathResolver _resolver;
    private readonly CollectionElementResolver _elementResolver;
    private int _lambdaVarId;

    internal ProjectionMappingProcessor(
        MapperGenerationContext context,
        MappingActionBuilder actions,
        MemberPathResolver resolver,
        CollectionElementResolver elementResolver
    )
    {
        _context = context;
        _actions = actions;
        _resolver = resolver;
        _elementResolver = elementResolver;
    }

    internal void GenerateProjection(MapTargetInfo mapTarget)
    {
        if (mapTarget.GenerateProjection is false)
            return;

        if (mapTarget.Direction.HasFlag(MapDirections.To) is false)
        {
            ReportUnsupported(
                mapTarget,
                mapTarget.MapTargetLocation,
                "GenerateProjection requires Direction to include MapDirections.To"
            );
            return;
        }

        if (mapTarget.ConfigInfo is not null)
        {
            if (mapTarget.ConfigInfo.MapTo.HasActions)
            {
                ReportUnsupported(
                    mapTarget,
                    mapTarget.MapTargetLocation,
                    "MapperConfig lifecycle actions cannot be translated into an expression tree"
                );
                return;
            }
            if (
                mapTarget.ConfigInfo.Converters.Count > 0
                || mapTarget.ConfigInfo.CompositeConverters.Count > 0
            )
            {
                ReportUnsupported(
                    mapTarget,
                    mapTarget.MapTargetLocation,
                    "MapperConfig runtime converters cannot be translated into an expression tree"
                );
                return;
            }
        }

        if (
            mapTarget.TargetType.HasAccessibleParameterlessConstructorInContext(
                _context.ClassInfo.Compilation,
                _context.ClassInfo.OutputContainerSymbol
            )
            is false
        )
        {
            ReportUnsupported(
                mapTarget,
                mapTarget.MapTargetLocation,
                $"target type '{mapTarget.TargetType.GetName()}' does not have an accessible parameterless constructor"
            );
            return;
        }

        var sourceTypeName = mapTarget.SourceType.GetGlobalFullName(includeNullability: false);
        var targetTypeName = mapTarget.TargetType.GetGlobalFullName(includeNullability: false);
        var visitedPairs = new HashSet<string>(StringComparer.Ordinal);
        if (
            TryBuildObjectProjectionExpression(
                mapTarget.SourceType,
                mapTarget.TargetType,
                mapTarget.TargetName,
                mapTarget.MapFields,
                mapTarget.MapParentProperties,
                mapTarget.MapParentFields,
                mapTarget.IgnoreProperties,
                mapTarget.IgnoreFields,
                "source",
                mapTarget,
                visitedPairs,
                out var bodyExpr
            )
            is false
        )
        {
            return;
        }

        var exprType =
            $"global::System.Linq.Expressions.Expression<global::System.Func<{sourceTypeName}, {targetTypeName}>>";
        string fieldBaseName;
        if (_context.ClassInfo.UsesExternalContainer)
        {
            var sourceHash = HashCodeHelper.ComputeDeterministicStringHash(sourceTypeName);
            fieldBaseName =
                $"_{mapTarget.SourceType.Name.FirstLetterToLower()}_{sourceHash:x8}_{mapTarget.ProjectionPropertyName}";
        }
        else
        {
            fieldBaseName = $"_{mapTarget.ProjectionPropertyName.FirstLetterToLower()}";
        }

        string propName;
        if (_context.ClassInfo.UsesExternalContainer)
        {
            propName = BuildExternalProjectionPropertyName(mapTarget);
            if (
                _context.ClassInfo.SharedContainerMemberNames is not null
                && _context.ClassInfo.SharedContainerMemberNames.Add(propName) is false
            )
            {
                var sourceHash = HashCodeHelper.ComputeDeterministicStringHash(sourceTypeName);
                propName = $"{propName}_{sourceHash:x8}";
                _context.ClassInfo.SharedContainerMemberNames.Add(propName);
            }
        }
        else
        {
            propName = mapTarget.ProjectionPropertyName;
        }

        mapTarget.ProjectionField = new FieldGenerateInfo(exprType, fieldBaseName)
        {
            Accessibility = Accessibility.Private,
            IsStatic = true,
            IsReadOnly = true,
            Default = $"static source => {bodyExpr}",
        };

        mapTarget.ProjectionProperty = new PropertyGenerateInfo(exprType, propName)
        {
            Accessibility = mapTarget.MapToMethod.Accessibility,
            IsStatic = true,
            ExpressionBody = fieldBaseName,
        };

        var queryableSource = $"global::System.Linq.IQueryable<{sourceTypeName}>";
        var queryableTarget = $"global::System.Linq.IQueryable<{targetTypeName}>";
        var projectMethod = new MethodGenerateInfo(
            queryableTarget,
            mapTarget.ProjectToMethodName,
            string.Empty
        )
        {
            Accessibility = mapTarget.MapToMethod.Accessibility,
            IsStatic = true,
            Params = [new(queryableSource, "query") { GenerateType = ParameterGenerateType.This }],
        };
        projectMethod.Contents.Add(
            $"if (query is null) throw new global::System.ArgumentNullException(nameof(query));"
        );
        projectMethod.Contents.Add(
            $"return global::System.Linq.Queryable.Select(query, {fieldBaseName});"
        );
        mapTarget.ProjectToMethod = projectMethod;
    }

    private static string BuildExternalProjectionPropertyName(MapTargetInfo mapTarget)
    {
        var isGenericSource = mapTarget.SourceType.TypeArguments.Length > 0;
        var typeArgSuffix = isGenericSource
            ? "_" + string.Join("_", mapTarget.SourceType.TypeArguments.Select(static x => x.Name))
            : string.Empty;
        return $"{mapTarget.SourceType.Name}{typeArgSuffix}{mapTarget.ProjectionPropertyName}";
    }

    private bool TryBuildObjectProjectionExpression(
        INamedTypeSymbol sourceType,
        INamedTypeSymbol targetType,
        string targetName,
        bool mapFields,
        bool mapParentProperties,
        bool mapParentFields,
        HashSet<string> ignoreProperties,
        HashSet<string> ignoreFields,
        string paramName,
        MapTargetInfo rootTarget,
        HashSet<string> visitedPairs,
        out string expression
    )
    {
        expression = string.Empty;
        var pairKey =
            $"{sourceType.GetGlobalFullName(includeNullability: false)}->{targetType.GetGlobalFullName(includeNullability: false)}:{targetName}";
        if (visitedPairs.Add(pairKey) is false)
        {
            ReportUnsupported(
                rootTarget,
                rootTarget.MapTargetLocation,
                $"cyclic nested projection detected between '{sourceType.GetName()}' and '{targetType.GetName()}'"
            );
            return false;
        }

        try
        {
            var sourceMembers = CollectMappableSourceMembers(
                sourceType,
                mapFields,
                mapParentProperties,
                mapParentFields
            );
            var targetMembersByName = CollectMappableTargetMembers(targetType, mapFields);
            var bindings = new List<string>();
            var assignedTargetNames = new HashSet<string>(StringComparer.Ordinal);

            foreach (var member in sourceMembers)
            {
                var isField = member.IsField;
                if ((isField ? ignoreFields : ignoreProperties).Contains(member.Name))
                    continue;

                var ignoreAttr = isField
                    ? TypeFullNames.MapIgnoreFieldAttribute
                    : TypeFullNames.MapIgnorePropertyAttribute;
                if (member.Symbol.HasAttribute(ignoreAttr))
                    continue;

                var compositeAttrName = isField
                    ? TypeFullNames.MapCompositeFieldAttribute
                    : TypeFullNames.MapCompositePropertyAttribute;
                if (
                    member
                        .Symbol.GetAttributes(compositeAttrName)
                        .Any(a => _actions.GetCompositePropertyTargetName(a) == targetName)
                )
                {
                    ReportUnsupported(
                        rootTarget,
                        member.GetSafeLocation(rootTarget.MapTargetLocation),
                        $"composite converter on member '{member.Name}' cannot be translated into an expression tree"
                    );
                    return false;
                }

                var memberAttrName = isField
                    ? TypeFullNames.MapFieldAttribute
                    : TypeFullNames.MapPropertyAttribute;
                var matchingAttrs = member
                    .Symbol.GetAttributes(memberAttrName)
                    .Where(a => _actions.GetMapPropertyTargetName(a) == targetName)
                    .ToArray();
                if (matchingAttrs.Length > 1)
                    return false;

                var attrData = matchingAttrs.FirstOrDefault();
                if (
                    attrData is not null
                    && attrData.NamedArguments.Any(static x =>
                        x.Key == "Ignore" && x.Value.Value is true
                    )
                )
                    continue;

                var attrInfo = attrData is null ? null : new AttributeInfo(attrData);
                var memberDirection = MapDirections.Both;
                if (attrInfo?.TryGetParam<MapDirections>("Direction", out var explicitDir) is true)
                    memberDirection = explicitDir;
                if ((memberDirection & MapDirections.To) == 0)
                    continue;

                if (
                    attrInfo?.TryGetParam<INamedTypeSymbol>("ConverterType", out var convType)
                        is true
                    && convType is not null
                )
                {
                    ReportUnsupported(
                        rootTarget,
                        attrData.GetSafeLocation(rootTarget.MapTargetLocation),
                        $"custom converter '{convType.GetName()}' on member '{member.Name}' cannot be translated into an expression tree"
                    );
                    return false;
                }

                var targetParamName = isField ? "FieldName" : "PropertyName";
                var targetMemberName =
                    attrInfo?.TryGetParam<string>(targetParamName, out var explicitTargetName)
                        is true
                    && string.IsNullOrWhiteSpace(explicitTargetName) is false
                        ? explicitTargetName!
                        : member.Name;

                if (targetMemberName.IndexOf('.') >= 0)
                {
                    ReportUnsupported(
                        rootTarget,
                        member.GetSafeLocation(rootTarget.MapTargetLocation),
                        $"dotted target path '{targetMemberName}' cannot be assigned in an expression tree MemberInit"
                    );
                    return false;
                }

                if (
                    targetMembersByName.TryGetValue(targetMemberName, out var targetMember) is false
                )
                    continue;
                if (
                    targetMember.IsStatic
                    || (targetMember.IsField && targetMember.IsReadOnly)
                    || (
                        targetMember.IsField is false
                        && (
                            targetMember.SetMethod is null
                            || _context.ClassInfo.IsSymbolAccessible(targetMember.SetMethod)
                                is false
                        )
                    )
                )
                {
                    return false;
                }

                var sourceAccessMember = member;
                string sourceAccessExpr;
                if (
                    attrInfo?.TryGetParam<string>("SourcePath", out var srcPath) is true
                    && string.IsNullOrWhiteSpace(srcPath) is false
                )
                {
                    if (
                        TryResolveProjectionSourcePath(
                            sourceType,
                            mapFields,
                            paramName,
                            srcPath!,
                            out sourceAccessMember,
                            out sourceAccessExpr
                        )
                        is false
                    )
                    {
                        ReportUnsupported(
                            rootTarget,
                            member.GetSafeLocation(rootTarget.MapTargetLocation),
                            $"SourcePath '{srcPath}' on member '{member.Name}' could not be resolved for expression projection"
                        );
                        return false;
                    }
                }
                else
                {
                    if (
                        member.IsField is false
                        && (
                            member.GetMethod is null
                            || _context.ClassInfo.IsSymbolAccessible(member.GetMethod) is false
                        )
                    )
                        return false;
                    sourceAccessExpr = $"{paramName}.{member.EscapedName}";
                }

                var condition = MemberConditionBuilder.GetCondition(attrInfo, "MapToCondition");
                if (
                    condition
                    is MapMemberCondition.TargetIsDefault
                        or MapMemberCondition.TargetIsNotDefault
                )
                {
                    ReportUnsupported(
                        rootTarget,
                        member.GetSafeLocation(rootTarget.MapTargetLocation),
                        $"target-dependent condition '{condition}' on member '{member.Name}' is not available in expression projection"
                    );
                    return false;
                }

                var mapType = MapPropertyType.None;
                if (
                    attrInfo?.TryGetParam<MapPropertyType>("MapType", out var parsedMapType) is true
                )
                    mapType = parsedMapType;

                if (
                    TryBuildMemberValueExpression(
                        rootTarget,
                        member,
                        sourceAccessMember.Type,
                        targetMember.Type,
                        sourceAccessExpr,
                        mapType,
                        visitedPairs,
                        out var valueExpr
                    )
                    is false
                )
                {
                    return false;
                }

                if (
                    condition
                    is MapMemberCondition.SourceIsDefault
                        or MapMemberCondition.SourceIsNotDefault
                )
                {
                    var isDefaultCheck = sourceAccessMember.Type.IsReferenceType
                        ? $"{sourceAccessExpr} == null"
                        : $"{sourceAccessExpr} == default({sourceAccessMember.Type.GetGlobalFullName()})";
                    var targetDefaultExpr = $"default({targetMember.Type.GetGlobalFullName()})!";
                    valueExpr =
                        condition == MapMemberCondition.SourceIsDefault
                            ? $"({isDefaultCheck} ? {valueExpr} : {targetDefaultExpr})"
                            : $"({isDefaultCheck} ? {targetDefaultExpr} : {valueExpr})";
                }

                if (assignedTargetNames.Add(targetMember.Name) is false)
                    return false;
                bindings.Add($"{targetMember.EscapedName} = {valueExpr}");
            }

            var setsRequired = targetType.InstanceConstructors.Any(static c =>
                c.Parameters.Length == 0
                && c.HasAttribute(
                    "global::System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute"
                )
            );
            if (setsRequired is false)
            {
                var missingReq = targetMembersByName
                    .Values.Where(x =>
                        x.IsRequired && assignedTargetNames.Contains(x.Name) is false
                    )
                    .ToArray();
                if (missingReq.Length > 0)
                {
                    ReportUnsupported(
                        rootTarget,
                        rootTarget.MapTargetLocation,
                        $"required target member '{missingReq[0].Name}' on '{targetType.GetName()}' is not initialized in expression projection"
                    );
                    return false;
                }
            }

            var targetFull = targetType.GetGlobalFullName(includeNullability: false);
            expression =
                bindings.Count == 0
                    ? $"new {targetFull}()"
                    : $"new {targetFull}() {{ {string.Join(", ", bindings)} }}";
            return true;
        }
        finally
        {
            visitedPairs.Remove(pairKey);
        }
    }

    private bool TryBuildMemberValueExpression(
        MapTargetInfo rootTarget,
        MapMemberInfo diagMember,
        ITypeSymbol sourceMemberType,
        ITypeSymbol targetMemberType,
        string sourceExpr,
        MapPropertyType mapType,
        HashSet<string> visitedPairs,
        out string valueExpr
    )
    {
        valueExpr = string.Empty;
        var unwrappedSource = sourceMemberType.UnwrapNullable();
        var unwrappedTarget = targetMemberType.UnwrapNullable();
        var sourceNullable = sourceMemberType.IsNullableType();
        var targetNullable = targetMemberType.IsNullableType();

        if (mapType is MapPropertyType.ConstructFromSelf)
        {
            var dstTypeFull = unwrappedTarget.GetGlobalFullName(includeNullability: false);
            if (sourceNullable)
            {
                var nullFallback = targetNullable
                    ? $"({targetMemberType.GetGlobalFullName()})null"
                    : "default!";
                valueExpr =
                    $"({sourceExpr} == null ? {nullFallback} : new {dstTypeFull}({sourceExpr}))";
            }
            else
            {
                valueExpr = $"new {dstTypeFull}({sourceExpr})";
            }
            return true;
        }

        if (mapType is MapPropertyType.Nested)
        {
            return TryBuildNestedObjectValueExpression(
                rootTarget,
                diagMember,
                sourceMemberType,
                targetMemberType,
                unwrappedSource,
                unwrappedTarget,
                sourceNullable,
                targetNullable,
                sourceExpr,
                visitedPairs,
                out valueExpr
            );
        }

        if (
            TryBuildCollectionProjectionExpression(
                rootTarget,
                diagMember,
                sourceMemberType,
                targetMemberType,
                unwrappedSource,
                unwrappedTarget,
                sourceNullable,
                targetNullable,
                sourceExpr,
                visitedPairs,
                out valueExpr,
                out var attemptedCollection
            )
        )
        {
            return true;
        }
        if (attemptedCollection)
            return false;

        if (
            EnumMappingProcessor.AreDistinctEnums(
                unwrappedSource,
                unwrappedTarget,
                out var srcEnum,
                out var dstEnum
            )
        )
        {
            if (EnumMappingProcessor.HaveIdenticalDefinitions(srcEnum, dstEnum) is false)
                return false;
            var dstEnumName = dstEnum.GetGlobalFullName(includeNullability: false);
            if (sourceNullable is false)
            {
                var cast = $"({dstEnumName})({sourceExpr})";
                valueExpr = targetNullable ? $"({dstEnumName}?){cast}" : cast;
            }
            else
            {
                var fallback = targetNullable ? $"({dstEnumName}?)null" : $"default({dstEnumName})";
                valueExpr =
                    $"({sourceExpr} == null ? {fallback} : ({dstEnumName})({sourceExpr}.Value))";
            }
            return true;
        }

        if (
            unwrappedSource.SymbolEquals(unwrappedTarget)
            && sourceNullable
            && targetNullable is false
            && unwrappedSource.IsReferenceType
            && mapType is not MapPropertyType.Reference
            && unwrappedSource.SpecialType != SpecialType.System_String
        )
        {
            return false;
        }

        if (
            sourceMemberType.SymbolEquals(targetMemberType) is false
            && unwrappedSource.SymbolEquals(unwrappedTarget) is false
        )
        {
            ReportUnsupported(
                rootTarget,
                diagMember.GetSafeLocation(rootTarget.MapTargetLocation),
                $"member '{diagMember.Name}' has incompatible type for expression projection"
            );
            return false;
        }

        if (unwrappedSource.SpecialType != SpecialType.System_String)
        {
            if (
                unwrappedSource.HasInterface(TypeFullNames.ICloneable)
                && mapType is MapPropertyType.None
            )
            {
                ReportUnsupported(
                    rootTarget,
                    diagMember.GetSafeLocation(rootTarget.MapTargetLocation),
                    $"ICloneable member '{diagMember.Name}' cannot use Clone() inside an expression tree; use MapPropertyType.Reference or ignore it"
                );
                return false;
            }
            if (unwrappedSource.IsReferenceType && mapType is not MapPropertyType.Reference)
            {
                ReportUnsupported(
                    rootTarget,
                    diagMember.GetSafeLocation(rootTarget.MapTargetLocation),
                    $"reference type member '{diagMember.Name}' requires MapPropertyType.Reference or MapPropertyType.Nested in expression projection"
                );
                return false;
            }
        }

        if (sourceNullable && targetNullable is false)
        {
            valueExpr = unwrappedSource.IsValueType
                ? $"({sourceExpr} ?? default({unwrappedTarget.GetGlobalFullName()}))"
                : $"({sourceExpr} ?? default!)";
            return true;
        }

        valueExpr = sourceExpr;
        return true;
    }

    private bool TryBuildNestedObjectValueExpression(
        MapTargetInfo rootTarget,
        MapMemberInfo diagMember,
        ITypeSymbol sourceMemberType,
        ITypeSymbol targetMemberType,
        ITypeSymbol unwrappedSource,
        ITypeSymbol unwrappedTarget,
        bool sourceNullable,
        bool targetNullable,
        string sourceExpr,
        HashSet<string> visitedPairs,
        out string valueExpr
    )
    {
        valueExpr = string.Empty;
        if (
            unwrappedSource is not INamedTypeSymbol namedSource
            || unwrappedTarget is not INamedTypeSymbol namedTarget
            || TryFindNestedMappingDefinition(
                namedSource,
                namedTarget,
                out var nestedTargetName,
                out var nestedMapFields,
                out var nestedMapParentProps,
                out var nestedMapParentFields,
                out var nestedIgnoreProps,
                out var nestedIgnoreFields,
                out var hasUnsupportedConfig
            )
                is false
        )
        {
            ReportUnsupported(
                rootTarget,
                diagMember.GetSafeLocation(rootTarget.MapTargetLocation),
                $"nested projection for '{diagMember.Name}' requires a declared [MapTarget] or [MapSource] from '{unwrappedSource.GetName()}' to '{unwrappedTarget.GetName()}'"
            );
            return false;
        }

        if (hasUnsupportedConfig)
        {
            ReportUnsupported(
                rootTarget,
                diagMember.GetSafeLocation(rootTarget.MapTargetLocation),
                $"nested mapping for '{diagMember.Name}' uses MapperConfig converters or actions that cannot be translated into an expression tree"
            );
            return false;
        }

        if (
            namedTarget.HasAccessibleParameterlessConstructorInContext(
                _context.ClassInfo.Compilation,
                _context.ClassInfo.OutputContainerSymbol
            )
            is false
        )
        {
            ReportUnsupported(
                rootTarget,
                diagMember.GetSafeLocation(rootTarget.MapTargetLocation),
                $"nested target type '{namedTarget.GetName()}' does not have an accessible parameterless constructor"
            );
            return false;
        }

        if (sourceNullable && targetNullable is false && namedTarget.IsReferenceType)
        {
            ReportUnsupported(
                rootTarget,
                diagMember.GetSafeLocation(rootTarget.MapTargetLocation),
                $"nullable nested member '{diagMember.Name}' cannot project to a non-nullable reference target"
            );
            return false;
        }

        var innerAccess =
            namedSource.IsValueType && sourceNullable ? $"{sourceExpr}.Value" : sourceExpr;
        if (
            TryBuildObjectProjectionExpression(
                namedSource,
                namedTarget,
                nestedTargetName,
                nestedMapFields,
                nestedMapParentProps,
                nestedMapParentFields,
                nestedIgnoreProps,
                nestedIgnoreFields,
                innerAccess,
                rootTarget,
                visitedPairs,
                out var nestedInit
            )
            is false
        )
        {
            return false;
        }

        if (sourceNullable)
        {
            var fallback = targetNullable
                ? $"({targetMemberType.GetGlobalFullName()})null"
                : $"default({targetMemberType.GetGlobalFullName()})";
            valueExpr = $"({sourceExpr} == null ? {fallback} : {nestedInit})";
        }
        else
        {
            valueExpr = nestedInit;
        }
        return true;
    }

    private bool TryBuildCollectionProjectionExpression(
        MapTargetInfo rootTarget,
        MapMemberInfo diagMember,
        ITypeSymbol sourceMemberType,
        ITypeSymbol targetMemberType,
        ITypeSymbol unwrappedSource,
        ITypeSymbol unwrappedTarget,
        bool sourceNullable,
        bool targetNullable,
        string sourceExpr,
        HashSet<string> visitedPairs,
        out string valueExpr,
        out bool attempted
    )
    {
        valueExpr = string.Empty;
        attempted = false;
        if (
            unwrappedSource.SpecialType == SpecialType.System_String
            || unwrappedTarget.SpecialType == SpecialType.System_String
        )
            return false;

        if (
            unwrappedSource.TryGetGenericTypeArguments(TypeFullNames.IDictionaryT, out _)
            || unwrappedTarget.TryGetGenericTypeArguments(TypeFullNames.IDictionaryT, out _)
            || ImmutableCollectionMappingProcessor.IsDictionaryKind(
                ImmutableCollectionMappingProcessor.GetImmutableCollectionKind(unwrappedSource)
            )
            || ImmutableCollectionMappingProcessor.IsDictionaryKind(
                ImmutableCollectionMappingProcessor.GetImmutableCollectionKind(unwrappedTarget)
            )
        )
        {
            attempted = true;
            ReportUnsupported(
                rootTarget,
                diagMember.GetSafeLocation(rootTarget.MapTargetLocation),
                $"dictionary member '{diagMember.Name}' cannot be translated into an IQueryable expression tree projection"
            );
            return false;
        }

        if (
            TryGetProjectionEnumerableElement(unwrappedSource, out var srcElem) is false
            || TryGetProjectionEnumerableElement(unwrappedTarget, out var dstElem) is false
        )
            return false;

        attempted = true;
        if (sourceNullable && targetNullable is false)
        {
            ReportUnsupported(
                rootTarget,
                diagMember.GetSafeLocation(rootTarget.MapTargetLocation),
                $"nullable collection member '{diagMember.Name}' cannot project to a non-nullable collection target"
            );
            return false;
        }

        if (TryGetCollectionMaterializer(unwrappedTarget, dstElem, out var materializer) is false)
        {
            ReportUnsupported(
                rootTarget,
                diagMember.GetSafeLocation(rootTarget.MapTargetLocation),
                $"target collection type '{unwrappedTarget.GetName()}' on member '{diagMember.Name}' is not supported in expression projection"
            );
            return false;
        }

        var itemParam = $"__p{_lambdaVarId++}";
        var elemMapType = IsNestedMappedElementPair(
            srcElem.UnwrapNullable(),
            dstElem.UnwrapNullable()
        )
            ? MapPropertyType.Nested
            : MapPropertyType.None;

        if (
            TryBuildMemberValueExpression(
                rootTarget,
                diagMember,
                srcElem,
                dstElem,
                itemParam,
                elemMapType,
                visitedPairs,
                out var mappedElemExpr
            )
            is false
        )
        {
            return false;
        }

        var srcValues = sourceMemberType.IsNullableValueType() ? $"{sourceExpr}.Value" : sourceExpr;
        var projected =
            mappedElemExpr == itemParam
                ? materializer(srcValues)
                : materializer(
                    $"global::System.Linq.Enumerable.Select({srcValues}, {itemParam} => {mappedElemExpr})"
                );

        if (sourceNullable)
        {
            valueExpr =
                $"({sourceExpr} == null ? ({targetMemberType.GetGlobalFullName()})null : {projected})";
        }
        else
        {
            valueExpr = projected;
        }
        return true;
    }

    private bool IsNestedMappedElementPair(ITypeSymbol unwrappedSource, ITypeSymbol unwrappedTarget)
    {
        if (unwrappedSource.SymbolEquals(unwrappedTarget))
            return false;
        if (EnumMappingProcessor.AreDistinctEnums(unwrappedSource, unwrappedTarget, out _, out _))
            return false;
        return unwrappedSource is INamedTypeSymbol ns
            && unwrappedTarget is INamedTypeSymbol nt
            && _elementResolver.TryFindNestedTarget(ns, nt, out _);
    }

    private static bool TryGetProjectionEnumerableElement(ITypeSymbol type, out ITypeSymbol element)
    {
        if (type is IArrayTypeSymbol { Rank: 1 } arr)
        {
            element = arr.ElementType;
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

    private static bool TryGetCollectionMaterializer(
        ITypeSymbol unwrappedTarget,
        ITypeSymbol dstElem,
        out Func<string, string> materializer
    )
    {
        var elemFull = dstElem.GetGlobalFullName(includeNullability: true);
        if (unwrappedTarget is IArrayTypeSymbol { Rank: 1 })
        {
            materializer = seq => $"global::System.Linq.Enumerable.ToArray<{elemFull}>({seq})";
            return true;
        }
        if (unwrappedTarget is INamedTypeSymbol named)
        {
            var meta =
                $"{named.OriginalDefinition.ContainingNamespace}.{named.OriginalDefinition.MetadataName}";
            switch (meta)
            {
                case "System.Collections.Generic.List`1":
                case "System.Collections.Generic.IList`1":
                case "System.Collections.Generic.ICollection`1":
                case "System.Collections.Generic.IReadOnlyList`1":
                case "System.Collections.Generic.IReadOnlyCollection`1":
                    materializer = seq =>
                        $"global::System.Linq.Enumerable.ToList<{elemFull}>({seq})";
                    return true;
                case "System.Collections.Generic.IEnumerable`1":
                    materializer = static seq => seq;
                    return true;
                case "System.Collections.Generic.HashSet`1":
                case "System.Collections.Generic.ISet`1":
                    materializer = seq =>
                        $"new global::System.Collections.Generic.HashSet<{elemFull}>({seq})";
                    return true;
            }
        }
        materializer = null!;
        return false;
    }

    private bool TryFindNestedMappingDefinition(
        INamedTypeSymbol sourceType,
        INamedTypeSymbol targetType,
        out string targetName,
        out bool mapFields,
        out bool mapParentProperties,
        out bool mapParentFields,
        out HashSet<string> ignoreProperties,
        out HashSet<string> ignoreFields,
        out bool hasUnsupportedConfig
    )
    {
        targetName = targetType.Name;
        mapFields = false;
        mapParentProperties = false;
        mapParentFields = false;
        ignoreProperties = new HashSet<string>(StringComparer.Ordinal);
        ignoreFields = new HashSet<string>(StringComparer.Ordinal);
        hasUnsupportedConfig = false;

        var compilation = _context.ClassInfo.Compilation;
        var mapTargetAttrSymbol = compilation.GetTypeByMetadataName(
            TypeFullNames.MapTargetAttributeFullName
        );
        var attrs = mapTargetAttrSymbol is not null
            ? sourceType.GetAttributes(mapTargetAttrSymbol)
            : sourceType.GetAttributes(TypeFullNames.MapTargetAttribute);
        foreach (var attr in attrs)
        {
            var info = attr.GetInfo();
            if (
                info is null
                || info.TryGetParam<INamedTypeSymbol>("TargetType", out var attrTarget) is false
                || attrTarget.SymbolEquals(targetType) is false
            )
                continue;
            PopulateNestedAttributeOptions(
                info,
                targetType,
                out targetName,
                out var dir,
                out mapFields,
                out mapParentProperties,
                out mapParentFields,
                ignoreProperties,
                ignoreFields,
                out hasUnsupportedConfig
            );
            return dir.HasFlag(MapDirections.To);
        }

        if (
            _context.ClassInfo.OutputContainerSymbol is INamedTypeSymbol localContainer
            && TryMatchSourceAttrOnContainer(
                localContainer,
                compilation,
                sourceType,
                targetType,
                out var localMatchedInfo
            )
        )
        {
            PopulateNestedAttributeOptions(
                localMatchedInfo,
                targetType,
                out targetName,
                out var dir,
                out mapFields,
                out mapParentProperties,
                out mapParentFields,
                ignoreProperties,
                ignoreFields,
                out hasUnsupportedConfig
            );
            return dir.HasFlag(MapDirections.To);
        }

        _context.NeedsExternalMapSources = true;
        var sourceKey = sourceType.GetGlobalFullName(includeNullability: false);
        var targetKey = targetType.GetGlobalFullName(includeNullability: false);
        NestedElementTargetInfo? matchedExternal = null;
        if (_context.ExternalMapSources.TryGetValue(sourceKey, out var externalTargets))
        {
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
                    matchedExternal = externalTargets[i];
                    break;
                }
            }
        }

        if (matchedExternal is not null)
        {
            var containerMetadataName = matchedExternal.Value.ExtensionClassFullName.StartsWith(
                "global::",
                StringComparison.Ordinal
            )
                ? matchedExternal.Value.ExtensionClassFullName.Substring("global::".Length)
                : matchedExternal.Value.ExtensionClassFullName;
            var containerSym = compilation.GetTypeByMetadataName(containerMetadataName);
            if (
                containerSym is not null
                && TryMatchSourceAttrOnContainer(
                    containerSym,
                    compilation,
                    sourceType,
                    targetType,
                    out var matchedInfo
                )
            )
            {
                PopulateNestedAttributeOptions(
                    matchedInfo,
                    targetType,
                    out targetName,
                    out var dir,
                    out mapFields,
                    out mapParentProperties,
                    out mapParentFields,
                    ignoreProperties,
                    ignoreFields,
                    out hasUnsupportedConfig
                );
                return dir.HasFlag(MapDirections.To);
            }
        }

        return false;
    }

    private static bool TryMatchSourceAttrOnContainer(
        INamedTypeSymbol containerSym,
        Compilation compilation,
        INamedTypeSymbol sourceType,
        INamedTypeSymbol targetType,
        out AttributeInfo matchedInfo
    )
    {
        var mapSourceAttrSymbol = compilation.GetTypeByMetadataName(
            TypeFullNames.MapSourceAttributeFullName
        );
        var sourceAttrs = mapSourceAttrSymbol is not null
            ? containerSym.GetAttributes(mapSourceAttrSymbol)
            : containerSym.GetAttributes(TypeFullNames.MapSourceAttribute);
        foreach (var attr in sourceAttrs)
        {
            var info = attr.GetInfo();
            if (
                info is null
                || info.TryGetParam<INamedTypeSymbol>("SourceType", out var sType) is false
                || info.TryGetParam<INamedTypeSymbol>("TargetType", out var tType) is false
                || sType.SymbolEquals(sourceType) is false
                || tType.SymbolEquals(targetType) is false
            )
                continue;
            matchedInfo = info;
            return true;
        }
        matchedInfo = null!;
        return false;
    }

    private void PopulateNestedAttributeOptions(
        AttributeInfo info,
        INamedTypeSymbol targetType,
        out string targetName,
        out MapDirections direction,
        out bool mapFields,
        out bool mapParentProperties,
        out bool mapParentFields,
        HashSet<string> ignoreProperties,
        HashSet<string> ignoreFields,
        out bool hasUnsupportedConfig
    )
    {
        var explicitName = info.GetParam<string>("TargetName");
        targetName = string.IsNullOrWhiteSpace(explicitName) ? targetType.Name : explicitName;
        direction = info.TryGetParam<MapDirections>("Direction", out var d)
            ? d
            : MapDirections.Both;
        mapFields = info.TryGetParam<bool>("MapFields", out var mf) && mf;
        mapParentProperties = info.TryGetParam<bool>("MapParentProperties", out var mpp) && mpp;
        mapParentFields = info.TryGetParam<bool>("MapParentFields", out var mpf) && mpf;
        if (info.TryGetParams<string>("IgnoreProperties", out var igP))
            ignoreProperties.UnionWith(igP);
        if (info.TryGetParams<string>("IgnoreFields", out var igF))
            ignoreFields.UnionWith(igF);

        hasUnsupportedConfig = false;
        if (
            info.TryGetParam<INamedTypeSymbol>("Config", out var configType)
            && configType.GetBaseType(TypeFullNames.MapConfigClass) is not null
        )
        {
            var parsed = new MapConfigInfo(_context.ClassInfo, configType);
            ignoreProperties.UnionWith(parsed.IgnoreProperties);
            ignoreFields.UnionWith(parsed.IgnoreFields);
            if (
                parsed.MapTo.HasActions
                || parsed.Converters.Count > 0
                || parsed.CompositeConverters.Count > 0
            )
            {
                hasUnsupportedConfig = true;
            }
        }
    }

    private bool TryResolveProjectionSourcePath(
        INamedTypeSymbol sourceType,
        bool mapFields,
        string rootParamName,
        string sourcePath,
        out MapMemberInfo resolvedLeaf,
        out string accessExpression
    )
    {
        resolvedLeaf = null!;
        accessExpression = string.Empty;
        var segments = sourcePath.Split('.');
        if (segments.Any(string.IsNullOrWhiteSpace))
            return false;

        ITypeSymbol current = sourceType;
        var exprParts = new List<string> { rootParamName };
        for (var i = 0; i < segments.Length; i++)
        {
            if (current is not INamedTypeSymbol namedCurrent)
                return false;
            ISymbol? found = namedCurrent
                .FindMembersIncludingBaseTypes<IPropertySymbol>(segments[i])
                .FirstOrDefault(static x => x.IsIndexer is false);
            if (found is null && mapFields)
            {
                found = namedCurrent
                    .FindMembersIncludingBaseTypes<IFieldSymbol>(segments[i])
                    .FirstOrDefault(static x => x.IsImplicitlyDeclared is false);
            }
            if (
                found is null
                || found.IsStatic
                || _context.ClassInfo.IsSymbolAccessible(found) is false
            )
                return false;
            if (
                found is IPropertySymbol prop
                && (
                    prop.GetMethod is null
                    || _context.ClassInfo.IsSymbolAccessible(prop.GetMethod) is false
                )
            )
                return false;

            exprParts.Add(segments[i].EscapeIdentifier());
            var memberType = found is IPropertySymbol p ? p.Type : ((IFieldSymbol)found).Type;
            var isLeaf = i == segments.Length - 1;
            if (isLeaf)
            {
                accessExpression = string.Join(".", exprParts);
                resolvedLeaf = found is IPropertySymbol leafP
                    ? new MapMemberInfo(leafP, accessExpression, sourcePath)
                    : new MapMemberInfo((IFieldSymbol)found, accessExpression, sourcePath);
                return true;
            }

            if (memberType.IsNullableValueType())
                exprParts.Add("Value");
            current = memberType.UnwrapNullable();
        }
        return false;
    }

    private List<MapMemberInfo> CollectMappableSourceMembers(
        INamedTypeSymbol sourceType,
        bool mapFields,
        bool mapParentProperties,
        bool mapParentFields
    )
    {
        var result = new List<MapMemberInfo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (
            var prop in sourceType
                .GetMembers()
                .OfType<IPropertySymbol>()
                .Where(_context.ClassInfo.IsMappableProperty)
        )
        {
            seen.Add(prop.Name);
            result.Add(new MapMemberInfo(prop));
        }
        if (mapParentProperties)
        {
            for (var t = sourceType.BaseType; t is not null; t = t.BaseType)
            {
                foreach (
                    var prop in t.GetMembers()
                        .OfType<IPropertySymbol>()
                        .Where(_context.ClassInfo.IsMappableProperty)
                )
                {
                    if (seen.Add(prop.Name))
                        result.Add(new MapMemberInfo(prop));
                }
            }
        }
        if (mapFields)
        {
            foreach (
                var fld in sourceType
                    .GetMembers()
                    .OfType<IFieldSymbol>()
                    .Where(f =>
                        f.IsStatic is false
                        && f.IsConst is false
                        && f.IsImplicitlyDeclared is false
                        && _context.ClassInfo.IsMappableMember(f)
                    )
            )
            {
                seen.Add(fld.Name);
                result.Add(new MapMemberInfo(fld));
            }
            if (mapParentFields)
            {
                for (var t = sourceType.BaseType; t is not null; t = t.BaseType)
                {
                    foreach (
                        var fld in t.GetMembers()
                            .OfType<IFieldSymbol>()
                            .Where(f =>
                                f.IsStatic is false
                                && f.IsConst is false
                                && f.IsImplicitlyDeclared is false
                                && _context.ClassInfo.IsMappableMember(f)
                            )
                    )
                    {
                        if (seen.Add(fld.Name))
                            result.Add(new MapMemberInfo(fld));
                    }
                }
            }
        }
        return result;
    }

    private Dictionary<string, MapMemberInfo> CollectMappableTargetMembers(
        INamedTypeSymbol targetType,
        bool mapFields
    )
    {
        var dict = new Dictionary<string, MapMemberInfo>(StringComparer.Ordinal);
        for (var t = targetType; t is not null; t = t.BaseType)
        {
            foreach (
                var prop in t.GetMembers()
                    .OfType<IPropertySymbol>()
                    .Where(x => x.IsIndexer is false && _context.ClassInfo.IsMappableMember(x))
            )
            {
                if (dict.ContainsKey(prop.Name) is false)
                    dict.Add(prop.Name, new MapMemberInfo(prop));
            }
        }
        if (mapFields)
        {
            for (var t = targetType; t is not null; t = t.BaseType)
            {
                foreach (
                    var fld in t.GetMembers()
                        .OfType<IFieldSymbol>()
                        .Where(x =>
                            x.IsStatic is false
                            && x.IsConst is false
                            && x.IsImplicitlyDeclared is false
                            && _context.ClassInfo.IsMappableMember(x)
                        )
                )
                {
                    if (dict.ContainsKey(fld.Name) is false)
                        dict.Add(fld.Name, new MapMemberInfo(fld));
                }
            }
        }
        return dict;
    }

    private void ReportUnsupported(MapTargetInfo mapTarget, Location location, string reason)
    {
        _context.ClassInfo.Diagnostics.Report(
            Descriptors.ProjectionFeatureNotSupported,
            location,
            mapTarget.TargetName,
            reason
        );
    }
}
