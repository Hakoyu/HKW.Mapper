using System;
using System.Collections.Generic;
using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;

namespace HKW.Mapper.SourceGenerator;

internal sealed class MemberPathResolver
{
    private readonly MapperGenerationContext _context;

    internal MemberPathResolver(MapperGenerationContext context)
    {
        _context = context;
    }

    internal MapMemberInfo? GetTargetProperty(
        MapTargetInfo mapTarget,
        MapMemberInfo property,
        string targetPropertyName,
        MapDirections direction,
        bool allowPath = false
    )
    {
        MapMemberInfo? targetProperty;
        if (allowPath && targetPropertyName.IndexOf('.') >= 0)
        {
            targetProperty = ResolveTargetPath(mapTarget, property, targetPropertyName, direction);
            if (targetProperty is null)
                return null;
        }
        else if (
            mapTarget.MemberByName.TryGetValue(targetPropertyName, out targetProperty) is false
        )
        {
            ReportTargetPathNotFound(mapTarget, property, targetPropertyName);
            return null;
        }

        // 静态属性
        if (targetProperty.IsStatic)
        {
            _context.ClassInfo.Diagnostics.Report(
                Descriptors.TargetMemberIsStatic,
                GetPropertyDiagnosticLocation(mapTarget, property),
                targetProperty.LogicalPath
            );
            return null;
        }
        if (property.IsField && IsMemberAccessible(property.Symbol) is false)
        {
            ReportSourceAccessorDiagnostic(mapTarget, property, "field");
            return null;
        }
        if (targetProperty.IsField && IsMemberAccessible(targetProperty.Symbol) is false)
        {
            ReportTargetAccessorDiagnostic(mapTarget, property, targetProperty, "field");
            return null;
        }
        if (property.IsField && direction.HasFlag(MapDirections.From) && property.IsReadOnly)
        {
            _context.ClassInfo.Diagnostics.Report(
                Descriptors.FieldIsReadOnly,
                GetPropertyDiagnosticLocation(mapTarget, property),
                property.Name,
                nameof(MapDirections.From)
            );
            return null;
        }
        if (
            targetProperty.IsField
            && direction.HasFlag(MapDirections.To)
            && targetProperty.IsReadOnly
        )
        {
            _context.ClassInfo.Diagnostics.Report(
                Descriptors.FieldIsReadOnly,
                GetPropertyDiagnosticLocation(mapTarget, property),
                targetProperty.LogicalPath,
                nameof(MapDirections.To)
            );
            return null;
        }

        if (
            property.IsField is false
            && direction.HasFlag(MapDirections.To)
            && (property.GetMethod is null || IsMemberAccessible(property.GetMethod) is false)
        )
        {
            ReportSourceAccessorDiagnostic(mapTarget, property, "getter");
            return null;
        }
        if (
            property.IsField is false
            && direction.HasFlag(MapDirections.From)
            && (property.SetMethod is null || IsMemberAccessible(property.SetMethod) is false)
        )
        {
            ReportSourceAccessorDiagnostic(mapTarget, property, "setter");
            return null;
        }
        if (
            targetProperty.IsField is false
            && direction.HasFlag(MapDirections.To)
            && (
                targetProperty.SetMethod is null
                || IsMemberAccessible(targetProperty.SetMethod) is false
            )
        )
        {
            ReportTargetAccessorDiagnostic(mapTarget, property, targetProperty, "setter");
            return null;
        }
        if (
            targetProperty.IsField is false
            && direction.HasFlag(MapDirections.From)
            && (
                targetProperty.GetMethod is null
                || IsMemberAccessible(targetProperty.GetMethod) is false
            )
        )
        {
            ReportTargetAccessorDiagnostic(mapTarget, property, targetProperty, "getter");
            return null;
        }
        return targetProperty;
    }

