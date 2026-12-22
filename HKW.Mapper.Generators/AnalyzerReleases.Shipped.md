; Shipped analyzer releases
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

## Release 0.4.0

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
MAP0054 | HKWMapper | Error | Duplicate map config converter for source member
MAP0055 | HKWMapper | Error | Converter is not instantiable
MAP0056 | HKWMapper | Error | Map config is not instantiable
MAP0057 | HKWMapper | Error | Generic MapTarget source type is not supported
MAP0058 | HKWMapper | Error | Mapped source type is inaccessible
MAP0059 | HKWMapper | Error | Enum definition mismatch
MAP0060 | HKWMapper | Error | Nested object mapping is unavailable or incompatible
MAP0061 | HKWMapper | Error | Mapping feature is not supported in expression projection

## Release 0.3.9

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
MAP0001 | HKWMapper | Error | Duplicate map method name
MAP0002 | HKWMapper | Error | Multiple source members map to the same target member
MAP0003 | HKWMapper | Error | Invalid map config type
MAP0004 | HKWMapper | Warning | Target member does not exist
MAP0005 | HKWMapper | Error | Target member type is incompatible
MAP0006 | HKWMapper | Error | Target member is static
MAP0007 | HKWMapper | Error | Target member accessor is inaccessible
MAP0008 | HKWMapper | Error | Source member is a reference type
MAP0009 | HKWMapper | Error | Converter does not implement IMapConverter
MAP0010 | HKWMapper | Error | Converter generic arguments are incompatible
MAP0011 | HKWMapper | Error | Map config converter member name is invalid
MAP0012 | HKWMapper | Error | Map config action member name is invalid
MAP0013 | HKWMapper | Error | Duplicate map config action for member
MAP0014 | HKWMapper | Error | Map config action method cannot have parameters
MAP0015 | HKWMapper | Error | Map config action method is inaccessible
MAP0016 | HKWMapper | Warning | Member mapping target not found
MAP0017 | HKWMapper | Error | Member mapping target is ambiguous
MAP0018 | HKWMapper | Error | Map config generic arguments are incompatible
MAP0019 | HKWMapper | Error | Converter does not implement IMapCompositeConverter
MAP0020 | HKWMapper | Error | Composite converter requires a tuple
MAP0021 | HKWMapper | Error | Composite target member count mismatch
MAP0022 | HKWMapper | Error | Composite target member type mismatch
MAP0023 | HKWMapper | Error | Composite target member names are invalid
MAP0024 | HKWMapper | Error | Composite converter source type mismatch
MAP0025 | HKWMapper | Error | Map config composite member names are invalid
MAP0026 | HKWMapper | Error | Map config composite initializer cannot be analyzed
MAP0027 | HKWMapper | Warning | Map config converter overrides mapping attribute
MAP0028 | HKWMapper | Warning | Ignore configuration overrides mapping configuration
MAP0029 | HKWMapper | Warning | Composite mapping attribute overrides regular mapping attribute
MAP0030 | HKWMapper | Error | Source member accessor is inaccessible
MAP0031 | HKWMapper | Error | Field is read-only
MAP0032 | HKWMapper | Error | Target path value type is not writable
MAP0033 | HKWMapper | Warning | Source path member does not exist
MAP0034 | HKWMapper | Error | Source path member is static
MAP0035 | HKWMapper | Error | Source path value type is not writable
MAP0036 | HKWMapper | Warning | Member mapping direction conflicts with MapTarget
MAP0037 | HKWMapper | Error | Map constructor target not found
MAP0038 | HKWMapper | Error | Map constructor not found
MAP0039 | HKWMapper | Error | Map constructor is inaccessible
MAP0040 | HKWMapper | Error | Duplicate map constructor
MAP0041 | HKWMapper | Error | Readonly struct cannot map from a target
MAP0042 | HKWMapper | Error | Required target member is not initialized
MAP0043 | HKWMapper | Error | Init-only target member cannot be initialized
MAP0044 | HKWMapper | Error | Nullable collection requires a nullable target
MAP0045 | HKWMapper | Warning | Init-only source member cannot map from a target
MAP0046 | HKWMapper | Error | Conditional target member cannot be initialized
MAP0047 | HKWMapper | Error | Invalid MapSource container
MAP0048 | HKWMapper | Error | Duplicate MapSource target name
MAP0049 | HKWMapper | Warning | Ignored source member is not available
MAP0050 | HKWMapper | Warning | Map config ignore initializer cannot be analyzed
MAP0051 | HKWMapper | Error | Invalid MapSource constructor container
MAP0052 | HKWMapper | Error | MapSource constructor source not found
MAP0053 | HKWMapper | Error | MapSource constructor target not found

