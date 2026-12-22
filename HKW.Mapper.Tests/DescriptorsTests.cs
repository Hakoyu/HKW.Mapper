using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace HKW.Mapper.Tests;

[TestClass]
public sealed class DescriptorsTests
{
    [TestMethod]
    public void RuntimeAssembly_DoesNotReferenceRoslynOrContainGenerators()
    {
        var runtimeAssembly = typeof(MapTargetAttribute).Assembly;
        var referencedNames = runtimeAssembly
            .GetReferencedAssemblies()
            .Select(static assemblyName => assemblyName.Name)
            .ToArray();

        Assert.IsFalse(
            referencedNames.Any(static name =>
                name is not null
                && (
                    name.StartsWith("Microsoft.CodeAnalysis", StringComparison.Ordinal)
                    || string.Equals(name, "HKW.SourceGeneratorUtils", StringComparison.Ordinal)
                )
            ),
            $"Runtime assembly should not reference Roslyn or HKW.SourceGeneratorUtils, actual: {string.Join(", ", referencedNames)}"
        );

        var allTypes = runtimeAssembly.GetTypes();
        Assert.IsFalse(
            allTypes.Any(static type => typeof(IIncrementalGenerator).IsAssignableFrom(type)),
            "Runtime assembly should not contain Roslyn source generator types."
        );
    }

    [TestMethod]
    public void HKWMAP0001_ReportsDuplicateTargetName()
    {
        AssertDiagnostic(
            "HKWMAP0001",
            DiagnosticSeverity.Error,
            "MapTarget(typeof(TargetB)",
            ["Same", "already in use", "different target name"],
            """
            [MapTarget(typeof(TargetA), TargetName = "Same")]
            [MapTarget(typeof(TargetB), TargetName = "Same")]
            public sealed class Source;
            public sealed class TargetA;
            public sealed class TargetB;
            """
        );
    }

    [TestMethod]
    public void HKWMAP0002_ReportsMultipleSourcePropertiesForSameTargetProperty()
    {
        AssertDiagnostic(
            "HKWMAP0002",
            DiagnosticSeverity.Error,
            "Second",
            ["First", "Second", "Value"],
            """
            [MapTarget(typeof(Target))]
            public sealed class Source
            {
                [MapProperty(typeof(Target), nameof(Target.Value))]
                public int First { get; set; }
                [MapProperty(typeof(Target), nameof(Target.Value))]
                public int Second { get; set; }
            }
            public sealed class Target { public int Value { get; set; } }
            """
        );
    }

    [TestMethod]
    public void HKWMAP0002_DoesNotReportDuplicateTargetsForAttributeConverters()
    {
        const string source = """
            using HKW.Mapper;
            [MapTarget(typeof(Target), MapFields = true)]
            public sealed class Source
            {
                [MapProperty(typeof(Target), nameof(Target.Property), typeof(Converter))]
                public int FirstProperty { get; set; }

                [MapProperty(typeof(Target), nameof(Target.Property), typeof(Converter))]
                public int SecondProperty { get; set; }

                [MapField(typeof(Target), nameof(Target.Field), typeof(Converter))]
                public int FirstField;

                [MapField(typeof(Target), nameof(Target.Field), typeof(Converter))]
                public int SecondField;
            }

            public sealed class Target
            {
                public int Property { get; set; }
                public int Field;
            }

            public sealed class Converter : IMapConverter<int, int>
            {
                public int Convert(int value, MapConvertArgs args) => value;
                public int ConvertBack(int value, MapConvertArgs args) => value;
            }
            """;

        Assert.IsFalse(RunGenerator(source).Any(d => d.Id == "HKWMAP0002"));
    }

    [TestMethod]
    public void HKWMAP0002_DoesNotReportDuplicateTargetsForConfigConverters()
    {
        const string source = """
            using HKW.Mapper;
            [MapTarget(typeof(Target), typeof(Config), MapFields = true)]
            public sealed class Source
            {
                public int FirstProperty { get; set; }
                public int SecondProperty { get; set; }
                public int FirstField;
                public int SecondField;
            }

            public sealed class Target
            {
                public int Property { get; set; }
                public int Field;
            }

            public sealed class Config : MapperConfigBase<Source, Target>
            {
                public Config(Source source, Target target) : base(source, target) { }

                public MapConfigMemberConverter<int, int> FirstPropertyConverter { get; } =
                    new(nameof(Source.FirstProperty), nameof(Target.Property), (value, _) => value, (value, _) => value);

                public MapConfigMemberConverter<int, int> SecondPropertyConverter { get; } =
                    new(nameof(Source.SecondProperty), nameof(Target.Property), (value, _) => value, (value, _) => value);

                public MapConfigMemberConverter<int, int> FirstFieldConverter { get; } =
                    new(nameof(Source.FirstField), nameof(Target.Field), (value, _) => value, (value, _) => value);

                public MapConfigMemberConverter<int, int> SecondFieldConverter { get; } =
                    new(nameof(Source.SecondField), nameof(Target.Field), (value, _) => value, (value, _) => value);
            }
            """;

        Assert.IsFalse(RunGenerator(source).Any(d => d.Id == "HKWMAP0002"));
    }

    [TestMethod]
    public void HKWMAP0003_ReportsInvalidMapperConfigType()
    {
        AssertDiagnostic(
            "HKWMAP0003",
            DiagnosticSeverity.Error,
            "MapTarget",
            ["BadConfig", "MapperConfig"],
            """
            [MapTarget(typeof(Target), typeof(BadConfig))]
            public sealed class Source;
            public sealed class Target;
            public sealed class BadConfig;
            """
        );
    }

    [TestMethod]
    public void HKWMAP0004_ReportsMissingTargetProperty()
    {
        AssertDiagnostic(
            "HKWMAP0004",
            DiagnosticSeverity.Warning,
            "Value",
            ["Target.Value", "does not exist"],
            Basic("public int Value { get; set; }", string.Empty)
        );
    }

    [TestMethod]
    public void HKWMAP0005_ReportsPropertyTypeMismatch()
    {
        AssertDiagnostic(
            "HKWMAP0005",
            DiagnosticSeverity.Error,
            "Value",
            ["Target.Value", "incompatible type"],
            Basic(
                "public int Value { get; set; }",
                "public string Value { get; set; } = string.Empty;"
            )
        );
    }

    [TestMethod]
    public void HKWMAP0006_ReportsStaticTargetProperty()
    {
        AssertDiagnostic(
            "HKWMAP0006",
            DiagnosticSeverity.Error,
            "Value",
            ["Value", "static"],
            Basic("public int Value { get; set; }", "public static int Value { get; set; }")
        );
    }

    [TestMethod]
    public void HKWMAP0007_ReportsInaccessibleTargetSetter()
    {
        AssertDiagnostic(
            "HKWMAP0007",
            DiagnosticSeverity.Error,
            "Value",
            ["Value", "setter", "accessibility"],
            Basic(
                "public int Value { get; set; }",
                "public int Value { get; private set; }",
                "Direction = MapDirections.To"
            )
        );
    }

    [TestMethod]
    public void HKWMAP0008_ReportsReferenceTypeWithoutConverter()
    {
        AssertDiagnostic(
            "HKWMAP0008",
            DiagnosticSeverity.Error,
            "Value",
            ["Source.Value", "reference type"],
            Basic(
                "public Item Value { get; set; } = new();",
                "public Item Value { get; set; } = new();"
            ) + "\npublic sealed class Item;"
        );
    }

    [TestMethod]
    public void HKWMAP0009_ReportsInvalidPropertyConverterType()
    {
        AssertDiagnostic(
            "HKWMAP0009",
            DiagnosticSeverity.Error,
            "MapProperty",
            ["BadConverter", "IMapConverter"],
            """
            [MapTarget(typeof(Target))]
            public sealed class Source
            {
                [MapProperty(typeof(Target), typeof(BadConverter))]
                public int Value { get; set; }
            }
            public sealed class Target { public int Value { get; set; } }
            public sealed class BadConverter;
            """
        );
    }

    [TestMethod]
    public void HKWMAP0010_ReportsIncompatiblePropertyConverterTypes()
    {
        AssertDiagnostic(
            "HKWMAP0010",
            DiagnosticSeverity.Error,
            "MapProperty",
            ["string", "int", "incompatible"],
            """
            [MapTarget(typeof(Target))]
            public sealed class Source
            {
                [MapProperty(typeof(Target), typeof(BadConverter))]
                public int Value { get; set; }
            }
            public sealed class Target { public int Value { get; set; } }
            public sealed class BadConverter : IMapConverter<string, string>
            {
                public string Convert(string value, MapConvertArgs args) => value;
                public string ConvertBack(string value, MapConvertArgs args) => value;
            }
            """
        );
    }

    [TestMethod]
    public void HKWMAP0011_ReportsInvalidConfigConverterPropertyName()
    {
        AssertDiagnostic(
            "HKWMAP0011",
            DiagnosticSeverity.Error,
            "ValueConverter",
            ["source member name", "non-empty string"],
            Config(
                "public MapConfigMemberConverter<int, int> ValueConverter { get; } = new(\"\", (value, _) => value, (value, _) => value);"
            )
        );
    }

    [TestMethod]
    public void HKWMAP0012_ReportsMissingConfigActionPropertyName()
    {
        AssertDiagnostic(
            "HKWMAP0012",
            DiagnosticSeverity.Error,
            "Run",
            ["action member name", "non-empty string", "action mode"],
            Config("[MapToConfigAction(MapConfigActionMode.BeforeProperty)] public void Run() { }")
        );
    }

