using System.Collections.Immutable;
namespace HKW.Mapper.Tests;

[TestClass]
public sealed class RegressionFixesTests
{
    [TestMethod]
    public void NullInterfaceCollectionsUseDefaultConcreteImplementations()
    {
        var source = new InterfaceCollectionSource
        {
            List = [1, 2],
            Set = [3, 4],
            Dictionary = new Dictionary<string, int> { ["five"] = 5 },
        };
        var target = new InterfaceCollectionTarget();

        source.MapTo(target);

        Assert.IsInstanceOfType<List<int>>(target.List);
        Assert.IsInstanceOfType<HashSet<int>>(target.Set);
        Assert.IsInstanceOfType<Dictionary<string, int>>(target.Dictionary);
        CollectionAssert.AreEqual(new[] { 1, 2 }, target.List.ToArray());
        CollectionAssert.AreEquivalent(new[] { 3, 4 }, target.Set.ToArray());
        Assert.AreEqual(5, target.Dictionary["five"]);
    }

    [TestMethod]
    public void NullableCollectionsPreserveNullWithoutTouchingLaterMembers()
    {
        var source = new NullableCollectionRegressionSource { Value = 7 };
        var target = new NullableCollectionRegressionTarget { Items = [1] };

        source.MapTo(target);

        Assert.IsNull(target.Items);
        Assert.AreEqual(7, target.Value);
    }

    [TestMethod]
    public void ReplacePropertyRemovesAllCollectionMappingStatements()
    {
        var source = new ReplaceCollectionSource { Items = [1, 2] };
        var target = new ReplaceCollectionTarget();

        source.MapTo(target);

        CollectionAssert.AreEqual(new[] { 9 }, target.Items);
    }

    [TestMethod]
    public void ConverterDeclaredOnConfigBaseClassIsUsed()
    {
        var source = new InheritedConfigSource { Value = 8 };
        var target = new InheritedConfigTarget();

        source.MapTo(target);

        Assert.AreEqual("base:8", target.Text);
    }

    [TestMethod]
    public void ParameterizedConstructorEvaluatesRequiredSettableConverterOnce()
    {
        RequiredConverter.CallCount = 0;
        var target = new RequiredConstructorSource { Text = "value" }.MapTo(
            (RequiredConstructorTarget?)null,
            4
        );

        Assert.AreEqual("value", target.Text);
        Assert.AreEqual(4, target.Seed);
        Assert.AreEqual(1, RequiredConverter.CallCount);
    }

    [TestMethod]
    public void ExistingStructTargetKeepsUnmappedFields()
    {
        var source = new StructCreationRegressionSource { Value = 3 };
        var target = new StructCreationRegressionTarget { Value = 1, Marker = 17 };

        source.MapTo(target);

        Assert.AreEqual(17, target.Marker);
        Assert.AreEqual(1, target.Value);
    }

    [TestMethod]
    public void ImmutableCollectionMapsBackToArray()
    {
        var source = new ImmutableArrayRegressionSource();
        var target = new ImmutableArrayRegressionTarget { Values = ImmutableArray.Create(1, 2, 3) };

        source.MapFrom(target);

        CollectionAssert.AreEqual(new[] { 1, 2, 3 }, source.Values);
    }
}

[MapTarget(typeof(InterfaceCollectionTarget))]
public sealed class InterfaceCollectionSource
{
    public List<int>? List { get; set; }
    public HashSet<int>? Set { get; set; }
    public Dictionary<string, int>? Dictionary { get; set; }
}

public sealed class InterfaceCollectionTarget
{
    public IList<int>? List { get; set; }
    public ISet<int>? Set { get; set; }
    public IDictionary<string, int>? Dictionary { get; set; }
}

[MapTarget(typeof(NullableCollectionRegressionTarget))]
public sealed class NullableCollectionRegressionSource
{
    public List<int>? Items { get; set; }
    public int Value { get; set; }
}

public sealed class NullableCollectionRegressionTarget
{
    public List<int>? Items { get; set; }
    public int Value { get; set; }
}

[MapTarget(typeof(ReplaceCollectionTarget), typeof(ReplaceCollectionConfig))]
public sealed class ReplaceCollectionSource
{
    public List<int> Items { get; set; } = [];
}

public sealed class ReplaceCollectionTarget
{
    public List<int> Items { get; set; } = [];
}

public sealed class ReplaceCollectionConfig
    : MapperConfigBase<ReplaceCollectionSource, ReplaceCollectionTarget>
{
    public ReplaceCollectionConfig(ReplaceCollectionSource source, ReplaceCollectionTarget target)
        : base(source, target) { }

    [MapToConfigAction(MapConfigActionMode.ReplaceProperty, nameof(ReplaceCollectionSource.Items))]
    public void ReplaceItems() => Target.Items = [9];
}

[MapTarget(typeof(InheritedConfigTarget), typeof(InheritedConfig))]
public sealed class InheritedConfigSource
{
    public int Value { get; set; }
}

public sealed class InheritedConfigTarget
{
    public string Text { get; set; } = string.Empty;
}

public abstract class InheritedConfigBase
    : MapperConfigBase<InheritedConfigSource, InheritedConfigTarget>
{
    protected InheritedConfigBase(InheritedConfigSource source, InheritedConfigTarget target)
        : base(source, target) { }

    public MapConfigMemberConverter<int, string> Converter { get; } =
        new(
            nameof(InheritedConfigSource.Value),
            nameof(InheritedConfigTarget.Text),
            (value, _) => $"base:{value}",
            (value, _) => int.Parse(value["base:".Length..])
        );
}

public sealed class InheritedConfig : InheritedConfigBase
{
    public InheritedConfig(InheritedConfigSource source, InheritedConfigTarget target)
        : base(source, target) { }
}

[MapTarget(typeof(RequiredConstructorTarget), Direction = MapDirections.To)]
[MapConstructor(typeof(RequiredConstructorTarget), typeof(int))]
public sealed class RequiredConstructorSource
{
    [MapProperty(
        typeof(RequiredConstructorTarget),
        nameof(RequiredConstructorTarget.Text),
        typeof(RequiredConverter)
    )]
    public string Text { get; set; } = string.Empty;
}

public sealed class RequiredConstructorTarget(int seed)
{
    public int Seed { get; } = seed;
    public required string Text { get; set; }
}

public sealed class RequiredConverter : IMapConverter<string, string>
{
    public static int CallCount { get; set; }

    public string Convert(string value, MapConvertArgs args)
    {
        CallCount++;
        return value;
    }

    public string ConvertBack(string value, MapConvertArgs args) => value;
}

[MapTarget(typeof(StructCreationRegressionTarget), Direction = MapDirections.To)]
public sealed class StructCreationRegressionSource
{
    public int Value { get; set; }
}

public struct StructCreationRegressionTarget
{
    public int Value { get; init; }
    public int Marker;
}

[MapTarget(typeof(ImmutableArrayRegressionTarget))]
public sealed class ImmutableArrayRegressionSource
{
    public int[] Values { get; set; } = [];
}

public sealed class ImmutableArrayRegressionTarget
{
    public ImmutableArray<int> Values { get; set; } = [];
}
