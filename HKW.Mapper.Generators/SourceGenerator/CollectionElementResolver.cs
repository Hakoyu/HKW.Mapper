using System;
using System.Linq;
using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;

namespace HKW.Mapper.SourceGenerator;

internal readonly struct CollectionElementMapping
{
    public CollectionElementMapping(
        Func<string, string>? toTarget,
        Func<string, string>? toSource,
        bool canMapTo,
        bool canMapFrom,
        bool reportedDiagnostic = false
    )
    {
        ToTarget = toTarget;
        ToSource = toSource;
        CanMapTo = canMapTo;
        CanMapFrom = canMapFrom;
        ReportedDiagnostic = reportedDiagnostic;
    }

    public Func<string, string>? ToTarget { get; }
    public Func<string, string>? ToSource { get; }
    public bool CanMapTo { get; }
    public bool CanMapFrom { get; }
    public bool ReportedDiagnostic { get; }
}

internal sealed class CollectionElementResolver
{
    private readonly MapperGenerationContext _context;
    private int _variableId;

    internal CollectionElementResolver(MapperGenerationContext context)
    {
        _context = context;
    }

    internal int NextVariableId() => _variableId++;

    internal bool TryGetElementMapping(
        ITypeSymbol sourceType,
        ITypeSymbol targetType,
        out CollectionElementMapping mapping,
        Location? diagnosticLocation = null
    )
    {
        var unwrappedSource = sourceType.UnwrapNullable();
        var unwrappedTarget = targetType.UnwrapNullable();
        var sourceNullable = sourceType.IsNullableType();
        var targetNullable = targetType.IsNullableType();

        if (
            TryGetNestedCollectionElementMapping(
                sourceType,
                targetType,
                unwrappedSource,
                unwrappedTarget,
                sourceNullable,
                targetNullable,
                diagnosticLocation,
                out mapping
            )
        )
            return true;

        if (
            EnumMappingProcessor.AreDistinctEnums(
                unwrappedSource,
                unwrappedTarget,
                out var sourceEnum,
                out var targetEnum
            )
        )
        {
            if (EnumMappingProcessor.HaveIdenticalDefinitions(sourceEnum, targetEnum) is false)
            {
                _context.ClassInfo.Diagnostics.Report(
                    Descriptors.EnumDefinitionMismatch,
                    diagnosticLocation ?? Location.None,
                    sourceEnum.GetName(),
                    targetEnum.GetName()
                );
                mapping = new(null, null, false, false, reportedDiagnostic: true);
                return false;
            }

            var sType = sourceType;
            var tType = targetType;
            var sEnum = sourceEnum;
            var tEnum = targetEnum;
            mapping = new(
                value => EnumMappingProcessor.BuildEnumCastExpression(value, sType, tType, tEnum),
                value => EnumMappingProcessor.BuildEnumCastExpression(value, tType, sType, sEnum),
                true,
                true
            );
            return true;
        }

        if (unwrappedSource.SymbolEquals(unwrappedTarget))
        {
            if (sourceType.SymbolEquals(targetType))
            {
                mapping = new(static value => value, static value => value, true, true);
                return true;
            }
            if (sourceNullable && targetNullable is false)
            {
                mapping = new(
                    static value => $"{value} ?? default!",
                    static value => value,
                    true,
                    true
                );
                return true;
            }
            if (targetNullable && sourceNullable is false)
            {
                mapping = new(
                    static value => value,
                    static value => $"{value} ?? default!",
                    true,
                    true
                );
                return true;
            }
        }

        mapping = default;
        if (
            unwrappedSource is not INamedTypeSymbol namedSource
            || unwrappedTarget is not INamedTypeSymbol namedTarget
            || TryFindNestedTarget(namedSource, namedTarget, out var nested) is false
            || nested.HasAccessibleParameterlessTargetCtor is false
        )
            return false;

        var canMapTo = nested.Direction.HasFlag(MapDirections.To) && nested.IsAsyncTo is false;
        var canInstantiateSource = namedSource.HasAccessibleParameterlessConstructorInContext(
            _context.ClassInfo.Compilation,
            _context.ClassInfo.OutputContainerSymbol
        );
        var canMapFrom =
            nested.Direction.HasFlag(MapDirections.From)
            && nested.IsAsyncFrom is false
            && canInstantiateSource;
        if (canMapTo is false && canMapFrom is false)
            return false;

        var targetTypeName = namedTarget.GetGlobalFullName(includeNullability: false);
        var sourceTypeName = namedSource.GetGlobalFullName(includeNullability: false);
        var captured = nested;

        Func<string, string>? toTarget = null;
        if (canMapTo)
        {
            toTarget = value =>
            {
                var inputExpr =
                    namedSource.IsValueType && sourceNullable ? $"{value}.Value" : value;
                var targetSeed = namedTarget.IsValueType
                    ? $"default({targetTypeName}?)"
                    : $"new {targetTypeName}()";
                var call =
                    $"{captured.ExtensionClassFullName}.{captured.MapToName}({inputExpr}, {targetSeed})";
                if (sourceNullable)
                {
                    var nullResult = targetNullable ? $"({targetTypeName}?)null" : "default!";
                    return $"({value} is null ? {nullResult} : {call})";
                }
                return call;
            };
        }

        Func<string, string>? toSource = null;
        if (canMapFrom)
        {
            toSource = value =>
            {
                var inputExpr =
                    namedTarget.IsValueType && targetNullable ? $"{value}.Value" : value;
                var call = namedSource.IsValueType
                    ? $"((global::System.Func<{sourceTypeName}>)(() => {{ var __mapped = new {sourceTypeName}(); {captured.ExtensionClassFullName}.{captured.MapFromName}(ref __mapped, {inputExpr}); return __mapped; }}))()"
                    : $"{captured.ExtensionClassFullName}.{captured.MapFromName}(new {sourceTypeName}(), {inputExpr})";
                if (targetNullable)
                {
                    var nullResult = sourceNullable ? $"({sourceTypeName}?)null" : "default!";
                    return $"({value} is null ? {nullResult} : {call})";
                }
                return call;
            };
        }

        mapping = new(toTarget, toSource, canMapTo, canMapFrom);
        return true;
    }