    [TestMethod]
    public void HKWMAP0013_ReportsDuplicateConfigActionsForProperty()
    {
        AssertDiagnostic(
            "HKWMAP0013",
            DiagnosticSeverity.Error,
            "Second",
            ["one map config action", "member", "action mode"],
            Config(
                "[MapToConfigAction(MapConfigActionMode.BeforeProperty, nameof(Source.Value))] public void First() { }\n"
                    + "[MapToConfigAction(MapConfigActionMode.BeforeProperty, nameof(Source.Value))] public void Second() { }"
            )
        );
    }

    [TestMethod]
    public void HKWMAP0014_ReportsConfigActionWithParameters()
    {
        AssertDiagnostic(
            "HKWMAP0014",
            DiagnosticSeverity.Error,
            "Run",
            ["cannot declare parameters"],
            Config("[MapToConfigAction(MapConfigActionMode.Start)] public void Run(int value) { }")
        );
    }

    [TestMethod]
    public void HKWMAP0015_ReportsInaccessibleConfigAction()
    {
        AssertDiagnostic(
            "HKWMAP0015",
            DiagnosticSeverity.Error,
            "Run",
            ["internal or public"],
            Config("[MapToConfigAction(MapConfigActionMode.Start)] private void Run() { }")
        );
    }

    [TestMethod]
    public void HKWMAP0016_ReportsPropertyMappingForUnconfiguredTarget()
    {
        AssertDiagnostic(
            "HKWMAP0016",
            DiagnosticSeverity.Warning,
            "MapProperty",
            ["Other", "does not match any MapTarget"],
            """
            [MapTarget(typeof(Target))]
            public sealed class Source
            {
                [MapProperty(typeof(Other))]
                public int Value { get; set; }
            }
            public sealed class Target;
            public sealed class Other;
            """
        );
    }

    [TestMethod]
    public void HKWMAP0017_ReportsMultiplePropertyMappingsForSameTarget()
    {
        AssertDiagnostic(
            "HKWMAP0017",
            DiagnosticSeverity.Error,
            "Value",
            ["Value", "more than one"],
            """
            [MapTarget(typeof(Target))]
            public sealed class Source
            {
                [MapProperty(typeof(Target))]
                [MapProperty(typeof(Target), nameof(Target.Value))]
                public int Value { get; set; }
            }
            public sealed class Target { public int Value { get; set; } }
            """
        );
    }

    [TestMethod]
    public void HKWMAP0018_ReportsMapperConfigTypeMismatch()
    {
        AssertDiagnostic(
            "HKWMAP0018",
            DiagnosticSeverity.Error,
            "MapTarget",
            ["OtherSource", "Source", "Target"],
            """
            [MapTarget(typeof(Target), typeof(Config))]
            public sealed class Source;
            public sealed class OtherSource;
            public sealed class Target;
            public sealed class Config : MapperConfigBase<OtherSource, Target>
            {
                public Config(OtherSource source, Target target) : base(source, target) { }
            }
            """
        );
    }

    [TestMethod]
    public void HKWMAP0019_ReportsInvalidCompositeConverterType()
    {
        AssertDiagnostic(
            "HKWMAP0019",
            DiagnosticSeverity.Error,
            "MapCompositeProperty",
            ["BadConverter", "IMapCompositeConverter"],
            Composite(
                "BadConverter",
                "nameof(Target.First), nameof(Target.Second)",
                "public sealed class BadConverter;"
            )
        );
    }

    [TestMethod]
    public void HKWMAP0020_ReportsNonTupleCompositeConverterTarget()
    {
        AssertDiagnostic(
            "HKWMAP0020",
            DiagnosticSeverity.Error,
            "MapCompositeProperty",
            ["ScalarConverter", "ValueTuple"],
            Composite(
                "ScalarConverter",
                "nameof(Target.First), nameof(Target.Second)",
                """
                public sealed class ScalarConverter : IMapCompositeConverter<int, int>
                {
                    public int Convert(int value, MapCompositeConvertArgs args) => value;
                    public int ConvertBack(int values, MapCompositeConvertArgs args) => values;
                }
                """
            )
        );
    }

    [TestMethod]
    public void HKWMAP0021_ReportsCompositeTargetCountMismatch()
    {
        AssertDiagnostic(
            "HKWMAP0021",
            DiagnosticSeverity.Error,
            "MapCompositeProperty",
            ["3 target members", "2 elements"],
            Composite(
                "TupleConverter",
                "nameof(Target.First), nameof(Target.Second), nameof(Target.Third)",
                TupleConverter("int", "int"),
                "public int Third { get; set; }"
            )
        );
    }

    [TestMethod]
    public void HKWMAP0022_ReportsCompositeTargetTypeMismatch()
    {
        AssertDiagnostic(
            "HKWMAP0022",
            DiagnosticSeverity.Error,
            "MapCompositeProperty",
            ["Second", "int", "element 2", "string"],
            Composite(
                "MixedConverter",
                "nameof(Target.First), nameof(Target.Second)",
                TupleConverter("int", "string", "MixedConverter")
            )
        );
    }

    [TestMethod]
    public void HKWMAP0023_ReportsDuplicateCompositeTargetProperties()
    {
        AssertDiagnostic(
            "HKWMAP0023",
            DiagnosticSeverity.Error,
            "MapCompositeProperty",
            ["two unique", "non-empty"],
            Composite(
                "TupleConverter",
                "nameof(Target.First), nameof(Target.First)",
                TupleConverter("int", "int")
            )
        );
    }

    [TestMethod]
    public void HKWMAP0024_ReportsCompositeSourceTypeMismatch()
    {
        AssertDiagnostic(
            "HKWMAP0024",
            DiagnosticSeverity.Error,
            "MapCompositeProperty",
            ["string", "int", "source type"],
            Composite(
                "StringSourceConverter",
                "nameof(Target.First), nameof(Target.Second)",
                """
                public sealed class StringSourceConverter : IMapCompositeConverter<string, (int, int)>
                {
                    public (int, int) Convert(string value, MapCompositeConvertArgs args) => default;
                    public string ConvertBack((int, int) values, MapCompositeConvertArgs args) => string.Empty;
                }
                """
            )
        );
    }

    [TestMethod]
    public void HKWMAP0025_ReportsDuplicateConfigCompositeTargetProperties()
    {
        AssertDiagnostic(
            "HKWMAP0025",
            DiagnosticSeverity.Error,
            "ValueConverter",
            ["source member", "two unique target members"],
            Config(
                "public MapConfigCompositeMemberConverter<int, (int, int)> ValueConverter { get; } = "
                    + "new(nameof(Source.Value), [nameof(Target.First), nameof(Target.First)], (value, _) => (value, value), (values, _) => values.Item1);",
                "public int First { get; set; } public int Second { get; set; }"
            )
        );
    }

    [TestMethod]
    public void HKWMAP0026_ReportsNonInlineConfigCompositeConverter()
    {
        AssertDiagnostic(
            "HKWMAP0026",
            DiagnosticSeverity.Error,
            "ValueConverter",
            ["inline object initializer", "inline target member array"],
            Config(
                "public MapConfigCompositeMemberConverter<int, (int, int)> ValueConverter => "
                    + "new(nameof(Source.Value), [nameof(Target.First), nameof(Target.Second)], (value, _) => (value, value), (values, _) => values.Item1);",
                "public int First { get; set; } public int Second { get; set; }"
            )
        );
    }

    [TestMethod]
    public void HKWMAP0027_ReportsConfigConverterOverridingAttributeConverter()
    {
        AssertDiagnostic(
            "HKWMAP0027",
            DiagnosticSeverity.Warning,
            "MapProperty",
            ["config converter", "redundant mapping attribute"],
            Config(
                "public MapConfigMemberConverter<int, int> ValueConverter { get; } = new(nameof(Source.Value), (value, _) => value, (value, _) => value);",
                "public int Value { get; set; }",
                "[MapProperty(typeof(Target), typeof(AttributeConverter))] public int Value { get; set; }",
                """
                public sealed class AttributeConverter : IMapConverter<int, int>
                {
                    public int Convert(int value, MapConvertArgs args) => value;
                    public int ConvertBack(int value, MapConvertArgs args) => value;
                }
                """
            )
        );
    }

    [TestMethod]
    public void HKWMAP0028_ReportsIgnoreAttributeOverridingMappingAttribute()
    {
        AssertDiagnostic(
            "HKWMAP0028",
            DiagnosticSeverity.Warning,
            "MapIgnoreProperty",
            ["ignore configuration", "Value", "Target", "redundant mapping configuration"],
            """
            [MapTarget(typeof(Target))]
            public sealed class Source
            {
                [MapIgnoreProperty, MapProperty(typeof(Target))]
                public int Value { get; set; }
            }
            public sealed class Target;
            """
        );
    }

    [TestMethod]
    public void HKWMAP0028_ReportsMapTargetIgnoreOverridingFieldMapping()
    {
        AssertDiagnostic(
            "HKWMAP0028",
            DiagnosticSeverity.Warning,
            "MapTarget",
            ["ignore configuration", "Value", "Target"],
            """
            [MapTarget(typeof(Target), MapFields = true, IgnoreFields = new[] { nameof(Source.Value) })]
            public sealed class Source
            {
                [MapField(typeof(Target))]
                public int Value;
            }
            public sealed class Target { public int Value; }
            """
        );
    }

