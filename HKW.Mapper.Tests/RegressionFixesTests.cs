using System.Collections.Immutable;

namespace HKW.Mapper.Tests;

[TestClass]
public sealed class RegressionFixesTests
{
    [TestMethod]
    public void NullableArraysDistinguishNullDefaultAndValues()
    {
        var source = new ReviewSource();
        var target = new ReviewTarget
        {
            List = [9],
            Array = [9],
            Frozen = [9],
        };
        source.MapTo(target);
        Assert.IsNull(target.List);
        Assert.IsNull(target.Array);
        Assert.IsNull(target.Frozen);
        source.List = source.Array = source.Frozen = default(ImmutableArray<int>);
        source.MapTo(target);
        Assert.AreEqual(0, target.List!.Count);
        Assert.AreEqual(0, target.Array!.Length);
        Assert.IsTrue(target.Frozen!.Value.IsEmpty);
        source.List = source.Array = source.Frozen = ImmutableArray.Create(7);
        source.MapTo(target);
        Assert.AreEqual(7, target.List.Single());
        Assert.AreEqual(7, target.Array.Single());
        source.MapFrom(new ReviewTarget { Frozen = ImmutableArray.Create(42) });
        Assert.AreEqual(42, source.Frozen!.Value.Single());
        Assert.IsFalse(source.List.HasValue);
    }

    [TestMethod]
    public void NullableClonesAndPathsPreserveDeclaredNames()
    {
        var source = new ReviewSource
        {
            Token = new(11),
            Other = new(12),
            Box = new(22),
            Items = [null, "item"],
        };
        var target = source.MapTo(new ReviewTarget());
        Assert.IsTrue(target.Token!.Value.WasCloned);
        Assert.IsTrue(target.Other.WasCloned);
        Assert.AreEqual("Box.Code:22", target.Text);
        Assert.IsNull(target.Items[0]);
        Assert.AreEqual("item", target.Items[1]);
        new ReviewSource().MapTo(target);
        Assert.IsNull(target.Token);
        Assert.AreEqual(default(ValueCloneToken), target.Other);
        source.MapFrom(target);
        Assert.AreEqual("Box.Code:33", source.Description);
    }

    [TestMethod]
    public void OnlyEnabledCollectionDirectionsValidateNullability()
    {
        var source = new DirectionSource
        {
            Values = [5],
            Lookup = new() { [1] = null },
        };
        var target = source.MapTo(new DirectionTarget { Names = ["first", null] });
        Assert.AreEqual(5, target.Values!.Single());
        Assert.IsNull(target.Lookup![1]);
        source.MapFrom(target);
        Assert.IsNull(source.Names![1]);
    }

    [MapTarget(typeof(DirectionTarget))]
    public sealed class DirectionSource
    {
        [MapProperty(typeof(DirectionTarget), Direction = MapDirections.To)]
        public int[] Values { get; set; } = [];

        [MapProperty(typeof(DirectionTarget), Direction = MapDirections.To)]
        public Dictionary<int, string?> Lookup { get; set; } = [];

        [MapProperty(typeof(DirectionTarget), Direction = MapDirections.From)]
        public IList<string?>? Names { get; set; }
    }

    public sealed class DirectionTarget
    {
        public int[]? Values { get; set; }
        public ImmutableDictionary<int, string?>? Lookup { get; set; }
        public List<string?> Names { get; set; } = [];
    }

    [MapTarget(typeof(ReviewTarget))]
    public sealed class ReviewSource
    {
        public ImmutableArray<int>? List { get; set; }
        public ImmutableArray<int>? Array { get; set; }
        public ImmutableArray<int>? Frozen { get; set; }
        public ValueCloneToken? Token { get; set; }
        public ValueCloneToken? Other { get; set; }
        public List<string?> Items { get; set; } = [];

        [MapProperty(typeof(ReviewTarget), Direction = MapDirections.To)]
        public ImmutableArray<int> OnlyTo { get; set; }

        [MapProperty(
            typeof(ReviewTarget),
            "Text",
            typeof(PathConverter),
            SourcePath = "Box.Code",
            Direction = MapDirections.To
        )]
        public ValueCloneToken? Box { get; set; } = new ValueCloneToken(0);

        [MapProperty(
            typeof(ReviewTarget),
            "Box.Code",
            typeof(ReversePathConverter),
            Direction = MapDirections.From
        )]
        public string Description { get; set; } = "";
    }

    public sealed class ReviewTarget
    {
        public List<int>? List { get; set; }
        public int[]? Array { get; set; }
        public ImmutableArray<int>? Frozen { get; set; }
        public ValueCloneToken? Token { get; set; }
        public ValueCloneToken Other { get; set; }
        public ImmutableArray<string?> Items { get; set; }
        public IList<int>? OnlyTo { get; set; }
        public ValueCloneToken? Box { get; set; } = new ValueCloneToken(33);
        public string Text { get; set; } = "";
    }

