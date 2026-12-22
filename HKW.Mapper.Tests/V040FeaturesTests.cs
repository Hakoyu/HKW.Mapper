using System.Collections.Immutable;

namespace HKW.Mapper.Tests;

[TestClass]
public sealed class V040FeaturesTests
{
    [TestMethod]
    public void RequiredNonNullValidatingSetter_DoesNotReceiveTemporaryDefaultNullOnCreation()
    {
        var source = new GuardedRequiredSource { Name = "Validated", Count = 5 };

        var created = source.MapTo((GuardedRequiredTarget?)null);

        Assert.AreEqual("Validated", created.Name);
        Assert.AreEqual(5, created.Count);
        Assert.AreEqual(1, created.SetterCalls);

        var existing = new GuardedRequiredTarget { Name = "Initial" };
        source.Name = "Updated";
        source.MapTo(existing);

        Assert.AreEqual("Updated", existing.Name);
        Assert.AreEqual(2, existing.SetterCalls);
    }

    [TestMethod]
    public void StructCustomEquatableWithAllZeroDefaultComparison_DoesNotOverwriteUnmappedFieldsInPlace()
    {
        var source = new CustomEqStructSource { Value = 99 };
        var existing = new CustomEqStructTarget
        {
            Id = 0,
            InitOnlyTag = 777,
            Marker = 42,
        };

        var inPlaceResult = source.MapTo(existing);
        Assert.AreEqual(99, inPlaceResult.Value);
        Assert.AreEqual(777, inPlaceResult.InitOnlyTag);
        Assert.AreEqual(42, inPlaceResult.Marker);

        var createdResult = source.MapTo((CustomEqStructTarget?)null);
        Assert.AreEqual(99, createdResult.Value);
        Assert.AreEqual(99, createdResult.InitOnlyTag);
        Assert.AreEqual(0, createdResult.Marker);

        var wrappedExistingResult = source.MapTo((CustomEqStructTarget?)existing);
        Assert.AreEqual(99, wrappedExistingResult.Value);
        Assert.AreEqual(777, wrappedExistingResult.InitOnlyTag);
        Assert.AreEqual(42, wrappedExistingResult.Marker);
    }

    [TestMethod]
    public void ConfigConverterPreservesAttributeDirectionConditionAndSourcePath()
    {
        var source = new MergedConfigAttrSource
        {
            Node = new() { RawNumber = 0 },
            ToOnlyValue = 5,
        };
        var target = new MergedConfigAttrTarget { Formatted = "keep", ToOnlyText = "keep-to" };

        source.MapTo(target);
        Assert.AreEqual("keep", target.Formatted);
        Assert.AreEqual("to:5", target.ToOnlyText);

        source.Node.RawNumber = 12;
        source.MapTo(target);
        Assert.AreEqual("num:12", target.Formatted);

        target.Formatted = "num:88";
        target.ToOnlyText = "to:99";
        source.MapFrom(target);
        Assert.AreEqual(88, source.Node.RawNumber);
        Assert.AreEqual(5, source.ToOnlyValue);
    }

    [TestMethod]
    public void StaticConfigConvertersAndIgnores_ExecuteWithoutConfigInstanceConstructor()
    {
        StaticOnlyMapperConfig.ConstructorCalls = 0;
        var source = new StaticConfigSource
        {
            Amount = 15,
            Pair = (3, 4),
            Secret = "hidden",
        };
        var target = new StaticConfigTarget { Secret = "untouched" };

        source.MapTo(target);

        Assert.AreEqual(0, StaticOnlyMapperConfig.ConstructorCalls);
        Assert.AreEqual("amt:15", target.AmountText);
        Assert.AreEqual(3, target.Left);
        Assert.AreEqual(4, target.Right);
        Assert.AreEqual("untouched", target.Secret);

        target.AmountText = "amt:27";
        target.Left = 8;
        target.Right = 9;
        source.MapFrom(target);

        Assert.AreEqual(0, StaticOnlyMapperConfig.ConstructorCalls);
        Assert.AreEqual(27, source.Amount);
        Assert.AreEqual((8, 9), source.Pair);
    }