    [TestMethod]
    public void HKWMAP0028_ReportsConfigIgnoreOverridingConverter()
    {
        AssertDiagnostic(
            "HKWMAP0028",
            DiagnosticSeverity.Warning,
            "IgnoreProperties",
            ["ignore configuration", "Value", "Target"],
            """
            [MapTarget(typeof(Target), typeof(Config))]
            public sealed class Source { public int Value { get; set; } }
            public sealed class Target { public int Value { get; set; } }
            public sealed class Config : MapperConfigBase<Source, Target>
            {
                public Config(Source source, Target target) : base(source, target) { }
                public string[] IgnoreProperties { get; } = [nameof(Source.Value)];
                public MapConfigMemberConverter<int, int> ValueConverter { get; } =
                    new(nameof(Source.Value), (value, _) => value, (value, _) => value);
            }
            """
        );
    }

    [TestMethod]
    public void HKWMAP0028_ReportsMapFieldIgnoreWithMappingOptions()
    {
        AssertDiagnostic(
            "HKWMAP0028",
            DiagnosticSeverity.Warning,
            "MapField",
            ["ignore configuration", "Value", "Target"],
            """
            [MapTarget(typeof(Target), MapFields = true)]
            public sealed class Source
            {
                [MapField(typeof(Target), nameof(Target.Other), Ignore = true)]
                public int Value;
            }
            public sealed class Target { public int Other; }
            """
        );
    }

    [TestMethod]
    public void HKWMAP0028_DoesNotReportTargetSpecificIgnoreForAnotherMapping()
    {
        const string source = """
            using HKW.Mapper;
            [MapTarget(typeof(TargetA))]
            [MapTarget(typeof(TargetB))]
            public sealed class Source
            {
                [MapProperty(typeof(TargetA), Ignore = true)]
                [MapProperty(typeof(TargetB))]
                public int Value { get; set; }
            }
            public sealed class TargetA { public int Value { get; set; } }
            public sealed class TargetB { public int Value { get; set; } }
            """;

        Assert.IsFalse(RunGenerator(source).Any(d => d.Id == "HKWMAP0028"));
    }

    [TestMethod]
    public void HKWMAP0029_ReportsCompositeAttributeOverridingPropertyAttribute()
    {
        AssertDiagnostic(
            "HKWMAP0029",
            DiagnosticSeverity.Warning,
            "MapCompositeProperty",
            ["composite mapping attribute", "regular mapping attribute"],
            """
            [MapTarget(typeof(Target))]
            public sealed class Source
            {
                [MapProperty(typeof(Target))]
                [MapCompositeProperty(typeof(Target), typeof(TupleConverter), nameof(Target.First), nameof(Target.Second))]
                public int Value { get; set; }
            }
            public sealed class Target { public int First { get; set; } public int Second { get; set; } }
            """ + TupleConverter("int", "int")
        );
    }

    [TestMethod]
    public void HKWMAP0030_ReportsInaccessibleSourceGetter()
    {
        AssertDiagnostic(
            "HKWMAP0030",
            DiagnosticSeverity.Error,
            "Value",
            ["Value", "getter", "accessibility"],
            Basic(
                "public int Value { private get; set; }",
                "public int Value { get; set; }",
                "Direction = MapDirections.To"
            )
        );
    }

    [TestMethod]
    public void HKWMAP0030_UsesMemberDirectionForAccessorDiagnostics()
    {
        AssertDiagnostic(
            "HKWMAP0030",
            DiagnosticSeverity.Error,
            "Value",
            ["Value", "getter", "accessibility"],
            Basic(
                "[MapProperty(typeof(Target), Direction = MapDirections.To)] public int Value { private get; set; }",
                "public int Value { get; set; }"
            )
        );
    }

    [TestMethod]
    public void HKWMAP0031_ReportsReadonlyFieldForBothDirections()
    {
        AssertDiagnostic(
            "HKWMAP0031",
            DiagnosticSeverity.Error,
            "Value",
            ["Value", "From", "written"],
            """
            [MapTarget(typeof(Target), MapFields = true)]
            public sealed class Source
            {
                public readonly int Value;
            }
            public sealed class Target { public int Value; }
            """
        );
    }

    [TestMethod]
    public void HKWMAP0031_ReportsReadonlyTargetFieldForMapTo()
    {
        AssertDiagnostic(
            "HKWMAP0031",
            DiagnosticSeverity.Error,
            "Value",
            ["Value", "To", "written"],
            """
            [MapTarget(typeof(Target), Direction = MapDirections.To, MapFields = true)]
            public sealed class Source { public int Value; }
            public sealed class Target { public readonly int Value; }
            """
        );
    }

    [TestMethod]
    public void CorrectedDescriptorsUseAccurateMemberTerminology()
    {
        const string source = """
            using HKW.Mapper;

            [MapTarget(typeof(Target))]
            public sealed class Source
            {
                public int Value { get; set; }
                public ReferenceValue Reference { get; set; } = new();
            }

            public sealed class Target
            {
                public int Value { get; private set; }
                public ReferenceValue Reference { get; set; } = new();
            }

            public sealed class ReferenceValue;
            """;

        var diagnostics = RunGenerator(source);
        var targetAccessor = diagnostics.Single(d => d.Id == "HKWMAP0007");
        var referenceType = diagnostics.Single(d => d.Id == "HKWMAP0008");

        Assert.AreEqual(
            "Target member accessor is inaccessible",
            targetAccessor.Descriptor.Title.ToString()
        );
        StringAssert.Contains(targetAccessor.GetMessage(), "Target member 'Value'");
        Assert.AreEqual(
            "Source member is a reference type",
            referenceType.Descriptor.Title.ToString()
        );
        StringAssert.Contains(referenceType.GetMessage(), "MapPropertyType.Reference");
    }

    private static void AssertDiagnostic(
        string id,
        DiagnosticSeverity severity,
        string locationText,
        string[] messageParts,
        string source
    )
    {
        var runResult = RunGeneratorResult(WithUsings(source));
        Assert.AreEqual(1, runResult.GetDiagnostics(id).Length);
        runResult.AssertHasDiagnostic(id, severity, locationText, messageParts);
    }

    [TestMethod]
    public void HKWMAP0033_ReportsMissingNestedSourcePathSegment()
    {
        AssertDiagnostic(
            "HKWMAP0033",
            DiagnosticSeverity.Warning,
            "Node",
            ["Source.Node.Missing.Value", "does not exist"],
            """
            [MapTarget(typeof(Target))]
            public sealed class Source
            {
                [MapProperty(typeof(Target), nameof(Target.Value), SourcePath = "Node.Missing.Value")]
                public Node Node { get; set; } = new();
            }
            public sealed class Node { public int Value { get; set; } }
            public sealed class Target { public int Value { get; set; } }
            """
        );
    }

    [TestMethod]
    public void HKWMAP0030_ReportsUnreadableIntermediateSourcePathSegment()
    {
        AssertDiagnostic(
            "HKWMAP0030",
            DiagnosticSeverity.Error,
            "Anchor",
            ["Anchor", "getter", "accessibility"],
            """
            [MapTarget(typeof(Target), Direction = MapDirections.To)]
            public sealed class Source
            {
                [MapProperty(typeof(Target), nameof(Target.Value), SourcePath = "Node.Value")]
                public int Anchor { get; set; }

                [MapIgnoreProperty]
                public Node Node { private get; set; } = new();
            }
            public sealed class Node { public int Value { get; set; } }
            public sealed class Target { public int Value { get; set; } }
            """
        );
    }

    [TestMethod]
    public void HKWMAP0035_ReportsValueTypePropertyInWritableSourcePath()
    {
        AssertDiagnostic(
            "HKWMAP0035",
            DiagnosticSeverity.Error,
            "Anchor",
            ["Point", "value type", "writable"],
            """
            [MapTarget(typeof(Target), Direction = MapDirections.From)]
            public sealed class Source
            {
                [MapProperty(typeof(Target), nameof(Target.Value), SourcePath = "Point.Value")]
                public int Anchor { get; set; }

                [MapIgnoreProperty]
                public Point Point { get; set; }
            }
            public struct Point { public int Value; }
            public sealed class Target { public int Value { get; set; } }
            """
        );
    }

    [TestMethod]
    public void HKWMAP0031_ReportsReadonlySourcePathFieldForMapFrom()
    {
        AssertDiagnostic(
            "HKWMAP0031",
            DiagnosticSeverity.Error,
            "Node",
            ["Node.Value", "From", "written"],
            """
            [MapTarget(typeof(Target), Direction = MapDirections.From, MapFields = true)]
            public sealed class Source
            {
                [MapField(typeof(Target), nameof(Target.Value), SourcePath = "Node.Value")]
                public Node Node = new();
            }
            public sealed class Node { public readonly int Value; }
            public sealed class Target { public int Value; }
            """
        );
    }

    [TestMethod]
    public void HKWMAP0004_ReportsMissingNestedTargetPathSegment()
    {
        AssertDiagnostic(
            "HKWMAP0004",
            DiagnosticSeverity.Warning,
            "Value",
            ["Target.Node.Missing.Value", "does not exist"],
            """
            [MapTarget(typeof(Target))]
            public sealed class Source
            {
                [MapProperty(typeof(Target), "Node.Missing.Value")]
                public int Value { get; set; }
            }
            public sealed class Target { public Node Node { get; set; } = new(); }
            public sealed class Node;
            """
        );
    }

