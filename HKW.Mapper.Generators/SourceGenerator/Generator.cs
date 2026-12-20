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

        var mapSources = context
            .SyntaxProvider.ForAttributeWithMetadataName(
                TypeFullNames.MapSourceAttributeFullName,
                static (node, _) => node is TypeDeclarationSyntax,
                static (attributeContext, _) => ExtractMapSourceDirect(attributeContext)
            )
            .Where(static item => item.HasValue)
            .Select(static (item, _) => item!.Value)
            .WithTrackingName("MapSourceDirect");

        var externalMapSourceEntries = mapSources
            .Select(static (item, _) => item.Entries)
            .Collect()
            .Select(static (groups, _) => FlattenExternalEntries(groups))
            .WithTrackingName("ExternalMapSourceEntries");

        var mapTargets = context
            .SyntaxProvider.ForAttributeWithMetadataName(
                TypeFullNames.MapTargetAttributeFullName,
                static (node, _) => node is TypeDeclarationSyntax,
                static (attributeContext, _) => ExtractMapTargetDirect(attributeContext)
            )
            .Where(static item => item.HasValue)
            .Select(static (item, _) => item!.Value)
            .WithTrackingName("MapTargetDirect");

        RegisterOutputs(
            context,
            mapTargets,
            externalMapSourceEntries,
            "MapTargetOutputs",
            ReextractMapTargetWithExternals
        );
        RegisterOutputs(
            context,
            mapSources,
            externalMapSourceEntries,
            "MapSourceOutputs",
            ExtractMapSource
        );
    }

    private readonly record struct DirectResult(
        CandidateIdentity Identity,
        GeneratedCandidateOutput DirectOutput,
        EquatableArray<ExternalMapSourceEntry> Entries
    );

    private readonly record struct ExternalIndex(
        EquatableArray<ExternalMapSourceEntry> Entries,
        EquatableArray<string> ConflictingContainers
    );

    private static void RegisterOutputs(
        IncrementalGeneratorInitializationContext context,
        IncrementalValuesProvider<DirectResult> candidates,
        IncrementalValueProvider<ExternalIndex> index,
        string trackingName,
        Func<
            CandidateIdentity,
            EquatableArray<ExternalMapSourceEntry>,
            Compilation,
            GeneratedCandidateOutput?
        > reextract
    )
    {
        // 在合并 Compilation 之前分流, 避免无关编辑使独立映射失去缓存.
        var resolved = candidates
            .Combine(index)
            .Select(
                static (pair, _) =>
                {
                    var (candidate, external) = pair;
                    var needsLookup = candidate.Identity.NeedsExternalMapSources;
                    if (needsLookup is false && candidate.Entries.IsEmpty is false)
                    {
                        for (var i = 0; i < external.ConflictingContainers.Count; i++)
                        {
                            if (external.ConflictingContainers[i] == candidate.Identity.SymbolKey)
                            {
                                needsLookup = true;
                                break;
                            }
                        }
                    }
                    return (
                        Candidate: candidate,
                        Entries: needsLookup
                            ? external.Entries
                            : EquatableArray<ExternalMapSourceEntry>.Empty
                    );
                }
            );
        var direct = resolved
            .Where(static item => item.Entries.IsEmpty)
            .Select(static (item, _) => item.Candidate.DirectOutput)
            .WithTrackingName(trackingName);
        var dependent = resolved
            .Where(static item => item.Entries.IsEmpty is false)
            .Combine(context.CompilationProvider)
            .Select(
                (pair, _) =>
                    reextract(pair.Left.Candidate.Identity, pair.Left.Entries, pair.Right)
                    ?? pair.Left.Candidate.DirectOutput
            )
            .WithTrackingName(trackingName);
        context.RegisterSourceOutput(direct, EmitCandidateOutput);
        context.RegisterSourceOutput(dependent, EmitCandidateOutput);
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

    private static ExternalIndex FlattenExternalEntries(
        ImmutableArray<EquatableArray<ExternalMapSourceEntry>> groups
    )
    {
        var entries = new List<ExternalMapSourceEntry>();
        var winners = new Dictionary<(string Source, string Name), string>();
        var conflicts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in groups)
        {
            for (var i = 0; i < group.Count; i++)
            {
                var entry = group[i];
                entries.Add(entry);
                var key = (entry.SourceTypeKey, entry.TargetName);
                if (winners.TryGetValue(key, out var winner))
                {
                    if (string.CompareOrdinal(winner, entry.ContainerFullName) < 0)
                    {
                        conflicts.Add(entry.ContainerFullName);
                        continue;
                    }
                    conflicts.Add(winner);
                }
                winners[key] = entry.ContainerFullName;
            }
        }
        entries.RemoveAll(entry =>
            winners[(entry.SourceTypeKey, entry.TargetName)] != entry.ContainerFullName
        );
        return new ExternalIndex(
            new EquatableArray<ExternalMapSourceEntry>(entries),
            new EquatableArray<string>(conflicts.ToArray())
        );
    }

    private static Dictionary<string, List<NestedElementTargetInfo>> BuildExternalLookup(
        EquatableArray<ExternalMapSourceEntry> entries
    )
    {
        var result = new Dictionary<string, List<NestedElementTargetInfo>>(StringComparer.Ordinal);
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (result.TryGetValue(entry.SourceTypeKey, out var targets) is false)
            {
                targets = new List<NestedElementTargetInfo>();
                result.Add(entry.SourceTypeKey, targets);
            }
            targets.Add(entry.TargetInfo);
        }
        return result;
    }

    private static DirectResult? ExtractMapTargetDirect(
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
        var attributes = GetMatchingAttributes(
            symbol,
            mapTargetAttrSymbol,
            TypeFullNames.MapTargetAttribute
        );
        if (
            attributes.Count == 0
            || IsPrimaryAttributeDeclaration(symbol, syntax, attributes) is false
        )
            return null;

        var output = GenerateMapTargetOutput(
            symbol,
            syntax,
            attributes,
            compilation,
            externalMapSources: null,
            out var needsExternalMapSources
        );
        var identity = new CandidateIdentity(
            syntax.SyntaxTree.FilePath,
            syntax.Span,
            symbol.GetGlobalFullName(includeNullability: false),
            needsExternalMapSources
        );
        return new DirectResult(identity, output, EquatableArray<ExternalMapSourceEntry>.Empty);
    }

    private static GeneratedCandidateOutput? ReextractMapTargetWithExternals(
        CandidateIdentity identity,
        EquatableArray<ExternalMapSourceEntry> externalEntries,
        Compilation compilation
    )
    {
        if (TryResolveCandidate(compilation, identity, out var symbol, out var syntax) is false)
            return null;

        var mapTargetAttrSymbol = compilation.GetTypeByMetadataName(
            TypeFullNames.MapTargetAttributeFullName
        );
        var attributes = GetMatchingAttributes(
            symbol,
            mapTargetAttrSymbol,
            TypeFullNames.MapTargetAttribute
        );
        if (
            attributes.Count == 0
            || IsPrimaryAttributeDeclaration(symbol, syntax, attributes) is false
        )
            return null;

        return GenerateMapTargetOutput(
            symbol,
            syntax,
            attributes,
            compilation,
            BuildExternalLookup(externalEntries),
            out _
        );
    }

    private static GeneratedCandidateOutput GenerateMapTargetOutput(
        INamedTypeSymbol symbol,
        TypeDeclarationSyntax syntax,
        List<AttributeData> attributes,
        Compilation compilation,
        IReadOnlyDictionary<string, List<NestedElementTargetInfo>>? externalMapSources,
        out bool needsExternalMapSources
    )
    {
        needsExternalMapSources = false;
        var deduplicationKey = $"MapTarget:{symbol.GetGlobalFullName(includeNullability: false)}";
        var diagnostics = new DiagnosticBag();
        if (symbol.IsAccessibleFromCurrentAssembly(compilation) is false)
        {
            diagnostics.Report(
                Descriptors.MappedSourceTypeInaccessible,
                attributes[0].GetSafeLocation(symbol.GetSafeLocation()),
                symbol.GetName()
            );
            return new GeneratedCandidateOutput(
                DeduplicationKey: deduplicationKey,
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
                DeduplicationKey: deduplicationKey,
                Files: EquatableArray<GeneratedFileOutput>.Empty,
                Diagnostics: diagnostics.ToEquatableArray()
            );
        }

        var classInfo = new ClassInfo(diagnostics, compilation, syntax, symbol, attributes);
        needsExternalMapSources = MapperGenerator.Generate(classInfo, externalMapSources);
        var file = ClassSourceWriter.Build(classInfo);

        return new GeneratedCandidateOutput(
            DeduplicationKey: deduplicationKey,
            Files: new EquatableArray<GeneratedFileOutput>(new[] { file }),
            Diagnostics: diagnostics.ToEquatableArray()
        );
    }

    private static DirectResult? ExtractMapSourceDirect(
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
        var attributes = GetMatchingAttributes(
            containerSymbol,
            mapSourceAttrSymbol,
            TypeFullNames.MapSourceAttribute
        );
        if (
            attributes.Count == 0
            || IsPrimaryAttributeDeclaration(containerSymbol, containerSyntax, attributes) is false
        )
            return null;

        var entries = new List<ExternalMapSourceEntry>();
        var output = GenerateMapSourceOutput(
            containerSymbol,
            containerSyntax,
            attributes,
            compilation,
            EquatableArray<ExternalMapSourceEntry>.Empty,
            entries,
            out var needsExternalMapSources
        );
        var identity = new CandidateIdentity(
            containerSyntax.SyntaxTree.FilePath,
            containerSyntax.Span,
            containerSymbol.GetGlobalFullName(includeNullability: false),
            needsExternalMapSources
        );
        return new DirectResult(
            identity,
            output,
            new EquatableArray<ExternalMapSourceEntry>(entries)
        );
    }

    private static GeneratedCandidateOutput? ExtractMapSource(
        CandidateIdentity identity,
        EquatableArray<ExternalMapSourceEntry> externalEntries,
        Compilation compilation
    )
    {
        if (
            TryResolveCandidate(
                compilation,
                identity,
                out var containerSymbol,
                out var containerSyntax
            )
            is false
        )
            return null;

        var mapSourceAttrSymbol = compilation.GetTypeByMetadataName(
            TypeFullNames.MapSourceAttributeFullName
        );
        var attributes = GetMatchingAttributes(
            containerSymbol,
            mapSourceAttrSymbol,
            TypeFullNames.MapSourceAttribute
        );
        if (
            attributes.Count == 0
            || IsPrimaryAttributeDeclaration(containerSymbol, containerSyntax, attributes) is false
        )
            return null;

        return GenerateMapSourceOutput(
            containerSymbol,
            containerSyntax,
            attributes,
            compilation,
            externalEntries,
            null,
            out _
        );
    }

    private static GeneratedCandidateOutput GenerateMapSourceOutput(
        INamedTypeSymbol containerSymbol,
        TypeDeclarationSyntax containerSyntax,
        List<AttributeData> attributes,
        Compilation compilation,
        EquatableArray<ExternalMapSourceEntry> externalEntries,
        List<ExternalMapSourceEntry>? localEntries,
        out bool needsExternalMapSources
    )
    {
        needsExternalMapSources = false;
        var mapTargetAttrSymbol = compilation.GetTypeByMetadataName(
            TypeFullNames.MapTargetAttributeFullName
        );
        var containerFullName = containerSymbol.GetGlobalFullName(includeNullability: false);
        var deduplicationKey = $"MapSource:{containerFullName}";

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

        // 记录跨容器声明: 对同一 SourceType + TargetName, 按容器全名字典序最早者优先, 其余容器报 MAP0048
        var otherContainerDeclared = new Dictionary<string, HashSet<string>>(
            StringComparer.Ordinal
        );
        for (var i = 0; i < externalEntries.Count; i++)
        {
            var entry = externalEntries[i];
            if (string.Equals(entry.ContainerFullName, containerFullName, StringComparison.Ordinal))
                continue;
            if (string.CompareOrdinal(entry.ContainerFullName, containerFullName) < 0)
            {
                if (otherContainerDeclared.TryGetValue(entry.SourceTypeKey, out var names) is false)
                {
                    names = new HashSet<string>(StringComparer.Ordinal);
                    otherContainerDeclared.Add(entry.SourceTypeKey, names);
                }
                names.Add(entry.TargetName);
            }
        }

        var externalMapSources = BuildExternalLookup(externalEntries);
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

            // 先收集源类型自身 [MapTarget] 以及其他容器中已声明的目标名, 用于检测 MAP0048 同名冲突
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
            var sourceKey = sourceType.GetGlobalFullName(includeNullability: false);
            if (otherContainerDeclared.TryGetValue(sourceKey, out var crossContainerNames))
            {
                declaredNames.UnionWith(crossContainerNames);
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
            // 仅发布通过 MapTargetInfo 配置校验和本地名称检查的映射.
            if (localEntries is not null)
            {
                foreach (var target in classInfo.MapTargets)
                {
                    var attribute = validAttributes.First(a =>
                        GetTargetName(a) == target.TargetName
                    );
                    var targetInfo = CollectionElementResolver.BuildNestedTargetInfo(
                        compilation,
                        sourceType,
                        target.TargetType,
                        attribute.GetInfo()!,
                        containerFullName,
                        containerSymbol
                    );
                    localEntries.Add(
                        new ExternalMapSourceEntry(
                            containerFullName,
                            sourceKey,
                            target.TargetName,
                            targetInfo
                        )
                    );
                }
            }
            needsExternalMapSources |= MapperGenerator.Generate(classInfo, externalMapSources);
            files.Add(ClassSourceWriter.Build(classInfo));
        }

        return new GeneratedCandidateOutput(
            DeduplicationKey: deduplicationKey,
            Files: new EquatableArray<GeneratedFileOutput>(files),
            Diagnostics: diagnostics.ToEquatableArray()
        );
    }

    private static bool TryResolveCandidate(
        Compilation compilation,
        CandidateIdentity identity,
        out INamedTypeSymbol symbol,
        out TypeDeclarationSyntax syntax
    )
    {
        symbol = null!;
        syntax = null!;
        foreach (var tree in compilation.SyntaxTrees)
        {
            if (string.Equals(tree.FilePath, identity.FilePath, StringComparison.Ordinal) is false)
                continue;
            var root = tree.GetRoot();
            if (root.FullSpan.Contains(identity.Span) is false)
                continue;
            if (root.FindNode(identity.Span) is not TypeDeclarationSyntax foundSyntax)
                continue;
            var semanticModel = compilation.GetSemanticModel(tree);
            if (
                semanticModel.GetDeclaredSymbol(foundSyntax) is INamedTypeSymbol foundSymbol
                && string.Equals(
                    foundSymbol.GetGlobalFullName(includeNullability: false),
                    identity.SymbolKey,
                    StringComparison.Ordinal
                )
            )
            {
                symbol = foundSymbol;
                syntax = foundSyntax;
                return true;
            }
        }
        return false;
    }

    private static List<AttributeData> GetMatchingAttributes(
        INamedTypeSymbol symbol,
        INamedTypeSymbol? expectedAttrSymbol,
        string fallbackGlobalName
    ) =>
        symbol
            .GetAttributes()
            .Where(x =>
                expectedAttrSymbol is not null
                    ? x.AttributeClass.SymbolEquals(expectedAttrSymbol)
                    : x.AttributeClass?.GetGlobalFullName(includeNullability: false)
                        == fallbackGlobalName
            )
            .ToList();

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

        var constructors = GetMatchingAttributes(
                symbol,
                ctorAttrSymbol,
                TypeFullNames.MapSourceConstructorAttribute
            )
            .ToArray();
        if (constructors.Length == 0)
            return EquatableArray<DiagnosticInfo>.Empty;

        var mapSources = GetMatchingAttributes(
                symbol,
                mapSourceAttrSymbol,
                TypeFullNames.MapSourceAttribute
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
