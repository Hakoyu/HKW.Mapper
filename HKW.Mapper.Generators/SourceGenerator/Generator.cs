using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace HKW.Mapper.SourceGenerator;

[Generator]
public partial class Generator : IIncrementalGenerator
{
    internal static GeneratorContext GeneratorContext { get; } =
        GeneratorContext.ForType<Generator>();

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var mapSourceConstructorDiagnostics = context
            .SyntaxProvider.ForAttributeWithMetadataName(
                TypeFullNames.MapSourceConstructorAttributeFullName,
                static (node, _) => node is TypeDeclarationSyntax,
                static (attributeContext, _) =>
                    ExtractMapSourceConstructorDiagnostics(attributeContext)
            )
            .Where(static diags => diags.IsEmpty is false)
            .WithTrackingName("MapSourceConstructorDiagnostics");

        context.RegisterSourceOutput(mapSourceConstructorDiagnostics, static (spc, diagnostics) =>
        {
            for (var i = 0; i < diagnostics.Count; i++)
                diagnostics[i].ReportTo(spc);
        });

        var mapTargetOutputs = context
            .SyntaxProvider.ForAttributeWithMetadataName(
                TypeFullNames.MapTargetAttributeFullName,
                static (node, _) => node is TypeDeclarationSyntax,
                static (attributeContext, _) => ExtractMapTarget(attributeContext)
            )
            .Where(static output => output.HasValue)
            .Select(static (output, _) => output!.Value)
            .WithTrackingName("MapTargetOutputs");

        var mapSourceOutputs = context
            .SyntaxProvider.ForAttributeWithMetadataName(
                TypeFullNames.MapSourceAttributeFullName,
                static (node, _) => node is TypeDeclarationSyntax,
                static (attributeContext, _) => ExtractMapSource(attributeContext)
            )
            .Where(static output => output.HasValue)
            .Select(static (output, _) => output!.Value)
            .WithTrackingName("MapSourceOutputs");

        context.RegisterSourceOutput(
            mapTargetOutputs
                .Collect()
                .Select(static (items, _) => DeduplicateOutputs(items))
                .SelectMany(static (items, _) => items.Array),
            static (spc, output) => EmitCandidateOutput(spc, output)
        );