    [TestMethod]
    public void HKWMAP0004_ReportsNestedTargetFieldWhenMapFieldsIsDisabled()
    {
        AssertDiagnostic(
            "HKWMAP0004",
            DiagnosticSeverity.Warning,
            "Value",
            ["Target.Node.Value", "does not exist"],
            """
            [MapTarget(typeof(Target))]
            public sealed class Source
            {
                [MapProperty(typeof(Target), "Node.Value")]
                public int Value { get; set; }
            }
            public sealed class Target { public Node Node = new(); }
            public sealed class Node { public int Value { get; set; } }
            """
        );
    }

    [TestMethod]
    public void HKWMAP0007_ReportsUnreadableIntermediateTargetPathSegment()
    {
        AssertDiagnostic(
            "HKWMAP0007",
            DiagnosticSeverity.Error,
            "Value",
            ["Node", "getter", "accessibility"],
            """
            [MapTarget(typeof(Target), Direction = MapDirections.To)]
            public sealed class Source
            {
                [MapProperty(typeof(Target), "Node.Value")]
                public int Value { get; set; }
            }
            public sealed class Target { public Node Node { private get; set; } = new(); }
            public sealed class Node { public int Value { get; set; } }
            """
        );
    }

    [TestMethod]
    public void HKWMAP0032_ReportsValueTypePropertyInWritableTargetPath()
    {
        AssertDiagnostic(
            "HKWMAP0032",
            DiagnosticSeverity.Error,
            "Value",
            ["Point", "value type", "writable"],
            """
            using HKW.Mapper;
            [MapTarget(typeof(Target), Direction = MapDirections.To)]
            public sealed class Source
            {
                [MapProperty(typeof(Target), "Point.Value")]
                public int Value { get; set; }
            }
            public sealed class Target { public Point Point { get; set; } }
            public struct Point { public int Value; }
            """
        );
    }

    [TestMethod]
    public void DifferentTargetPathsWithSameLeafNameDoNotConflict()
    {
        const string source = """
            using HKW.Mapper;
            [MapTarget(typeof(Target))]
            public sealed class Source
            {
                [MapProperty(typeof(Target), "First.Value")]
                public int First { get; set; }

                [MapProperty(typeof(Target), "Second.Value")]
                public int Second { get; set; }
            }
            public sealed class Target
            {
                public Node First { get; set; } = new();
                public Node Second { get; set; } = new();
            }
            public sealed class Node { public int Value { get; set; } }
            """;

        Assert.IsFalse(RunGenerator(source).Any(d => d.Id == "HKWMAP0002"));
    }

    [TestMethod]
    public void DoesNotReportSourceAccessorDiagnosticForUnusedDirectionalAccessors()
    {
        const string source = """
            using HKW.Mapper;
            [MapTarget(typeof(ToTarget), Direction = MapDirections.To)]
            [MapTarget(typeof(FromTarget), Direction = MapDirections.From)]
            public sealed class Source
            {
                [MapProperty(typeof(ToTarget))]
                public int ToValue { get; private set; }

                [MapProperty(typeof(FromTarget))]
                public int FromValue { private get; set; }
            }

            public sealed class ToTarget { public int ToValue { get; set; } }
            public sealed class FromTarget { public int FromValue { get; set; } }
            """;

        Assert.IsFalse(RunGenerator(source).Any(d => d.Id == "HKWMAP0030"));
    }

    [TestMethod]
    public void MemberDirectionsOnlyDiagnoseAccessorsUsedByTheEffectiveDirection()
    {
        const string source = """
            using HKW.Mapper;
            [MapTarget(typeof(Target), MapFields = true)]
            public sealed class Source
            {
                [MapProperty(typeof(Target), Direction = MapDirections.To)]
                public int ToProperty { get; private set; }

                [MapProperty(typeof(Target), Direction = MapDirections.From)]
                public int FromProperty { private get; set; }

                [MapField(typeof(Target), Direction = MapDirections.To)]
                public readonly int ToField;

                [MapField(typeof(Target), Direction = MapDirections.From)]
                public int FromField;
            }

            public sealed class Target
            {
                public int ToProperty { private get; set; }
                public int FromProperty { get; private set; }
                public int ToField;
                public readonly int FromField;
            }
            """;

        var diagnostics = RunGenerator(source);

        Assert.IsFalse(diagnostics.Any(d => d.Id == "HKWMAP0030"));
        Assert.IsFalse(diagnostics.Any(d => d.Id == "HKWMAP0031"));
    }

    [TestMethod]
    public void MemberDirectionIntersectionReportsConflictAndSkipsAccessorDiagnostics()
    {
        const string source = """
            using HKW.Mapper;
            [MapTarget(typeof(Target), Direction = MapDirections.To)]
            public sealed class Source
            {
                [MapProperty(typeof(Target), Direction = MapDirections.From)]
                public int Value { private get; set; }
            }

            public sealed class Target
            {
                public int Value { get; private set; }
            }
            """;

        var diagnostics = RunGenerator(source);
        var diagnostic = diagnostics.Single();

        Assert.AreEqual("HKWMAP0036", diagnostic.Id);
        Assert.AreEqual(DiagnosticSeverity.Warning, diagnostic.Severity);
        StringAssert.Contains(GetLocationText(diagnostic, source), "MapProperty");
        StringAssert.Contains(diagnostic.GetMessage(), "From");
        StringAssert.Contains(diagnostic.GetMessage(), "To");
        StringAssert.Contains(diagnostic.GetMessage(), "skipped");
    }

    [TestMethod]
    public void HKWMAP0036_ReportsAllMemberAttributeDirectionConflicts()
    {
        const string source = """
            using HKW.Mapper;
            [MapTarget(typeof(PropertyTarget), Direction = MapDirections.To)]
            [MapTarget(typeof(CompositePropertyTarget), Direction = MapDirections.To)]
            [MapTarget(typeof(FieldTarget), Direction = MapDirections.To, MapFields = true)]
            [MapTarget(typeof(CompositeFieldTarget), Direction = MapDirections.To, MapFields = true)]
            public sealed class Source
            {
                [MapProperty(typeof(PropertyTarget), Direction = MapDirections.From)]
                [MapCompositeProperty(typeof(CompositePropertyTarget), typeof(Converter), nameof(CompositePropertyTarget.First), nameof(CompositePropertyTarget.Second), Direction = MapDirections.From)]
                public int PropertyValue { get; set; }

                [MapField(typeof(FieldTarget), Direction = MapDirections.From)]
                [MapCompositeField(typeof(CompositeFieldTarget), typeof(Converter), nameof(CompositeFieldTarget.First), nameof(CompositeFieldTarget.Second), Direction = MapDirections.From)]
                public int FieldValue;
            }

            public sealed class PropertyTarget { public int PropertyValue { get; set; } }
            public sealed class CompositePropertyTarget
            {
                public int First { get; set; }
                public int Second { get; set; }
            }
            public sealed class FieldTarget { public int FieldValue; }
            public sealed class CompositeFieldTarget
            {
                public int First;
                public int Second;
            }
            public sealed class Converter : IMapCompositeConverter<int, (int, int)>
            {
                public (int, int) Convert(int value, MapCompositeConvertArgs args) => (value, value);
                public int ConvertBack((int, int) values, MapCompositeConvertArgs args) => values.Item1;
            }
            """;

        var diagnostics = RunGenerator(source).Where(d => d.Id == "HKWMAP0036").ToArray();

        Assert.AreEqual(4, diagnostics.Length);
        Assert.IsTrue(diagnostics.All(d => d.Severity == DiagnosticSeverity.Warning));
        Assert.IsTrue(diagnostics.All(d => d.GetMessage().Contains("From")));
        Assert.IsTrue(diagnostics.All(d => d.GetMessage().Contains("To")));
        var locations = diagnostics.Select(d => GetLocationText(d, source)).ToArray();
        Assert.IsTrue(locations.Any(x => x.StartsWith("MapProperty(")));
        Assert.IsTrue(locations.Any(x => x.StartsWith("MapCompositeProperty(")));
        Assert.IsTrue(locations.Any(x => x.StartsWith("MapField(")));
        Assert.IsTrue(locations.Any(x => x.StartsWith("MapCompositeField(")));
    }

    [TestMethod]
    public void HKWMAP0036_DoesNotReportWhenDirectionsOverlap()
    {
        const string source = """
            using HKW.Mapper;
            [MapTarget(typeof(Target), Direction = MapDirections.To)]
            public sealed class Source
            {
                [MapProperty(typeof(Target), Direction = MapDirections.Both)]
                public int Value { get; set; }
            }

            public sealed class Target { public int Value { get; set; } }
            """;

        Assert.IsFalse(RunGenerator(source).Any(d => d.Id == "HKWMAP0036"));
    }

    [TestMethod]
    public void DoesNotReportSourceAccessorDiagnosticForAccessibleAccessors()
    {
        const string source = """
            using HKW.Mapper;
            [MapTarget(typeof(Target))]
            public sealed class Source
            {
                internal int Value { get; set; }
            }

            public sealed class Target
            {
                internal int Value { get; set; }
            }
            """;

        Assert.IsFalse(RunGenerator(source).Any(d => d.Id == "HKWMAP0030"));
    }

