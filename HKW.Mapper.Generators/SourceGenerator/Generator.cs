using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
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
    private static readonly ConditionalWeakTable<
        Compilation,
        Dictionary<string, List<NestedElementTargetInfo>>
    > ExternalMapSourcesCache = new();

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
                static (attributeContext, _) => CreateAttributeCandidate(attributeContext)
            )
            .Combine(context.CompilationProvider)
            .Select(static (pair, _) => ExtractMapTarget(pair.Left, pair.Right))
            .Where(static output => output.HasValue)
            .Select(static (output, _) => output!.Value)
            .WithTrackingName("MapTargetOutputs");

        var mapSourceOutputs = context
            .SyntaxProvider.ForAttributeWithMetadataName(
                TypeFullNames.MapSourceAttributeFullName,
                static (node, _) => node is TypeDeclarationSyntax,
                static (attributeContext, _) => CreateAttributeCandidate(attributeContext)
            )
            .Combine(context.CompilationProvider)
            .Select(static (pair, _) => ExtractMapSource(pair.Left, pair.Right))
            .Where(static output => output.HasValue)
            .Select(static (output, _) => output!.Value)
            .WithTrackingName("MapSourceOutputs");

        context.RegisterSourceOutput(mapTargetOutputs, static (spc, output) =>
            EmitCandidateOutput(spc, output)
        );

        context.RegisterSourceOutput(mapSourceOutputs, static (spc, output) =>
            EmitCandidateOutput(spc, output)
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

    private static AttributeCandidate CreateAttributeCandidate(
        GeneratorAttributeSyntaxContext attributeContext
    ) =>
        new(
            attributeContext.TargetNode.SyntaxTree.FilePath,
            attributeContext.TargetNode.SyntaxTree.GetText().ToString(),
            attributeContext.TargetNode.Span
        );

    private static bool TryResolveAttributeCandidate(
        Compilation compilation,
        AttributeCandidate candidate,
        out INamedTypeSymbol symbol,
        out TypeDeclarationSyntax syntax
    )
    {
        symbol = null!;
        syntax = null!;
        var tree = compilation.SyntaxTrees.FirstOrDefault(x =>
            x.FilePath == candidate.FilePath && x.GetText().ToString() == candidate.SourceText
        );
        if (tree?.GetRoot().FindNode(candidate.Span) is not TypeDeclarationSyntax foundSyntax)
            return false;
        var semanticModel = compilation.GetSemanticModel(tree);
        if (semanticModel.GetDeclaredSymbol(foundSyntax) is not INamedTypeSymbol foundSymbol)
            return false;
        symbol = foundSymbol;
        syntax = foundSyntax;
        return true;
    }

    private static GeneratedCandidateOutput? ExtractMapTarget(
        AttributeCandidate candidate,
        Compilation compilation
    )
    {
        if (
            TryResolveAttributeCandidate(compilation, candidate, out var symbol, out var syntax)
            is false
        )
            return null;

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
        if (IsPrimaryAttributeDeclaration(symbol, syntax, attributes) is false)
            return null;

        var diagnostics = new DiagnosticBag();
        if (symbol.IsAccessibleFromCurrentAssembly(compilation) is false)
        {
            diagnostics.Report(
                Descriptors.MappedSourceTypeInaccessible,
                attributes[0].GetSafeLocation(symbol.GetSafeLocation()),
                symbol.GetName()
            );
            return new GeneratedCandidateOutput(
                DeduplicationKey: $"MapTarget:{symbol.GetGlobalFullName(includeNullability: false)}",
                Files: EquatableArray<GeneratedFileOutput>.Empty,
                Diagnostics: diagnostics.ToEquatableArray()
            );
        }
        if (symbol.TypeParameters.Length > 0 || symbol.ContainingType?.TypeParameters.Length > 0)
        {
            foreach (var attribute in attributes)
            {
                diagnostics.Report(
                    Descriptors.GenericMapTargetNotSupported,
                    attribute.GetSafeLocation(symbol.GetSafeLocation()),
                    symbol.GetName()
                );
            }
            return new GeneratedCandidateOutput(
                DeduplicationKey: $"MapTarget:{symbol.GetGlobalFullName(includeNullability: false)}",
                Files: EquatableArray<GeneratedFileOutput>.Empty,
                Diagnostics: diagnostics.ToEquatableArray()
            );
        }
        var classInfo = new ClassInfo(diagnostics, compilation, syntax, symbol, attributes);
        var externalMapSources = GetExternalMapSources(compilation);
        MapperGenerator.Generate(classInfo, externalMapSources);
        var file = ClassSourceWriter.Build(classInfo);

        return new GeneratedCandidateOutput(
            DeduplicationKey: $"MapTarget:{symbol.GetGlobalFullName(includeNullability: false)}",
            Files: new EquatableArray<GeneratedFileOutput>(new[] { file }),
            Diagnostics: diagnostics.ToEquatableArray()
        );
    }

    private static GeneratedCandidateOutput? ExtractMapSource(
        AttributeCandidate candidate,
        Compilation compilation
    )
    {
        if (
            TryResolveAttributeCandidate(
                compilation,
                candidate,
                out var containerSymbol,
                out var containerSyntax
            )
            is false
        )
            return null;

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
        if (IsPrimaryAttributeDeclaration(containerSymbol, containerSyntax, attributes) is false)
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

        var externalMapSources = GetExternalMapSources(compilation);
        var files = new List<GeneratedFileOutput>();

        foreach (
            var sourceGroup in attributes.GroupBy(GetSourceType, SymbolEqualityComparer.Default)
        )
        {
            if (sourceGroup.Key is not INamedTypeSymbol sourceType)
                continue;
            if (compilation.IsSymbolAccessibleWithin(sourceType, containerSymbol) is false)
            {
                foreach (var attribute in sourceGroup)
                {
                    diagnostics.Report(
                        Descriptors.MappedSourceTypeInaccessible,
                        attribute.GetSafeLocation(),
                        sourceType.GetName()
                    );
                }
                continue;
            }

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

    private static IReadOnlyDictionary<string, List<NestedElementTargetInfo>> GetExternalMapSources(
        Compilation compilation
    ) => ExternalMapSourcesCache.GetValue(compilation, BuildExternalMapSources);

    private static Dictionary<string, List<NestedElementTargetInfo>> BuildExternalMapSources(
        Compilation compilation
    )
    {
        var mapSourceAttrSymbol = compilation.GetTypeByMetadataName(
            TypeFullNames.MapSourceAttributeFullName
        );
        var result = new Dictionary<string, List<NestedElementTargetInfo>>(StringComparer.Ordinal);
        if (mapSourceAttrSymbol is not null)
        {
            CollectExternalMapSources(
                compilation,
                compilation.Assembly.GlobalNamespace,
                mapSourceAttrSymbol,
                result
            );
        }
        return result;
    }

    private static void CollectExternalMapSources(
        Compilation compilation,
        INamespaceSymbol namespaceSymbol,
        INamedTypeSymbol mapSourceAttrSymbol,
        Dictionary<string, List<NestedElementTargetInfo>> result
    )
    {
        foreach (var containerSymbol in namespaceSymbol.GetTypeMembers())
        {
            if (
                containerSymbol.TypeKind != TypeKind.Class
                || containerSymbol.IsStatic is false
                || containerSymbol.TypeParameters.Length > 0
            )
                continue;

            var extensionClass = containerSymbol.GetGlobalFullName(includeNullability: false);
            foreach (var attribute in containerSymbol.GetAttributes())
            {
                if (
                    attribute.AttributeClass.SymbolEquals(mapSourceAttrSymbol) is false
                    || attribute.GetInfo() is not { } info
                    || GetSourceType(attribute) is not INamedTypeSymbol sourceType
                    || info.TryGetParam<INamedTypeSymbol>("TargetType", out var targetType) is false
                )
                    continue;

                var sourceKey = sourceType.GetGlobalFullName(includeNullability: false);
                if (result.TryGetValue(sourceKey, out var targets) is false)
                {
                    targets = new List<NestedElementTargetInfo>();
                    result.Add(sourceKey, targets);
                }
                targets.Add(
                    CollectionMappingProcessor.BuildNestedTargetInfo(
                        compilation,
                        sourceType,
                        targetType,
                        info,
                        extensionClass,
                        containerSymbol
                    )
                );
            }
        }

        foreach (var childNamespace in namespaceSymbol.GetNamespaceMembers())
            CollectExternalMapSources(compilation, childNamespace, mapSourceAttrSymbol, result);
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

    private static bool IsPrimaryAttributeDeclaration(
        INamedTypeSymbol symbol,
        TypeDeclarationSyntax syntax,
        IReadOnlyCollection<AttributeData> attributes
    )
    {
        foreach (var declaration in symbol.DeclaringSyntaxReferences)
        {
            var hasAttribute = attributes.Any(attribute =>
                attribute.ApplicationSyntaxReference is { } reference
                && reference.SyntaxTree == declaration.SyntaxTree
                && declaration.Span.Contains(reference.Span)
            );
            if (hasAttribute is false)
                continue;
            return declaration.SyntaxTree == syntax.SyntaxTree && declaration.Span == syntax.Span;
        }
        return false;
    }

    private static Location GetLocation(AttributeData attribute) =>
        attribute.ApplicationSyntaxReference?.SyntaxTree.GetLocation(
            attribute.ApplicationSyntaxReference.Span
        ) ?? Location.None;
}
