using System;
using System.Linq;
using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;

namespace HKW.Mapper.SourceGenerator;

internal sealed class CreationMethodFinalizer
{
    private const string CreatedFlagName = "__isCreatedTarget__";
    private readonly MapperGenerationContext _context;

    internal CreationMethodFinalizer(MapperGenerationContext context)
    {
        _context = context;
    }

    internal void FinalizeCreationMethods(MapTargetInfo mapTarget)
    {
        if (mapTarget.Direction.HasFlag(MapDirections.To) is false)
            return;

        if (mapTarget.Constructors.Count == 0 && mapTarget.CreationInitializers.Count > 0)
        {
            foreach (var memberName in mapTarget.CreationInitializers.Keys)
            {
                if (
                    mapTarget.MemberByName.TryGetValue(memberName, out var targetMember)
                    && targetMember.IsInitOnly
                )
                {
                    _context.ClassInfo.Diagnostics.Report(
                        Descriptors.InitTargetMemberCannotBeCreated,
                        mapTarget.MapTargetLocation,
                        memberName
                    );
                }
            }
        }

        var requiredMembers = mapTarget
            .MemberByName.Values.Where(x => x.IsRequired)
            .Distinct()
            .ToArray();
        var targetTypeName = mapTarget.TargetType.GetGlobalFullName(includeNullability: false);
        var directRequiredSettable = new System.Collections.Generic.HashSet<string>(
            mapTarget.CreationRequiredSettableMembers.Where(x =>
                mapTarget.ContextDependentRequiredSettableMembers.Contains(x) is false
            ),
            StringComparer.Ordinal
        );

        foreach (var constructorInfo in mapTarget.Constructors)
        {
            var constructor = constructorInfo.Constructor;
            var setsRequiredMembers = constructor.HasAttribute(
                "global::System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute"
            );
            var missingRequired = setsRequiredMembers
                ? []
                : requiredMembers
                    .Where(x => mapTarget.CreationInitializers.ContainsKey(x.Name) is false)
                    .ToArray();
            if (missingRequired.Length > 0)
            {
                foreach (
                    var member in missingRequired.Where(x =>
                        mapTarget.IgnoredRequiredTargetMembers.Contains(x.Name) is false
                    )
                )
                {
                    _context.ClassInfo.Diagnostics.Report(
                        Descriptors.RequiredTargetMemberNotInitialized,
                        constructorInfo.Location,
                        member.Name
                    );
                }
                continue;
            }

            if (mapTarget.IgnoredRequiredTargetMembers.Count > 0 && setsRequiredMembers is false)
            {
                continue;
            }

            var arguments = constructor.Parameters.Select(GetConstructorArgument).ToArray();
            if (constructor.Parameters.Length == 0)
            {
                if (mapTarget.TargetType.IsReferenceType)
                {
                    mapTarget.MapToMethod.Params![1] = new(
                        $"{targetTypeName}?",
                        MapTargetInfo.TargetParamName
                    );
                    var initializer = BuildObjectInitializer(
                        mapTarget,
                        useContextDependentDefaultsOnly: true
                    );
                    if (directRequiredSettable.Count > 0)
                    {
                        GuardDirectRequiredAssignmentsInWriteMethod(
                            mapTarget,
                            directRequiredSettable
                        );
                        mapTarget.MapToMethod.Contents.Insert(0, $"var {CreatedFlagName} = false;");
                        mapTarget.MapToMethod.Contents.Insert(
                            1,
                            $"if ({MapTargetInfo.TargetParamName} is null) {{ {CreatedFlagName} = true; {MapTargetInfo.TargetParamName} = new {targetTypeName}({string.Join(", ", arguments)}){initializer}; }}"
                        );
                        var lastIdx = mapTarget.MapToMethod.Contents.Count - 1;
                        if (
                            lastIdx >= 0
                            && mapTarget.MapToMethod.Contents[lastIdx]
                                == $"return {MapTargetInfo.TargetParamName};"
                        )
                        {
                            mapTarget.MapToMethod.Contents[lastIdx] =
                                $"return {MapTargetInfo.TargetParamName}!;";
                        }
                    }
                    else
                    {
                        mapTarget.MapToMethod.Contents.Insert(
                            0,
                            $"{MapTargetInfo.TargetParamName} ??= new {targetTypeName}({string.Join(", ", arguments)}){initializer};"
                        );
                    }
                }
                else
                {
                    mapTarget.MapToCreationMethods.Add(
                        BuildNullableStructParameterlessCreationMethod(
                            mapTarget,
                            targetTypeName,
                            directRequiredSettable
                        )
                    );
                }
                continue;
            }

            var method = new MethodGenerateInfo(
                mapTarget.MapToMethod.TypeName,
                mapTarget.MapToName,
                string.Empty
            )
            {
                IsAsync = mapTarget.MapToMethod.IsAsync,
                IsStatic = true,
                Accessibility = mapTarget.MapToMethod.Accessibility,
                Params = [],
            };
            method.Params.Add(
                new(
                    mapTarget.SourceType.GetGlobalFullName(includeNullability: false),
                    MapTargetInfo.SourceParamName
                )
                {
                    GenerateType = ParameterGenerateType.This,
                }
            );
            method.Params.Add(
                new(
                    mapTarget.TargetType.IsReferenceType
                        ? $"{targetTypeName}?"
                        : $"global::System.Nullable<{targetTypeName}>",
                    MapTargetInfo.TargetParamName
                )
            );
            foreach (var parameter in constructor.Parameters)
            {
                method.Params.Add(parameter.ToGenerateInfo(GetConstructorParameterName(parameter)));
            }
            method.Contents.Add(
                $"if ({MapTargetInfo.TargetParamName} is not null) throw new global::System.ArgumentException(\"A target instance cannot be supplied when constructor arguments are used.\", nameof({MapTargetInfo.TargetParamName}));"
            );

            var placeholderInitializer = BuildObjectInitializer(
                mapTarget,
                forceAllSettableRequiredDefaults: true
            );
            method.Contents.Add(
                $"var mappedTarget = new {targetTypeName}({string.Join(", ", arguments)}){placeholderInitializer};"
            );

            method.Contents.Add(
                mapTarget.ConfigInfo?.MapTo.IsAsync is true
                    ? $"return await {mapTarget.MapToName}({MapTargetInfo.SourceParamName}, mappedTarget);"
                    : $"return {mapTarget.MapToName}({MapTargetInfo.SourceParamName}, mappedTarget);"
            );
            mapTarget.MapToCreationMethods.Add(method);
        }
    }