    [TestMethod]
    public void DoesNotReportCompositeOverrideForDifferentMappingTargets()
    {
        const string source = """
            using HKW.Mapper;
            [MapTarget(typeof(PropertyTarget))]
            [MapTarget(typeof(CompositeTarget))]
            public sealed class Source
            {
                [MapProperty(typeof(PropertyTarget))]
                [MapCompositeProperty(typeof(CompositeTarget), typeof(Converter), nameof(CompositeTarget.First), nameof(CompositeTarget.Second))]
                public int Value { get; set; }
            }

            public sealed class PropertyTarget { public int Value { get; set; } }
            public sealed class CompositeTarget
            {
                public int First { get; set; }
                public int Second { get; set; }
            }

            public sealed class Converter : IMapCompositeConverter<int, (int, int)>
            {
                public (int, int) Convert(int value, MapCompositeConvertArgs args) => (value, value);
                public int ConvertBack((int, int) values, MapCompositeConvertArgs args) => values.Item1;
            }
            """;

        Assert.IsFalse(RunGenerator(source).Any(d => d.Id == "HKWMAP0029"));
    }

    [TestMethod]
    public void HKWMAP0037_ReportsUnknownConstructorTarget()
    {
        AssertDiagnostic(
            "HKWMAP0037",
            DiagnosticSeverity.Error,
            "MapConstructor",
            ["Missing", "does not match"],
            """
            using HKW.Mapper;
            [MapTarget(typeof(Target))]
            [MapConstructor("Missing", typeof(int))]
            public sealed class Source { public int Value { get; set; } }
            public sealed class Target { public int Value { get; set; } }
            """
        );
    }

    [TestMethod]
    public void HKWMAP0038_ReportsMissingConstructorSignature()
    {
        AssertDiagnostic(
            "HKWMAP0038",
            DiagnosticSeverity.Error,
            "MapConstructor",
            ["Target", "string"],
            """
            using HKW.Mapper;
            [MapTarget(typeof(Target))]
            [MapConstructor(typeof(Target), typeof(string))]
            public sealed class Source { public int Value { get; set; } }
            public sealed class Target { public Target(int value) {} public int Value { get; set; } }
            """
        );
    }

    [TestMethod]
    public void HKWMAP0039_ReportsInaccessibleConstructor()
    {
        AssertDiagnostic(
            "HKWMAP0039",
            DiagnosticSeverity.Error,
            "MapConstructor",
            ["Target", "not accessible"],
            """
            using HKW.Mapper;
            [MapTarget(typeof(Target), Direction = MapDirections.To)]
            [MapConstructor(typeof(Target), typeof(int))]
            public sealed class Source { public int Value { get; set; } }
            public sealed class Target
            {
                private Target(int value) { }
                public int Value { get; set; }
            }
            """
        );
    }

    [TestMethod]
    public void HKWMAP0040_ReportsDuplicateConstructorSelection()
    {
        AssertDiagnostic(
            "HKWMAP0040",
            DiagnosticSeverity.Error,
            "MapConstructor(typeof(Target), typeof(int))",
            ["int", "Target"],
            """
            using HKW.Mapper;
            [MapTarget(typeof(Target), Direction = MapDirections.To)]
            [MapConstructor(typeof(Target), typeof(int))]
            [MapConstructor(typeof(Target), typeof(int))]
            public sealed class Source { public int Value { get; set; } }
            public sealed class Target
            {
                public Target(int value) { }
                public int Value { get; set; }
            }
            """
        );
    }

    [TestMethod]
    public void HKWMAP0041_ReportsReadonlyStructReverseMapping()
    {
        AssertDiagnostic(
            "HKWMAP0041",
            DiagnosticSeverity.Error,
            "MapTarget",
            ["Source", "cannot be modified", "Direction"],
            """
            using HKW.Mapper;
            [MapTarget(typeof(Target))]
            public readonly struct Source { public int Value { get; init; } }
            public sealed class Target { public int Value { get; set; } }
            """
        );
    }

    [TestMethod]
    public void HKWMAP0042_ReportsUnmappedRequiredTargetMember()
    {
        AssertDiagnostic(
            "HKWMAP0042",
            DiagnosticSeverity.Error,
            "MapTarget",
            ["Name", "not initialized"],
            """
            [MapTarget(typeof(Target), Direction = MapDirections.To)]
            public sealed class Source { public int Value { get; set; } }
            public sealed class Target
            {
                public int Value { get; set; }
                public required string Name { get; init; }
            }
            """
        );
    }

    [TestMethod]
    public void HKWMAP0042_DoesNotReportExplicitlyIgnoredRequiredTargetMember()
    {
        const string source = """
            [MapTarget(typeof(Model))]
            public sealed partial class Model
            {
                public Model() { }

                [MapIgnoreProperty]
                public required object Obj { get; set; }
            }
            """;

        Assert.IsFalse(RunGenerator(WithUsings(source)).Any(d => d.Id == "HKWMAP0042"));
    }

    [TestMethod]
    public void HKWMAP0042_DoesNotReportRequiredTargetMemberIgnoredByMapTarget()
    {
        const string source = """
            [MapTarget(typeof(Model), IgnoreProperties = new[] { nameof(Model.Obj) })]
            public sealed partial class Model
            {
                public Model() { }

                public required object Obj { get; set; }
            }
            """;

        Assert.IsFalse(RunGenerator(WithUsings(source)).Any(d => d.Id == "HKWMAP0042"));
    }

    [TestMethod]
    public void HKWMAP0042_DoesNotReportRequiredTargetMemberIgnoredByConfig()
    {
        const string source = """
            [MapTarget(typeof(Model), typeof(Config))]
            public sealed partial class Model
            {
                public Model() { }

                public required object Obj { get; set; }
            }

            public sealed class Config : MapperConfigBase<Model, Model>
            {
                public Config(Model source, Model target) : base(source, target) { }

                public string[] IgnoreProperties { get; } = [nameof(Model.Obj)];
            }
            """;

        Assert.IsFalse(RunGenerator(WithUsings(source)).Any(d => d.Id == "HKWMAP0042"));
    }

    [TestMethod]
    public void HKWMAP0042_DoesNotReportRequiredFieldIgnoredByAnyMechanism()
    {
        var sources = new[]
        {
            """
                [MapTarget(typeof(Model), MapFields = true)]
                public sealed partial class Model
                {
                    public Model() { }
                    [MapIgnoreField]
                    public required object Value;
                }
                """,
            """
                [MapTarget(typeof(Model), MapFields = true, IgnoreFields = new[] { nameof(Model.Value) })]
                public sealed partial class Model
                {
                    public Model() { }
                    public required object Value;
                }
                """,
            """
                [MapTarget(typeof(Model), typeof(Config), MapFields = true)]
                public sealed partial class Model
                {
                    public Model() { }
                    public required object Value;
                }
                public sealed class Config : MapperConfigBase<Model, Model>
                {
                    public Config(Model source, Model target) : base(source, target) { }
                    public string[] IgnoreFields { get; } = [nameof(Model.Value)];
                }
                """,
            """
                [MapTarget(typeof(Model), MapFields = true)]
                public sealed partial class Model
                {
                    public Model() { }
                    [MapField(typeof(Model), Ignore = true)]
                    public required object Value;
                }
                """,
        };

        foreach (var source in sources)
            Assert.IsFalse(RunGenerator(WithUsings(source)).Any(d => d.Id == "HKWMAP0042"));
    }

    [TestMethod]
    public void HKWMAP0042_DoesNotReportRequiredPropertyIgnoredByMapProperty()
    {
        const string source = """
            [MapTarget(typeof(Model))]
            public sealed partial class Model
            {
                public Model() { }

                [MapProperty(typeof(Model), Ignore = true)]
                public required object Obj { get; set; }
            }
            """;

        Assert.IsFalse(RunGenerator(WithUsings(source)).Any(d => d.Id == "HKWMAP0042"));
    }

    [TestMethod]
    public void HKWMAP0044_ReportsNullableCollectionToNonNullableImmutableTarget()
    {
        AssertDiagnostic(
            "HKWMAP0044",
            DiagnosticSeverity.Error,
            "Items",
            ["Items", "non-nullable collection"],
            """
            using HKW.Mapper;
            [MapTarget(typeof(Target), Direction = MapDirections.To)]
            public sealed class Source
            {
                public System.Collections.Generic.List<int>? Items { get; set; }
            }
            public sealed class Target
            {
                public System.Collections.Immutable.ImmutableList<int> Items { get; set; } = [];
            }
            """
        );
    }

    [TestMethod]
    public void HKWMAP0045_WarnsAndKeepsMapToForInitOnlySourceMember()
    {
        const string source = """
            using HKW.Mapper;
            [MapTarget(typeof(Target))]
            public sealed record Source(int Value);
            public sealed class Target { public int Value { get; set; } }
            """;

        var diagnostics = RunGenerator(source);
        var diagnostic = diagnostics.Single(x => x.Id == "HKWMAP0045");

        Assert.AreEqual(DiagnosticSeverity.Warning, diagnostic.Severity);
    }