    public sealed class ReversePathConverter : IMapConverter<string, int>
    {
        public int Convert(string value, MapConvertArgs args) => throw new NotSupportedException();

        public string ConvertBack(int value, MapConvertArgs args) =>
            $"{args.TargetPropertyName}:{value}";
    }

    public sealed class PathConverter : IMapConverter<int, string>
    {
        public string Convert(int value, MapConvertArgs args) =>
            $"{args.SourcePropertyName}:{value}";

        public int ConvertBack(string value, MapConvertArgs args) =>
            throw new NotSupportedException();
    }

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

    [TestMethod]
    public void ImmutableArrayMapsToInterfaceListAndHandlesDefaultStruct()
    {
        var source = new ImmutableToInterfaceSource { Values = default };
        var target = new ImmutableToInterfaceTarget();

        source.MapTo(target);
        Assert.IsInstanceOfType<List<int>>(target.Values);
        Assert.AreEqual(0, target.Values!.Count);

        source.Values = ImmutableArray.Create(4, 5);
        source.MapTo(target);
        CollectionAssert.AreEqual(new[] { 4, 5 }, target.Values!.ToArray());
    }

    [TestMethod]
    public void IndexersAreIgnoredAndValueTypeICloneableClonesWithoutNullConditionalError()
    {
        var source = new IndexerAndValueCloneSource { Id = 9, Tag = new ValueCloneToken(42) };
        var target = new IndexerAndValueCloneTarget();

        source.MapTo(target);

        Assert.AreEqual(9, target.Id);
        Assert.AreEqual(42, target.Tag.Code);
        Assert.IsTrue(target.Tag.WasCloned);
    }

    [TestMethod]
    public void ConditionWrapAllSkipsBeforeAndAfterPropertyActionsWhenFalse()
    {
        var source = new ConditionLifecycleSource { Name = null };
        var target = new ConditionLifecycleTarget { Name = "keep" };
        ConditionLifecycleConfig.Events.Clear();

        source.MapTo(target);

        Assert.AreEqual("keep", target.Name);
        Assert.AreEqual(0, ConditionLifecycleConfig.Events.Count);

        source.Name = "updated";
        source.MapTo(target);

        Assert.AreEqual("updated", target.Name);
        CollectionAssert.AreEqual(new[] { "before", "after" }, ConditionLifecycleConfig.Events);
    }

    [TestMethod]
    public void MapSourceSharedContainerAllowsSameNamedAndClosedGenericSourcesWithSameConverter()
    {
        var intBox = new SharedBox<int> { Value = 10 };
        var strBox = new SharedBox<string> { Value = "hi" };
        var intTarget = new SharedBoxTarget();
        var strTarget = new SharedBoxTarget();

        intBox.MapTo(intTarget);
        strBox.MapTo(strTarget);

        Assert.AreEqual("conv:10", intTarget.Text);
        Assert.AreEqual("conv:hi", strTarget.Text);
    }

    [TestMethod]
    public void NullableNestedCollectionElementsPreserveNull()
    {
        var source = new NullableElementCollectionSource
        {
            Items =
            [
                new NullableElementItemSource { Id = 1 },
                null,
                new NullableElementItemSource { Id = 2 },
            ],
        };
        var target = new NullableElementCollectionTarget();

        source.MapTo(target);

        Assert.AreEqual(3, target.Items.Count);
        Assert.AreEqual(1, target.Items[0]!.Id);
        Assert.IsNull(target.Items[1]);
        Assert.AreEqual(2, target.Items[2]!.Id);
    }

    [TestMethod]
    public void ConstructorOverloadPreservesDefaultParameterValues()
    {
        var target = new DefaultParamCtorSource { Name = "Ada" }.MapTo(
            (DefaultParamCtorTarget?)null,
            7
        );
        Assert.AreEqual("Ada", target.Name);
        Assert.AreEqual(7, target.RetryCount);
        Assert.AreEqual("default", target.Tag);
    }