    private bool TryGetNestedCollectionElementMapping(
        ITypeSymbol sourceOuterType,
        ITypeSymbol targetOuterType,
        ITypeSymbol unwrappedSource,
        ITypeSymbol unwrappedTarget,
        bool sourceNullable,
        bool targetNullable,
        Location? diagnosticLocation,
        out CollectionElementMapping mapping
    )
    {
        mapping = default;
        if (
            unwrappedSource.SpecialType == SpecialType.System_String
            || unwrappedTarget.SpecialType == SpecialType.System_String
        )
            return false;

        if (
            TryExtractDictionaryKeyValueTypes(unwrappedSource, out var srcKey, out var srcVal)
            && TryExtractDictionaryKeyValueTypes(unwrappedTarget, out var dstKey, out var dstVal)
        )
        {
            CollectionElementMapping valMap = default;
            if (
                TryGetElementMapping(srcKey, dstKey, out var keyMap, diagnosticLocation) is false
                || TryGetElementMapping(srcVal, dstVal, out valMap, diagnosticLocation) is false
            )
            {
                if (keyMap.ReportedDiagnostic || valMap.ReportedDiagnostic)
                    mapping = new(null, null, false, false, reportedDiagnostic: true);
                return false;
            }

            var canTo =
                keyMap.CanMapTo && valMap.CanMapTo && CanConstructNestedDictionary(unwrappedTarget);
            var canFrom =
                keyMap.CanMapFrom
                && valMap.CanMapFrom
                && CanConstructNestedDictionary(unwrappedSource);
            if (canTo is false && canFrom is false)
                return false;

            Func<string, string>? toTarget = canTo
                ? value =>
                    BuildNestedDictionaryValueExpression(
                        value,
                        sourceNullable,
                        targetNullable,
                        targetOuterType,
                        unwrappedTarget,
                        dstKey,
                        dstVal,
                        keyMap.ToTarget!,
                        valMap.ToTarget!
                    )
                : null;
            Func<string, string>? toSource = canFrom
                ? value =>
                    BuildNestedDictionaryValueExpression(
                        value,
                        targetNullable,
                        sourceNullable,
                        sourceOuterType,
                        unwrappedSource,
                        srcKey,
                        srcVal,
                        keyMap.ToSource!,
                        valMap.ToSource!
                    )
                : null;
            mapping = new(toTarget, toSource, canTo, canFrom);
            return true;
        }

        if (
            TryExtractLinearElementType(unwrappedSource, out var srcElem)
            && TryExtractLinearElementType(unwrappedTarget, out var dstElem)
        )
        {
            if (
                TryGetElementMapping(srcElem, dstElem, out var elemMap, diagnosticLocation) is false
            )
            {
                if (elemMap.ReportedDiagnostic)
                    mapping = new(null, null, false, false, reportedDiagnostic: true);
                return false;
            }

            var canTo = elemMap.CanMapTo && CanConstructNestedCollection(unwrappedTarget);
            var canFrom = elemMap.CanMapFrom && CanConstructNestedCollection(unwrappedSource);
            if (canTo is false && canFrom is false)
                return false;

            Func<string, string>? toTarget = canTo
                ? value =>
                    BuildNestedLinearValueExpression(
                        value,
                        sourceNullable,
                        targetNullable,
                        sourceOuterType,
                        targetOuterType,
                        unwrappedSource,
                        unwrappedTarget,
                        dstElem,
                        elemMap.ToTarget!
                    )
                : null;
            Func<string, string>? toSource = canFrom
                ? value =>
                    BuildNestedLinearValueExpression(
                        value,
                        targetNullable,
                        sourceNullable,
                        targetOuterType,
                        sourceOuterType,
                        unwrappedTarget,
                        unwrappedSource,
                        srcElem,
                        elemMap.ToSource!
                    )
                : null;
            mapping = new(toTarget, toSource, canTo, canFrom);
            return true;
        }

        return false;
    }

