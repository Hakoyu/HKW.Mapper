using System.Collections.Immutable;
using System.Text;
using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace HKW.Mapper.SourceGenerator;

internal class ClassInfo
{
    public ClassInfo(
        DiagnosticBag diagnostics,
        Compilation compilation,
        TypeDeclarationSyntax? classSyntax,
        INamedTypeSymbol classSymbol,
        List<AttributeData> attributeDatas,
        INamedTypeSymbol? outputContainerSymbol = null,
        TypeDeclarationSyntax? outputContainerSyntax = null
    )
    {
        Diagnostics = diagnostics;
        Compilation = compilation;
        ClassSyntax = classSyntax;
        ClassSymbol = classSymbol;
        OutputContainerSymbol = outputContainerSymbol;
        OutputContainerSyntax = outputContainerSyntax;
        Name = classSymbol.Name;
        Namespace = classSymbol.ContainingNamespace.ToString();

        foreach (var attributeData in attributeDatas)
        {
            var mapTarget = new MapTargetInfo(this, classSymbol, attributeData);
            if (mapTarget.IsInvalid)
                continue;
            if (MapTargets.Add(mapTarget) is false)
            {
                Diagnostics.Report(
                    Descriptors.DuplicateMapMethodName,
                    attributeData.GetSafeLocation(),
                    mapTarget.TargetName
                );
            }
        }
        ResolveMapConstructors();
        // 分析所有成员
        foreach (
            var propertySymbol in classSymbol
                .GetMembers()
                .OfType<IPropertySymbol>()
                .Where(IsMappableMember)
        )
        {
            if (propertySymbol.IsStatic)
                continue;
            Properties.Add(new(propertySymbol));
        }
        foreach (
            var fieldSymbol in classSymbol
                .GetMembers()
                .OfType<IFieldSymbol>()
                .Where(IsMappableField)
        )
            Fields.Add(new(fieldSymbol));

        if (MapTargets.Any(x => x.MapParentProperties || x.MapParentFields))
        {
            var memberNames = new HashSet<string>(
                Properties.Concat(Fields).Select(x => x.Name),
                StringComparer.Ordinal
            );
            for (var type = classSymbol.BaseType; type is not null; type = type.BaseType)
            {
                if (MapTargets.Any(x => x.MapParentProperties))
                {
                    foreach (
                        var propertySymbol in type.GetMembers()
                            .OfType<IPropertySymbol>()
                            .Where(IsMappableMember)
                    )
                    {
                        if (
                            propertySymbol.IsStatic || memberNames.Add(propertySymbol.Name) is false
                        )
                            continue;
                        ParentProperties.Add(new(propertySymbol));
                    }
                }
                if (MapTargets.Any(x => x.MapParentFields))
                {
                    foreach (
                        var fieldSymbol in type.GetMembers()
                            .OfType<IFieldSymbol>()
                            .Where(IsMappableField)
                    )
                    {
                        if (memberNames.Add(fieldSymbol.Name) is false)
                            continue;
                        ParentFields.Add(new(fieldSymbol));
                    }
                }
            }
        }
    }

    public Compilation Compilation { get; }
    public DiagnosticBag Diagnostics { get; }
    public string Namespace { get; }
    public string Name { get; }
    public string TypeName =>
        ClassSymbol.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
    public string FullName =>
        ClassSymbol.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
    public string FullTypeName => FullName;
    public TypeDeclarationSyntax? ClassSyntax { get; }
    public INamedTypeSymbol ClassSymbol { get; }
    public INamedTypeSymbol? OutputContainerSymbol { get; }
    public TypeDeclarationSyntax? OutputContainerSyntax { get; }
    public bool UsesExternalContainer => OutputContainerSymbol is not null;
    public string ExtensionClassFullName =>
        UsesExternalContainer
            ? OutputContainerSymbol!.GetGlobalFullName(includeNullability: false)
            : $"global::HKW.Mapper.{ClassSourceWriter.BuildExtensionClassName(ClassSymbol)}";

