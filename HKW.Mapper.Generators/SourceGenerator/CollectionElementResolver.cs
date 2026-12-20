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

internal sealed class CollectionElementResolver
{
    private readonly MapperGenerationContext _context;

    internal CollectionElementResolver(MapperGenerationContext context)
    {
        _context = context;
    }

    internal bool TryGetElementMapping(
        INamedTypeSymbol sourceType,
        INamedTypeSymbol targetType,
        out CollectionElementMapping mapping
    )
    {
        var unwrappedSource =
            ConverterMappingProcessor.UnwrapNullable(sourceType) as INamedTypeSymbol ?? sourceType;
        var unwrappedTarget =
            ConverterMappingProcessor.UnwrapNullable(targetType) as INamedTypeSymbol ?? targetType;
        var sourceNullable = ConverterMappingProcessor.IsNullable(sourceType);
        var targetNullable = ConverterMappingProcessor.IsNullable(targetType);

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
            TryFindNestedTarget(unwrappedSource, unwrappedTarget, out var nested) is false
            || nested.HasAccessibleParameterlessTargetCtor is false
        )
            return false;

        var canMapTo = nested.Direction.HasFlag(MapDirections.To);
        var canInstantiateSource =
            unwrappedSource.IsAbstract is false
            && (
                unwrappedSource.IsValueType
                || unwrappedSource.InstanceConstructors.Any(constructor =>
                    constructor.Parameters.Length == 0
                    && constructor.IsAccessibleFromCurrentAssembly(_context.ClassInfo.Compilation)
                )
            );
        var canMapFrom = nested.Direction.HasFlag(MapDirections.From) && canInstantiateSource;
        if (canMapTo is false && canMapFrom is false)
            return false;

        var targetTypeName = unwrappedTarget.GetGlobalFullName(includeNullability: false);
        var sourceTypeName = unwrappedSource.GetGlobalFullName(includeNullability: false);
        var captured = nested;

        Func<string, string>? toTarget = null;
        if (canMapTo)
        {
            toTarget = value =>
            {
                var inputExpr =
                    unwrappedSource.IsValueType && sourceNullable ? $"{value}.Value" : value;
                var call =
                    $"{captured.ExtensionClassFullName}.{captured.MapToName}({inputExpr}, new {targetTypeName}())";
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
                    unwrappedTarget.IsValueType && targetNullable ? $"{value}.Value" : value;
                var call = unwrappedSource.IsValueType
                    ? $"((global::System.Func<{sourceTypeName}>)(() => {{ var mapped = new {sourceTypeName}(); {captured.ExtensionClassFullName}.{captured.MapFromName}(ref mapped, {inputExpr}); return mapped; }}))()"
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

    internal static bool TryGetGeneric(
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

        var hasAccessibleCtor =
            targetType.IsAbstract is false
            && targetType.InstanceConstructors.Any(c =>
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
        _context.NeedsExternalMapSources = true;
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
}