    private bool CanConstructNestedCollection(ITypeSymbol unwrappedOutput)
    {
        if (unwrappedOutput is IArrayTypeSymbol { Rank: 1 })
            return true;
        if (
            ImmutableCollectionMappingProcessor.GetImmutableCollectionKind(unwrappedOutput)
            is string kind
        )
            return ImmutableCollectionMappingProcessor.IsDictionaryKind(kind) is false;
        if (unwrappedOutput.TryGetGenericTypeArguments(TypeFullNames.ICollectionT, out _) is false)
            return false;
        if (unwrappedOutput is INamedTypeSymbol { TypeKind: TypeKind.Interface } iface)
        {
            var meta =
                $"{iface.OriginalDefinition.ContainingNamespace}.{iface.OriginalDefinition.MetadataName}";
            return meta
                is "System.Collections.Generic.IList`1"
                    or "System.Collections.Generic.ICollection`1"
                    or "System.Collections.Generic.ISet`1";
        }
        return unwrappedOutput is INamedTypeSymbol named
            && named.HasAccessibleParameterlessConstructorInContext(
                _context.ClassInfo.Compilation,
                _context.ClassInfo.OutputContainerSymbol
            );
    }

    private bool CanConstructNestedDictionary(ITypeSymbol unwrappedOutput)
    {
        if (
            ImmutableCollectionMappingProcessor.GetImmutableCollectionKind(unwrappedOutput)
            is string kind
        )
            return ImmutableCollectionMappingProcessor.IsDictionaryKind(kind);
        if (unwrappedOutput.TryGetGenericTypeArguments(TypeFullNames.IDictionaryT, out _) is false)
            return false;
        if (unwrappedOutput is INamedTypeSymbol { TypeKind: TypeKind.Interface } iface)
        {
            var meta =
                $"{iface.OriginalDefinition.ContainingNamespace}.{iface.OriginalDefinition.MetadataName}";
            return meta == "System.Collections.Generic.IDictionary`2";
        }
        return unwrappedOutput is INamedTypeSymbol named
            && named.HasAccessibleParameterlessConstructorInContext(
                _context.ClassInfo.Compilation,
                _context.ClassInfo.OutputContainerSymbol
            );
    }

