; Shipped analyzer releases
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

## Release 0.4.0

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
HKWMAP0054 | HKW.Mapper | Error | Duplicate map config converter for source member
HKWMAP0055 | HKW.Mapper | Error | Converter is not instantiable
HKWMAP0056 | HKW.Mapper | Error | Map config is not instantiable
HKWMAP0057 | HKW.Mapper | Error | Generic MapTarget source type is not supported
HKWMAP0058 | HKW.Mapper | Error | Mapped source type is inaccessible
HKWMAP0059 | HKW.Mapper | Error | Enum definition mismatch
HKWMAP0060 | HKW.Mapper | Error | Nested object mapping is unavailable or incompatible
HKWMAP0061 | HKW.Mapper | Error | Mapping feature is not supported in expression projection

## Release 0.3.9

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
HKWMAP0001 | HKW.Mapper | Error | Duplicate map method name
HKWMAP0002 | HKW.Mapper | Error | Multiple source members map to the same target member
HKWMAP0003 | HKW.Mapper | Error | Invalid map config type
HKWMAP0004 | HKW.Mapper | Warning | Target member does not exist
HKWMAP0005 | HKW.Mapper | Error | Target member type is incompatible
HKWMAP0006 | HKW.Mapper | Error | Target member is static
HKWMAP0007 | HKW.Mapper | Error | Target member accessor is inaccessible
HKWMAP0008 | HKW.Mapper | Error | Source member is a reference type
HKWMAP0009 | HKW.Mapper | Error | Converter does not implement IMapConverter
HKWMAP0010 | HKW.Mapper | Error | Converter generic arguments are incompatible
HKWMAP0011 | HKW.Mapper | Error | Map config converter member name is invalid
HKWMAP0012 | HKW.Mapper | Error | Map config action member name is invalid
HKWMAP0013 | HKW.Mapper | Error | Duplicate map config action for member
HKWMAP0014 | HKW.Mapper | Error | Map config action method cannot have parameters
HKWMAP0015 | HKW.Mapper | Error | Map config action method is inaccessible
HKWMAP0016 | HKW.Mapper | Warning | Member mapping target not found
HKWMAP0017 | HKW.Mapper | Error | Member mapping target is ambiguous
HKWMAP0018 | HKW.Mapper | Error | Map config generic arguments are incompatible
HKWMAP0019 | HKW.Mapper | Error | Converter does not implement IMapCompositeConverter
HKWMAP0020 | HKW.Mapper | Error | Composite converter requires a tuple
HKWMAP0021 | HKW.Mapper | Error | Composite target member count mismatch
HKWMAP0022 | HKW.Mapper | Error | Composite target member type mismatch
HKWMAP0023 | HKW.Mapper | Error | Composite target member names are invalid
HKWMAP0024 | HKW.Mapper | Error | Composite converter source type mismatch
HKWMAP0025 | HKW.Mapper | Error | Map config composite member names are invalid
HKWMAP0026 | HKW.Mapper | Error | Map config composite initializer cannot be analyzed
HKWMAP0027 | HKW.Mapper | Warning | Map config converter overrides mapping attribute
HKWMAP0028 | HKW.Mapper | Warning | Ignore configuration overrides mapping configuration
HKWMAP0029 | HKW.Mapper | Warning | Composite mapping attribute overrides regular mapping attribute
HKWMAP0030 | HKW.Mapper | Error | Source member accessor is inaccessible
HKWMAP0031 | HKW.Mapper | Error | Field is read-only
HKWMAP0032 | HKW.Mapper | Error | Target path value type is not writable
HKWMAP0033 | HKW.Mapper | Warning | Source path member does not exist
HKWMAP0034 | HKW.Mapper | Error | Source path member is static
HKWMAP0035 | HKW.Mapper | Error | Source path value type is not writable
HKWMAP0036 | HKW.Mapper | Warning | Member mapping direction conflicts with MapTarget
HKWMAP0037 | HKW.Mapper | Error | Map constructor target not found
HKWMAP0038 | HKW.Mapper | Error | Map constructor not found
HKWMAP0039 | HKW.Mapper | Error | Map constructor is inaccessible
HKWMAP0040 | HKW.Mapper | Error | Duplicate map constructor
HKWMAP0041 | HKW.Mapper | Error | Readonly struct cannot map from a target
HKWMAP0042 | HKW.Mapper | Error | Required target member is not initialized
HKWMAP0043 | HKW.Mapper | Error | Init-only target member cannot be initialized
HKWMAP0044 | HKW.Mapper | Error | Nullable collection requires a nullable target
HKWMAP0045 | HKW.Mapper | Warning | Init-only source member cannot map from a target
HKWMAP0046 | HKW.Mapper | Error | Conditional target member cannot be initialized
HKWMAP0047 | HKW.Mapper | Error | Invalid MapSource container
HKWMAP0048 | HKW.Mapper | Error | Duplicate MapSource target name
HKWMAP0049 | HKW.Mapper | Warning | Ignored source member is not available
HKWMAP0050 | HKW.Mapper | Warning | Map config ignore initializer cannot be analyzed
HKWMAP0051 | HKW.Mapper | Error | Invalid MapSource constructor container
HKWMAP0052 | HKW.Mapper | Error | MapSource constructor source not found
HKWMAP0053 | HKW.Mapper | Error | MapSource constructor target not found