    [TestMethod]
    public void HKWMAP0046_ReportsConditionalInitOnlyTargetMember()
    {
        AssertDiagnostic(
            "HKWMAP0046",
            DiagnosticSeverity.Error,
            "MapProperty",
            ["Value", "init-only or required", "MapTo condition"],
            """
            [MapTarget(typeof(Target), Direction = MapDirections.To)]
            public sealed class Source
            {
                [MapProperty(typeof(Target), MapToCondition = MapMemberCondition.SourceIsNotDefault)]
                public int Value { get; set; }
            }
            public sealed class Target { public int Value { get; init; } }
            """
        );
    }

    [TestMethod]
    public void HKWMAP0046_ReportsConditionalRequiredTargetMember()
    {
        AssertDiagnostic(
            "HKWMAP0046",
            DiagnosticSeverity.Error,
            "MapProperty",
            ["Value", "init-only or required", "MapTo condition"],
            """
            using HKW.Mapper;
            [MapTarget(typeof(Target), Direction = MapDirections.To)]
            public sealed class Source
            {
                [MapProperty(typeof(Target), MapToCondition = MapMemberCondition.SourceIsDefault)]
                public string Value { get; set; } = string.Empty;
            }
            public sealed class Target { public required string Value { get; set; } }
            """
        );
    }

    [TestMethod]
    public void HKWMAP0047_ReportsInvalidMapSourceContainers()
    {
        const string source = """
            using HKW.Mapper;
            public sealed class Source { public int Value { get; set; } }
            public sealed class Target { public int Value { get; set; } }

            [MapSource(typeof(Source), typeof(Target))]
            public partial class NotStatic;

            [MapSource(typeof(Source), typeof(Target))]
            public static class NotPartial;

            [MapSource(typeof(Source), typeof(Target))]
            public static partial class Generic<T>;

            public sealed class Outer
            {
                [MapSource(typeof(Source), typeof(Target))]
                public static partial class Nested;
            }
            """;

        var diagnostics = RunGenerator(source).Where(x => x.Id == "HKWMAP0047").ToArray();

        Assert.AreEqual(4, diagnostics.Length);
        Assert.IsTrue(diagnostics.All(x => x.Severity == DiagnosticSeverity.Error));
    }

    [TestMethod]
    public void HKWMAP0048_ReportsMapSourceConflictWithMapTarget()
    {
        AssertDiagnostic(
            "HKWMAP0048",
            DiagnosticSeverity.Error,
            "MapSource",
            ["Target", "Source", "already declared"],
            """
            [MapTarget(typeof(Target))]
            public sealed class Source { public int Value { get; set; } }
            public sealed class Target { public int Value { get; set; } }

            [MapSource(typeof(Source), typeof(Target))]
            public static partial class Mappings;
            """
        );
    }

    [TestMethod]
    public void HKWMAP0048_ReportsDuplicateMapSourceTargetName()
    {
        AssertDiagnostic(
            "HKWMAP0048",
            DiagnosticSeverity.Error,
            "MapSource",
            ["Same", "Source", "already declared"],
            """
            public sealed class Source { public int Value { get; set; } }
            public sealed class TargetA { public int Value { get; set; } }
            public sealed class TargetB { public int Value { get; set; } }

            [MapSource(typeof(Source), typeof(TargetA), TargetName = "Same")]
            [MapSource(typeof(Source), typeof(TargetB), TargetName = "Same")]
            public static partial class Mappings;
            """
        );
    }

    [TestMethod]
    public void HKWMAP0049_ReportsUnavailableIgnoredProperty()
    {
        AssertDiagnostic(
            "HKWMAP0049",
            DiagnosticSeverity.Warning,
            "MapTarget",
            ["property", "Missing", "Target", "mapping scope"],
            """
            [MapTarget(typeof(Target), IgnoreProperties = new[] { "Missing" })]
            public sealed class Source { public int Value { get; set; } }
            public sealed class Target { public int Value { get; set; } }
            """
        );
    }

    [TestMethod]
    public void HKWMAP0049_ReportsIgnoredFieldWhenFieldMappingIsDisabled()
    {
        AssertDiagnostic(
            "HKWMAP0049",
            DiagnosticSeverity.Warning,
            "MapTarget",
            ["field", "Value", "Target", "mapping scope"],
            """
            [MapTarget(typeof(Target), IgnoreFields = new[] { nameof(Source.Value) })]
            public sealed class Source { public int Value; }
            public sealed class Target { public int Value; }
            """
        );
    }

    [TestMethod]
    public void HKWMAP0050_ReportsUnanalyzableConfigIgnoreInitializer()
    {
        AssertDiagnostic(
            "HKWMAP0050",
            DiagnosticSeverity.Warning,
            "IgnoreProperties",
            ["IgnoreProperties", "statically analyzable", "string array"],
            """
            [MapTarget(typeof(Target), typeof(Config))]
            public sealed class Source { public int Value { get; set; } }
            public sealed class Target { public int Value { get; set; } }
            public sealed class Config : MapperConfigBase<Source, Target>
            {
                public Config(Source source, Target target) : base(source, target) { }
                public string[] IgnoreProperties { get; } = GetIgnored();
                private static string[] GetIgnored() => [nameof(Source.Value)];
            }
            """
        );
    }

    [TestMethod]
    public void HKWMAP0051_ReportsInvalidMapSourceConstructorContainer()
    {
        AssertDiagnostic(
            "HKWMAP0051",
            DiagnosticSeverity.Error,
            "MapSourceConstructor",
            ["top-level", "static partial", "MapSource"],
            """
            using HKW.Mapper;
            public sealed class Source;
            public sealed class Target(int value);

            [MapSourceConstructor(typeof(Source), typeof(Target), typeof(int))]
            public sealed class Mappings;
            """
        );
    }

    [TestMethod]
    public void MapSourceDoesNotReadMapConstructorFromSourceType()
    {
        const string source = """
            using HKW.Mapper;
            [MapConstructor(typeof(Target), typeof(string))]
            public sealed class Source;
            public sealed class Target(int value);

            [MapSource(typeof(Source), typeof(Target), Direction = MapDirections.To)]
            public static partial class Mappings;
            """;

        Assert.IsFalse(RunGenerator(source).Any(x => x.Id == "HKWMAP0038"));
    }

    [TestMethod]
    public void HKWMAP0052_ReportsUnknownMapSourceConstructorSource()
    {
        AssertDiagnostic(
            "HKWMAP0052",
            DiagnosticSeverity.Error,
            "MapSourceConstructor",
            ["OtherSource", "does not match", "MapSource"],
            """
            public sealed class Source;
            public sealed class OtherSource;
            public sealed class Target(int value);

            [MapSource(typeof(Source), typeof(Target), Direction = MapDirections.To)]
            [MapSourceConstructor(typeof(OtherSource), typeof(Target), typeof(int))]
            public static partial class Mappings;
            """
        );
    }

    [TestMethod]
    public void HKWMAP0053_ReportsUnknownMapSourceConstructorTarget()
    {
        AssertDiagnostic(
            "HKWMAP0053",
            DiagnosticSeverity.Error,
            "MapSourceConstructor",
            ["OtherTarget", "Source", "does not match"],
            """
            public sealed class Source;
            public sealed class Target(int value);
            public sealed class OtherTarget(int value);

            [MapSource(typeof(Source), typeof(Target), Direction = MapDirections.To)]
            [MapSourceConstructor(typeof(Source), typeof(OtherTarget), typeof(int))]
            public static partial class Mappings;
            """
        );
    }

    [TestMethod]
    public void HKWMAP0038_ReportsMissingMapSourceConstructorSignature()
    {
        AssertDiagnostic(
            "HKWMAP0038",
            DiagnosticSeverity.Error,
            "MapSourceConstructor",
            ["Target", "string"],
            """
            public sealed class Source;
            public sealed class Target(int value);

            [MapSource(typeof(Source), typeof(Target), Direction = MapDirections.To)]
            [MapSourceConstructor(typeof(Source), typeof(Target), typeof(string))]
            public static partial class Mappings;
            """
        );
    }

    [TestMethod]
    public void HKWMAP0039_ReportsInaccessibleMapSourceConstructor()
    {
        AssertDiagnostic(
            "HKWMAP0039",
            DiagnosticSeverity.Error,
            "MapSourceConstructor",
            ["Target", "not accessible"],
            """
            public sealed class Source;
            public sealed class Target
            {
                private Target(int value) { }
            }

            [MapSource(typeof(Source), typeof(Target), Direction = MapDirections.To)]
            [MapSourceConstructor(typeof(Source), typeof(Target), typeof(int))]
            public static partial class Mappings;
            """
        );
    }

    [TestMethod]
    public void HKWMAP0040_ReportsDuplicateMapSourceConstructorSelection()
    {
        AssertDiagnostic(
            "HKWMAP0040",
            DiagnosticSeverity.Error,
            "MapSourceConstructor",
            ["int", "Target"],
            """
            public sealed class Source;
            public sealed class Target(int value);

            [MapSource(typeof(Source), typeof(Target), Direction = MapDirections.To)]
            [MapSourceConstructor(typeof(Source), typeof(Target), typeof(int))]
            [MapSourceConstructor(typeof(Source), typeof(Target), typeof(int))]
            public static partial class Mappings;
            """
        );
    }