    [TestMethod]
    public void RuntimeApiEnhancementsExposeConverterMetadataAndDirectionsNone()
    {
        Assert.AreEqual(0, (int)MapDirections.None);

        var single = new MapConfigMemberConverter<int, string>(
            "Src",
            "Dst",
            static (v, _) => v.ToString(),
            static (v, _) => int.Parse(v)
        );
        Assert.AreEqual("Src", single.SourceMember);
        Assert.AreEqual("Dst", single.TargetMember);

        var targets = new[] { "A", "B" };
        var composite = new MapConfigCompositeMemberConverter<int, (int, int)>(
            "Src",
            targets,
            static (v, _) => (v, v),
            static (v, _) => v.Item1
        );
        targets[0] = "Mutated";
        Assert.AreEqual("Src", composite.SourceMember);
        CollectionAssert.AreEqual(new[] { "A", "B" }, composite.TargetMembers.ToArray());

        Assert.ThrowsExactly<ArgumentNullException>(() => new MapPropertyAttribute((Type)null!));
        Assert.ThrowsExactly<ArgumentNullException>(() => new MapFieldAttribute((Type)null!));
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

[MapTarget(typeof(ImmutableToInterfaceTarget), Direction = MapDirections.To)]
public sealed class ImmutableToInterfaceSource
{
    public ImmutableArray<int> Values { get; set; }
}

public sealed class ImmutableToInterfaceTarget
{
    public IList<int>? Values { get; set; }
}

public readonly struct ValueCloneToken : ICloneable
{
    public ValueCloneToken(int code, bool wasCloned = false)
    {
        Code = code;
        WasCloned = wasCloned;
    }

    public int Code { get; }
    public bool WasCloned { get; }

    public object Clone() => new ValueCloneToken(Code, wasCloned: true);
}

[MapTarget(typeof(IndexerAndValueCloneTarget))]
public sealed class IndexerAndValueCloneSource
{
    public int Id { get; set; }
    public ValueCloneToken Tag { get; set; }
    public string this[int index]
    {
        get => index.ToString();
        set { }
    }
}

public sealed class IndexerAndValueCloneTarget
{
    public int Id { get; set; }
    public ValueCloneToken Tag { get; set; }
    public string this[int index]
    {
        get => index.ToString();
        set { }
    }
}

[MapTarget(typeof(ConditionLifecycleTarget), typeof(ConditionLifecycleConfig))]
public sealed class ConditionLifecycleSource
{
    [MapProperty(
        typeof(ConditionLifecycleTarget),
        MapToCondition = MapMemberCondition.SourceIsNotDefault
    )]
    public string? Name { get; set; }
}

public sealed class ConditionLifecycleTarget
{
    public string? Name { get; set; }
}

public sealed class ConditionLifecycleConfig
    : MapperConfigBase<ConditionLifecycleSource, ConditionLifecycleTarget>
{
    public static List<string> Events { get; } = [];

    public ConditionLifecycleConfig(
        ConditionLifecycleSource source,
        ConditionLifecycleTarget target
    )
        : base(source, target) { }

    [MapToConfigAction(MapConfigActionMode.BeforeProperty, nameof(ConditionLifecycleSource.Name))]
    public void BeforeName() => Events.Add("before");

    [MapToConfigAction(MapConfigActionMode.AfterProperty, nameof(ConditionLifecycleSource.Name))]
    public void AfterName() => Events.Add("after");
}

public sealed class SharedObjectToTextConverter : IMapConverter<object?, string>
{
    public string Convert(object? value, MapConvertArgs args) => $"conv:{value}";

    public object? ConvertBack(string value, MapConvertArgs args) => value;
}

public sealed class SharedBox<T>
{
    [MapProperty(
        typeof(SharedBoxTarget),
        nameof(SharedBoxTarget.Text),
        typeof(SharedObjectToTextConverter)
    )]
    public T? Value { get; set; }
}

public sealed class SharedBoxTarget
{
    public string Text { get; set; } = string.Empty;
}

[MapSource(typeof(SharedBox<int>), typeof(SharedBoxTarget), Direction = MapDirections.To)]
[MapSource(typeof(SharedBox<string>), typeof(SharedBoxTarget), Direction = MapDirections.To)]
public static partial class SharedBoxMappings;

[MapTarget(typeof(NullableElementItemTarget))]
public sealed class NullableElementItemSource
{
    public int Id { get; set; }
}

public sealed class NullableElementItemTarget
{
    public int Id { get; set; }
}

[MapTarget(typeof(NullableElementCollectionTarget))]
public sealed class NullableElementCollectionSource
{
    public List<NullableElementItemSource?> Items { get; set; } = [];
}

public sealed class NullableElementCollectionTarget
{
    public List<NullableElementItemTarget?> Items { get; set; } = [];
}

[MapTarget(typeof(DefaultParamCtorTarget), Direction = MapDirections.To)]
[MapConstructor(typeof(DefaultParamCtorTarget), typeof(int), typeof(string))]
public sealed class DefaultParamCtorSource
{
    public string Name { get; set; } = string.Empty;
}

public sealed class DefaultParamCtorTarget(int retryCount = 7, string tag = "default")
{
    public int RetryCount { get; } = retryCount;
    public string Tag { get; } = tag;
    public string Name { get; set; } = string.Empty;
}
