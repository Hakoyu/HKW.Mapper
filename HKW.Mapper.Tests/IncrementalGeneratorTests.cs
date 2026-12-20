using HKW.SourceGeneratorUtils;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace HKW.Mapper.Tests;

[TestClass]
public sealed class IncrementalGeneratorTests
{
    private static readonly MetadataReference[] MapperReferences =
    [
        MetadataReference.CreateFromFile(typeof(MapTargetAttribute).Assembly.Location),
    ];

    private static readonly CSharpParseOptions ParseOptions =
        CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);

    [TestMethod]
    public void MapTarget_HitsIncrementalCacheAndDoesNotLeakRoslynObjects()
    {
        var sources = new[]
        {
            WithUsings(
                """
                using System.Collections.Generic;
                namespace SampleApp;

                [MapTarget(typeof(ItemTarget))]
                public sealed class ItemSource
                {
                    public int Id { get; set; }
                }

                public sealed class ItemTarget
                {
                    public int Id { get; set; }
                }

                [MapTarget(typeof(OrderTarget), MapFields = true)]
                public sealed class OrderSource
                {
                    public string Name { get; set; } = string.Empty;
                    public int Count;
                    public List<ItemSource> Items { get; set; } = [];
                }

                public sealed class OrderTarget
                {
                    public string Name { get; set; } = string.Empty;
                    public int Count;
                    public List<ItemTarget> Items { get; set; } = [];
                }
                """
            ),
        };

        var result = TestHelper.RunGenerator<HKW.Mapper.SourceGenerator.Generator>(
            sources,
            additionalReferences: MapperReferences,
            parseOptions: ParseOptions
        );
        result.ThrowIfErrors();

        var generated = result.GetGeneratedSources();
        Assert.AreEqual(2, generated.Count);

        TestHelper.VerifyIncrementalCaching<HKW.Mapper.SourceGenerator.Generator>(
            sources,
            trackedStepNames: ["MapTargetOutputs"],
            additionalReferences: MapperReferences,
            parseOptions: ParseOptions,
            checkObjectGraphForRoslynTypes: true,
            requireCachedOutputs: true
        );
    }

    [TestMethod]
    public void MapSourceAndConstructors_HitIncrementalCacheAndDoNotLeakRoslynObjects()
    {
        var sources = new[]
        {
            WithUsings(
                """
                using System.Collections.Generic;
                namespace SampleApp;

                public sealed class ExternalItemSource
                {
                    public int Value { get; set; }
                }

                public sealed class ExternalItemTarget
                {
                    public int Value { get; set; }
                }

                public sealed class ExternalHolderSource
                {
                    public List<ExternalItemSource> Items { get; set; } = [];
                }

                public sealed class ExternalHolderTarget(int seed)
                {
                    public ExternalHolderTarget() : this(0) { }
                    public int Seed { get; } = seed;
                    public List<ExternalItemTarget> Items { get; set; } = [];
                }

                [MapSource(typeof(ExternalItemSource), typeof(ExternalItemTarget))]
                [MapSource(typeof(ExternalHolderSource), typeof(ExternalHolderTarget), Direction = MapDirections.To)]
                [MapSourceConstructor(typeof(ExternalHolderSource), typeof(ExternalHolderTarget), typeof(int))]
                public static partial class ExternalMappings;
                """
            ),
        };

        var result = TestHelper.RunGenerator<HKW.Mapper.SourceGenerator.Generator>(
            sources,
            additionalReferences: MapperReferences,
            parseOptions: ParseOptions
        );
        result.ThrowIfErrors();

        var generated = result.GetGeneratedSources();
        Assert.AreEqual(2, generated.Count);

        TestHelper.VerifyIncrementalCaching<HKW.Mapper.SourceGenerator.Generator>(
            sources,
            trackedStepNames: ["MapSourceOutputs"],
            additionalReferences: MapperReferences,
            parseOptions: ParseOptions,
            checkObjectGraphForRoslynTypes: true,
            requireCachedOutputs: true
        );
    }

    [TestMethod]
    public void MapConfigWithAsyncAndConverters_HitsIncrementalCacheAndSupportsValueTask()
    {
        var sources = new[]
        {
            WithUsings(
                """
                using System.Threading.Tasks;
                namespace SampleApp;

                [MapTarget(typeof(ConfigTarget), typeof(SampleConfig))]
                public sealed class ConfigSource
                {
                    public int Number { get; set; }
                    public string Ignored { get; set; } = string.Empty;
                }

                public sealed class ConfigTarget
                {
                    public string Text { get; set; } = string.Empty;
                }

                public sealed class SampleConfig : MapperConfigBase<ConfigSource, ConfigTarget>
                {
                    public SampleConfig(ConfigSource source, ConfigTarget target) : base(source, target) { }

                    public string[] IgnoreProperties { get; } = [nameof(ConfigSource.Ignored)];

                    public MapConfigMemberConverter<int, string> NumberConverter { get; } =
                        new(
                            nameof(ConfigSource.Number),
                            nameof(ConfigTarget.Text),
                            static (v, _) => v.ToString(),
                            static (v, _) => int.Parse(v)
                        );

                    [MapToConfigAction(MapConfigActionMode.Start)]
                    internal ValueTask StartAsync() => ValueTask.CompletedTask;
                }
                """
            ),
        };

        var result = TestHelper.RunGenerator<HKW.Mapper.SourceGenerator.Generator>(
            sources,
            additionalReferences: MapperReferences,
            parseOptions: ParseOptions
        );
        result.ThrowIfErrors();

        var generated = result.GetGeneratedSources();
        Assert.AreEqual(1, generated.Count);
        var generatedCode = generated.Values.Single();
        StringAssert.Contains(
            generatedCode,
            "public static async global::System.Threading.Tasks.Task<"
        );
        StringAssert.Contains(generatedCode, "MapToAsync(");
        StringAssert.Contains(generatedCode, "await __config__.StartAsync();");

        TestHelper.VerifyIncrementalCaching<HKW.Mapper.SourceGenerator.Generator>(
            sources,
            trackedStepNames: ["MapTargetOutputs"],
            additionalReferences: MapperReferences,
            parseOptions: ParseOptions,
            checkObjectGraphForRoslynTypes: true,
            requireCachedOutputs: true
        );
    }

    [TestMethod]
    public void RelevantEdit_RecomputesAndUpdatesGeneratedSource()
    {
        var initialSource = WithUsings(
            """
            namespace SampleApp;

            [MapTarget(typeof(Dto))]
            public sealed class Entity
            {
                public int Id { get; set; }
            }

            public sealed class Dto
            {
                public int Id { get; set; }
                public string Name { get; set; } = string.Empty;
            }
            """
        );

        var updatedSource = WithUsings(
            """
            namespace SampleApp;

            [MapTarget(typeof(Dto))]
            public sealed class Entity
            {
                public int Id { get; set; }
                public string Name { get; set; } = string.Empty;
            }

            public sealed class Dto
            {
                public int Id { get; set; }
                public string Name { get; set; } = string.Empty;
            }
            """
        );

        var initialTree = CSharpSyntaxTree.ParseText(
            initialSource,
            ParseOptions,
            path: "Entity.cs"
        );
        var compilation = TestHelper.CreateCompilation(
            [initialTree],
            "IncrementalEditTest",
            additionalReferences: MapperReferences,
            fixedAssemblyName: true
        );

        var firstRun = TestHelper.RunGeneratorFromCompilation<HKW.Mapper.SourceGenerator.Generator>(
            compilation,
            parseOptions: ParseOptions
        );
        firstRun.ThrowIfErrors();
        var firstCode = firstRun.GetGeneratedSources().Values.Single();
        Assert.IsFalse(firstCode.Contains("target.Name = source.Name;"));

        var updatedTree = CSharpSyntaxTree.ParseText(
            updatedSource,
            ParseOptions,
            path: "Entity.cs"
        );
        var updatedCompilation = compilation.ReplaceSyntaxTree(initialTree, updatedTree);
        var driver = firstRun.Driver.RunGeneratorsAndUpdateCompilation(
            updatedCompilation,
            out var secondOutputCompilation,
            out var diagnostics
        );
        Assert.IsFalse(diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error));
        Assert.IsFalse(
            secondOutputCompilation
                .GetDiagnostics()
                .Any(d => d.Severity == DiagnosticSeverity.Error)
        );

        var secondRunResult = driver.GetRunResult();
        var secondCode = secondRunResult.GeneratedTrees.Single().GetText().ToString();
        StringAssert.Contains(secondCode, "target.Name = source.Name;");
    }

    [TestMethod]
    public void SafeHintName_AvoidsCaseCollisionBetweenSourceTypes()
    {
        var sources = new[]
        {
            WithUsings(
                """
                namespace SampleApp;

                [MapTarget(typeof(TargetA))]
                public sealed class Item
                {
                    public int Value { get; set; }
                }

                [MapTarget(typeof(TargetB))]
                public sealed class item
                {
                    public int Value { get; set; }
                }

                public sealed class TargetA
                {
                    public int Value { get; set; }
                }

                public sealed class TargetB
                {
                    public int Value { get; set; }
                }
                """
            ),
        };

        var result = TestHelper.RunGenerator<HKW.Mapper.SourceGenerator.Generator>(
            sources,
            additionalReferences: MapperReferences,
            parseOptions: ParseOptions
        );
        result.ThrowIfErrors();

        var generated = result.GetGeneratedSources();
        Assert.AreEqual(2, generated.Count);
        var distinctIgnoreCase = generated.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count();
        Assert.AreEqual(2, distinctIgnoreCase);
    }

    [TestMethod]
    public void MapTarget_OnLaterPartialDeclarationIsGenerated()
    {
        var source = WithUsings(
            """
            namespace SampleApp;

            public sealed partial class Source
            {
                public int First { get; set; }
            }

            [MapTarget(typeof(Target))]
            public sealed partial class Source
            {
                public int Second { get; set; }
            }

            public sealed class Target
            {
                public int First { get; set; }
                public int Second { get; set; }
            }
            """
        );

        var result = TestHelper.RunGenerator<HKW.Mapper.SourceGenerator.Generator>(
            [source],
            additionalReferences: MapperReferences,
            parseOptions: ParseOptions
        );
        result.ThrowIfErrors();
        var generatedCode = result.GetGeneratedSources().Values.Single();
        StringAssert.Contains(generatedCode, "target.First = source.First;");
        StringAssert.Contains(generatedCode, "target.Second = source.Second;");
    }

    [TestMethod]
    public void ExternalMapSourceEdit_InvalidatesDependentCollectionMapping()
    {
        var modelSource = WithUsings(
            """
            using System.Collections.Generic;
            namespace SampleApp;

            public sealed class ItemSource { public int Value { get; set; } }
            public sealed class ItemTarget { public int Value { get; set; } }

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
        var initialMapping = WithUsings(
            """
            namespace SampleApp;

            [MapSource(
                typeof(ItemSource),
                typeof(ItemTarget),
                Direction = MapDirections.To)]
            public static partial class Mappings;
            """
        );
        var updatedMapping = WithUsings(
            """
            namespace SampleApp;

            [MapSource(
                typeof(ItemSource),
                typeof(ItemTarget),
                Direction = MapDirections.Both)]
            public static partial class Mappings;
            """
        );

        var modelTree = CSharpSyntaxTree.ParseText(modelSource, ParseOptions, path: "Model.cs");
        var mappingTree = CSharpSyntaxTree.ParseText(
            initialMapping,
            ParseOptions,
            path: "Mappings.cs"
        );
        var compilation = TestHelper.CreateCompilation(
            [modelTree, mappingTree],
            "ExternalMapSourceIncrementalTest",
            additionalReferences: MapperReferences,
            fixedAssemblyName: true
        );

        var firstRun = TestHelper.RunGeneratorFromCompilation<HKW.Mapper.SourceGenerator.Generator>(
            compilation,
            parseOptions: ParseOptions
        );
        firstRun.ThrowIfErrors();
        var initialHolderCode = firstRun
            .GetGeneratedSources()
            .Where(x => x.Key.Contains("HolderSource", StringComparison.Ordinal))
            .Select(x => x.Value)
            .Single();
        Assert.IsFalse(initialHolderCode.Contains(".MapFrom("));

        var updatedTree = CSharpSyntaxTree.ParseText(
            updatedMapping,
            ParseOptions,
            path: "Mappings.cs"
        );
        var updatedCompilation = compilation.ReplaceSyntaxTree(mappingTree, updatedTree);
        var driver = firstRun.Driver.RunGeneratorsAndUpdateCompilation(
            updatedCompilation,
            out var outputCompilation,
            out var diagnostics
        );
        Assert.IsFalse(diagnostics.Any(x => x.Severity == DiagnosticSeverity.Error));
        Assert.IsFalse(
            outputCompilation.GetDiagnostics().Any(x => x.Severity == DiagnosticSeverity.Error)
        );
        var updatedHolderCode = driver
            .GetRunResult()
            .GeneratedTrees.Select(x => x.GetText().ToString())
            .Single(x => x.Contains("HolderSourceMapExtensions"));
        StringAssert.Contains(updatedHolderCode, ".MapFrom(");
    }

    [TestMethod]
    [DataRow("public class Bad;", "MAP0003")]
    [DataRow("public class Bad(Other s, Dto t) : MapperConfigBase<Other, Dto>(s, t);", "MAP0018")]
    [DataRow(
        "public abstract class Bad(Item s, Dto t) : MapperConfigBase<Item, Dto>(s, t);",
        "MAP0056"
    )]
    public void InvalidExternalConfig_IsNotUsedForNestedMapping(string config, string diagnostic)
    {
        AssertSkippedMapping(
            $$"""
            {{config}}
            [MapSource(typeof(Item), typeof(Dto), typeof(Bad))]
            public static partial class Skipped;
            """,
            diagnostic
        );
    }

    [TestMethod]
    [DataRow("[MapTarget(typeof(Other), TargetName = \"Shared\")]")]
    [DataRow(
        "[MapSource(typeof(Item), typeof(Other), TargetName = \"Shared\")] public static partial class First;"
    )]
    public void ConflictingExternalMapping_IsNotUsedForNestedMapping(string winner)
    {
        AssertSkippedMapping(
            $$"""
            [MapSource(typeof(Item), typeof(Dto), TargetName = "Shared")]
            public static partial class Skipped;
            {{winner}}
            """,
            "MAP0048"
        );
    }

    private static void AssertSkippedMapping(string declarations, string diagnostic)
    {
        var source = WithUsings(
            $$"""
            namespace SampleApp;
            {{declarations}}
            public class Item { public int Id { get; set; } }
            public class Other { public int Id { get; set; } }
            public class Dto { public int Id { get; set; } }
            [MapTarget(typeof(HolderDto))]
            public class Holder { public Item[] Items { get; set; } = []; }
            public class HolderDto { public Dto[] Items { get; set; } = []; }
            """
        );
        var result = TestHelper.RunGenerator<HKW.Mapper.SourceGenerator.Generator>(
            [source],
            additionalReferences: MapperReferences,
            parseOptions: ParseOptions
        );
        var run = result.Driver.GetRunResult();
        Assert.AreEqual(1, run.Diagnostics.Count(d => d.Id == diagnostic));
        var holder = run
            .GeneratedTrees.Select(t => t.ToString())
            .Single(t => t.Contains("HolderMapExtensions"));
        Assert.IsFalse(holder.Contains("Skipped.Map"));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void UnrelatedFileEdit_KeepsMapTargetDirectAndOutputsCached(bool withMapSource)
    {
        var modelSource = WithUsings(
            """
            namespace SampleApp;

            [MapTarget(typeof(Target))]
            public sealed class Source
            {
                public int Id { get; set; }
            }

            public sealed class Target
            {
                public int Id { get; set; }
            }
            """
        );
        if (withMapSource)
            modelSource += """

                [MapSource(typeof(External), typeof(Target))]
                public static partial class Mappings;
                public class External { public int Id { get; set; } }
                """;
        var unrelatedInitial =
            "namespace SampleApp; public sealed class Unrelated { public int A { get; set; } }";
        var unrelatedUpdated =
            "namespace SampleApp; public sealed class Unrelated { public int B { get; set; } }";

        var modelTree = CSharpSyntaxTree.ParseText(modelSource, ParseOptions, path: "Model.cs");
        var unrelatedTree = CSharpSyntaxTree.ParseText(
            unrelatedInitial,
            ParseOptions,
            path: "Unrelated.cs"
        );
        var compilation = TestHelper.CreateCompilation(
            [modelTree, unrelatedTree],
            "UnrelatedEditIncrementalTest",
            additionalReferences: MapperReferences,
            fixedAssemblyName: true
        );

        var generator = new HKW.Mapper.SourceGenerator.Generator().AsSourceGenerator();
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [generator],
            parseOptions: ParseOptions,
            driverOptions: new GeneratorDriverOptions(
                IncrementalGeneratorOutputKind.None,
                trackIncrementalGeneratorSteps: true
            )
        );
        driver = driver.RunGenerators(compilation);

        var updatedTree = CSharpSyntaxTree.ParseText(
            unrelatedUpdated,
            ParseOptions,
            path: "Unrelated.cs"
        );
        var updatedCompilation = compilation.ReplaceSyntaxTree(unrelatedTree, updatedTree);
        driver = driver.RunGenerators(updatedCompilation);

        var runResult = driver.GetRunResult().Results.Single();
        var directReasons = runResult
            .TrackedSteps["MapTargetDirect"]
            .SelectMany(static step => step.Outputs)
            .Select(static output => output.Reason)
            .ToArray();
        Assert.IsTrue(directReasons.Length > 0);
        Assert.IsTrue(
            directReasons.All(static r =>
                r is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged
            ),
            $"Expected cached/unchanged MapTargetDirect, got: {string.Join(", ", directReasons)}"
        );

        AssertCached("MapTargetOutputs");
        if (withMapSource)
            AssertCached("MapSourceOutputs");

        void AssertCached(string name)
        {
            var reasons = runResult
                .TrackedSteps[name]
                .SelectMany(static step => step.Outputs)
                .Select(static output => output.Reason)
                .ToArray();
            Assert.IsTrue(reasons.Length > 0);
            Assert.IsTrue(
                reasons.All(static r => r is IncrementalStepRunReason.Cached),
                $"Expected cached {name}, got: {string.Join(", ", reasons)}"
            );
        }
    }

    private static string WithUsings(string source) => "using HKW.Mapper;\n" + source;
}
