using System;
using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;

namespace HKW.Mapper.SourceGenerator;

internal sealed class CreationMethodFinalizer
{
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
                _context.ClassInfo.Diagnostics.Report(
                    Descriptors.InitTargetMemberCannotBeCreated,
                    mapTarget.MapTargetLocation,
                    memberName
                );
            }
        }

        var requiredMembers = mapTarget
            .MemberByName.Values.Where(x => x.IsRequired)
            .Distinct()
            .ToArray();
        var targetTypeName = mapTarget.TargetType.GetGlobalFullName(includeNullability: false);
        foreach (var constructorInfo in mapTarget.Constructors)
        {
            var constructor = constructorInfo.Constructor;
            var setsRequiredMembers = constructor
                .GetAttributes()
                .Any(x =>
                    x.AttributeClass?.GetGlobalFullName(includeNullability: false)
                    == "global::System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute"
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

            var arguments = constructor.Parameters.Select(GetConstructorArgument).ToArray();
            var initializer = BuildObjectInitializer(mapTarget, useRequiredDefaults: true);
            if (constructor.Parameters.Length == 0)
            {
                if (mapTarget.TargetType.IsReferenceType)
                {
                    mapTarget.MapToMethod.Params![1] = new(
                        $"{targetTypeName}?",
                        MapTargetInfo.TargetParamName
                    );
                    mapTarget.MapToMethod.Contents.Insert(
                        0,
                        $"{MapTargetInfo.TargetParamName} ??= new {targetTypeName}({string.Join(", ", arguments)}){initializer};"
                    );
                }
                else if (mapTarget.CreationInitializers.Count > 0)
                {
                    mapTarget.MapToMethod.Contents.Insert(
                        0,
                        $"if (global::System.Collections.Generic.EqualityComparer<{targetTypeName}>.Default.Equals({MapTargetInfo.TargetParamName}, default)) "
                            + $"{MapTargetInfo.TargetParamName} = new {targetTypeName}({string.Join(", ", arguments)}){initializer};"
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
                var generatedParameter = new ParameterGenerateInfo(
                    parameter.Type,
                    GetConstructorParameterName(parameter)
                );
                generatedParameter.GenerateType = parameter.IsParams
                    ? ParameterGenerateType.Params
                    : parameter.RefKind switch
                    {
                        RefKind.Ref => ParameterGenerateType.Ref,
                        RefKind.Out => ParameterGenerateType.Out,
                        RefKind.In => ParameterGenerateType.In,
                        _ => ParameterGenerateType.None,
                    };
                if (parameter.HasExplicitDefaultValue)
                {
                    generatedParameter.Default = FormatDefaultParameterValue(parameter);
                }
                method.Params.Add(generatedParameter);
            }
            method.Contents.Add(
                $"if ({MapTargetInfo.TargetParamName} is not null) throw new global::System.ArgumentException(\"A target instance cannot be supplied when constructor arguments are used.\", nameof({MapTargetInfo.TargetParamName}));"
            );
            var requiredSafeInitializer = BuildObjectInitializer(
                mapTarget,
                useRequiredDefaults: true
            );
            method.Contents.Add(
                $"var mappedTarget = new {targetTypeName}({string.Join(", ", arguments)}){requiredSafeInitializer};"
            );
            method.Contents.Add(
                mapTarget.ConfigInfo?.MapTo.IsAsync is true
                    ? $"return await {mapTarget.MapToName}({MapTargetInfo.SourceParamName}, mappedTarget);"
                    : $"return {mapTarget.MapToName}({MapTargetInfo.SourceParamName}, mappedTarget);"
            );
            mapTarget.MapToCreationMethods.Add(method);
        }
    }

    private static string BuildObjectInitializer(
        MapTargetInfo mapTarget,
        bool useRequiredDefaults = false
    ) =>
        mapTarget.CreationInitializers.Count == 0
            ? string.Empty
            : " { "
                + string.Join(
                    ", ",
                    mapTarget.CreationInitializers.Select(x =>
                        $"{x.Key} = {GetInitializerValue(mapTarget, x.Key, x.Value, useRequiredDefaults)}"
                    )
                )
                + " }";

    private static string GetInitializerValue(
        MapTargetInfo mapTarget,
        string memberName,
        string value,
        bool useRequiredDefaults
    ) =>
        useRequiredDefaults && mapTarget.CreationRequiredSettableMembers.Contains(memberName)
            ? "default!"
            : value;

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
            _ => string.Empty,
        };
        return modifier + GetConstructorParameterName(parameter);
    }

    private static string FormatDefaultParameterValue(IParameterSymbol parameter)
    {
        var value = parameter.ExplicitDefaultValue;
        if (value is null)
            return parameter.Type.IsValueType ? "default" : "null";

        if (parameter.Type.TypeKind == TypeKind.Enum)
        {
            var enumTypeName = parameter.Type.GetGlobalFullName(includeNullability: false);
            return $"({enumTypeName}){Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatPrimitive(value, quoteStrings: false, useHexadecimalNumbers: false)}";
        }

        if (value is float f)
            return Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatPrimitive(
                    f,
                    quoteStrings: false,
                    useHexadecimalNumbers: false
                ) + "f";
        if (value is decimal dec)
            return Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatPrimitive(
                    dec,
                    quoteStrings: false,
                    useHexadecimalNumbers: false
                ) + "m";
        if (value is long l)
            return l.ToString(System.Globalization.CultureInfo.InvariantCulture) + "L";
        if (value is ulong ul)
            return ul.ToString(System.Globalization.CultureInfo.InvariantCulture) + "UL";
        if (value is uint ui)
            return ui.ToString(System.Globalization.CultureInfo.InvariantCulture) + "U";

        return Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatPrimitive(
            value,
            quoteStrings: true,
            useHexadecimalNumbers: false
        ) ?? "default";
    }

    internal void TryAddConfig(MapTargetInfo mapTarget)
    {
        if (mapTarget.ConfigInfo is null)
            return;
        var configTypeName = mapTarget.ConfigInfo.Type.GetGlobalFullName(includeNullability: false);
        mapTarget.MapToMethod.Contents.Add(
            $"var {MapConfigInfo.ConfigName} = new {configTypeName}({MapTargetInfo.SourceParamName}, {MapTargetInfo.TargetParamName});"
        );
        mapTarget.MapFromMethod.Contents.Add(
            $"var {MapConfigInfo.ConfigName} = new {configTypeName}({MapTargetInfo.SourceParamName}, {MapTargetInfo.TargetParamName});"
        );
    }
}