    private string BuildNestedLinearValueExpression(
        string input,
        bool inputNullable,
        bool outputNullable,
        ITypeSymbol inputOuterType,
        ITypeSymbol outputOuterType,
        ITypeSymbol unwrappedInput,
        ITypeSymbol unwrappedOutput,
        ITypeSymbol outputElement,
        Func<string, string> convertElement
    )
    {
        var id = NextVariableId();
        var itemVar = $"__item{id}";
        var idxVar = $"__i{id}";
        var resVar = $"__col{id}";
        var values = inputOuterType.IsNullableValueType() ? $"{input}.Value" : input;
        var elemTypeName = outputElement.GetGlobalFullName(includeNullability: true);
        var outFullTypeName = outputOuterType.GetGlobalFullName(includeNullability: true);
        var unwrappedOutTypeName = unwrappedOutput.GetGlobalFullName(includeNullability: false);
        var inputIsImmutableArray =
            ImmutableCollectionMappingProcessor.GetImmutableCollectionKind(unwrappedInput)
            == "ImmutableArray";

        string coreCreation;
        if (unwrappedOutput is IArrayTypeSymbol { Rank: 1 })
        {
            if (unwrappedInput is IArrayTypeSymbol { Rank: 1 } || inputIsImmutableArray)
            {
                var defaultGuard = inputIsImmutableArray
                    ? $"if ({values}.IsDefault) return global::System.Array.Empty<{elemTypeName}>(); "
                    : string.Empty;
                coreCreation =
                    $"((global::System.Func<{unwrappedOutTypeName}>)(() => {{ {defaultGuard}var {resVar} = new {elemTypeName}[{values}.Length]; for (var {idxVar} = 0; {idxVar} < {values}.Length; {idxVar}++) {resVar}[{idxVar}] = {convertElement($"{values}[{idxVar}]")}; return {resVar}; }}))()";
            }
            else
            {
                coreCreation =
                    $"global::System.Linq.Enumerable.ToArray<{elemTypeName}>(global::System.Linq.Enumerable.Select({values}, {itemVar} => {convertElement(itemVar)}))";
            }
        }
        else if (
            ImmutableCollectionMappingProcessor.GetImmutableCollectionKind(unwrappedOutput)
            is string outKind
        )
        {
            var selected =
                $"global::System.Linq.Enumerable.Select({values}, {itemVar} => ({elemTypeName})({convertElement(itemVar)}))";
            if (inputIsImmutableArray)
            {
                selected =
                    $"{values}.IsDefault ? global::System.Linq.Enumerable.Empty<{elemTypeName}>() : {selected}";
            }
            coreCreation = ImmutableCollectionMappingProcessor.BuildImmutableCollectionFactory(
                outKind,
                elemTypeName,
                selected
            );
        }
        else
        {
            var concreteNew = BuildConcreteLinearNewExpression(
                unwrappedOutput,
                elemTypeName,
                TryGetKnownCountOrLengthExpression(unwrappedInput, values)
            );
            var guardOpen = inputIsImmutableArray
                ? $"if ({values}.IsDefault is false) "
                : string.Empty;
            coreCreation =
                $"((global::System.Func<{unwrappedOutTypeName}>)(() => {{ var {resVar} = {concreteNew}; {guardOpen}foreach (var {itemVar} in {values}) {resVar}.Add({convertElement(itemVar)}); return {resVar}; }}))()";
        }

        if (inputNullable)
        {
            var fallback = outputNullable ? $"({outFullTypeName})null" : "default!";
            return $"({input} is null ? {fallback} : {coreCreation})";
        }
        return coreCreation;
    }

