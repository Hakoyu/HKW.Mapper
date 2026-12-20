using System;
using System.Collections.Generic;
using Microsoft.CodeAnalysis;

namespace HKW.Mapper.SourceGenerator;

internal sealed class MapperGenerationContext
{
    private static readonly IReadOnlyDictionary<
        string,
        List<NestedElementTargetInfo>
    > EmptyExternalMapSources = new Dictionary<string, List<NestedElementTargetInfo>>(
        StringComparer.Ordinal
    );

    internal MapperGenerationContext(
        ClassInfo classInfo,
        IReadOnlyDictionary<string, List<NestedElementTargetInfo>>? externalMapSources = null
    )
    {
        ClassInfo = classInfo;
        ExternalMapSources = externalMapSources ?? EmptyExternalMapSources;
    }

    internal ClassInfo ClassInfo { get; }
    internal bool NeedsExternalMapSources { get; set; }
    internal IReadOnlyDictionary<string, List<NestedElementTargetInfo>> ExternalMapSources { get; }
    internal Dictionary<
        MapTargetInfo,
        Dictionary<string, List<(MapMemberInfo Source, MapDirections Direction)>>
    > MappedTargets { get; } = [];
    internal HashSet<string> ReportedIgnoreConflicts { get; } = [];
}