    internal MapMemberInfo? ResolveSourcePath(
        MapTargetInfo mapTarget,
        MapMemberInfo annotatedMember,
        string sourcePath,
        MapDirections direction
    )
    {
        var segments = sourcePath.Split('.');
        if (segments.Any(string.IsNullOrWhiteSpace))
        {
            ReportSourcePathNotFound(mapTarget, annotatedMember, sourcePath);
            return null;
        }

        ITypeSymbol currentType = mapTarget.SourceType;
        var accessSegments = new List<string>(segments.Length + 2);
        for (var i = 0; i < segments.Length; i++)
        {
            var symbol = FindTargetPathMember(currentType, segments[i], mapTarget.MapFields);
            if (symbol is null)
            {
                ReportSourcePathNotFound(mapTarget, annotatedMember, sourcePath);
                return null;
            }
            accessSegments.Add(segments[i]);

            var member = symbol switch
            {
                IPropertySymbol property => new MapMemberInfo(property, sourcePath),
                IFieldSymbol field => new MapMemberInfo(field, sourcePath),
                _ => null,
            };
            if (member is null)
            {
                ReportSourcePathNotFound(mapTarget, annotatedMember, sourcePath);
                return null;
            }

            var segmentPath = string.Join(".", segments, 0, i + 1);
            if (member.IsStatic)
            {
                _context.ClassInfo.Diagnostics.Report(
                    Descriptors.SourcePathMemberIsStatic,
                    GetPropertyDiagnosticLocation(mapTarget, annotatedMember),
                    segmentPath
                );
                return null;
            }

            var isLeaf = i == segments.Length - 1;
            if (member.IsField)
            {
                if (IsMemberAccessible(member.Symbol) is false)
                {
                    ReportSourceAccessorDiagnostic(mapTarget, annotatedMember, "field");
                    return null;
                }

                if (
                    direction.HasFlag(MapDirections.From)
                    && member.IsReadOnly
                    && (isLeaf || member.Type.IsValueType)
                )
                {
                    _context.ClassInfo.Diagnostics.Report(
                        Descriptors.FieldIsReadOnly,
                        GetPropertyDiagnosticLocation(mapTarget, annotatedMember),
                        segmentPath,
                        nameof(MapDirections.From)
                    );
                    return null;
                }
            }
            else if (isLeaf)
            {
                if (
                    direction.HasFlag(MapDirections.To)
                    && (member.GetMethod is null || IsMemberAccessible(member.GetMethod) is false)
                )
                {
                    ReportSourceAccessorDiagnostic(mapTarget, annotatedMember, "getter");
                    return null;
                }
                if (
                    direction.HasFlag(MapDirections.From)
                    && (member.SetMethod is null || IsMemberAccessible(member.SetMethod) is false)
                )
                {
                    ReportSourceAccessorDiagnostic(mapTarget, annotatedMember, "setter");
                    return null;
                }
            }
            else
            {
                if (member.GetMethod is null || IsMemberAccessible(member.GetMethod) is false)
                {
                    ReportSourceAccessorDiagnostic(mapTarget, annotatedMember, "getter");
                    return null;
                }
                if (
                    direction.HasFlag(MapDirections.From)
                    && member.Type.IsValueType
                    && member.Symbol is IPropertySymbol property
                    && (property.ReturnsByRef is false || property.ReturnsByRefReadonly)
                )
                {
                    _context.ClassInfo.Diagnostics.Report(
                        Descriptors.SourcePathValueTypeNotWritable,
                        GetPropertyDiagnosticLocation(mapTarget, annotatedMember),
                        segmentPath,
                        sourcePath
                    );
                    return null;
                }
            }

            if (isLeaf)
            {
                var accessPath = string.Join(".", accessSegments);
                return symbol switch
                {
                    IPropertySymbol prop => new MapMemberInfo(prop, accessPath, sourcePath),
                    IFieldSymbol fld => new MapMemberInfo(fld, accessPath, sourcePath),
                    _ => null,
                };
            }

            if (IsNullableValueType(member.Type))
            {
                if (direction.HasFlag(MapDirections.From))
                {
                    _context.ClassInfo.Diagnostics.Report(
                        Descriptors.SourcePathValueTypeNotWritable,
                        GetPropertyDiagnosticLocation(mapTarget, annotatedMember),
                        segmentPath,
                        sourcePath
                    );
                    return null;
                }
                accessSegments[accessSegments.Count - 1] += "!";
                accessSegments.Add("Value");
            }

            currentType = ConverterMappingProcessor.UnwrapNullable(member.Type);
        }

        return null;
    }

