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
        TypeDeclarationSyntax? outputContainerSyntax = null,
        HashSet<string>? sharedContainerMemberNames = null
    )
    {
        Diagnostics = diagnostics;
        Compilation = compilation;
        ClassSyntax = classSyntax;
        ClassSymbol = classSymbol;
        OutputContainerSymbol = outputContainerSymbol;
        OutputContainerSyntax = outputContainerSyntax;
        SharedContainerMemberNames = sharedContainerMemberNames;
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
                .Where(IsMappableProperty)
        )
        {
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
                            .Where(IsMappableProperty)
                    )
                    {
                        if (memberNames.Add(propertySymbol.Name) is false)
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
    public HashSet<string>? SharedContainerMemberNames { get; }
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

    internal bool IsSymbolAccessible(ISymbol symbol) =>
        symbol.IsAccessibleInGeneratedContext(Compilation, OutputContainerSymbol);

    internal bool IsMappableMember(ISymbol member) => IsSymbolAccessible(member);

    internal bool IsMappableProperty(IPropertySymbol property) =>
        property.IsStatic is false && property.IsIndexer is false && IsMappableMember(property);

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
        var attributes = (
            UsesExternalContainer ? OutputContainerSymbol! : ClassSymbol
        ).GetAttributes(constructorAttributeName);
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
            if (target.TargetType.IsValueType)
            {
                var parameterlessStructCtor = target.TargetType.InstanceConstructors.FirstOrDefault(
                    x => x.Parameters.Length == 0 && IsAccessible(x)
                )
                    ?? target.TargetType.Constructors.FirstOrDefault(x =>
                        x.IsStatic is false && x.Parameters.Length == 0
                    );
                if (parameterlessStructCtor is not null)
                {
                    target.AddConstructor(
                        parameterlessStructCtor,
                        isAutomatic: true,
                        target.MapTargetLocation
                    );
                }
                continue;
            }
            var parameterless = target.TargetType.InstanceConstructors.FirstOrDefault(x =>
                x.Parameters.Length == 0 && IsAccessible(x)
            );
            if (parameterless is not null)
                target.AddConstructor(parameterless, isAutomatic: true, target.MapTargetLocation);
        }
    }

    private bool IsAccessible(ISymbol symbol) => IsSymbolAccessible(symbol);

    public void AddConverters(INamedTypeSymbol typeSymbol, out string fieldName)
    {
        var typeFullName = typeSymbol.GetGlobalFullName();
        var existing = MapConverters.FirstOrDefault(x => x.TypeName == typeFullName);
        if (existing is not null)
        {
            fieldName = existing.Name;
            return;
        }

        string baseFieldName;
        if (UsesExternalContainer)
        {
            var sourceHash = HashCodeHelper.ComputeDeterministicStringHash(
                ClassSymbol.GetGlobalFullName(includeNullability: false)
            );
            baseFieldName =
                $"_{ClassSymbol.Name.FirstLetterToLower()}_{sourceHash:x8}_{typeSymbol.Name.FirstLetterToLower()}";
        }
        else
        {
            baseFieldName = $"_{typeSymbol.Name.FirstLetterToLower()}";
        }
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
            IsReadOnly = true,
        };
        MapConverters.Add(field);
    }

    public string AddCompositeTargetNamesField(IReadOnlyList<string> targetMemberNames)
    {
        var literalItems = string.Join(", ", targetMemberNames.Select(x => $"\"{x}\""));
        var initializer = $"new global::System.String[] {{ {literalItems} }}";
        var existing = MapConverters.FirstOrDefault(x =>
            x.TypeName == "global::System.String[]" && x.Default == initializer
        );
        if (existing is not null)
            return existing.Name;

        var identity =
            (
                UsesExternalContainer
                    ? ClassSymbol.GetGlobalFullName(includeNullability: false) + "|"
                    : string.Empty
            ) + string.Join("|", targetMemberNames);
        var hash = HashCodeHelper.ComputeDeterministicStringHash(identity);
        var baseFieldName = $"_compositeTargetNames_{hash:x8}";
        var candidateName = baseFieldName;
        var count = 0;
        while (MapConverters.Any(x => x.Name == candidateName))
        {
            candidateName = $"{baseFieldName}_{count++}";
        }
        var field = new FieldGenerateInfo("global::System.String[]", candidateName)
        {
            Default = initializer,
            IsStatic = true,
            IsReadOnly = true,
        };
        MapConverters.Add(field);
        return candidateName;
    }
}