    [TestMethod]
    public void HKWMAP0054_ReportsDuplicateConfigConverters()
    {
        AssertDiagnostic(
            "HKWMAP0054",
            DiagnosticSeverity.Error,
            "SecondConverter",
            ["Config", "Value"],
            """
            [MapTarget(typeof(Target), typeof(Config))]
            public sealed class Source { public int Value { get; set; } }
            public sealed class Target { public int Value { get; set; } }
            public sealed class Config : MapperConfigBase<Source, Target>
            {
                public Config(Source source, Target target) : base(source, target) { }
                public MapConfigMemberConverter<int, int> FirstConverter { get; } =
                    new(nameof(Source.Value), (value, _) => value, (value, _) => value);
                public MapConfigMemberConverter<int, int> SecondConverter { get; } =
                    new(nameof(Source.Value), (value, _) => value, (value, _) => value);
            }
            """
        );
    }

    [TestMethod]
    public void HKWMAP0055_ReportsNonInstantiableConverter()
    {
        AssertDiagnostic(
            "HKWMAP0055",
            DiagnosticSeverity.Error,
            "MapProperty",
            ["AbstractConverter", "parameterless"],
            """
            [MapTarget(typeof(Target))]
            public sealed class Source
            {
                [MapProperty(typeof(Target), nameof(Target.Value), typeof(AbstractConverter))]
                public int Value { get; set; }
            }
            public sealed class Target { public int Value { get; set; } }
            public abstract class AbstractConverter : IMapConverter<int, int>
            {
                public abstract int Convert(int value, MapConvertArgs args);
                public abstract int ConvertBack(int value, MapConvertArgs args);
            }
            """
        );
    }

    [TestMethod]
    public void HKWMAP0056_ReportsNonInstantiableConfig()
    {
        AssertDiagnostic(
            "HKWMAP0056",
            DiagnosticSeverity.Error,
            "MapTarget",
            ["Config", "Source", "Target"],
            """
            [MapTarget(typeof(Target), typeof(Config))]
            public sealed class Source;
            public sealed class Target;
            public sealed class Config : MapperConfigBase<Source, Target>
            {
                public Config(Source source) : base(source, new Target()) { }
            }
            """
        );
    }

    [TestMethod]
    public void HKWMAP0057_ReportsGenericMapTargetSource()
    {
        AssertDiagnostic(
            "HKWMAP0057",
            DiagnosticSeverity.Error,
            "MapTarget",
            ["Source", "MapSourceAttribute"],
            """
            [MapTarget(typeof(Target))]
            public sealed class Source<T>;
            public sealed class Target;
            """
        );
    }

    [TestMethod]
    public void HKWMAP0054_ReportsDuplicateConvertersOnConfigBase()
    {
        AssertDiagnostic(
            "HKWMAP0054",
            DiagnosticSeverity.Error,
            "SecondConverter",
            ["ConfigBase", "Value"],
            """
            [MapTarget(typeof(Target), typeof(Config))]
            public sealed class Source { public int Value { get; set; } }
            public sealed class Target { public int Value { get; set; } }
            public abstract class ConfigBase : MapperConfigBase<Source, Target>
            {
                protected ConfigBase(Source source, Target target) : base(source, target) { }
                public MapConfigMemberConverter<int, int> FirstConverter { get; } =
                    new(nameof(Source.Value), (value, _) => value, (value, _) => value);
                public MapConfigMemberConverter<int, int> SecondConverter { get; } =
                    new(nameof(Source.Value), (value, _) => value, (value, _) => value);
            }
            public sealed class Config : ConfigBase
            {
                public Config(Source source, Target target) : base(source, target) { }
            }
            """
        );
    }

    [TestMethod]
    public void HKWMAP0058_ReportsProtectedSourceType()
    {
        AssertDiagnostic(
            "HKWMAP0058",
            DiagnosticSeverity.Error,
            "MapTarget",
            ["Source", "not accessible"],
            """
            public sealed class Target;
            public class Container
            {
                [MapTarget(typeof(Target))]
                protected sealed class Source;
            }
            """
        );
    }

    [TestMethod]
    public void HKWMAP0034_ReportsStaticSourcePathSegment()
    {
        AssertDiagnostic(
            "HKWMAP0034",
            DiagnosticSeverity.Error,
            "Anchor",
            ["Anchor.StaticText", "is static"],
            """
            [MapTarget(typeof(Target))]
            public sealed class Source
            {
                [MapProperty(typeof(Target), nameof(Target.Text), SourcePath = "Anchor.StaticText")]
                public Node Anchor { get; set; } = new();
            }

            public sealed class Node
            {
                public static string StaticText { get; set; } = string.Empty;
            }

            public sealed class Target
            {
                public string Text { get; set; } = string.Empty;
            }
            """
        );
    }

    [TestMethod]
    public void HKWMAP0043_ReportsInitOnlyTargetWithConverter()
    {
        AssertDiagnostic(
            "HKWMAP0043",
            DiagnosticSeverity.Error,
            "Value",
            ["Value", "object initializer"],
            """
            [MapTarget(typeof(Target), Direction = MapDirections.To)]
            public sealed class Source
            {
                [MapProperty(typeof(Target), typeof(IntToStringConverter))]
                public int Value { get; set; }
            }

            public sealed class Target
            {
                public string Value { get; init; } = string.Empty;
            }

            public sealed class IntToStringConverter : IMapConverter<int, string>
            {
                public string Convert(int value, MapConvertArgs args) => value.ToString();
                public int ConvertBack(string value, MapConvertArgs args) => int.Parse(value);
            }
            """
        );
    }

    [TestMethod]
    public void HKWMAP0043_ReportsInitOnlyTargetWithConfigConverter()
    {
        AssertDiagnostic(
            "HKWMAP0043",
            DiagnosticSeverity.Error,
            "Value",
            ["Value", "object initializer"],
            """
            [MapTarget(typeof(Target), typeof(Config), Direction = MapDirections.To)]
            public sealed class Source
            {
                public int Value { get; set; }
            }

            public sealed class Target
            {
                public string Value { get; init; } = string.Empty;
            }

            public sealed class Config : MapperConfigBase<Source, Target>
            {
                public Config(Source source, Target target) : base(source, target) { }
                public MapConfigMemberConverter<int, string> ValueConverter { get; } =
                    new(nameof(Source.Value), (v, _) => v.ToString(), (v, _) => int.Parse(v));
            }
            """
        );
    }

    [TestMethod]
    public void HKWMAP0048_ReportsCrossContainerDuplicateMapSourceTargetName()
    {
        var diagnostics = RunGenerator(
            WithUsings(
                """
                public sealed class Source { public int Value { get; set; } }
                public sealed class Target { public int Value { get; set; } }

                [MapSource(typeof(Source), typeof(Target))]
                public static partial class FirstContainer;

                [MapSource(typeof(Source), typeof(Target))]
                public static partial class SecondContainer;
                """
            )
        );
        Assert.IsTrue(diagnostics.Any(x => x.Id == "HKWMAP0048"));
    }

    [TestMethod]
    public void HKWMAP0008_ReportsNullableReferenceTypeToNonNullableTarget()
    {
        AssertDiagnostic(
            "HKWMAP0008",
            DiagnosticSeverity.Error,
            "Child",
            ["Source.Child", "reference type"],
            """
            #nullable enable
            [MapTarget(typeof(Target))]
            public sealed class Source
            {
                public Child? Child { get; set; }
            }

            public sealed class Target
            {
                public Child Child { get; set; } = new();
            }

            public sealed class Child
            {
                public int Id { get; set; }
            }
            """
        );
    }

    [TestMethod]
    public void HKWMAP0010_DoesNotCascadeIntoHKWMAP0005()
    {
        var diagnostics = RunGenerator(
            WithUsings(
                """
                [MapTarget(typeof(Target))]
                public sealed class Source
                {
                    [MapProperty(typeof(Target), typeof(BadConverter))]
                    public int Value { get; set; }
                }

                public sealed class Target
                {
                    public string Value { get; set; } = string.Empty;
                }

                public sealed class BadConverter : IMapConverter<double, string>
                {
                    public string Convert(double value, MapConvertArgs args) => value.ToString();
                    public double ConvertBack(string value, MapConvertArgs args) => double.Parse(value);
                }
                """
            )
        );
        Assert.IsTrue(diagnostics.Any(x => x.Id == "HKWMAP0010"));
        Assert.IsFalse(diagnostics.Any(x => x.Id == "HKWMAP0005"));
    }

    [TestMethod]
    public void NonPartialMapSourceContainer_DoesNotPolluteNestedCollectionMapping()
    {
        var source = WithUsings(
            """
            using System.Collections.Generic;
            public sealed class ItemSource { public int Value { get; set; } }
            public sealed class ItemTarget { public int Value { get; set; } }

            [MapSource(typeof(ItemSource), typeof(ItemTarget))]
            public static class InvalidNonPartialMappings { }

            [MapTarget(typeof(HolderTarget))]
            public sealed class HolderSource
            {
                public List<ItemSource> Items { get; set; } = [];
            }

            public sealed class HolderTarget
            {
                public List<ItemTarget> Items { get; set; } = [];
            }
            """
        );
        var diagnostics = RunGenerator(source);
        Assert.IsTrue(diagnostics.Any(x => x.Id == "HKWMAP0047"));
        Assert.IsTrue(diagnostics.Any(x => x.Id == "HKWMAP0005"));
    }

