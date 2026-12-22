using System;
using System.Collections.Generic;
using System.Linq;
using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;

namespace HKW.Mapper.SourceGenerator;

internal class MapTargetInfo : IEquatable<MapTargetInfo>
{
    public const string SourceParamName = "source";
    public const string TargetParamName = "target";

#pragma warning disable CS8618, S3776
    public MapTargetInfo(
        ClassInfo classInfo,
        INamedTypeSymbol sourceType,
        AttributeData attributeData
    )
#pragma warning restore CS8618, S3776
    {
        ClassInfo = classInfo;
        SourceType = sourceType;
        MapTargetLocation = attributeData.GetSafeLocation();
        var attributeInfo = attributeData.GetInfo()!;

        if (attributeInfo.TryGetParam<INamedTypeSymbol>("TargetType", out var targetType))
        {
            TargetType = targetType;
        }
        else
        {
            IsInvalid = true;
            return;
        }

        if (attributeInfo.TryGetParam<INamedTypeSymbol>("Config", out var configType))
        {
            var configBase = configType.GetBaseType(TypeFullNames.MapConfigClass);
            if (configBase is null)
            {
                classInfo.Diagnostics.Report(
                    Descriptors.InvalidMapConfigType,
                    MapTargetLocation,
                    configType.GetName()
                );
                IsInvalid = true;
                return;
            }
            if (
                sourceType.SymbolEquals(configBase.TypeArguments[0]) is false
                || TargetType?.SymbolEquals(configBase.TypeArguments[1]) is not true
            )
            {
                classInfo.Diagnostics.Report(
                    Descriptors.MapConfigGenericTypeMismatch,
                    MapTargetLocation,
                    configBase.TypeArguments[0].GetName(),
                    configBase.TypeArguments[1].GetName(),
                    sourceType.GetName(),
                    TargetType?.GetName()
                );
                IsInvalid = true;
                return;
            }
            if (classInfo.IsSymbolAccessible(configType) is false)
            {
                classInfo.Diagnostics.Report(
                    Descriptors.MapConfigNotInstantiable,
                    MapTargetLocation,
                    configType.GetName(),
                    sourceType.GetName(),
                    TargetType.GetName()
                );
                IsInvalid = true;
                return;
            }

            var parsedConfig = new MapConfigInfo(classInfo, configType);
            if (
                parsedConfig.RequiresInstanceForAnyDirection
                && configType.IsInstantiableMapConfig(
                    sourceType,
                    TargetType,
                    classInfo.Compilation,
                    classInfo.OutputContainerSymbol
                )
                    is false
            )
            {
                classInfo.Diagnostics.Report(
                    Descriptors.MapConfigNotInstantiable,
                    MapTargetLocation,
                    configType.GetName(),
                    sourceType.GetName(),
                    TargetType.GetName()
                );
                IsInvalid = true;
                return;
            }

            ConfigInfo = parsedConfig;
        }

        TargetName = attributeInfo.GetParam<string>("TargetName");
        if (string.IsNullOrWhiteSpace(TargetName))
            TargetName = TargetType.Name;

        if (IsInvalid)
            return;

        if (attributeInfo.TryGetParam<MapDirections>("Direction", out var direction))
            Direction = direction;

        if (
            SourceType.IsValueType
            && SourceType.IsReadOnly
            && Direction.HasFlag(MapDirections.From)
        )
        {
            classInfo.Diagnostics.Report(
                Descriptors.ReadOnlyStructCannotMapFrom,
                MapTargetLocation,
                SourceType.GetName()
            );
            Direction &= ~MapDirections.From;
        }

        if (attributeInfo.TryGetParam<bool>("MapFields", out var mapFields))
            MapFields = mapFields;
        if (attributeInfo.TryGetParam<bool>("MapParentProperties", out var mapParentProperties))
            MapParentProperties = mapParentProperties;
        if (attributeInfo.TryGetParam<bool>("MapParentFields", out var mapParentFields))
            MapParentFields = mapParentFields;
        if (attributeInfo.TryGetParam<bool>("GenerateProjection", out var generateProjection))
            GenerateProjection = generateProjection;

        if (attributeInfo.TryGetParams<string>("IgnoreProperties", out var ignoreProperties))
        {
            AttributeIgnoreProperties.UnionWith(ignoreProperties);
            IgnoreProperties.UnionWith(ignoreProperties);
        }
        if (attributeInfo.TryGetParams<string>("IgnoreFields", out var ignoreFields))
        {
            AttributeIgnoreFields.UnionWith(ignoreFields);
            IgnoreFields.UnionWith(ignoreFields);
        }

        if (ConfigInfo is not null)
        {
            IgnoreProperties.UnionWith(ConfigInfo.IgnoreProperties);
            IgnoreFields.UnionWith(ConfigInfo.IgnoreFields);
        }

        var resolvedTargetType = TargetType;
        // 属性优先于同名字段, 派生类型成员优先于基类成员
        for (var type = resolvedTargetType; type is not null; type = type.BaseType)
        {
            foreach (
                var property in type.GetMembers()
                    .OfType<IPropertySymbol>()
                    .Where(x => x.IsIndexer is false && classInfo.IsMappableMember(x))
            )
                MemberByName.TryAdd(property.Name, new(property));
        }
        if (MapFields)
        {
            for (var type = resolvedTargetType; type is not null; type = type.BaseType)
            {
                foreach (
                    var field in type.GetMembers()
                        .OfType<IFieldSymbol>()
                        .Where(x =>
                            x.IsStatic is false
                            && x.IsConst is false
                            && x.IsImplicitlyDeclared is false
                            && classInfo.IsMappableMember(x)
                        )
                )
                    MemberByName.TryAdd(field.Name, new(field));
            }
        }
        var lowestAccessibility = sourceType.GetLowestAccessibility(resolvedTargetType);
        var resolvedTargetTypeName = resolvedTargetType.GetGlobalFullName(
            includeNullability: false
        );
        var sourceTypeName = SourceType.GetGlobalFullName(includeNullability: false);
        // MapTo扩展方法
        MapToMethod = new(
            ConfigInfo?.MapTo.IsAsync is true
                ? $"{GeneratorHelper.TaskTypeFullName}<{resolvedTargetTypeName}>"
                : resolvedTargetTypeName,
            MapToName,
            string.Empty
        )
        {
            IsAsync = ConfigInfo?.MapTo.IsAsync is true,
            IsStatic = true,
            Accessibility = lowestAccessibility,
            Params =
            [
                new(sourceTypeName, SourceParamName) { GenerateType = ParameterGenerateType.This },
                new(resolvedTargetTypeName, TargetParamName),
            ],
        };

        // MapFrom扩展方法
        MapFromMethod = new(
            ConfigInfo?.MapFrom.IsAsync is true
                ? $"{GeneratorHelper.TaskTypeFullName}<{sourceTypeName}>"
                : sourceTypeName,
            MapFromName,
            string.Empty
        )
        {
            IsAsync = ConfigInfo?.MapFrom.IsAsync is true,
            IsStatic = true,
            Accessibility = lowestAccessibility,
            Params =
            [
                SourceType.IsValueType
                    ? new($"ref {sourceTypeName}", SourceParamName)
                    {
                        GenerateType = ParameterGenerateType.This,
                    }
                    : new(sourceTypeName, SourceParamName)
                    {
                        GenerateType = ParameterGenerateType.This,
                    },
                new(resolvedTargetTypeName, TargetParamName),
            ],
        };
    }