    private static MethodGenerateInfo BuildNullableStructParameterlessCreationMethod(
        MapTargetInfo mapTarget,
        string targetTypeName,
        System.Collections.Generic.HashSet<string> directRequiredSettable
    )
    {
        var method = new MethodGenerateInfo(
            mapTarget.MapToMethod.TypeName,
            mapTarget.MapToName,
            string.Empty
        )
        {
            IsAsync = mapTarget.MapToMethod.IsAsync,
            IsStatic = true,
            Accessibility = mapTarget.MapToMethod.Accessibility,
            Params =
            [
                new(
                    mapTarget.SourceType.GetGlobalFullName(includeNullability: false),
                    MapTargetInfo.SourceParamName
                )
                {
                    GenerateType = ParameterGenerateType.This,
                },
                new($"global::System.Nullable<{targetTypeName}>", MapTargetInfo.TargetParamName),
            ],
        };

        var isAsync = mapTarget.ConfigInfo?.MapTo.IsAsync is true;
        method.Contents.Add($"if ({MapTargetInfo.TargetParamName}.HasValue)");
        method.Contents.Add(
            isAsync
                ? $"    return await {mapTarget.MapToName}({MapTargetInfo.SourceParamName}, {MapTargetInfo.TargetParamName}.GetValueOrDefault());"
                : $"    return {mapTarget.MapToName}({MapTargetInfo.SourceParamName}, {MapTargetInfo.TargetParamName}.GetValueOrDefault());"
        );

        var hasRemainingAssignments = HasWriteAssignmentsExcludingDirectRequired(
            mapTarget,
            directRequiredSettable
        );
        if (hasRemainingAssignments is false)
        {
            var fullInitializer = BuildObjectInitializer(
                mapTarget,
                useContextDependentDefaultsOnly: false
            );
            method.Contents.Add($"return new {targetTypeName}(){fullInitializer};");
            return method;
        }

        var safeInitializer = BuildObjectInitializer(
            mapTarget,
            forceAllSettableRequiredDefaults: true
        );
        method.Contents.Add($"var mappedTarget = new {targetTypeName}(){safeInitializer};");
        method.Contents.Add(
            isAsync
                ? $"return await {mapTarget.MapToName}({MapTargetInfo.SourceParamName}, mappedTarget);"
                : $"return {mapTarget.MapToName}({MapTargetInfo.SourceParamName}, mappedTarget);"
        );
        return method;
    }

