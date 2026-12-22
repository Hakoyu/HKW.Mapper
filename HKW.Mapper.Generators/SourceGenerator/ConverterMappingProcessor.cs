using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace HKW.Mapper.SourceGenerator;

internal sealed class ConverterMappingProcessor
{
    private readonly MapperGenerationContext _context;

    internal ConverterMappingProcessor(MapperGenerationContext context)
    {
        _context = context;
    }

    internal bool AreConverterTypesCompatible(ITypeSymbol converterType, ITypeSymbol propertyType)
    {
        return HasImplicitCompatibleConversion(converterType, propertyType)
            || HasImplicitCompatibleConversion(propertyType, converterType);
    }

    internal bool HasImplicitCompatibleConversion(ITypeSymbol sourceType, ITypeSymbol targetType)
    {
        var conversion = ClassifyConversion(sourceType, targetType);
        return conversion.Exists
            && conversion.IsImplicit
            && (conversion.IsIdentity || conversion.IsReference || conversion.IsBoxing);
    }

    internal string ConvertExpression(
        string expression,
        ITypeSymbol sourceType,
        ITypeSymbol targetType
    )
    {
        var conversion = ClassifyConversion(sourceType, targetType);
        if (conversion.Exists && conversion.IsImplicit)
            return expression;
        return $"({targetType.GetGlobalFullName()})({expression})";
    }

    internal Conversion ClassifyConversion(ITypeSymbol sourceType, ITypeSymbol targetType)
    {
        return ((CSharpCompilation)_context.ClassInfo.Compilation).ClassifyConversion(
            sourceType,
            targetType
        );
    }

    internal bool TryUseConfigMemberConverter(
        MapTargetInfo mapTarget,
        MapMemberInfo annotatedMember,
        MapMemberInfo sourceProperty,
        MapMemberInfo targetProperty
    )
    {
        if (
            mapTarget.ConfigInfo?.Converters.TryGetValue(annotatedMember.Name, out var data)
            is not true
        )
            return false;

        if (_context.ClassInfo.IsSymbolAccessible(data.Property) is false)
        {
            _context.ClassInfo.Diagnostics.Report(
                Descriptors.MapConfigActionMethodInaccessible,
                data.Property.GetSafeLocation(mapTarget.MapTargetLocation)
            );
            return true;
        }

        var converterType = (INamedTypeSymbol)data.Property.Type;
        var isTypedArgs = converterType.TypeArguments.Length == 4;
        if (isTypedArgs)
        {
            if (
                AreConverterTypesCompatible(converterType.TypeArguments[0], mapTarget.SourceType)
                    is false
                || AreConverterTypesCompatible(converterType.TypeArguments[1], mapTarget.TargetType)
                    is false
            )
            {
                _context.ClassInfo.Diagnostics.Report(
                    Descriptors.ConverterGenericTypeMismatch,
                    data.Property.GetSafeLocation(mapTarget.MapTargetLocation),
                    converterType.TypeArguments[0].GetName(),
                    converterType.TypeArguments[1].GetName(),
                    mapTarget.SourceType.GetName(),
                    mapTarget.TargetType.GetName()
                );
                return true;
            }
        }

        var converterSourceType = isTypedArgs
            ? converterType.TypeArguments[2]
            : converterType.TypeArguments[0];
        var converterTargetType = isTypedArgs
            ? converterType.TypeArguments[3]
            : converterType.TypeArguments[1];
        if (
            AreConverterTypesCompatible(converterSourceType, sourceProperty.Type) is false
            || AreConverterTypesCompatible(converterTargetType, targetProperty.Type) is false
        )
        {
            _context.ClassInfo.Diagnostics.Report(
                Descriptors.ConverterGenericTypeMismatch,
                data.Property.GetSafeLocation(mapTarget.MapTargetLocation),
                converterSourceType.GetName(),
                converterTargetType.GetName(),
                sourceProperty.Type.GetName(),
                targetProperty.Type.GetName()
            );
            return true;
        }

        var receiver = data.Property.IsStatic
            ? data.Property.ContainingType.GetGlobalFullName(includeNullability: false)
            : MapConfigInfo.ConfigName;
        var convertName = $"{receiver}.{data.Property.Name.EscapeIdentifier()}";
        var convertArgs = isTypedArgs
            ? BuildTypedConvertArgs(
                mapTarget,
                converterType.TypeArguments[0],
                converterType.TypeArguments[1],
                sourceProperty,
                targetProperty
            )
            : BuildUntypedConvertArgs(sourceProperty, targetProperty);

        AppendConverterStatements(
            mapTarget,
            sourceProperty,
            targetProperty,
            convertName,
            converterSourceType,
            converterTargetType,
            convertArgs
        );
        return true;
    }

