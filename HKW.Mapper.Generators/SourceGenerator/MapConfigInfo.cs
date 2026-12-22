using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace HKW.Mapper.SourceGenerator;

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
    public bool RequiresInstanceForAnyDirection =>
        HasAnyStaticOnlyContent is false
        || Converters.Values.Any(static x => x.Property.IsStatic is false)
        || CompositeConverters.Values.Any(static x => x.Property.IsStatic is false)
        || MapTo.HasActions
        || MapFrom.HasActions;

    public bool RequiresInstanceForTo =>
        MapTo.HasInstanceActions
        || Converters.Values.Any(static x => x.Property.IsStatic is false)
        || CompositeConverters.Values.Any(static x => x.Property.IsStatic is false);

    public bool RequiresInstanceForFrom =>
        MapFrom.HasInstanceActions
        || Converters.Values.Any(static x => x.Property.IsStatic is false)
        || CompositeConverters.Values.Any(static x => x.Property.IsStatic is false);

    private bool HasAnyStaticOnlyContent =>
        Converters.Values.Any(static x => x.Property.IsStatic)
        || CompositeConverters.Values.Any(static x => x.Property.IsStatic)
        || HasStaticIgnoreList;

    public bool HasStaticIgnoreList { get; private set; }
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

        if (propertySymbol.IsStatic)
            HasStaticIgnoreList = true;
        if (propertySymbol.Name == "IgnoreProperties")
            IgnorePropertiesLocation = propertySyntax.GetLocation();
        else
            IgnoreFieldsLocation = propertySyntax.GetLocation();

        var expressions = propertySyntax.Initializer?.Value.GetInlineArrayExpressions();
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
        if (propertySymbol.Type is not INamedTypeSymbol namedType)
            return false;
        var originalDefName = namedType.OriginalDefinition.GetGlobalFullName(
            includeNullability: false
        );
        if (
            originalDefName != TypeFullNames.MapConfigMemberConverter
            && originalDefName != TypeFullNames.MapTypedConfigMemberConverter
        )
            return false;
        if (propertySymbol.DeclaringSyntaxReferences.Length < 1)
            return false;
        var syntaxReference = propertySymbol.DeclaringSyntaxReferences[0];
        if (syntaxReference.GetSyntax() is not PropertyDeclarationSyntax propertySyntax)
            return false;

        var semanticModel = _classInfo.Compilation.GetSemanticModel(propertySyntax.SyntaxTree);
        // 获取属性初始化器来解析参数
        var argumentList = propertySyntax.Initializer?.Value.GetObjectCreationArgumentList();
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
        if (propertySymbol.Type is not INamedTypeSymbol namedType)
            return false;
        var originalDefName = namedType.OriginalDefinition.GetGlobalFullName(
            includeNullability: false
        );
        if (
            originalDefName != TypeFullNames.MapConfigCompositeMemberConverter
            && originalDefName != TypeFullNames.MapTypedConfigCompositeMemberConverter
        )
            return false;
        if (
            propertySymbol.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax()
            is not PropertyDeclarationSyntax propertySyntax
        )
            return false;

        var argumentList = propertySyntax.Initializer?.Value.GetObjectCreationArgumentList();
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
        var targetExpressions = argumentList.Arguments[1].Expression.GetInlineArrayExpressions();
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

        if (_classInfo.IsSymbolAccessible(methodSymbol) is false)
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

    public bool HasActions =>
        StartActions.Count > 0
        || EndActions.Count > 0
        || BeforePropertyActions.Count > 0
        || AfterPropertyActions.Count > 0
        || ReplacePropertyActions.Count > 0;

    public bool HasInstanceActions =>
        StartActions.Any(static x => x.IsStatic is false)
        || EndActions.Any(static x => x.IsStatic is false)
        || BeforePropertyActions.Values.Any(static x => x.IsStatic is false)
        || AfterPropertyActions.Values.Any(static x => x.IsStatic is false)
        || ReplacePropertyActions.Values.Any(static x => x.IsStatic is false);
}
