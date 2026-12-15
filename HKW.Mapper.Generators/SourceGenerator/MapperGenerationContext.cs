using System.Collections.Generic;
using Microsoft.CodeAnalysis;

namespace HKW.Mapper.SourceGenerator;

internal sealed class MapperGenerationContext
{
    private static readonly IReadOnlyDictionary<
        INamedTypeSymbol,
        List<NestedElementTargetInfo>
    > EmptyExternalMapSources = new Dictionary<INamedTypeSymbol, List<NestedElementTargetInfo>>(
        SymbolEqualityComparer.Default
    );

    internal MapperGenerationContext(
        ClassInfo classInfo,
        IReadOnlyDictionary<INamedTypeSymbol, List<NestedElementTargetInfo>>? externalMapSources =
            null
    )
    {
        ClassInfo = classInfo;
        ExternalMapSources = externalMapSources ?? EmptyExternalMapSources;
    }

    internal ClassInfo ClassInfo { get; }
    internal IReadOnlyDictionary<
        INamedTypeSymbol,
        List<NestedElementTargetInfo>
    > ExternalMapSources { get; }
    internal Dictionary<
        MapTargetInfo,
        Dictionary<string, List<(MapMemberInfo Source, MapDirections Direction)>>
    > MappedTargets { get; } = [];
    internal HashSet<string> ReportedIgnoreConflicts { get; } = [];
}