    [TestMethod]
    public void StronglyTypedStructConverters_AvoidBoxingAllocations()
    {
        var source = new ZeroAllocStructSource
        {
            Amount = 10,
            Multiplier = 3,
            Bounds = (2, 9),
        };
        var target = new ZeroAllocStructTarget { Offset = 5 };

        // Warm up JIT before measuring thread allocations.
        var warmTarget = source.MapTo(target);
        source.MapFrom(warmTarget);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var mapped = source.MapTo(target);
        source.MapFrom(mapped);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.AreEqual(
            0L,
            allocated,
            $"Expected 0 bytes allocated for struct converter mapping, actual: {allocated}"
        );
        Assert.AreEqual(35, mapped.Computed);
        Assert.AreEqual(2, mapped.Min);
        Assert.AreEqual(9, mapped.Max);
    }

    [TestMethod]
    public void NestedAndJaggedCollections_MapRecursivelyInBothDirections()
    {
        var source = new NestedCollectionsSource
        {
            JaggedInts =
            [
                [1, 2],
                [3],
            ],
            ListOfArrays =
            [
                [new NestedElemSource { Code = 10 }],
                [],
            ],
            MatrixOfLists =
            [
                [new NestedElemSource { Code = 20 }, new NestedElemSource { Code = 21 }],
            ],
            GroupedLookup = new() { ["g1"] = [new NestedElemSource { Code = 30 }] },
            ImmutableNested = [ImmutableArray.Create(40, 41)],
        };

        var target = source.MapTo((NestedCollectionsTarget?)null);

        Assert.AreEqual(2, target.JaggedInts.Length);
        CollectionAssert.AreEqual(new[] { 1, 2 }, target.JaggedInts[0]);
        CollectionAssert.AreEqual(new[] { 3 }, target.JaggedInts[1]);
        Assert.AreNotSame(source.JaggedInts[0], target.JaggedInts[0]);

        Assert.AreEqual(10, target.ListOfArrays[0][0].Code);
        Assert.AreEqual(0, target.ListOfArrays[1].Length);
        Assert.AreEqual(21, target.MatrixOfLists[0][1].Code);
        Assert.AreEqual(30, target.GroupedLookup["g1"][0].Code);
        CollectionAssert.AreEqual(new[] { 40, 41 }, target.ImmutableNested[0].ToArray());

        target.JaggedInts =
        [
            [9],
        ];
        target.ListOfArrays =
        [
            [new NestedElemTarget { Code = 77 }],
        ];
        source.MapFrom(target);

        CollectionAssert.AreEqual(new[] { 9 }, source.JaggedInts[0]);
        Assert.AreEqual(77, source.ListOfArrays[0][0].Code);
    }

    [TestMethod]
    public void IdenticalDistinctEnums_MapScalarsNullablesAndCollectionsInBothDirections()
    {
        var source = new IdenticalEnumSource
        {
            Status = OrderStatusDomain.Shipped,
            OptionalStatus = null,
            Permissions = AccessFlagsDomain.Read | AccessFlagsDomain.Write,
            History = [OrderStatusDomain.Pending, OrderStatusDomain.Shipped],
        };

        var target = source.MapTo((IdenticalEnumTarget?)null);

        Assert.AreEqual(OrderStatusDto.Shipped, target.Status);
        Assert.IsNull(target.OptionalStatus);
        Assert.AreEqual(AccessFlagsDto.Read | AccessFlagsDto.Write, target.Permissions);
        CollectionAssert.AreEqual(
            new[] { OrderStatusDto.Pending, OrderStatusDto.Shipped },
            target.History
        );

        target.Status = OrderStatusDto.Cancelled;
        target.OptionalStatus = OrderStatusDto.Pending;
        source.MapFrom(target);

        Assert.AreEqual(OrderStatusDomain.Cancelled, source.Status);
        Assert.AreEqual(OrderStatusDomain.Pending, source.OptionalStatus);
    }

    [TestMethod]
    public void ExplicitNestedObjectMapping_PreservesExistingInstanceOrCreatesWhenNull()
    {
        var source = new NestedOrderSource
        {
            Id = 100,
            Shipping = new NestedAddressSource { City = "Shanghai", Zip = "200000" },
            Billing = null,
            ExternalTag = new ExternalNestedTagSource { Label = "VIP" },
        };

        var created = source.MapTo((NestedOrderTarget?)null);
        Assert.AreEqual(100, created.Id);
        Assert.AreEqual("Shanghai", created.Shipping.City);
        Assert.IsNull(created.Billing);
        Assert.AreEqual("VIP", created.ExternalTag.Label);

        var existingShipping = created.Shipping;
        existingShipping.UnmappedNote = "keep-note";
        source.Shipping.City = "Beijing";
        source.Billing = new NestedAddressSource { City = "Shenzhen", Zip = "518000" };

        source.MapTo(created);
        Assert.AreSame(existingShipping, created.Shipping);
        Assert.AreEqual("keep-note", created.Shipping.UnmappedNote);
        Assert.AreEqual("Beijing", created.Shipping.City);
        Assert.IsNotNull(created.Billing);
        Assert.AreEqual("Shenzhen", created.Billing!.City);

        created.Shipping.City = "Hangzhou";
        created.Billing = null;
        source.MapFrom(created);
        Assert.AreEqual("Hangzhou", source.Shipping.City);
        Assert.IsNull(source.Billing);
    }