    public HashSet<MapTargetInfo> MapTargets { get; } = [];

    public HashSet<MapMemberInfo> Properties { get; } = [];
    public HashSet<MapMemberInfo> ParentProperties { get; } = [];
    public HashSet<MapMemberInfo> Fields { get; } = [];
    public HashSet<MapMemberInfo> ParentFields { get; } = [];

    public List<FieldGenerateInfo> MapConverters { get; } = [];

    internal bool IsMappableMember(ISymbol member) =>
        UsesExternalContainer
            ? Compilation.IsSymbolAccessibleWithin(member, OutputContainerSymbol!)
            : member.DeclaredAccessibility >= Accessibility.Internal;

    private bool IsMappableField(IFieldSymbol field) =>
        field.IsStatic is false
        && field.IsConst is false
        && field.IsImplicitlyDeclared is false
        && IsMappableMember(field);

    private void ResolveMapConstructors()
    {
        var constructorAttributeName = UsesExternalContainer
            ? TypeFullNames.MapSourceConstructorAttribute
            : TypeFullNames.MapConstructorAttribute;
        var attributes = (UsesExternalContainer ? OutputContainerSymbol! : ClassSymbol)
            .GetAttributes()
            .Where(x => x.AttributeClass?.IsName(constructorAttributeName) is true);
        if (UsesExternalContainer)
        {
            attributes = attributes.Where(x =>
                x.ConstructorArguments[0].Value is INamedTypeSymbol sourceType
                && ClassSymbol.SymbolEquals(sourceType)
            );
        }

        foreach (var attribute in attributes)
        {
            var location = attribute.GetSafeLocation();
            var selectorIndex = UsesExternalContainer ? 1 : 0;
            var parameterTypesIndex = UsesExternalContainer ? 2 : 1;
            var selector = attribute.ConstructorArguments[selectorIndex];
            var target = selector.Value is INamedTypeSymbol targetType
                ? MapTargets.FirstOrDefault(x => x.TargetType.SymbolEquals(targetType))
                : MapTargets.FirstOrDefault(x => x.TargetName == selector.Value as string);
            if (target is null)
            {
                Diagnostics.Report(
                    UsesExternalContainer
                        ? Descriptors.MapSourceConstructorTargetNotFound
                        : Descriptors.MapConstructorTargetNotFound,
                    location,
                    selector.Value?.ToString() ?? string.Empty,
                    ClassSymbol.GetName()
                );
                continue;
            }

            var parameterTypes =
                attribute.ConstructorArguments.Length > parameterTypesIndex
                    ? attribute
                        .ConstructorArguments[parameterTypesIndex]
                        .Values.Select(x => x.Value as ITypeSymbol)
                        .Where(x => x is not null)
                        .Cast<ITypeSymbol>()
                        .ToArray()
                    : [];
            var constructors = target
                .TargetType.InstanceConstructors.Where(x =>
                    x.Parameters.Length == parameterTypes.Length
                    && x.Parameters.Select(p => p.Type)
                        .Zip(parameterTypes, (left, right) => left.SymbolEquals(right))
                        .All(equal => equal)
                )
                .ToArray();
            if (constructors.Length == 0)
            {
                Diagnostics.Report(
                    Descriptors.MapConstructorNotFound,
                    location,
                    target.TargetType.GetName(),
                    string.Join(", ", parameterTypes.Select(x => x.GetName()))
                );
                continue;
            }

            var constructor = constructors[0];
            if (target.TargetType.IsAbstract || IsAccessible(constructor) is false)
            {
                Diagnostics.Report(
                    Descriptors.MapConstructorInaccessible,
                    location,
                    target.TargetType.GetName()
                );
                continue;
            }
            if (target.AddConstructor(constructor, isAutomatic: false, location) is false)
            {
                Diagnostics.Report(
                    Descriptors.DuplicateMapConstructor,
                    location,
                    string.Join(", ", parameterTypes.Select(x => x.GetName())),
                    target.TargetName
                );
            }
        }

        foreach (var target in MapTargets)
        {
            if (target.TargetType.IsAbstract)
                continue;
            var parameterless = target.TargetType.InstanceConstructors.FirstOrDefault(x =>
                x.Parameters.Length == 0 && IsAccessible(x)
            );
            if (parameterless is not null)
                target.AddConstructor(parameterless, isAutomatic: true, target.MapTargetLocation);
        }
    }

