using Microsoft.CodeAnalysis;

namespace HKW.Mapper;

internal static class Descriptors
{
    private const string Category = "HKW.Mapper";

    public static readonly DiagnosticDescriptor DuplicateMapMethodName = new(
        "HKWMAP0001",
        "Duplicate map method name",
        "Map method name '{0}' is already in use. Set a different target name on the attribute.",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor DuplicateMapTargetMember = new(
        "HKWMAP0002",
        "Multiple source members map to the same target member",
        "Source members '{0}' and '{1}' both map to target member '{2}'. Set a different target member name.",
        Category,
        DiagnosticSeverity.Error,
        true
    );

    public static readonly DiagnosticDescriptor InvalidMapConfigType = new(
        "HKWMAP0003",
        "Invalid map config type",
        "Map config '{0}' must inherit from MapperConfigBase<TSource, TTarget>",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor TargetMemberDoesNotExist = new(
        "HKWMAP0004",
        "Target member does not exist",
        "Target member '{0}' does not exist. Specify a valid member name or ignore the source member.",
        Category,
        DiagnosticSeverity.Warning,
        true
    );

    public static readonly DiagnosticDescriptor TargetMemberTypeIncompatible = new(
        "HKWMAP0005",
        "Target member type is incompatible",
        "Target member '{0}' has an incompatible type. Ignore the member or configure a converter.",
        Category,
        DiagnosticSeverity.Error,
        true
    );

    public static readonly DiagnosticDescriptor TargetMemberIsStatic = new(
        "HKWMAP0006",
        "Target member is static",
        "Target member '{0}' is static. Ignore it or map to an instance member.",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor TargetMemberAccessorInaccessible = new(
        "HKWMAP0007",
        "Target member accessor is inaccessible",
        "Target member '{0}' has an inaccessible {1}. Ignore the member or change its accessibility.",
        Category,
        DiagnosticSeverity.Error,
        true
    );

    public static readonly DiagnosticDescriptor SourceMemberIsReferenceType = new(
        "HKWMAP0008",
        "Source member is a reference type",
        "Source member '{0}' is a reference type. Ignore it or set MapType to MapPropertyType.Reference.",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor ConverterDoesNotImplementIMapConverter = new(
        "HKWMAP0009",
        "Converter does not implement IMapConverter",
        "Converter '{0}' must implement IMapConverter<TSourceValue, TTargetValue>",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor ConverterGenericTypeMismatch = new(
        "HKWMAP0010",
        "Converter generic arguments are incompatible",
        "Converter types '<{0}, {1}>' are incompatible with mapping types '<{2}, {3}>'",
        Category,
        DiagnosticSeverity.Error,
        true
    );

    public static readonly DiagnosticDescriptor InvalidMapConfigConverterMemberName = new(
        "HKWMAP0011",
        "Map config converter member name is invalid",
        "The map config converter source member name must be a non-empty string",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor InvalidMapConfigActionMemberName = new(
        "HKWMAP0012",
        "Map config action member name is invalid",
        "The map config action member name must be a non-empty string for this action mode",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor DuplicateMapConfigActionForMember = new(
        "HKWMAP0013",
        "Duplicate map config action for member",
        "Only one map config action can be assigned to a member for each action mode",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor MapConfigActionCannotHaveParameters = new(
        "HKWMAP0014",
        "Map config action method cannot have parameters",
        "A map config action method cannot declare parameters",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor MapConfigActionMethodInaccessible = new(
        "HKWMAP0015",
        "Map config action method is inaccessible",
        "A map config action method must be internal or public",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor MemberMappingTargetNotFound = new(
        "HKWMAP0016",
        "Member mapping target not found",
        "Member mapping target '{0}' does not match any MapTarget",
        Category,
        DiagnosticSeverity.Warning,
        true
    );
    public static readonly DiagnosticDescriptor MemberMappingTargetAmbiguous = new(
        "HKWMAP0017",
        "Member mapping target is ambiguous",
        "The mapping attribute on member '{0}' matches more than one MapTarget",
        Category,
        DiagnosticSeverity.Error,
        true
    );

    public static readonly DiagnosticDescriptor MapConfigGenericTypeMismatch = new(
        "HKWMAP0018",
        "Map config generic arguments are incompatible",
        "Map config types '<{0}, {1}>' are incompatible with MapTarget types '<{2}, {3}>'",
        Category,
        DiagnosticSeverity.Error,
        true
    );

    public static readonly DiagnosticDescriptor ConverterDoesNotImplementIMapCompositeConverter =
        new(
            "HKWMAP0019",
            "Converter does not implement IMapCompositeConverter",
            "Converter '{0}' must implement IMapCompositeConverter<TSourceValue, TTargetValues>",
            Category,
            DiagnosticSeverity.Error,
            true
        );
    public static readonly DiagnosticDescriptor CompositeConverterRequiresTuple = new(
        "HKWMAP0020",
        "Composite converter requires a tuple",
        "Composite converter '{0}' must use a ValueTuple as its target values type",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor CompositeTargetMemberCountMismatch = new(
        "HKWMAP0021",
        "Composite target member count mismatch",
        "Composite mapping declares {0} target members, but the converter tuple contains {1} elements",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor CompositeTargetMemberTypeMismatch = new(
        "HKWMAP0022",
        "Composite target member type mismatch",
        "Target member '{0}' has type '{1}', but tuple element {2} has type '{3}'",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor InvalidCompositeTargetMemberNames = new(
        "HKWMAP0023",
        "Composite target member names are invalid",
        "Composite target members must contain at least two unique, non-empty names",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor CompositeSourceTypeMismatch = new(
        "HKWMAP0024",
        "Composite converter source type mismatch",
        "Composite converter source type '{0}' cannot be applied to source member type '{1}'",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor InvalidMapConfigCompositeMemberNames = new(
        "HKWMAP0025",
        "Map config composite member names are invalid",
        "A map config composite converter requires one source member and at least two unique target members",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor MapConfigCompositeInitializerCannotBeAnalyzed = new(
        "HKWMAP0026",
        "Map config composite initializer cannot be analyzed",
        "A map config composite converter must use an inline object initializer with an inline target member array",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor MapConfigConverterOverridesAttribute = new(
        "HKWMAP0027",
        "Map config converter overrides mapping attribute",
        "Only the map config converter is used; remove the redundant mapping attribute",
        Category,
        DiagnosticSeverity.Warning,
        true
    );
    public static readonly DiagnosticDescriptor MapIgnoreOverridesMappingAttributes = new(
        "HKWMAP0028",
        "Ignore configuration overrides mapping configuration",
        "Only the ignore configuration is used for source member '{0}' in mapping target '{1}'; remove the redundant mapping configuration",
        Category,
        DiagnosticSeverity.Warning,
        true
    );
    public static readonly DiagnosticDescriptor CompositeMappingOverridesRegularMapping = new(
        "HKWMAP0029",
        "Composite mapping attribute overrides regular mapping attribute",
        "Only the composite mapping attribute is used for this mapping target; remove the regular mapping attribute for the same target",
        Category,
        DiagnosticSeverity.Warning,
        true
    );
    public static readonly DiagnosticDescriptor SourceMemberAccessorInaccessible = new(
        "HKWMAP0030",
        "Source member accessor is inaccessible",
        "Source member '{0}' has an inaccessible {1}. Ignore the member or change its accessibility.",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor FieldIsReadOnly = new(
        "HKWMAP0031",
        "Field is read-only",
        "Field '{0}' cannot be written when mapping {1}",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor TargetPathValueTypeNotWritable = new(
        "HKWMAP0032",
        "Target path value type is not writable",
        "Target path member '{0}' is a value type property and does not provide a writable variable for nested member '{1}'",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor SourcePathMemberDoesNotExist = new(
        "HKWMAP0033",
        "Source path member does not exist",
        "Source path member '{0}' does not exist. Check SourcePath.",
        Category,
        DiagnosticSeverity.Warning,
        true
    );
    public static readonly DiagnosticDescriptor SourcePathMemberIsStatic = new(
        "HKWMAP0034",
        "Source path member is static",
        "Source path member '{0}' is static. Check SourcePath.",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor SourcePathValueTypeNotWritable = new(
        "HKWMAP0035",
        "Source path value type is not writable",
        "Source path member '{0}' is a value type property and does not provide a writable variable for nested member '{1}'",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor MemberDirectionConflictsWithMapTarget = new(
        "HKWMAP0036",
        "Member mapping direction conflicts with MapTarget",
        "Member mapping direction '{0}' has no overlap with MapTarget direction '{1}'; this member mapping is skipped",
        Category,
        DiagnosticSeverity.Warning,
        true
    );
    public static readonly DiagnosticDescriptor MapConstructorTargetNotFound = new(
        "HKWMAP0037",
        "Map constructor target not found",
        "Map constructor target '{0}' does not match any MapTarget on this source type",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor MapConstructorNotFound = new(
        "HKWMAP0038",
        "Map constructor not found",
        "Target type '{0}' does not contain a constructor with parameter types ({1})",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor MapConstructorInaccessible = new(
        "HKWMAP0039",
        "Map constructor is inaccessible",
        "The selected constructor on target type '{0}' is not accessible from generated mapping code",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor DuplicateMapConstructor = new(
        "HKWMAP0040",
        "Duplicate map constructor",
        "The constructor ({0}) is selected more than once for map target '{1}'",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor ReadOnlyStructCannotMapFrom = new(
        "HKWMAP0041",
        "Readonly struct cannot map from a target",
        "Readonly struct source '{0}' cannot be modified by MapFrom. Use Direction = MapDirections.To.",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor RequiredTargetMemberNotInitialized = new(
        "HKWMAP0042",
        "Required target member is not initialized",
        "Required target member '{0}' is not initialized by this mapping, so the creation overload is not generated",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor InitTargetMemberCannotBeCreated = new(
        "HKWMAP0043",
        "Init-only target member cannot be initialized",
        "Init-only target member '{0}' cannot be represented in the generated object initializer",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor NullableCollectionRequiresNullableTarget = new(
        "HKWMAP0044",
        "Nullable collection requires a nullable target",
        "Nullable source collection member '{0}' cannot map to non-nullable collection target member '{1}'",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor InitOnlySourceMemberCannotMapFrom = new(
        "HKWMAP0045",
        "Init-only source member cannot map from a target",
        "Init-only source member '{0}' cannot be modified by MapFrom; only its MapTo direction is generated",
        Category,
        DiagnosticSeverity.Warning,
        true
    );
    public static readonly DiagnosticDescriptor ConditionalTargetMemberCannotBeInitialized = new(
        "HKWMAP0046",
        "Conditional target member cannot be initialized",
        "Target member '{0}' is init-only or required and cannot use a MapTo condition in a generated object initializer; its MapTo mapping is skipped",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor InvalidMapSourceContainer = new(
        "HKWMAP0047",
        "Invalid MapSource container",
        "MapSource must be declared on a top-level, non-generic static partial class",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor DuplicateMapSourceTargetName = new(
        "HKWMAP0048",
        "Duplicate MapSource target name",
        "MapSource target name '{0}' is already declared for source type '{1}'. Remove the duplicate declaration or use a different target name.",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor IgnoredSourceMemberNotFound = new(
        "HKWMAP0049",
        "Ignored source member is not available",
        "Ignored source {0} '{1}' is not available in mapping target '{2}'. Check the member name and mapping scope.",
        Category,
        DiagnosticSeverity.Warning,
        true
    );
    public static readonly DiagnosticDescriptor MapConfigIgnoreInitializerCannotBeAnalyzed = new(
        "HKWMAP0050",
        "Map config ignore initializer cannot be analyzed",
        "Map config member '{0}' must use a statically analyzable inline string array initializer",
        Category,
        DiagnosticSeverity.Warning,
        true
    );
    public static readonly DiagnosticDescriptor InvalidMapSourceConstructorContainer = new(
        "HKWMAP0051",
        "Invalid MapSource constructor container",
        "MapSourceConstructor must be declared on a top-level, non-generic static partial class that declares MapSource",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor MapSourceConstructorSourceNotFound = new(
        "HKWMAP0052",
        "MapSource constructor source not found",
        "MapSourceConstructor source type '{0}' does not match any MapSource on this container",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor MapSourceConstructorTargetNotFound = new(
        "HKWMAP0053",
        "MapSource constructor target not found",
        "MapSourceConstructor target '{0}' does not match any MapSource for source type '{1}' on this container",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor DuplicateMapConfigConverter = new(
        "HKWMAP0054",
        "Duplicate map config converter for source member",
        "Map config '{0}' declares multiple converters for source member '{1}'",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor ConverterNotInstantiable = new(
        "HKWMAP0055",
        "Converter is not instantiable",
        "Converter '{0}' must be an accessible non-abstract type with an accessible parameterless constructor",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor MapConfigNotInstantiable = new(
        "HKWMAP0056",
        "Map config is not instantiable",
        "Map config '{0}' must be an accessible non-abstract class with an accessible constructor accepting ({1}, {2})",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor GenericMapTargetNotSupported = new(
        "HKWMAP0057",
        "Generic MapTarget source type is not supported",
        "Generic type '{0}' cannot use MapTargetAttribute. Use MapSourceAttribute with a closed constructed type instead.",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor MappedSourceTypeInaccessible = new(
        "HKWMAP0058",
        "Mapped source type is inaccessible",
        "Source type '{0}' is not accessible from generated mapping code",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor EnumDefinitionMismatch = new(
        "HKWMAP0059",
        "Enum definition mismatch",
        "Enum type '{0}' and target enum type '{1}' do not have identical definitions. Align their underlying types, [Flags] attributes, member names, and values, or configure a converter.",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor NestedMappingNotFoundOrIncompatible = new(
        "HKWMAP0060",
        "Nested object mapping is unavailable or incompatible",
        "Nested mapping for member '{0}' from '{1}' to '{2}' cannot be generated: {3}",
        Category,
        DiagnosticSeverity.Error,
        true
    );
    public static readonly DiagnosticDescriptor ProjectionFeatureNotSupported = new(
        "HKWMAP0061",
        "Mapping feature is not supported in expression projection",
        "Expression projection for target '{0}' cannot be generated: {1}",
        Category,
        DiagnosticSeverity.Error,
        true
    );
}