    private string BuildNestedDictionaryValueExpression(
        string input,
        bool inputNullable,
        bool outputNullable,
        ITypeSymbol outputOuterType,
        ITypeSymbol unwrappedOutput,
        ITypeSymbol outputKey,
        ITypeSymbol outputValue,
        Func<string, string> convertKey,
        Func<string, string> convertValue
    )
    {
        var id = NextVariableId();
        var itemVar = $"__kv{id}";
        var resVar = $"__dict{id}";
        var keyName = outputKey.GetGlobalFullName(includeNullability: true);
        var valName = outputValue.GetGlobalFullName(includeNullability: true);
        var outFullTypeName = outputOuterType.GetGlobalFullName(includeNullability: true);
        var unwrappedOutTypeName = unwrappedOutput.GetGlobalFullName(includeNullability: false);

        string coreCreation;
        if (
            ImmutableCollectionMappingProcessor.GetImmutableCollectionKind(unwrappedOutput)
            is string outKind
        )
        {
            var pairType = $"global::System.Collections.Generic.KeyValuePair<{keyName}, {valName}>";
            var selected =
                $"global::System.Linq.Enumerable.Select({input}, {itemVar} => new {pairType}({convertKey($"{itemVar}.Key")}, {convertValue($"{itemVar}.Value")}))";
            coreCreation = ImmutableCollectionMappingProcessor.BuildImmutableDictionaryFactory(
                outKind,
                keyName,
                valName,
                selected
            );
        }
        else
        {
            var concreteNew = unwrappedOutput is INamedTypeSymbol { TypeKind: TypeKind.Interface }
                ? $"new global::System.Collections.Generic.Dictionary<{keyName}, {valName}>()"
                : $"new {unwrappedOutTypeName}()";
            coreCreation =
                $"((global::System.Func<{unwrappedOutTypeName}>)(() => {{ var {resVar} = {concreteNew}; foreach (var {itemVar} in {input}) {resVar}.Add({convertKey($"{itemVar}.Key")}, {convertValue($"{itemVar}.Value")}); return {resVar}; }}))()";
        }

        if (inputNullable)
        {
            var fallback = outputNullable ? $"({outFullTypeName})null" : "default!";
            return $"({input} is null ? {fallback} : {coreCreation})";
        }
        return coreCreation;
    }

    private static string BuildConcreteLinearNewExpression(
        ITypeSymbol unwrappedOutput,
        string elemTypeName,
        string? capacityExpr
    )
    {
        var capArg = capacityExpr ?? string.Empty;
        if (unwrappedOutput is INamedTypeSymbol { TypeKind: TypeKind.Interface } iface)
        {
            var meta =
                $"{iface.OriginalDefinition.ContainingNamespace}.{iface.OriginalDefinition.MetadataName}";
            return meta == "System.Collections.Generic.ISet`1"
                ? $"new global::System.Collections.Generic.HashSet<{elemTypeName}>()"
                : $"new global::System.Collections.Generic.List<{elemTypeName}>({capArg})";
        }
        var namedOut = (INamedTypeSymbol)unwrappedOutput;
        var fullOut = namedOut.GetGlobalFullName(includeNullability: false);
        var outMeta =
            $"{namedOut.OriginalDefinition.ContainingNamespace}.{namedOut.OriginalDefinition.MetadataName}";
        return outMeta == "System.Collections.Generic.List`1"
            ? $"new {fullOut}({capArg})"
            : $"new {fullOut}()";
    }

    internal static string? TryGetKnownCountOrLengthExpression(
        ITypeSymbol unwrappedInput,
        string inputAccess
    )
    {
        if (unwrappedInput is IArrayTypeSymbol { Rank: 1 })
            return $"{inputAccess}.Length";
        if (
            ImmutableCollectionMappingProcessor.GetImmutableCollectionKind(unwrappedInput)
            is string kind
        )
        {
            return kind == "ImmutableArray"
                ? $"({inputAccess}.IsDefault ? 0 : {inputAccess}.Length)"
                : $"{inputAccess}.Count";
        }
        if (
            unwrappedInput.TryGetGenericTypeArguments(TypeFullNames.ICollectionT, out _)
            || unwrappedInput.TryGetGenericTypeArguments(
                "System.Collections.Generic.IReadOnlyCollection<T>",
                out _
            )
        )
        {
            return $"{inputAccess}.Count";
        }
        return null;
    }