    private static bool HasWriteAssignmentsExcludingDirectRequired(
        MapTargetInfo mapTarget,
        System.Collections.Generic.HashSet<string> directRequiredSettable
    )
    {
        if (mapTarget.ConfigInfo is not null)
            return true;
        foreach (var line in mapTarget.MapToMethod.Contents)
        {
            if (line == $"return {MapTargetInfo.TargetParamName};")
                continue;
            var isDirectRequiredAssignment = directRequiredSettable.Any(memberName =>
                mapTarget.MemberByName.TryGetValue(memberName, out var member)
                && line.StartsWith(
                    $"{MapTargetInfo.TargetParamName}.{member.EscapedAccessPath} = ",
                    StringComparison.Ordinal
                )
            );
            if (isDirectRequiredAssignment is false)
                return true;
        }
        return false;
    }

    private static void GuardDirectRequiredAssignmentsInWriteMethod(
        MapTargetInfo mapTarget,
        System.Collections.Generic.HashSet<string> directRequiredSettable
    )
    {
        for (var i = 0; i < mapTarget.MapToMethod.Contents.Count; i++)
        {
            var line = mapTarget.MapToMethod.Contents[i];
            foreach (var memberName in directRequiredSettable)
            {
                if (mapTarget.MemberByName.TryGetValue(memberName, out var member) is false)
                    continue;
                var prefix = $"{MapTargetInfo.TargetParamName}.{member.EscapedAccessPath} = ";
                if (line.StartsWith(prefix, StringComparison.Ordinal))
                {
                    mapTarget.MapToMethod.Contents[i] =
                        $"if ({CreatedFlagName} is false) {MapTargetInfo.TargetParamName}!.{line.Substring(MapTargetInfo.TargetParamName.Length + 1)}";
                    break;
                }
            }
        }
    }

    private static string BuildObjectInitializer(
        MapTargetInfo mapTarget,
        bool useContextDependentDefaultsOnly = false,
        bool forceAllSettableRequiredDefaults = false
    ) =>
        mapTarget.CreationInitializers.Count == 0
            ? string.Empty
            : " { "
                + string.Join(
                    ", ",
                    mapTarget.CreationInitializers.Select(x =>
                        $"{x.Key.EscapeIdentifier()} = {GetInitializerValue(mapTarget, x.Key, x.Value, useContextDependentDefaultsOnly, forceAllSettableRequiredDefaults)}"
                    )
                )
                + " }";

    private static string GetInitializerValue(
        MapTargetInfo mapTarget,
        string memberName,
        string value,
        bool useContextDependentDefaultsOnly,
        bool forceAllSettableRequiredDefaults
    )
    {
        if (
            forceAllSettableRequiredDefaults
            && mapTarget.CreationRequiredSettableMembers.Contains(memberName)
        )
            return "default!";
        if (
            useContextDependentDefaultsOnly
            && mapTarget.ContextDependentRequiredSettableMembers.Contains(memberName)
        )
            return "default!";
        return value;
    }

    private static string GetConstructorParameterName(IParameterSymbol parameter) =>
        parameter.Name is MapTargetInfo.SourceParamName or MapTargetInfo.TargetParamName
            ? $"constructor_{parameter.Name}"
            : parameter.Name;

    private static string GetConstructorArgument(IParameterSymbol parameter)
    {
        var modifier = parameter.RefKind switch
        {
            RefKind.Ref => "ref ",
            RefKind.Out => "out ",
            RefKind.In => "in ",
            RefKind.RefReadOnlyParameter => "in ",
            _ => string.Empty,
        };
        return modifier
            + GetConstructorParameterName(parameter)
                .EscapeIdentifier(includeContextualKeywords: true);
    }

    internal void TryAddConfig(MapTargetInfo mapTarget)
    {
        if (mapTarget.ConfigInfo is null)
            return;
        var configTypeName = mapTarget.ConfigInfo.Type.GetGlobalFullName(includeNullability: false);
        if (mapTarget.ConfigInfo.RequiresInstanceForTo)
        {
            mapTarget.MapToMethod.Contents.Add(
                $"var {MapConfigInfo.ConfigName} = new {configTypeName}({MapTargetInfo.SourceParamName}, {MapTargetInfo.TargetParamName});"
            );
        }
        if (mapTarget.ConfigInfo.RequiresInstanceForFrom)
        {
            mapTarget.MapFromMethod.Contents.Add(
                $"var {MapConfigInfo.ConfigName} = new {configTypeName}({MapTargetInfo.SourceParamName}, {MapTargetInfo.TargetParamName});"
            );
        }
    }
}