    [TestMethod]
    public void AbstractNestedTarget_DoesNotGenerateAbstractInstantiation()
    {
        var source = WithUsings(
            """
            using System.Collections.Generic;
            [MapTarget(typeof(AbstractItemTarget), Direction = MapDirections.To)]
            public sealed class ConcreteItemSource { public int Value { get; set; } }
            public abstract class AbstractItemTarget { public int Value { get; set; } }

            [MapTarget(typeof(HolderTarget), Direction = MapDirections.To)]
            public sealed class HolderSource
            {
                public List<ConcreteItemSource> Items { get; set; } = [];
            }

            public sealed class HolderTarget
            {
                public List<AbstractItemTarget> Items { get; set; } = [];
            }
            """
        );
        var diagnostics = RunGenerator(source);
        Assert.IsTrue(diagnostics.Any(x => x.Id == "HKWMAP0005"));
    }

    [TestMethod]
    public void NullableValueTypeIntermediatePath_ReportsNotWritableOnWriteDirection()
    {
        AssertDiagnostic(
            "HKWMAP0032",
            DiagnosticSeverity.Error,
            "Code",
            ["Box", "Box.Code"],
            """
            [MapTarget(typeof(Target), Direction = MapDirections.To)]
            public sealed class Source
            {
                [MapProperty(typeof(Target), "Box.Code")]
                public int Code { get; set; }
            }

            public struct InnerBox { public int Code { get; set; } }
            public sealed class Target { public InnerBox? Box { get; set; } }
            """
        );
    }

    [TestMethod]
    public void MultiDimensionalArray_DoesNotGenerateInvalidOneDimensionalLoop()
    {
        var diagnostics = RunGenerator(
            WithUsings(
                """
                [MapTarget(typeof(Target))]
                public sealed class Source
                {
                    public int[,] Matrix { get; set; } = new int[1, 1];
                }

                public sealed class Target
                {
                    public int[,] Matrix { get; set; } = new int[1, 1];
                }
                """
            )
        );
        Assert.IsFalse(diagnostics.Any(x => x.Severity == DiagnosticSeverity.Error));
    }

    [TestMethod]
    public void UnsupportedCollectionOutputsReportIncompatibleMembers()
    {
        var diagnostics = RunGenerator(
            WithUsings(
                """
                using System.Collections.Generic;
                using System.Collections.Immutable;
                public class Custom(int capacity) : List<int>(capacity);
                [MapTarget(typeof(Target))]
                public class Source {
                    public ImmutableList<int> Values { get; set; }
                    public List<int> Other { get; set; }
                }
                public class Target {
                    public IReadOnlyList<int> Values { get; set; }
                    public Custom Other { get; set; }
                }
                """
            )
        );
        Assert.AreEqual(2, diagnostics.Count(d => d.Id == "HKWMAP0005"));
    }

    [TestMethod]
    public void HKWMAP0059_ReportsDistinctEnumsWithMismatchedMembersOrUnderlyingType()
    {
        AssertDiagnostic(
            "HKWMAP0059",
            DiagnosticSeverity.Error,
            "Status",
            ["SourceStatus", "TargetStatus", "identical definitions"],
            """
            public enum SourceStatus { Pending = 0, Active = 1 }
            public enum TargetStatus { Pending = 0, Active = 2 }

            [MapTarget(typeof(Target))]
            public sealed class Source { public SourceStatus Status { get; set; } }
            public sealed class Target { public TargetStatus Status { get; set; } }
            """
        );

        AssertDiagnostic(
            "HKWMAP0059",
            DiagnosticSeverity.Error,
            "Items",
            ["ByteStatus", "IntStatus", "identical definitions"],
            """
            using System.Collections.Generic;
            public enum ByteStatus : byte { A = 1 }
            public enum IntStatus : int { A = 1 }

            [MapTarget(typeof(Target))]
            public sealed class Source { public List<ByteStatus> Items { get; set; } = []; }
            public sealed class Target { public List<IntStatus> Items { get; set; } = []; }
            """
        );
    }

    [TestMethod]
    public void HKWMAP0060_ReportsUnavailableOrIncompatibleExplicitNestedMapping()
    {
        AssertDiagnostic(
            "HKWMAP0060",
            DiagnosticSeverity.Error,
            "Child",
            ["Child", "ChildSource", "ChildTarget", "no declared"],
            """
            public sealed class ChildSource { public int Id { get; set; } }
            public sealed class ChildTarget { public int Id { get; set; } }

            [MapTarget(typeof(Target))]
            public sealed class Source
            {
                [MapProperty(typeof(Target), MapType = MapPropertyType.Nested)]
                public ChildSource Child { get; set; } = new();
            }
            public sealed class Target { public ChildTarget Child { get; set; } = new(); }
            """
        );

        AssertDiagnostic(
            "HKWMAP0060",
            DiagnosticSeverity.Error,
            "Child",
            ["Child", "MapDirections.From"],
            """
            [MapTarget(typeof(ChildTarget), Direction = MapDirections.To)]
            public sealed class ChildSource { public int Id { get; set; } }
            public sealed class ChildTarget { public int Id { get; set; } }

            [MapTarget(typeof(Target), Direction = MapDirections.Both)]
            public sealed class Source
            {
                [MapProperty(typeof(Target), MapType = MapPropertyType.Nested)]
                public ChildSource Child { get; set; } = new();
            }
            public sealed class Target { public ChildTarget Child { get; set; } = new(); }
            """
        );
    }

    [TestMethod]
    public void HKWMAP0061_ReportsUnsupportedFeaturesInExpressionProjection()
    {
        AssertDiagnostic(
            "HKWMAP0061",
            DiagnosticSeverity.Error,
            "MapProperty",
            ["Target", "custom converter"],
            """
            public sealed class Conv : IMapConverter<int, string>
            {
                public string Convert(int value, MapConvertArgs args) => value.ToString();
                public int ConvertBack(string value, MapConvertArgs args) => int.Parse(value);
            }

            [MapTarget(typeof(Target), Direction = MapDirections.To, GenerateProjection = true)]
            public sealed class Source
            {
                [MapProperty(typeof(Target), typeof(Conv))]
                public int Value { get; set; }
            }
            public sealed class Target { public string Value { get; set; } = string.Empty; }
            """
        );

        AssertDiagnostic(
            "HKWMAP0061",
            DiagnosticSeverity.Error,
            "MapTarget",
            ["Target", "Direction"],
            """
            [MapTarget(typeof(Target), Direction = MapDirections.From, GenerateProjection = true)]
            public sealed class Source { public int Value { get; set; } }
            public sealed class Target { public int Value { get; set; } }
            """
        );
    }

    private static string Basic(
        string sourceProperty,
        string targetProperty,
        string? options = null
    ) =>
        $$"""
            [MapTarget(typeof(Target){{(options is null ? string.Empty : ", " + options)}})]
            public sealed class Source { {{sourceProperty}} }
            public sealed class Target { {{targetProperty}} }
            """;

    private static string Config(
        string member,
        string targetMembers = "public int Value { get; set; }",
        string sourceMember = "public int Value { get; set; }",
        string additionalType = ""
    ) =>
        $$"""
            [MapTarget(typeof(Target), typeof(Config))]
            public sealed class Source { {{sourceMember}} }
            public sealed class Target { {{targetMembers}} }
            public sealed class Config : MapperConfigBase<Source, Target>
            {
                public Config(Source source, Target target) : base(source, target) { }
                {{member}}
            }
            {{additionalType}}
            """;

    private static string Composite(
        string converterName,
        string targetNames,
        string converter,
        string additionalTargetMember = ""
    ) =>
        $$"""
            [MapTarget(typeof(Target))]
            public sealed class Source
            {
                [MapCompositeProperty(typeof(Target), typeof({{converterName}}), {{targetNames}})]
                public int Value { get; set; }
            }
            public sealed class Target
            {
                public int First { get; set; }
                public int Second { get; set; }
                {{additionalTargetMember}}
            }
            {{converter}}
            """;

    private static string TupleConverter(
        string firstType,
        string secondType,
        string name = "TupleConverter"
    ) =>
        $$"""
            public sealed class {{name}} : IMapCompositeConverter<int, ({{firstType}}, {{secondType}})>
            {
                public ({{firstType}}, {{secondType}}) Convert(int value, MapCompositeConvertArgs args) => default;
                public int ConvertBack(({{firstType}}, {{secondType}}) values, MapCompositeConvertArgs args) => default;
            }
            """;

    private static string WithUsings(string source) => "using HKW.Mapper;\n" + source;

    private static string GetLocationText(Diagnostic diagnostic, string source)
    {
        var tree = diagnostic.Location.SourceTree;
        if (tree is not null)
            return tree.GetText().ToString(diagnostic.Location.SourceSpan);

        var span = diagnostic.Location.SourceSpan;
        return source.Substring(span.Start, span.Length);
    }

    private static IReadOnlyList<Diagnostic> RunGenerator(string source) =>
        RunGeneratorResult(source).Diagnostics;

    private static GeneratorRunTestResult RunGeneratorResult(string source)
    {
        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
        var compilation = TestHelper.CreateCompilation(
            "DescriptorTests",
            [source],
            additionalReferences:
            [
                MetadataReference.CreateFromFile(typeof(MapTargetAttribute).Assembly.Location),
            ],
            parseOptions: parseOptions
        );
        var inputErrors = compilation
            .GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToArray();
        Assert.AreEqual(
            0,
            inputErrors.Length,
            string.Join(Environment.NewLine, inputErrors.Select(d => d.ToString()))
        );

        return TestHelper.RunGeneratorFromCompilation<HKW.Mapper.SourceGenerator.Generator>(
            compilation,
            parseOptions: parseOptions
        );
    }
}
