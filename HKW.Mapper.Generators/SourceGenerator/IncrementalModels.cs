using System;
using System.Collections.Generic;
using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace HKW.Mapper.SourceGenerator
{
    /// <summary>
    /// 纯值诊断信息, 避免在增量管线中缓存 Diagnostic 与 Location 对象
    /// </summary>
    internal readonly record struct DiagnosticInfo(
        DiagnosticDescriptor Descriptor,
        bool HasLocation,
        string FilePath,
        TextSpan TextSpan,
        LinePositionSpan LineSpan,
        EquatableArray<string> Arguments,
        bool IsSuppressed
    )
    {
        public static DiagnosticInfo Create(
            DiagnosticDescriptor descriptor,
            Location? location,
            params object?[] args
        )
        {
            var stringArgs =
                args.Length == 0
                    ? Array.Empty<string>()
                    : Array.ConvertAll(args, static a => a?.ToString() ?? string.Empty);

            if (location is null || location == Location.None || location.IsInSource is false)
            {
                return new DiagnosticInfo(
                    descriptor,
                    HasLocation: false,
                    FilePath: string.Empty,
                    TextSpan: default,
                    LineSpan: default,
                    Arguments: new EquatableArray<string>(stringArgs),
                    IsSuppressed: false
                );
            }

            var mapped = location.GetLineSpan();
            return new DiagnosticInfo(
                descriptor,
                HasLocation: true,
                FilePath: location.SourceTree?.FilePath ?? mapped.Path ?? string.Empty,
                TextSpan: location.SourceSpan,
                LineSpan: mapped.Span,
                Arguments: new EquatableArray<string>(stringArgs),
                IsSuppressed: IsPragmaSuppressed(location, descriptor.Id)
            );
        }

        public Diagnostic? ToDiagnostic()
        {
            if (IsSuppressed)
                return null;

            var location = HasLocation
                ? Location.Create(FilePath, TextSpan, LineSpan)
                : Location.None;
            if (Arguments.IsEmpty)
                return Diagnostic.Create(Descriptor, location);

            var objArgs = new object[Arguments.Count];
            for (var i = 0; i < Arguments.Count; i++)
                objArgs[i] = Arguments[i];
            return Diagnostic.Create(Descriptor, location, objArgs);
        }

        public void ReportTo(SourceProductionContext context)
        {
            if (ToDiagnostic() is { } diagnostic)
                context.ReportDiagnostic(diagnostic);
        }

        private static bool IsPragmaSuppressed(Location location, string diagnosticId)
        {
            var tree = location.SourceTree;
            if (tree is null)
                return false;

            // Location.Create(filePath, span, lineSpan) 不关联 SyntaxTree, 不会自动套用 #pragma warning disable;
            // 在 transform 阶段读取对应语法树的指令链表, 避免全树 Trivia 遍历并确保与源码 #pragma 行为一致
            var root = tree.GetRoot();
            if (root.ContainsDirectives is false)
                return false;

            var isDisabled = false;
            for (
                var directive = Microsoft.CodeAnalysis.CSharp.CSharpExtensions.GetFirstDirective(
                    root
                );
                directive is not null;
                directive = directive.GetNextDirective()
            )
            {
                if (directive.SpanStart > location.SourceSpan.Start)
                    break;

                if (
                    directive
                        is not Microsoft.CodeAnalysis.CSharp.Syntax.PragmaWarningDirectiveTriviaSyntax pragma
                    || pragma.IsActive is false
                )
                    continue;

                var matches = pragma.ErrorCodes.Count == 0;
                if (matches is false)
                {
                    foreach (var code in pragma.ErrorCodes)
                    {
                        if (
                            string.Equals(
                                code.ToString().Trim(),
                                diagnosticId,
                                StringComparison.OrdinalIgnoreCase
                            )
                        )
                        {
                            matches = true;
                            break;
                        }
                    }
                }

                if (matches)
                {
                    isDisabled = pragma.DisableOrRestoreKeyword.IsKind(
                        Microsoft.CodeAnalysis.CSharp.SyntaxKind.DisableKeyword
                    );
                }
            }
            return isDisabled;
        }
    }

    /// <summary>
    /// 诊断收集器, 在 Transform 阶段收集纯值诊断而非直接调用 SourceProductionContext
    /// </summary>
    internal sealed class DiagnosticBag
    {
        private readonly List<DiagnosticInfo> _diagnostics = new();

        public void Report(
            DiagnosticDescriptor descriptor,
            Location? location,
            params object?[] args
        )
        {
            _diagnostics.Add(DiagnosticInfo.Create(descriptor, location, args));
        }

        public EquatableArray<DiagnosticInfo> ToEquatableArray()
        {
            return _diagnostics.Count == 0
                ? EquatableArray<DiagnosticInfo>.Empty
                : new EquatableArray<DiagnosticInfo>(_diagnostics);
        }
    }

    /// <summary>
    /// 单个生成文件输出 (纯值模型, 零 Roslyn 对象引用)
    /// </summary>
    internal readonly record struct GeneratedFileOutput(string HintName, string SourceText);

    /// <summary>
    /// 单个候选类型的纯值输出 (生成文件与诊断)
    /// </summary>
    internal readonly record struct GeneratedCandidateOutput(
        string DeduplicationKey,
        EquatableArray<GeneratedFileOutput> Files,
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
        bool HasUnresolvedNestedCollections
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
        bool HasAccessibleParameterlessTargetCtor
    );
}

namespace System.Runtime.CompilerServices
{
    internal static class IsExternalInit { }
}