    private static bool TryExtractLinearElementType(ITypeSymbol type, out ITypeSymbol element)
    {
        if (type is IArrayTypeSymbol { Rank: 1 } array)
        {
            element = array.ElementType;
            return true;
        }
        if (
            type is INamedTypeSymbol named
            && ImmutableCollectionMappingProcessor.GetImmutableCollectionKind(type) is string kind
            && ImmutableCollectionMappingProcessor.IsDictionaryKind(kind) is false
        )
        {
            element = named.TypeArguments[0];
            return true;
        }
        if (type.TryGetGenericTypeArguments(TypeFullNames.ICollectionT, out var args))
        {
            element = args[0];
            return true;
        }
        element = null!;
        return false;
    }

    private static bool TryExtractDictionaryKeyValueTypes(
        ITypeSymbol type,
        out ITypeSymbol key,
        out ITypeSymbol value
    )
    {
        if (
            type is INamedTypeSymbol named
            && ImmutableCollectionMappingProcessor.IsDictionaryKind(
                ImmutableCollectionMappingProcessor.GetImmutableCollectionKind(type)
            )
        )
        {
            key = named.TypeArguments[0];
            value = named.TypeArguments[1];
            return true;
        }
        if (type.TryGetGenericTypeArguments(TypeFullNames.IDictionaryT, out var args))
        {
            key = args[0];
            value = args[1];
            return true;
        }
        key = null!;
        value = null!;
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
            && configType.GetBaseType(TypeFullNames.MapConfigClass) is not null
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

        var hasAccessibleCtor = targetType.HasAccessibleParameterlessConstructorInContext(
            compilation,
            containerSymbol
        );

        var requiredTargetMembers = GetRequiredMemberNames(targetType);
        if (requiredTargetMembers.Count > 0)
        {
            var sourceMemberNames = GetPotentialMappedTargetNames(sourceType, targetName, info);
            if (requiredTargetMembers.Any(req => sourceMemberNames.Contains(req) is false))
                hasAccessibleCtor = false;
        }

        return new NestedElementTargetInfo(
            TargetTypeKey: targetType.GetGlobalFullName(includeNullability: false),
            Direction: direction,
            MapToName: mapToName,
            MapFromName: mapFromName,
            ExtensionClassFullName: extensionClassFullName,
            HasAccessibleParameterlessTargetCtor: hasAccessibleCtor,
            IsAsyncTo: isAsyncTo,
            IsAsyncFrom: isAsyncFrom
        );
    }

    private static System.Collections.Generic.HashSet<string> GetRequiredMemberNames(
        INamedTypeSymbol targetType
    )
    {
        var result = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
        var hasSetsRequired = targetType.InstanceConstructors.Any(static c =>
            c.Parameters.Length == 0
            && c.HasAttribute(
                "global::System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute"
            )
        );
        if (hasSetsRequired)
            return result;
        for (var current = targetType; current is not null; current = current.BaseType)
        {
            foreach (var prop in current.GetMembers().OfType<IPropertySymbol>())
            {
                if (prop.IsRequired)
                    result.Add(prop.Name);
            }
            foreach (var fld in current.GetMembers().OfType<IFieldSymbol>())
            {
                if (fld.IsRequired)
                    result.Add(fld.Name);
            }
        }
        return result;
    }