        context.RegisterSourceOutput(
            mapSourceOutputs
                .Collect()
                .Select(static (items, _) => DeduplicateOutputs(items))
                .SelectMany(static (items, _) => items.Array),
            static (spc, output) => EmitCandidateOutput(spc, output)
        );
    }

    private static void EmitCandidateOutput(
        SourceProductionContext spc,
        GeneratedCandidateOutput output
    )
    {
        for (var i = 0; i < output.Diagnostics.Count; i++)
            output.Diagnostics[i].ReportTo(spc);

        for (var i = 0; i < output.Files.Count; i++)
            spc.AddSource(output.Files[i].HintName, output.Files[i].SourceText);
    }

    private static EquatableArray<GeneratedCandidateOutput> DeduplicateOutputs(
        ImmutableArray<GeneratedCandidateOutput> items
    )
    {
        if (items.IsDefaultOrEmpty)
            return EquatableArray<GeneratedCandidateOutput>.Empty;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var unique = new List<GeneratedCandidateOutput>(items.Length);
        for (var i = 0; i < items.Length; i++)
        {
            if (seen.Add(items[i].DeduplicationKey))
                unique.Add(items[i]);
        }
        return new EquatableArray<GeneratedCandidateOutput>(unique);
    }

    private static GeneratedCandidateOutput? ExtractMapTarget(
        GeneratorAttributeSyntaxContext attributeContext
    )
    {
        if (
            attributeContext.TargetSymbol is not INamedTypeSymbol symbol
            || attributeContext.TargetNode is not TypeDeclarationSyntax syntax
        )
            return null;

        var compilation = attributeContext.SemanticModel.Compilation;
        var mapTargetAttrSymbol = compilation.GetTypeByMetadataName(
            TypeFullNames.MapTargetAttributeFullName
        );
        var attributes = symbol
            .GetAttributes()
            .Where(x =>
                mapTargetAttrSymbol is not null
                    ? x.AttributeClass.SymbolEquals(mapTargetAttrSymbol)
                    : x.AttributeClass?.GetGlobalFullName(includeNullability: false)
                        == TypeFullNames.MapTargetAttribute
            )
            .ToList();
        if (attributes.Count == 0)
            return null;

        var diagnostics = new DiagnosticBag();
        var classInfo = new ClassInfo(diagnostics, compilation, syntax, symbol, attributes);
        var externalMapSources = CollectExternalMapSources(compilation);
        MapperGenerator.Generate(classInfo, externalMapSources);
        var file = ClassSourceWriter.Build(classInfo);

        return new GeneratedCandidateOutput(
            DeduplicationKey: $"MapTarget:{symbol.GetGlobalFullName(includeNullability: false)}",
            Files: new EquatableArray<GeneratedFileOutput>(new[] { file }),
            Diagnostics: diagnostics.ToEquatableArray()
        );
    }

    private static GeneratedCandidateOutput? ExtractMapSource(
        GeneratorAttributeSyntaxContext attributeContext
    )
    {
        if (
            attributeContext.TargetSymbol is not INamedTypeSymbol containerSymbol
            || attributeContext.TargetNode is not TypeDeclarationSyntax containerSyntax
        )
            return null;

        var compilation = attributeContext.SemanticModel.Compilation;
        var mapSourceAttrSymbol = compilation.GetTypeByMetadataName(
            TypeFullNames.MapSourceAttributeFullName
        );
        var mapTargetAttrSymbol = compilation.GetTypeByMetadataName(
            TypeFullNames.MapTargetAttributeFullName
        );
        var attributes = containerSymbol
            .GetAttributes()
            .Where(x =>
                mapSourceAttrSymbol is not null
                    ? x.AttributeClass.SymbolEquals(mapSourceAttrSymbol)
                    : x.AttributeClass?.GetGlobalFullName(includeNullability: false)
                        == TypeFullNames.MapSourceAttribute
            )
            .ToList();
        if (attributes.Count == 0)
            return null;

        var deduplicationKey =
            $"MapSource:{containerSymbol.GetGlobalFullName(includeNullability: false)}";

        var diagnostics = new DiagnosticBag();
        if (IsValidMapSourceContainer(containerSymbol, containerSyntax) is false)
        {
            foreach (var attribute in attributes)
                diagnostics.Report(Descriptors.InvalidMapSourceContainer, GetLocation(attribute));
            return new GeneratedCandidateOutput(
                DeduplicationKey: deduplicationKey,
                Files: EquatableArray<GeneratedFileOutput>.Empty,
                Diagnostics: diagnostics.ToEquatableArray()
            );
        }

        var externalMapSources = CollectExternalMapSources(compilation);
        var files = new List<GeneratedFileOutput>();

        foreach (
            var sourceGroup in attributes.GroupBy(GetSourceType, SymbolEqualityComparer.Default)
        )
        {
            if (sourceGroup.Key is not INamedTypeSymbol sourceType)
                continue;

            // 先收集源类型自身 [MapTarget] 已声明的目标名, 用于检测 MAP0048 同名冲突
            var declaredNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var attr in sourceType.GetAttributes())
            {
                var isMapTarget = mapTargetAttrSymbol is not null
                    ? attr.AttributeClass.SymbolEquals(mapTargetAttrSymbol)
                    : attr.AttributeClass?.GetGlobalFullName(includeNullability: false)
                        == TypeFullNames.MapTargetAttribute;
                if (isMapTarget)
                    declaredNames.Add(GetTargetName(attr));
            }

            var validAttributes = new List<AttributeData>();
            foreach (var attribute in sourceGroup)
            {
                var targetName = GetTargetName(attribute);
                if (declaredNames.Add(targetName) is false)
                {
                    diagnostics.Report(
                        Descriptors.DuplicateMapSourceTargetName,
                        GetLocation(attribute),
                        targetName,
                        sourceType.GetName()
                    );
                    continue;
                }
                validAttributes.Add(attribute);
            }

            if (validAttributes.Count == 0)
                continue;

            var sourceSyntax = sourceType
                .DeclaringSyntaxReferences.Select(static x => x.GetSyntax())
                .OfType<TypeDeclarationSyntax>()
                .FirstOrDefault();

            var classInfo = new ClassInfo(
                diagnostics,
                compilation,
                sourceSyntax,
                sourceType,
                validAttributes,
                containerSymbol,
                containerSyntax
            );
            MapperGenerator.Generate(classInfo, externalMapSources);
            files.Add(ClassSourceWriter.Build(classInfo));
        }

        return new GeneratedCandidateOutput(
            DeduplicationKey: deduplicationKey,
            Files: new EquatableArray<GeneratedFileOutput>(files),
            Diagnostics: diagnostics.ToEquatableArray()
        );
    }

    /// <summary>
    /// 扫描当前编译中的有效 [MapSource] 外部容器, 供嵌套集合元素映射查找
    /// </summary>
    private static Dictionary<
        INamedTypeSymbol,
        List<NestedElementTargetInfo>
    > CollectExternalMapSources(Compilation compilation)
    {
        var result = new Dictionary<INamedTypeSymbol, List<NestedElementTargetInfo>>(
            SymbolEqualityComparer.Default
        );
        var mapSourceAttrSymbol = compilation.GetTypeByMetadataName(
            TypeFullNames.MapSourceAttributeFullName
        );
        if (mapSourceAttrSymbol is null)
            return result;

        CollectExternalMapSourcesInNamespace(
            compilation,
            compilation.Assembly.GlobalNamespace,
            mapSourceAttrSymbol,
            result
        );
        return result;
    }

    private static void CollectExternalMapSourcesInNamespace(
        Compilation compilation,
        INamespaceSymbol namespaceSymbol,
        INamedTypeSymbol mapSourceAttrSymbol,
        Dictionary<INamedTypeSymbol, List<NestedElementTargetInfo>> result
    )
    {
        foreach (var type in namespaceSymbol.GetTypeMembers())
        {
            if (
                type.TypeKind != TypeKind.Class
                || type.IsStatic is false
                || type.TypeParameters.Length > 0
            )
                continue;

            var extensionClass = type.GetGlobalFullName(includeNullability: false);
            foreach (var attribute in type.GetAttributes())
            {
                if (attribute.AttributeClass.SymbolEquals(mapSourceAttrSymbol) is false)
                    continue;
                var info = attribute.GetInfo();
                if (
                    info is null
                    || GetSourceType(attribute) is not INamedTypeSymbol sourceType
                    || info.TryGetParam<INamedTypeSymbol>("TargetType", out var targetType) is false
                )
                    continue;

                if (result.TryGetValue(sourceType, out var list) is false)
                {
                    list = new List<NestedElementTargetInfo>();
                    result[sourceType] = list;
                }
                list.Add(
                    CollectionMappingProcessor.BuildNestedTargetInfo(
                        compilation,
                        sourceType,
                        targetType,
                        info,
                        extensionClass,
                        type
                    )
                );
            }
        }

        foreach (var childNs in namespaceSymbol.GetNamespaceMembers())
        {
            CollectExternalMapSourcesInNamespace(compilation, childNs, mapSourceAttrSymbol, result);
        }
    }

    private static EquatableArray<DiagnosticInfo> ExtractMapSourceConstructorDiagnostics(
        GeneratorAttributeSyntaxContext attributeContext
    )
    {
        if (
            attributeContext.TargetSymbol is not INamedTypeSymbol symbol
            || attributeContext.TargetNode is not TypeDeclarationSyntax syntax
        )
            return EquatableArray<DiagnosticInfo>.Empty;

        var compilation = attributeContext.SemanticModel.Compilation;
        var ctorAttrSymbol = compilation.GetTypeByMetadataName(
            TypeFullNames.MapSourceConstructorAttributeFullName
        );
        var mapSourceAttrSymbol = compilation.GetTypeByMetadataName(
            TypeFullNames.MapSourceAttributeFullName
        );

        var constructors = symbol
            .GetAttributes()
            .Where(x =>
                ctorAttrSymbol is not null
                    ? x.AttributeClass.SymbolEquals(ctorAttrSymbol)
                    : x.AttributeClass?.GetGlobalFullName(includeNullability: false)
                        == TypeFullNames.MapSourceConstructorAttribute
            )
            .ToArray();
        if (constructors.Length == 0)
            return EquatableArray<DiagnosticInfo>.Empty;

        var mapSources = symbol
            .GetAttributes()
            .Where(x =>
                mapSourceAttrSymbol is not null
                    ? x.AttributeClass.SymbolEquals(mapSourceAttrSymbol)
                    : x.AttributeClass?.GetGlobalFullName(includeNullability: false)
                        == TypeFullNames.MapSourceAttribute
            )
            .ToArray();

        var diagnostics = new DiagnosticBag();
        if (IsValidMapSourceContainer(symbol, syntax) is false || mapSources.Length == 0)
        {
            foreach (var constructor in constructors)
                diagnostics.Report(
                    Descriptors.InvalidMapSourceConstructorContainer,
                    GetLocation(constructor)
                );
            return diagnostics.ToEquatableArray();
        }

        var sourceTypes = new HashSet<INamedTypeSymbol>(
            mapSources.Select(GetSourceType).OfType<INamedTypeSymbol>(),
            SymbolEqualityComparer.Default
        );
        foreach (var constructor in constructors)
        {
            var sourceType = GetSourceType(constructor);
            if (sourceType is not null && sourceTypes.Contains(sourceType))
                continue;
            diagnostics.Report(
                Descriptors.MapSourceConstructorSourceNotFound,
                GetLocation(constructor),
                sourceType?.GetName() ?? string.Empty
            );
        }

        return diagnostics.ToEquatableArray();
    }

    private static bool IsValidMapSourceContainer(
        INamedTypeSymbol symbol,
        TypeDeclarationSyntax syntax
    ) =>
        symbol.TypeKind == TypeKind.Class
        && symbol.ContainingType is null
        && symbol.TypeParameters.Length == 0
        && symbol.IsStatic
        && syntax.Modifiers.Any(SyntaxKind.PartialKeyword);

    private static INamedTypeSymbol? GetSourceType(AttributeData attribute) =>
        attribute.ConstructorArguments.FirstOrDefault().Value as INamedTypeSymbol;

    private static string GetTargetName(AttributeData attribute)
    {
        var explicitName =
            attribute.NamedArguments.FirstOrDefault(static x => x.Key == "TargetName").Value.Value
            as string;
        var targetIndex =
            attribute.AttributeClass?.GetGlobalFullName(includeNullability: false)
            == TypeFullNames.MapSourceAttribute
                ? 1
                : 0;
        var targetType =
            attribute.ConstructorArguments.Length > targetIndex
                ? attribute.ConstructorArguments[targetIndex].Value as INamedTypeSymbol
                : null;
        return string.IsNullOrWhiteSpace(explicitName)
            ? targetType?.Name ?? string.Empty
            : explicitName!;
    }

    private static Location GetLocation(AttributeData attribute) =>
        attribute.ApplicationSyntaxReference?.SyntaxTree.GetLocation(
            attribute.ApplicationSyntaxReference.Span
        ) ?? Location.None;
}