    [TestMethod]
    public void QueryableProjection_BuildsExpressionTreeAndProjectsQueryable()
    {
        var expr = HKW_Mapper_Tests_ProjectionOrderSourceMapExtensions.MapToProjection;
        Assert.IsNotNull(expr);

        var data = new List<ProjectionOrderSource>
        {
            new()
            {
                Id = 1,
                Title = "Order-1",
                Status = OrderStatusDomain.Shipped,
                Customer = new ProjectionCustomerSource { Name = "Ada" },
                Shipping = new NestedAddressSource { City = "Tokyo", Zip = "100" },
                OptionalAddress = null,
                Lines =
                [
                    new ProjectionLineSource { Sku = "A1", Quantity = 2 },
                    new ProjectionLineSource { Sku = "B2", Quantity = 5 },
                ],
                ConditionalNote = null,
            },
            new()
            {
                Id = 2,
                Title = "Order-2",
                Status = OrderStatusDomain.Pending,
                Customer = new ProjectionCustomerSource { Name = "Grace" },
                Shipping = new NestedAddressSource { City = "Osaka", Zip = "530" },
                OptionalAddress = new NestedAddressSource { City = "Kyoto", Zip = "600" },
                Lines = [],
                ConditionalNote = "urgent",
            },
        }.AsQueryable();

        var results = data.ProjectTo().ToList();

        Assert.AreEqual(2, results.Count);
        Assert.AreEqual(1, results[0].Id);
        Assert.AreEqual("Order-1", results[0].OrderTitle);
        Assert.AreEqual(OrderStatusDto.Shipped, results[0].Status);
        Assert.AreEqual("Ada", results[0].CustomerName);
        Assert.AreEqual("Tokyo", results[0].Shipping.City);
        Assert.IsNull(results[0].OptionalAddress);
        Assert.AreEqual(2, results[0].Lines.Count);
        Assert.AreEqual("B2", results[0].Lines[1].Sku);
        Assert.IsNull(results[0].ConditionalNote);

        Assert.AreEqual("Kyoto", results[1].OptionalAddress!.City);
        Assert.AreEqual("urgent", results[1].ConditionalNote);

        var extResults = new List<ExternalProjectionSource>
        {
            new()
            {
                Code = 7,
                Label = "ext",
                Tag = new ExternalNestedTagSource { Label = "nested-ext" },
            },
        }
            .AsQueryable()
            .ProjectTo()
            .ToList();
        Assert.AreEqual(7, extResults[0].Code);
        Assert.AreEqual("ext", extResults[0].Label);
        Assert.AreEqual("nested-ext", extResults[0].Tag.Label);
        Assert.IsNotNull(V040ExternalMappings.ExternalProjectionSourceMapToProjection);
        Assert.IsNotNull(V040ExternalMappings.SameNameMapToProjection);
    }
}

[MapTarget(typeof(GuardedRequiredTarget), Direction = MapDirections.To)]
public sealed class GuardedRequiredSource
{
    public string Name { get; set; } = string.Empty;
    public int Count { get; set; }
}

public sealed class GuardedRequiredTarget
{
    private string _name = string.Empty;
    public int SetterCalls { get; private set; }

    public required string Name
    {
        get => _name;
        set
        {
            SetterCalls++;
            _name = value ?? throw new ArgumentNullException(nameof(value));
        }
    }

    public int Count { get; set; }
}

[MapTarget(typeof(CustomEqStructTarget), Direction = MapDirections.To)]
public sealed class CustomEqStructSource
{
    public int Value { get; set; }

    [MapProperty(typeof(CustomEqStructTarget), nameof(CustomEqStructTarget.InitOnlyTag))]
    public int Tag => Value;
}