    private bool IsAccessible(ISymbol symbol) =>
        symbol.IsAccessibleFromCurrentAssembly(Compilation);

    public void AddConverters(INamedTypeSymbol typeSymbol, out string fieldName)
    {
        var typeFullName = typeSymbol.GetGlobalFullName();
        var existing = MapConverters.FirstOrDefault(x => x.TypeName == typeFullName);
        if (existing is not null)
        {
            fieldName = existing.Name;
            return;
        }

        var baseFieldName =
            "_"
            + (UsesExternalContainer ? ClassSymbol.Name.FirstLetterToLower() + "_" : string.Empty)
            + typeSymbol.Name.FirstLetterToLower();
        var candidateName = baseFieldName;
        var count = 0;
        while (MapConverters.Any(x => x.Name == candidateName))
        {
            candidateName = $"{baseFieldName}_{count++}";
        }
        fieldName = candidateName;
        var field = new FieldGenerateInfo(typeSymbol, fieldName)
        {
            Default = "new()",
            IsStatic = true,
        };
        MapConverters.Add(field);
    }
}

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
            var configBase = configType.FindClosedBaseType(TypeFullNames.MapConfigClass);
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
            if (
                configType.IsInstantiableMapConfig(sourceType, TargetType, classInfo.Compilation)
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

            ConfigInfo = new(classInfo, configType);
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
        // 属性优先于同名字段，派生类型成员优先于基类成员。
        for (var type = resolvedTargetType; type is not null; type = type.BaseType)
        {
            foreach (
                var property in type.GetMembers()
                    .OfType<IPropertySymbol>()
                    .Where(classInfo.IsMappableMember)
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

    public MethodGenerateInfo MapToMethod { get; }
    public MethodGenerateInfo MapFromMethod { get; }
    public List<MethodGenerateInfo> MapToCreationMethods { get; } = [];
    public List<MapConstructorInfo> Constructors { get; } = [];
    public Dictionary<string, string> CreationInitializers { get; } = new(StringComparer.Ordinal);
    public HashSet<string> CreationRequiredSettableMembers { get; } = new(StringComparer.Ordinal);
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
        return TargetName.GetHashCode();
    }

    public override bool Equals(object obj)
    {
        return Equals(obj as MapTargetInfo);
    }

    public bool Equals(MapTargetInfo? other)
    {
        if (other is null)
            return false;
        return TargetName == other.TargetName;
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

internal sealed class MapConfigInfo
{
    public const string ConfigName = "__config__";

    public MapConfigInfo(ClassInfo classInfo, INamedTypeSymbol configType)
    {
        _classInfo = classInfo;
        Type = configType;
        var seenMembers = new HashSet<string>(StringComparer.Ordinal);
        for (
            var current = configType;
            current is not null
                && current.OriginalDefinition.GetGlobalFullName(includeNullability: false)
                    != TypeFullNames.MapConfigClass;
            current = current.BaseType
        )
        {
            var declaredConverterSources = new HashSet<string>(StringComparer.Ordinal);
            foreach (var member in current.GetMembers())
            {
                if (member is IPropertySymbol propertySymbol)
                {
                    if (
                        propertySymbol.Name is "IgnoreProperties" or "IgnoreFields"
                        && CheckIgnoredMembers(propertySymbol)
                    )
                        continue;

                    if (seenMembers.Add($"P:{propertySymbol.Name}") is false)
                        continue;

                    if (CheckProperty(propertySymbol, out var sourceName, out var targetName))
                    {
                        if (declaredConverterSources.Add(sourceName) is false)
                        {
                            _classInfo.Diagnostics.Report(
                                Descriptors.DuplicateMapConfigConverter,
                                propertySymbol.GetSafeLocation(),
                                current.GetName(),
                                sourceName
                            );
                            continue;
                        }
                        if (Converters.ContainsKey(sourceName))
                        {
                            continue;
                        }
                        Converters.Add(sourceName, (targetName, propertySymbol));
                    }
                    else if (
                        CheckCompositeProperty(propertySymbol, out sourceName, out var targetNames)
                    )
                    {
                        if (declaredConverterSources.Add(sourceName) is false)
                        {
                            _classInfo.Diagnostics.Report(
                                Descriptors.DuplicateMapConfigConverter,
                                propertySymbol.GetSafeLocation(),
                                current.GetName(),
                                sourceName
                            );
                            continue;
                        }
                        if (CompositeConverters.ContainsKey(sourceName))
                        {
                            continue;
                        }
                        CompositeConverters.Add(sourceName, (targetNames, propertySymbol));
                    }
                }
                else if (member is IMethodSymbol methodSymbol)
                {
                    if (
                        methodSymbol.MethodKind != MethodKind.Ordinary
                        || seenMembers.Add(
                            $"M:{methodSymbol.Name}:{methodSymbol.Parameters.Length}"
                        )
                            is false
                    )
                        continue;
                    CheckMethod(methodSymbol);
                }
            }
        }
    }

    private readonly ClassInfo _classInfo;

    public INamedTypeSymbol Type { get; }
    public Dictionary<string, (string TargetName, IPropertySymbol Property)> Converters { get; } =
    [];
    public Dictionary<
        string,
        (string[] TargetNames, IPropertySymbol Property)
    > CompositeConverters { get; } = [];
    public MapActionInfo MapTo { get; } = new();
    public MapActionInfo MapFrom { get; } = new();
    public HashSet<string> IgnoreProperties { get; } = new(StringComparer.Ordinal);
    public HashSet<string> IgnoreFields { get; } = new(StringComparer.Ordinal);
    public Location IgnorePropertiesLocation { get; private set; } = Location.None;
    public Location IgnoreFieldsLocation { get; private set; } = Location.None;

    private bool CheckIgnoredMembers(IPropertySymbol propertySymbol)
    {
        var destination = propertySymbol.Name switch
        {
            "IgnoreProperties" => IgnoreProperties,
            "IgnoreFields" => IgnoreFields,
            _ => null,
        };
        if (
            destination is null
            || propertySymbol.Type
                is not IArrayTypeSymbol { ElementType.SpecialType: SpecialType.System_String }
            || propertySymbol.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax()
                is not PropertyDeclarationSyntax propertySyntax
        )
            return false;

        if (propertySymbol.Name == "IgnoreProperties")
            IgnorePropertiesLocation = propertySyntax.GetLocation();
        else
            IgnoreFieldsLocation = propertySyntax.GetLocation();

        IEnumerable<ExpressionSyntax>? expressions = propertySyntax.Initializer?.Value switch
        {
            CollectionExpressionSyntax collection => collection
                .Elements.OfType<ExpressionElementSyntax>()
                .Select(x => x.Expression),
            ArrayCreationExpressionSyntax array => array.Initializer?.Expressions,
            ImplicitArrayCreationExpressionSyntax array => array.Initializer.Expressions,
            _ => null,
        };
        if (expressions is null)
        {
            _classInfo.Diagnostics.Report(
                Descriptors.MapConfigIgnoreInitializerCannotBeAnalyzed,
                propertySyntax.GetLocation(),
                propertySymbol.Name
            );
            return true;
        }

        var semanticModel = _classInfo.Compilation.GetSemanticModel(propertySyntax.SyntaxTree);
        var reportedUnanalyzableInitializer = false;
        foreach (var expression in expressions)
        {
            var propertyName = expression.GetConstantString(semanticModel);
            if (string.IsNullOrWhiteSpace(propertyName) is false)
            {
                destination.Add(propertyName!);
                continue;
            }

            if (reportedUnanalyzableInitializer)
                continue;
            _classInfo.Diagnostics.Report(
                Descriptors.MapConfigIgnoreInitializerCannotBeAnalyzed,
                expression.GetLocation(),
                propertySymbol.Name
            );
            reportedUnanalyzableInitializer = true;
        }
        return true;
    }

    private bool CheckProperty(
        IPropertySymbol propertySymbol,
        out string sourceName,
        out string targetName
    )
    {
        // 获取转换器属性并检查
        sourceName = targetName = string.Empty;
        if (propertySymbol.Type.Name != "MapConfigMemberConverter")
            return false;
        if (propertySymbol.DeclaringSyntaxReferences.Length < 1)
            return false;
        var syntaxReference = propertySymbol.DeclaringSyntaxReferences[0];
        if (syntaxReference.GetSyntax() is not PropertyDeclarationSyntax propertySyntax)
            return false;

        var semanticModel = _classInfo.Compilation.GetSemanticModel(propertySyntax.SyntaxTree);
        // 获取属性初始化器来解析参数
        var argumentList = propertySyntax.Initializer?.Value switch
        {
            ImplicitObjectCreationExpressionSyntax creation => creation.ArgumentList,
            ObjectCreationExpressionSyntax creation => creation.ArgumentList,
            _ => null,
        };
        var arguments = argumentList?.Arguments;

        if (arguments is null)
            return false;
        if (arguments.Value.Count == 3)
        {
            // 只有3个参数, 则源成员和目标成员同名
            sourceName = arguments.Value[0].Expression.GetConstantString(semanticModel)!;
            targetName = sourceName;
        }
        else if (arguments.Value.Count == 4)
        {
            sourceName = arguments.Value[0].Expression.GetConstantString(semanticModel)!;
            targetName = arguments.Value[1].Expression.GetConstantString(semanticModel)!;
        }
        if (string.IsNullOrWhiteSpace(sourceName) || string.IsNullOrWhiteSpace(targetName))
        {
            _classInfo.Diagnostics.Report(
                Descriptors.InvalidMapConfigConverterMemberName,
                propertySymbol.GetSafeLocation()
            );
            return false;
        }

        return true;
    }

    private bool CheckCompositeProperty(
        IPropertySymbol propertySymbol,
        out string sourceName,
        out string[] targetNames
    )
    {
        sourceName = string.Empty;
        targetNames = [];
        if (propertySymbol.Type.Name != "MapConfigCompositeMemberConverter")
            return false;
        if (
            propertySymbol.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax()
            is not PropertyDeclarationSyntax propertySyntax
        )
            return false;

        var argumentList = propertySyntax.Initializer?.Value switch
        {
            ImplicitObjectCreationExpressionSyntax creation => creation.ArgumentList,
            ObjectCreationExpressionSyntax creation => creation.ArgumentList,
            _ => null,
        };
        if (argumentList?.Arguments.Count != 4)
        {
            _classInfo.Diagnostics.Report(
                Descriptors.MapConfigCompositeInitializerCannotBeAnalyzed,
                propertySymbol.GetSafeLocation()
            );
            return false;
        }

        var semanticModel = _classInfo.Compilation.GetSemanticModel(propertySyntax.SyntaxTree);
        sourceName = argumentList.Arguments[0].Expression.GetConstantString(semanticModel)!;
        var targetExpression = argumentList.Arguments[1].Expression;
        IEnumerable<ExpressionSyntax>? targetExpressions = targetExpression switch
        {
            CollectionExpressionSyntax collection => collection
                .Elements.OfType<ExpressionElementSyntax>()
                .Select(x => x.Expression),
            ArrayCreationExpressionSyntax array => array.Initializer?.Expressions,
            ImplicitArrayCreationExpressionSyntax array => array.Initializer.Expressions,
            _ => null,
        };
        if (targetExpressions is null)
        {
            _classInfo.Diagnostics.Report(
                Descriptors.MapConfigCompositeInitializerCannotBeAnalyzed,
                propertySymbol.GetSafeLocation()
            );
            return false;
        }

        targetNames = targetExpressions
            .Select(x => x.GetConstantString(semanticModel) ?? string.Empty)
            .ToArray();
        if (
            string.IsNullOrWhiteSpace(sourceName)
            || targetNames.Length < 2
            || targetNames.Any(string.IsNullOrWhiteSpace)
            || targetNames.Distinct(StringComparer.Ordinal).Count() != targetNames.Length
        )
        {
            _classInfo.Diagnostics.Report(
                Descriptors.InvalidMapConfigCompositeMemberNames,
                propertySymbol.GetSafeLocation()
            );
            return false;
        }
        return true;
    }

    private void CheckMethod(IMethodSymbol methodSymbol)
    {
        var mapToAtt = methodSymbol.GetFirstAttribute(TypeFullNames.MapToConfigActionAttribute);
        if (mapToAtt is not null)
            CheckMapAction(methodSymbol, mapToAtt, MapTo);

        var mapFromAtt = methodSymbol.GetFirstAttribute(TypeFullNames.MapFromConfigActionAttribute);
        if (mapFromAtt is not null)
            CheckMapAction(methodSymbol, mapFromAtt, MapFrom);
    }

    private void CheckMapAction(
        IMethodSymbol methodSymbol,
        AttributeData att,
        MapActionInfo actionInfo
    )
    {
        if (methodSymbol.Parameters.Length > 0)
        {
            _classInfo.Diagnostics.Report(
                Descriptors.MapConfigActionCannotHaveParameters,
                methodSymbol.GetSafeLocation()
            );
            return;
        }

        if (methodSymbol.DeclaredAccessibility < Accessibility.Internal)
        {
            _classInfo.Diagnostics.Report(
                Descriptors.MapConfigActionMethodInaccessible,
                methodSymbol.GetSafeLocation()
            );
            return;
        }

        var attributeInfo = att.GetInfo()!;
        if (attributeInfo.TryGetParam<MapConfigActionMode>("Mode", out var mode) is false)
            return;

        if (mode is MapConfigActionMode.Start)
            actionInfo.StartActions.Add(methodSymbol);
        else if (mode is MapConfigActionMode.End)
            actionInfo.EndActions.Add(methodSymbol);
        else
        {
            attributeInfo.TryGetParam<string>("PropertyName", out var name);
            if (string.IsNullOrEmpty(name))
            {
                _classInfo.Diagnostics.Report(
                    Descriptors.InvalidMapConfigActionMemberName,
                    methodSymbol.GetSafeLocation()
                );
                return;
            }
            var result = mode switch
            {
                MapConfigActionMode.BeforeProperty => actionInfo.BeforePropertyActions.TryAdd(
                    name,
                    methodSymbol
                ),
                MapConfigActionMode.AfterProperty => actionInfo.AfterPropertyActions.TryAdd(
                    name,
                    methodSymbol
                ),
                MapConfigActionMode.ReplaceProperty => actionInfo.ReplacePropertyActions.TryAdd(
                    name,
                    methodSymbol
                ),
                _ => true,
            };
            if (result is false)
            {
                _classInfo.Diagnostics.Report(
                    Descriptors.DuplicateMapConfigActionForMember,
                    methodSymbol.GetSafeLocation()
                );
            }
        }

        if (actionInfo.IsAsync is false)
        {
            actionInfo.IsAsync = methodSymbol.ReturnType.IsTaskLike();
        }
    }
}

internal class MapActionInfo
{
    public bool IsAsync { get; set; }
    public List<IMethodSymbol> StartActions { get; } = [];
    public List<IMethodSymbol> EndActions { get; } = [];
    public Dictionary<string, IMethodSymbol> BeforePropertyActions { get; } = [];
    public Dictionary<string, IMethodSymbol> AfterPropertyActions { get; } = [];
    public Dictionary<string, IMethodSymbol> ReplacePropertyActions { get; } = [];
}