    internal bool TryUsePropertyConverter(
        MapTargetInfo mapTarget,
        MapMemberInfo propertySymbol,
        AttributeInfo? attributeInfo,
        MapMemberInfo targetProperty
    )
    {
        if (
            attributeInfo?.TryGetParam<INamedTypeSymbol>("ConverterType", out var converterType)
                is not true
            || converterType is null
        )
            return false;

        var attrLocation = attributeInfo.Data.GetSafeLocation(
            propertySymbol.GetSafeLocation(mapTarget.MapTargetLocation)
        );
        var typedInterface = FindMatchingTypedConverterInterface(mapTarget, converterType);
        var untypedInterface = converterType.GetInterface(TypeFullNames.MapConverterInterface);
        if (typedInterface is null && untypedInterface is null)
        {
            var anyTyped = converterType.GetInterface(TypeFullNames.MapTypedConverterInterface);
            if (anyTyped is not null)
            {
                _context.ClassInfo.Diagnostics.Report(
                    Descriptors.ConverterGenericTypeMismatch,
                    attrLocation,
                    anyTyped.TypeArguments[0].GetName(),
                    anyTyped.TypeArguments[1].GetName(),
                    mapTarget.SourceType.GetName(),
                    mapTarget.TargetType.GetName()
                );
                return true;
            }

            _context.ClassInfo.Diagnostics.Report(
                Descriptors.ConverterDoesNotImplementIMapConverter,
                attrLocation,
                converterType.GetName()
            );
            return true;
        }
        if (
            converterType.HasAccessibleParameterlessConstructorInContext(
                _context.ClassInfo.Compilation,
                _context.ClassInfo.OutputContainerSymbol
            )
            is false
        )
        {
            _context.ClassInfo.Diagnostics.Report(
                Descriptors.ConverterNotInstantiable,
                attrLocation,
                converterType.GetName()
            );
            return true;
        }

        var isTypedArgs = typedInterface is not null;
        var converterSourceType = isTypedArgs
            ? typedInterface!.TypeArguments[2]
            : untypedInterface!.TypeArguments[0];
        var converterTargetType = isTypedArgs
            ? typedInterface!.TypeArguments[3]
            : untypedInterface!.TypeArguments[1];
        if (
            AreConverterTypesCompatible(converterSourceType, propertySymbol.Type) is false
            || AreConverterTypesCompatible(converterTargetType, targetProperty.Type) is false
        )
        {
            _context.ClassInfo.Diagnostics.Report(
                Descriptors.ConverterGenericTypeMismatch,
                attrLocation,
                converterSourceType.GetName(),
                converterTargetType.GetName(),
                propertySymbol.Type.GetName(),
                targetProperty.Type.GetName()
            );
            return true;
        }

        _context.ClassInfo.AddConverters(converterType, out var fieldName);
        var convertArgs = isTypedArgs
            ? BuildTypedConvertArgs(
                mapTarget,
                typedInterface!.TypeArguments[0],
                typedInterface!.TypeArguments[1],
                propertySymbol,
                targetProperty
            )
            : BuildUntypedConvertArgs(propertySymbol, targetProperty);

        AppendConverterStatements(
            mapTarget,
            propertySymbol,
            targetProperty,
            fieldName,
            converterSourceType,
            converterTargetType,
            convertArgs
        );
        return true;
    }

    private INamedTypeSymbol? FindMatchingTypedConverterInterface(
        MapTargetInfo mapTarget,
        INamedTypeSymbol converterType
    )
    {
        foreach (var iface in converterType.AllInterfaces)
        {
            if (
                iface.OriginalDefinition.GetGlobalFullName(includeNullability: false)
                != TypeFullNames.MapTypedConverterInterface
            )
                continue;
            if (
                AreConverterTypesCompatible(iface.TypeArguments[0], mapTarget.SourceType)
                && AreConverterTypesCompatible(iface.TypeArguments[1], mapTarget.TargetType)
            )
                return iface;
        }
        return null;
    }

    private static string BuildUntypedConvertArgs(
        MapMemberInfo sourceProperty,
        MapMemberInfo targetProperty
    ) =>
        $"new global::HKW.Mapper.MapConvertArgs({MapTargetInfo.SourceParamName}, {MapTargetInfo.TargetParamName}, \"{sourceProperty.LogicalPath}\", \"{targetProperty.LogicalPath}\")";

    private string BuildTypedConvertArgs(
        MapTargetInfo mapTarget,
        ITypeSymbol converterSourceHostType,
        ITypeSymbol converterTargetHostType,
        MapMemberInfo sourceProperty,
        MapMemberInfo targetProperty
    )
    {
        var srcTypeName = converterSourceHostType.GetGlobalFullName();
        var dstTypeName = converterTargetHostType.GetGlobalFullName();
        var srcArg = ConvertExpression(
            MapTargetInfo.SourceParamName,
            mapTarget.SourceType,
            converterSourceHostType
        );
        var dstArg = ConvertExpression(
            MapTargetInfo.TargetParamName,
            mapTarget.TargetType,
            converterTargetHostType
        );
        return $"new global::HKW.Mapper.MapConvertArgs<{srcTypeName}, {dstTypeName}>({srcArg}, {dstArg}, \"{sourceProperty.LogicalPath}\", \"{targetProperty.LogicalPath}\")";
    }

    private void AppendConverterStatements(
        MapTargetInfo mapTarget,
        MapMemberInfo sourceProperty,
        MapMemberInfo targetProperty,
        string converterReceiver,
        ITypeSymbol converterSourceType,
        ITypeSymbol converterTargetType,
        string convertArgs
    )
    {
        var sourceValue = ConvertExpression(
            $"{MapTargetInfo.SourceParamName}.{sourceProperty.EscapedAccessPath}",
            sourceProperty.Type,
            converterSourceType
        );
        var convertedTargetValue = $"{converterReceiver}.Convert({sourceValue}, {convertArgs})";
        var targetValue = ConvertExpression(
            $"{MapTargetInfo.TargetParamName}.{targetProperty.EscapedAccessPath}",
            targetProperty.Type,
            converterTargetType
        );
        var convertedSourceValue = $"{converterReceiver}.ConvertBack({targetValue}, {convertArgs})";
        mapTarget.MapToMethod.Contents.Add(
            $"{MapTargetInfo.TargetParamName}.{targetProperty.EscapedAccessPath} = {ConvertExpression(convertedTargetValue, converterTargetType, targetProperty.Type)};"
        );
        mapTarget.MapFromMethod.Contents.Add(
            $"{MapTargetInfo.SourceParamName}.{sourceProperty.EscapedAccessPath} = {ConvertExpression(convertedSourceValue, converterSourceType, sourceProperty.Type)};"
        );
    }
}