public struct CustomEqStructTarget : IEquatable<CustomEqStructTarget>
{
    public int Id { get; set; }
    public int Value { get; set; }
    public int InitOnlyTag { get; init; }
    public int Marker;

    public readonly bool Equals(CustomEqStructTarget other) => Id == other.Id;

    public override readonly bool Equals(object? obj) =>
        obj is CustomEqStructTarget other && Equals(other);

    public override readonly int GetHashCode() => Id;
}

[MapTarget(typeof(MergedConfigAttrTarget), typeof(MergedConfigAttrMapperConfig))]
public sealed class MergedConfigAttrSource
{
    [MapProperty(
        typeof(MergedConfigAttrTarget),
        SourcePath = "Node.RawNumber",
        MapToCondition = MapMemberCondition.SourceIsNotDefault
    )]
    public MergedConfigNode Node { get; set; } = new();

    [MapProperty(typeof(MergedConfigAttrTarget), Direction = MapDirections.To)]
    public int ToOnlyValue { get; set; }
}

public sealed class MergedConfigNode
{
    public int RawNumber { get; set; }
}

public sealed class MergedConfigAttrTarget
{
    public string Formatted { get; set; } = string.Empty;
    public string ToOnlyText { get; set; } = string.Empty;
}

public sealed class MergedConfigAttrMapperConfig
    : MapperConfigBase<MergedConfigAttrSource, MergedConfigAttrTarget>
{
    public MergedConfigAttrMapperConfig(
        MergedConfigAttrSource source,
        MergedConfigAttrTarget target
    )
        : base(source, target) { }

    public static MapConfigMemberConverter<int, string> NodeConverter { get; } =
        new(
            nameof(MergedConfigAttrSource.Node),
            nameof(MergedConfigAttrTarget.Formatted),
            static (v, _) => $"num:{v}",
            static (s, _) => int.Parse(s["num:".Length..])
        );

    public static MapConfigMemberConverter<int, string> ToOnlyConverter { get; } =
        new(
            nameof(MergedConfigAttrSource.ToOnlyValue),
            nameof(MergedConfigAttrTarget.ToOnlyText),
            static (v, _) => $"to:{v}",
            static (s, _) => int.Parse(s["to:".Length..])
        );
}

[MapTarget(typeof(StaticConfigTarget), typeof(StaticOnlyMapperConfig))]
public sealed class StaticConfigSource
{
    public int Amount { get; set; }
    public (int A, int B) Pair { get; set; }
    public string Secret { get; set; } = string.Empty;
}

public sealed class StaticConfigTarget
{
    public string AmountText { get; set; } = string.Empty;
    public int Left { get; set; }
    public int Right { get; set; }
    public string Secret { get; set; } = string.Empty;
}

public sealed class StaticOnlyMapperConfig
    : MapperConfigBase<StaticConfigSource, StaticConfigTarget>
{
    public static int ConstructorCalls { get; set; }

    private StaticOnlyMapperConfig(StaticConfigSource source, StaticConfigTarget target)
        : base(source, target)
    {
        ConstructorCalls++;
    }

    public static string[] IgnoreProperties { get; } = [nameof(StaticConfigSource.Secret)];

    public static MapConfigMemberConverter<int, string> AmountConverter { get; } =
        new(
            nameof(StaticConfigSource.Amount),
            nameof(StaticConfigTarget.AmountText),
            static (v, _) => $"amt:{v}",
            static (s, _) => int.Parse(s["amt:".Length..])
        );

    public static MapConfigCompositeMemberConverter<
        (int A, int B),
        (int Left, int Right)
    > PairConverter { get; } =
        new(
            nameof(StaticConfigSource.Pair),
            [nameof(StaticConfigTarget.Left), nameof(StaticConfigTarget.Right)],
            static (v, _) => (v.A, v.B),
            static (v, _) => (v.Left, v.Right)
        );
}

[MapTarget(typeof(ZeroAllocStructTarget), typeof(ZeroAllocStructConfig))]
public struct ZeroAllocStructSource
{
    [MapProperty(
        typeof(ZeroAllocStructTarget),
        nameof(ZeroAllocStructTarget.Computed),
        typeof(TypedZeroAllocStructConverter)
    )]
    public int Amount { get; set; }

    [MapIgnoreProperty]
    public int Multiplier { get; set; }

    public (int Min, int Max) Bounds { get; set; }
}

public struct ZeroAllocStructTarget
{
    public int Computed { get; set; }
    public int Offset { get; set; }
    public int Min { get; set; }
    public int Max { get; set; }
}