    private static System.Collections.Generic.HashSet<string> GetPotentialMappedTargetNames(
        INamedTypeSymbol sourceType,
        string targetName,
        AttributeInfo mapTargetInfo
    )
    {
        var ignoredProps = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
        if (mapTargetInfo.TryGetParams<string>("IgnoreProperties", out var igP))
            ignoredProps.UnionWith(igP);
        var ignoredFields = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
        if (mapTargetInfo.TryGetParams<string>("IgnoreFields", out var igF))
            ignoredFields.UnionWith(igF);
        var mapFields = mapTargetInfo.TryGetParam<bool>("MapFields", out var mf) && mf;
        var mapParentProps =
            mapTargetInfo.TryGetParam<bool>("MapParentProperties", out var mpp) && mpp;
        var mapParentFields =
            mapTargetInfo.TryGetParam<bool>("MapParentFields", out var mpf) && mpf;

        var result = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
        for (
            var current = sourceType;
            current is not null;
            current = mapParentProps || mapParentFields ? current.BaseType : null
        )
        {
            var isOwn = SymbolEqualityComparer.Default.Equals(current, sourceType);
            if (isOwn || mapParentProps)
            {
                foreach (var prop in current.GetMembers().OfType<IPropertySymbol>())
                {
                    if (
                        prop.IsStatic
                        || prop.IsIndexer
                        || ignoredProps.Contains(prop.Name)
                        || prop.HasAttribute(TypeFullNames.MapIgnorePropertyAttribute)
                    )
                        continue;
                    AddMappedNamesFromMember(
                        prop,
                        targetName,
                        TypeFullNames.MapPropertyAttribute,
                        "PropertyName",
                        result
                    );
                }
            }
            if (mapFields && (isOwn || mapParentFields))
            {
                foreach (var fld in current.GetMembers().OfType<IFieldSymbol>())
                {
                    if (
                        fld.IsStatic
                        || fld.IsConst
                        || fld.IsImplicitlyDeclared
                        || ignoredFields.Contains(fld.Name)
                        || fld.HasAttribute(TypeFullNames.MapIgnoreFieldAttribute)
                    )
                        continue;
                    AddMappedNamesFromMember(
                        fld,
                        targetName,
                        TypeFullNames.MapFieldAttribute,
                        "FieldName",
                        result
                    );
                }
            }
        }
        return result;
    }

    private static void AddMappedNamesFromMember(
        ISymbol member,
        string targetName,
        string attrFullName,
        string paramName,
        System.Collections.Generic.HashSet<string> destination
    )
    {
        foreach (var attr in member.GetAttributes(attrFullName))
        {
            var info = attr.GetInfo();
            if (info is null)
                continue;
            var attrTarget = info.TryGetParam<INamedTypeSymbol>("TargetType", out var tt)
                ? tt.Name
                : info.GetParam<string>("TargetName");
            if (attrTarget != targetName)
                continue;
            if (attr.NamedArguments.Any(static x => x.Key == "Ignore" && x.Value.Value is true))
                return;
            if (
                info.TryGetParam<string>(paramName, out var renamed)
                && string.IsNullOrWhiteSpace(renamed) is false
            )
            {
                destination.Add(renamed);
                return;
            }
        }
        destination.Add(member.Name);
    }

    internal bool TryFindNestedTarget(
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
        var mapTargetAttributes = mapTargetAttrSymbol is not null
            ? sourceType.GetAttributes(mapTargetAttrSymbol)
            : sourceType.GetAttributes(TypeFullNames.MapTargetAttribute);
        foreach (var attribute in mapTargetAttributes)
        {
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

        // 2. 查找同一 [MapSource] 容器声明的嵌套映射 (无需合并全局 CompilationProvider)
        var targetKey = targetType.GetGlobalFullName(includeNullability: false);
        if (_context.ClassInfo.OutputContainerSymbol is INamedTypeSymbol localContainer)
        {
            var mapSourceAttrSymbol = compilation.GetTypeByMetadataName(
                TypeFullNames.MapSourceAttributeFullName
            );
            var sourceAttrs = mapSourceAttrSymbol is not null
                ? localContainer.GetAttributes(mapSourceAttrSymbol)
                : localContainer.GetAttributes(TypeFullNames.MapSourceAttribute);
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
                targetInfo = BuildNestedTargetInfo(
                    compilation,
                    sourceType,
                    targetType,
                    info,
                    localContainer.GetGlobalFullName(includeNullability: false),
                    localContainer
                );
                return true;
            }
        }

        // 3. 查找其他外部 [MapSource] 容器声明的嵌套映射
        _context.NeedsExternalMapSources = true;
        var sourceKey = sourceType.GetGlobalFullName(includeNullability: false);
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
                    targetInfo = externalTargets[i];
                    return true;
                }
            }
        }

        targetInfo = default;
        return false;
    }
}