    public ClassInfo ClassInfo { get; }
    public INamedTypeSymbol SourceType { get; }
    public string TargetName { get; }
    public string MapToName =>
        $"MapTo"
        + $"{(TargetName == TargetType.Name ? "" : TargetName)}"
        + $"{(ConfigInfo?.MapTo.IsAsync is true ? "Async" : "")}";
    public string MapFromName =>
        $"MapFrom"
        + $"{(TargetName == TargetType.Name ? "" : TargetName)}"
        + $"{(ConfigInfo?.MapFrom.IsAsync is true ? "Async" : "")}";

    public Dictionary<string, MapMemberInfo> MemberByName { get; } = [];
    public HashSet<string> IgnoreProperties { get; } = new(StringComparer.Ordinal);
    public HashSet<string> IgnoreFields { get; } = new(StringComparer.Ordinal);
    public HashSet<string> AttributeIgnoreProperties { get; } = new(StringComparer.Ordinal);
    public HashSet<string> AttributeIgnoreFields { get; } = new(StringComparer.Ordinal);
    public Location MapTargetLocation { get; }

    public bool IsInvalid { get; }

    public INamedTypeSymbol TargetType { get; }
    public MapDirections Direction { get; private set; } = MapDirections.Both;
    public bool MapFields { get; }
    public bool MapParentProperties { get; }
    public bool MapParentFields { get; }
    public bool GenerateProjection { get; }
    public string ProjectionSuffix => TargetName == TargetType.Name ? string.Empty : TargetName;
    public string ProjectionPropertyName => $"MapTo{ProjectionSuffix}Projection";
    public string ProjectToMethodName => $"ProjectTo{ProjectionSuffix}";

    public MethodGenerateInfo MapToMethod { get; }
    public MethodGenerateInfo MapFromMethod { get; }
    public List<MethodGenerateInfo> MapToCreationMethods { get; } = [];
    public FieldGenerateInfo? ProjectionField { get; set; }
    public PropertyGenerateInfo? ProjectionProperty { get; set; }
    public MethodGenerateInfo? ProjectToMethod { get; set; }
    public List<MapConstructorInfo> Constructors { get; } = [];
    public Dictionary<string, string> CreationInitializers { get; } = new(StringComparer.Ordinal);
    public HashSet<string> CreationRequiredSettableMembers { get; } = new(StringComparer.Ordinal);
    public HashSet<string> ContextDependentRequiredSettableMembers { get; } =
        new(StringComparer.Ordinal);
    public HashSet<string> IgnoredRequiredTargetMembers { get; } = new(StringComparer.Ordinal);

    public MapConfigInfo? ConfigInfo { get; }

    public bool AddConstructor(IMethodSymbol constructor, bool isAutomatic, Location location)
    {
        if (
            Constructors.Any(existing =>
                existing.Constructor.Parameters.Length == constructor.Parameters.Length
                && existing
                    .Constructor.Parameters.Select(x => x.Type)
                    .Zip(constructor.Parameters.Select(x => x.Type), (left, right) =>
                        left.SymbolEquals(right)
                    )
                    .All(equal => equal)
            )
        )
            return false;
        Constructors.Add(new(constructor, isAutomatic, location));
        return true;
    }

    #region IEquatable
    public override int GetHashCode()
    {
        return StringComparer.Ordinal.GetHashCode(TargetName);
    }

    public override bool Equals(object obj)
    {
        return Equals(obj as MapTargetInfo);
    }

    public bool Equals(MapTargetInfo? other)
    {
        if (other is null)
            return false;
        return string.Equals(TargetName, other.TargetName, StringComparison.Ordinal);
    }
    #endregion
}

internal sealed class MapConstructorInfo(
    IMethodSymbol constructor,
    bool isAutomatic,
    Location location
)
{
    public IMethodSymbol Constructor { get; } = constructor;
    public bool IsAutomatic { get; } = isAutomatic;
    public Location Location { get; } = location;
}