public sealed class TypedZeroAllocStructConverter
    : IMapConverter<ZeroAllocStructSource, ZeroAllocStructTarget, int, int>
{
    public int Convert(
        int value,
        MapConvertArgs<ZeroAllocStructSource, ZeroAllocStructTarget> args
    ) => (value * args.Source.Multiplier) + args.Target.Offset;

    public int ConvertBack(
        int value,
        MapConvertArgs<ZeroAllocStructSource, ZeroAllocStructTarget> args
    ) => (value - args.Target.Offset) / args.Source.Multiplier;
}

public sealed class ZeroAllocStructConfig
    : MapperConfigBase<ZeroAllocStructSource, ZeroAllocStructTarget>
{
    private ZeroAllocStructConfig(ZeroAllocStructSource s, ZeroAllocStructTarget t)
        : base(s, t) { }

    public static MapConfigCompositeMemberConverter<
        ZeroAllocStructSource,
        ZeroAllocStructTarget,
        (int Min, int Max),
        (int Min, int Max)
    > BoundsConverter { get; } =
        new(
            nameof(ZeroAllocStructSource.Bounds),
            [nameof(ZeroAllocStructTarget.Min), nameof(ZeroAllocStructTarget.Max)],
            static (v, _) => (v.Min, v.Max),
            static (v, _) => (v.Min, v.Max)
        );
}

[MapTarget(typeof(NestedElemTarget))]
public sealed class NestedElemSource
{
    public int Code { get; set; }
}

public sealed class NestedElemTarget
{
    public int Code { get; set; }
}

[MapTarget(typeof(NestedCollectionsTarget))]
public sealed class NestedCollectionsSource
{
    public int[][] JaggedInts { get; set; } = [];
    public List<NestedElemSource[]> ListOfArrays { get; set; } = [];
    public List<List<NestedElemSource>> MatrixOfLists { get; set; } = [];
    public Dictionary<string, List<NestedElemSource>> GroupedLookup { get; set; } = [];
    public ImmutableArray<ImmutableArray<int>> ImmutableNested { get; set; } = [];
}

public sealed class NestedCollectionsTarget
{
    public int[][] JaggedInts { get; set; } = [];
    public List<NestedElemTarget[]> ListOfArrays { get; set; } = [];
    public List<List<NestedElemTarget>> MatrixOfLists { get; set; } = [];
    public Dictionary<string, List<NestedElemTarget>> GroupedLookup { get; set; } = [];
    public List<ImmutableList<int>> ImmutableNested { get; set; } = [];
}

public enum OrderStatusDomain
{
    Pending = 0,
    Shipped = 1,
    Cancelled = 2,
}

public enum OrderStatusDto
{
    Pending = 0,
    Shipped = 1,
    Cancelled = 2,
}

[Flags]
public enum AccessFlagsDomain : byte
{
    None = 0,
    Read = 1,
    Write = 2,
}

[Flags]
public enum AccessFlagsDto : byte
{
    None = 0,
    Read = 1,
    Write = 2,
}

[MapTarget(typeof(IdenticalEnumTarget))]
public sealed class IdenticalEnumSource
{
    public OrderStatusDomain Status { get; set; }
    public OrderStatusDomain? OptionalStatus { get; set; }
    public AccessFlagsDomain Permissions { get; set; }
    public List<OrderStatusDomain> History { get; set; } = [];
}

public sealed class IdenticalEnumTarget
{
    public OrderStatusDto Status { get; set; }
    public OrderStatusDto? OptionalStatus { get; set; }
    public AccessFlagsDto Permissions { get; set; }
    public List<OrderStatusDto> History { get; set; } = [];
}

[MapTarget(typeof(NestedAddressTarget))]
public sealed class NestedAddressSource
{
    public string City { get; set; } = string.Empty;
    public string Zip { get; set; } = string.Empty;
}

public sealed class NestedAddressTarget
{
    public string City { get; set; } = string.Empty;
    public string Zip { get; set; } = string.Empty;
    public string UnmappedNote { get; set; } = string.Empty;
}

public sealed class ExternalNestedTagSource
{
    public string Label { get; set; } = string.Empty;
}

public sealed class ExternalNestedTagTarget
{
    public string Label { get; set; } = string.Empty;
}

public sealed class ExternalProjectionSource
{
    public int Code { get; set; }
    public string Label { get; set; } = string.Empty;

