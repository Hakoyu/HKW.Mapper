using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis.Text;

namespace HKW.Mapper.SourceGenerator
{
    /// <summary>
    /// 单个候选类型的纯值输出 (生成文件与诊断)
    /// </summary>
    internal readonly record struct GeneratedCandidateOutput(
        string DeduplicationKey,
        EquatableArray<GeneratedSourceFile> Files,
        EquatableArray<DiagnosticInfo> Diagnostics
    );

    internal readonly record struct ExternalMapSourceEntry(
        string ContainerFullName,
        string SourceTypeKey,
        string TargetName,
        NestedElementTargetInfo TargetInfo
    );

    internal readonly record struct CandidateIdentity(
        string FilePath,
        TextSpan Span,
        string SymbolKey,
        bool NeedsExternalMapSources
    );

    /// <summary>
    /// 嵌套集合元素映射元数据 (仅用于 Transform 阶段查找)
    /// </summary>
    internal readonly record struct NestedElementTargetInfo(
        string TargetTypeKey,
        MapDirections Direction,
        string MapToName,
        string MapFromName,
        string ExtensionClassFullName,
        bool HasAccessibleParameterlessTargetCtor,
        bool IsAsyncTo = false,
        bool IsAsyncFrom = false
    );
}

namespace System.Runtime.CompilerServices
{
    internal static class IsExternalInit { }
}