    private MapMemberInfo? ResolveTargetPath(
        MapTargetInfo mapTarget,
        MapMemberInfo sourceProperty,
        string targetPath,
        MapDirections direction
    )
    {
        var segments = targetPath.Split('.');
        if (segments.Any(string.IsNullOrWhiteSpace))
        {
            ReportTargetPathNotFound(mapTarget, sourceProperty, targetPath);
            return null;
        }

        ITypeSymbol currentType = mapTarget.TargetType;
        var accessSegments = new List<string>(segments.Length + 2);
        for (var i = 0; i < segments.Length; i++)
        {
            var symbol = FindTargetPathMember(currentType, segments[i], mapTarget.MapFields);
            if (symbol is null)
            {
                ReportTargetPathNotFound(mapTarget, sourceProperty, targetPath);
                return null;
            }
            accessSegments.Add(segments[i]);

            var member = symbol switch
            {
                IPropertySymbol property => new MapMemberInfo(property, targetPath),
                IFieldSymbol field => new MapMemberInfo(field, targetPath),
                _ => null,
            };
            if (member is null)
            {
                ReportTargetPathNotFound(mapTarget, sourceProperty, targetPath);
                return null;
            }

            var isLeaf = i == segments.Length - 1;
            if (isLeaf)
            {
                var accessPath = string.Join(".", accessSegments);
                return symbol switch
                {
                    IPropertySymbol prop => new MapMemberInfo(prop, accessPath, targetPath),
                    IFieldSymbol fld => new MapMemberInfo(fld, accessPath, targetPath),
                    _ => null,
                };
            }

            var segmentPath = string.Join(".", segments, 0, i + 1);
            if (member.IsStatic)
            {
                _context.ClassInfo.Diagnostics.Report(
                    Descriptors.TargetMemberIsStatic,
                    GetPropertyDiagnosticLocation(mapTarget, sourceProperty),
                    segmentPath
                );
                return null;
            }

            if (member.IsField)
            {
                if (IsMemberAccessible(member.Symbol) is false)
                {
                    ReportTargetAccessorDiagnostic(mapTarget, sourceProperty, member, "field");
                    return null;
                }

                if (
                    direction.HasFlag(MapDirections.To)
                    && member.Type.IsValueType
                    && member.IsReadOnly
                )
                {
                    _context.ClassInfo.Diagnostics.Report(
                        Descriptors.FieldIsReadOnly,
                        GetPropertyDiagnosticLocation(mapTarget, sourceProperty),
                        segmentPath,
                        nameof(MapDirections.To)
                    );
                    return null;
                }
            }
            else
            {
                if (member.GetMethod is null || IsMemberAccessible(member.GetMethod) is false)
                {
                    ReportTargetAccessorDiagnostic(mapTarget, sourceProperty, member, "getter");
                    return null;
                }

                if (
                    direction.HasFlag(MapDirections.To)
                    && member.Type.IsValueType
                    && member.Symbol is IPropertySymbol property
                    && (property.ReturnsByRef is false || property.ReturnsByRefReadonly)
                )
                {
                    _context.ClassInfo.Diagnostics.Report(
                        Descriptors.TargetPathValueTypeNotWritable,
                        GetPropertyDiagnosticLocation(mapTarget, sourceProperty),
                        segmentPath,
                        targetPath
                    );
                    return null;
                }
            }

            if (IsNullableValueType(member.Type))
            {
                if (direction.HasFlag(MapDirections.To))
                {
                    _context.ClassInfo.Diagnostics.Report(
                        Descriptors.TargetPathValueTypeNotWritable,
                        GetPropertyDiagnosticLocation(mapTarget, sourceProperty),
                        segmentPath,
                        targetPath
                    );
                    return null;
                }
                accessSegments[accessSegments.Count - 1] += "!";
                accessSegments.Add("Value");
            }

            currentType = ConverterMappingProcessor.UnwrapNullable(member.Type);
        }

        return null;
    }

    private static bool IsNullableValueType(ITypeSymbol type) =>
        type is INamedTypeSymbol named
        && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;

    private static ISymbol? FindTargetPathMember(
        ITypeSymbol containingType,
        string name,
        bool mapFields
    )
    {
        if (containingType is not INamedTypeSymbol namedType)
            return null;

        var property = namedType
            .FindMembersIncludingBaseTypes<IPropertySymbol>(name)
            .FirstOrDefault(static x => x.IsIndexer is false);
        if (property is not null)
            return property;

        if (mapFields is false)
            return null;

        return namedType
            .FindMembersIncludingBaseTypes<IFieldSymbol>(name)
            .FirstOrDefault(static x => x.IsImplicitlyDeclared is false);
    }

    private void ReportSourcePathNotFound(
        MapTargetInfo mapTarget,
        MapMemberInfo property,
        string sourcePath
    )
    {
        _context.ClassInfo.Diagnostics.Report(
            Descriptors.SourcePathMemberDoesNotExist,
            GetPropertyDiagnosticLocation(mapTarget, property),
            mapTarget.SourceType.GetName() + "." + sourcePath
        );
    }

    private void ReportTargetPathNotFound(
        MapTargetInfo mapTarget,
        MapMemberInfo property,
        string targetPath
    )
    {
        _context.ClassInfo.Diagnostics.Report(
            Descriptors.TargetMemberDoesNotExist,
            GetPropertyDiagnosticLocation(mapTarget, property),
            mapTarget.TargetType.GetName() + "." + targetPath
        );
    }

    private void ReportSourceAccessorDiagnostic(
        MapTargetInfo mapTarget,
        MapMemberInfo property,
        string accessor
    )
    {
        _context.ClassInfo.Diagnostics.Report(
            Descriptors.SourceMemberAccessorInaccessible,
            GetPropertyDiagnosticLocation(mapTarget, property),
            property.Name,
            accessor
        );
    }

    private void ReportTargetAccessorDiagnostic(
        MapTargetInfo mapTarget,
        MapMemberInfo source,
        MapMemberInfo target,
        string accessor
    )
    {
        _context.ClassInfo.Diagnostics.Report(
            Descriptors.TargetMemberAccessorInaccessible,
            GetPropertyDiagnosticLocation(mapTarget, source),
            target.LogicalPath,
            accessor
        );
    }

    private bool IsMemberAccessible(ISymbol member) =>
        member.IsAccessibleFromCurrentAssembly(_context.ClassInfo.Compilation);

    private Location GetPropertyDiagnosticLocation(MapTargetInfo mapTarget, MapMemberInfo property)
    {
        return
            _context.ClassInfo.ParentProperties.Contains(property)
            || _context.ClassInfo.ParentFields.Contains(property)
            ? mapTarget.MapTargetLocation
            : property.GetSafeLocation(mapTarget.MapTargetLocation);
    }
}