    [MapProperty(typeof(ExternalProjectionTarget), MapType = MapPropertyType.Nested)]
    public ExternalNestedTagSource Tag { get; set; } = new();
}

public sealed class ExternalProjectionTarget
{
    public int Code { get; set; }
    public string Label { get; set; } = string.Empty;
    public ExternalNestedTagTarget Tag { get; set; } = new();
}

[MapSource(typeof(ExternalNestedTagSource), typeof(ExternalNestedTagTarget))]
[MapSource(
    typeof(ExternalProjectionSource),
    typeof(ExternalProjectionTarget),
    Direction = MapDirections.To,
    GenerateProjection = true
)]
[MapSource(
    typeof(CollisionBoxA.SameName),
    typeof(CollisionBoxA.SameNameDto),
    Direction = MapDirections.To,
    GenerateProjection = true
)]
[MapSource(
    typeof(CollisionBoxB.SameName),
    typeof(CollisionBoxB.SameNameDto),
    Direction = MapDirections.To,
    GenerateProjection = true
)]
public static partial class V040ExternalMappings;

public static class CollisionBoxA
{
    public sealed class SameName
    {
        public int Id { get; set; }
    }

    public sealed class SameNameDto
    {
        public int Id { get; set; }
    }
}

public static class CollisionBoxB
{
    public sealed class SameName
    {
        public int Id { get; set; }
    }

    public sealed class SameNameDto
    {
        public int Id { get; set; }
    }
}

[MapTarget(typeof(NestedOrderTarget))]
public sealed class NestedOrderSource
{
    public int Id { get; set; }

    [MapProperty(typeof(NestedOrderTarget), MapType = MapPropertyType.Nested)]
    public NestedAddressSource Shipping { get; set; } = new();

    [MapProperty(typeof(NestedOrderTarget), MapType = MapPropertyType.Nested)]
    public NestedAddressSource? Billing { get; set; }

    [MapProperty(typeof(NestedOrderTarget), MapType = MapPropertyType.Nested)]
    public ExternalNestedTagSource ExternalTag { get; set; } = new();
}

public sealed class NestedOrderTarget
{
    public int Id { get; set; }
    public NestedAddressTarget Shipping { get; set; } = new();
    public NestedAddressTarget? Billing { get; set; }
    public ExternalNestedTagTarget ExternalTag { get; set; } = new();
}

public sealed class ProjectionCustomerSource
{
    public string Name { get; set; } = string.Empty;
}

[MapTarget(typeof(ProjectionLineTarget), Direction = MapDirections.To)]
public sealed class ProjectionLineSource
{
    public string Sku { get; set; } = string.Empty;
    public int Quantity { get; set; }
}

public sealed class ProjectionLineTarget
{
    public string Sku { get; set; } = string.Empty;
    public int Quantity { get; set; }
}

[MapTarget(typeof(ProjectionOrderTarget), Direction = MapDirections.To, GenerateProjection = true)]
public sealed class ProjectionOrderSource
{
    public int Id { get; set; }

    [MapProperty(typeof(ProjectionOrderTarget), nameof(ProjectionOrderTarget.OrderTitle))]
    public string Title { get; set; } = string.Empty;

    public OrderStatusDomain Status { get; set; }

    [MapProperty(
        typeof(ProjectionOrderTarget),
        nameof(ProjectionOrderTarget.CustomerName),
        SourcePath = "Customer.Name"
    )]
    public ProjectionCustomerSource Customer { get; set; } = new();

    [MapProperty(typeof(ProjectionOrderTarget), MapType = MapPropertyType.Nested)]
    public NestedAddressSource Shipping { get; set; } = new();

    [MapProperty(typeof(ProjectionOrderTarget), MapType = MapPropertyType.Nested)]
    public NestedAddressSource? OptionalAddress { get; set; }

    public List<ProjectionLineSource> Lines { get; set; } = [];

    [MapProperty(
        typeof(ProjectionOrderTarget),
        MapToCondition = MapMemberCondition.SourceIsNotDefault
    )]
    public string? ConditionalNote { get; set; }
}

public sealed class ProjectionOrderTarget
{
    public int Id { get; set; }
    public required string OrderTitle { get; init; }
    public OrderStatusDto Status { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public NestedAddressTarget Shipping { get; set; } = new();
    public NestedAddressTarget? OptionalAddress { get; set; }
    public List<ProjectionLineTarget> Lines { get; set; } = [];
    public string? ConditionalNote { get; set; }
}
