using FusionMapper.Testing;

namespace FusionMapper.Tests;

// Full PropertyPath composition across the whole TryMap graph. These tests run in both
// interceptor and runtime-fallback modes: identical expectations are the parity contract.
public class PropertyPathTests
{
    // Разовые расходы (кеш делегата статической лямбды, tiered JIT), которые warmup не всегда
    // поглощает полностью; лечь они могут на любую из двух сторон, поэтому допуск симметричный.
    // Константа не зависит от числа итераций, поэтому не может скрыть per-call регрессию: даже
    // один лишний объект на вызов дал бы десятки килобайт на 1000 итераций.
    private const long OneTimeInitSlack = 1024;

    [Test]
    public async Task Nested_Object_Chain_Has_Dotted_Path()
    {
        var source = new PathOrder
        {
            Customer = new PathCustomer
            {
                Address = new PathAddress { City = "NotACity" },
            },
        };

        var result = source.TryMap().To<PathOrderDto>();

        await Assert.That(result.IsSuccess).IsFalse();
        await Assert.That(result.Error!.PropertyPath).IsEqualTo("Customer.Address.City");
        await Assert.That(result.Error.Code).IsEqualTo("mapping.rejected");
    }

    [Test]
    public async Task Dictionary_Value_Member_Has_Keyed_Path()
    {
        var source = new PathDictionarySource
        {
            Items = new Dictionary<string, PathAddress>
            {
                ["ok"] = new PathAddress { City = "Paris" },
                ["bad"] = new PathAddress { City = "NotACity" },
            },
        };

        var result = source.TryMap().To<PathDictionaryTarget>();

        await Assert.That(result.IsSuccess).IsFalse();
        await Assert.That(result.Error!.PropertyPath).IsEqualTo("Items[bad].City");
    }

    [Test]
    public async Task Unknown_Size_Source_To_List_Has_Indexed_Path()
    {
        var source = new PathIteratorSource
        {
            Items = Iterate(
                new PathAddress { City = "Paris" },
                new PathAddress { City = "NotACity" }),
        };

        var result = source.TryMap().To<PathListTarget>();

        await Assert.That(result.IsSuccess).IsFalse();
        await Assert.That(result.Error!.PropertyPath).IsEqualTo("Items[1].City");
    }

    [Test]
    public async Task Unknown_Size_Source_To_Array_Has_Indexed_Path()
    {
        var source = new PathIteratorSource
        {
            Items = Iterate(
                new PathAddress { City = "Paris" },
                new PathAddress { City = "NotACity" }),
        };

        var result = source.TryMap().To<PathArrayTarget>();

        await Assert.That(result.IsSuccess).IsFalse();
        await Assert.That(result.Error!.PropertyPath).IsEqualTo("Items[1].City");
    }

    [Test]
    public async Task Array_Member_Has_Indexed_Path()
    {
        var source = new PathArraySource
        {
            Items =
            [
                new PathAddress { City = "Paris" },
                new PathAddress { City = "NotACity" },
            ],
        };

        var result = source.TryMap().To<PathArrayMemberTarget>();

        await Assert.That(result.IsSuccess).IsFalse();
        await Assert.That(result.Error!.PropertyPath).IsEqualTo("Items[1].City");
    }

    [Test]
    public async Task Nested_Collections_Has_Chained_Indexes()
    {
        var source = new List<List<PathAddress>>
        {
            new()
            {
                new PathAddress { City = "Paris" },
                new PathAddress { City = "NotACity" },
            },
        };

        var result = source.TryMap().To<List<List<PathAddressDto>>>();

        await Assert.That(result.IsSuccess).IsFalse();
        await Assert.That(result.Error!.PropertyPath).IsEqualTo("[0][1].City");
    }

    [Test]
    public async Task Nested_Arrays_Has_Chained_Indexes()
    {
        var source = new PathNestedArraySource
        {
            Items = [[new PathAddress { City = "Paris" }, new PathAddress { City = "NotACity" }]],
        };

        var result = source.TryMap().To<PathNestedArrayTarget>();

        await Assert.That(result.IsSuccess).IsFalse();
        await Assert.That(result.Error!.PropertyPath).IsEqualTo("Items[0][1].City");
    }

    [Test]
    public async Task Nested_Arrays_Map_Still_Works()
    {
        var source = new PathNestedArraySource
        {
            Items = [[new PathAddress { City = "Paris" }, new PathAddress { City = "London" }]],
        };

        var result = source.Map().To<PathNestedArrayTarget>();

        await Assert.That(result.Items[0][1].City).IsEqualTo(PathCity.London);
    }

    [Test]
    public async Task Record_Constructor_Parameter_Has_Path()
    {
        var source = new PathAddress { City = "NotACity" };

        var result = source.TryMap().To<PathRecordTarget>();

        await Assert.That(result.IsSuccess).IsFalse();
        await Assert.That(result.Error!.PropertyPath).IsEqualTo("City");
    }

    [Test]
    public async Task Null_Guard_Keeps_Original_Exception_And_Gains_Path()
    {
        var source = new PathNullableSource { Value = null };

        var result = source.TryMap().To<PathNonNullableTarget>();

        await Assert.That(result.IsSuccess).IsFalse();
        await Assert.That(result.Error!.PropertyPath).IsEqualTo("Value");
        await Assert.That(result.Error.Code).IsEqualTo("mapping.failed");
        await Assert.That(result.Error.Exception).IsTypeOf<InvalidOperationException>();
    }

    [Test]
    public async Task Nested_Constructor_Validation_Has_Member_Path()
    {
        var source = new PathValidatedSource { Child = new PathValidatedChild { Name = string.Empty } };

        var result = source.TryMap().To<PathValidatedTarget>();

        await Assert.That(result.IsSuccess).IsFalse();
        await Assert.That(result.Error!.PropertyPath).IsEqualTo("Child");
        await Assert.That(result.Error.Code).IsEqualTo("mapping.failed");
        await Assert.That(result.Error.Exception).IsTypeOf<ArgumentException>();
    }

    [Test]
    public async Task Nested_User_Conversion_Failure_Has_Member_Path()
    {
        var source = new PathConversionSource
        {
            Item = new UserConversionTests.ConvRaw { Code = "not-a-number" },
        };

        var result = source.TryMap().To<PathConversionTarget>();

        await Assert.That(result.IsSuccess).IsFalse();
        await Assert.That(result.Error!.PropertyPath).IsEqualTo("Item");
        await Assert.That(result.Error.Code).IsEqualTo("mapping.failed");
        await Assert.That(result.Error.Exception).IsTypeOf<FormatException>();
    }

    [Test]
    public async Task Root_Constructor_Validation_Stays_At_Root()
    {
        var source = new PathValidatedChild { Name = string.Empty };

        var result = source.TryMap().To<PathValidatedChildTarget>();

        await Assert.That(result.IsSuccess).IsFalse();
        await Assert.That(result.Error!.PropertyPath).IsEqualTo("(root)");
        await Assert.That(result.Error.Code).IsEqualTo("mapping.failed");
    }

    [Test]
    public async Task Success_Path_Is_Unaffected()
    {
        var source = new PathOrder
        {
            Customer = new PathCustomer
            {
                Address = new PathAddress { City = "Paris" },
            },
        };

        var result = source.TryMap().To<PathOrderDto>();

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.Value!.Customer.Address.City).IsEqualTo(PathCity.Paris);
    }

    // Path attribution must stay allocation-free on the success path: static IIFE delegates are
    // cached by the compiler, try/catch costs nothing, and the pooled buffer is reused.
    [Test]
    public async Task TryMap_Paths_Add_No_Allocations_For_Nested_Objects()
    {
        var source = new PathOrder
        {
            Customer = new PathCustomer { Address = new PathAddress { City = "Paris" } },
        };

        var mapped = AllocationGate.MeasureBytes(() => source.Map().To<PathOrderDto>(), 1000);
        var tryMapped = AllocationGate.MeasureBytes(() => source.TryMap().To<PathOrderDto>().Value, 1000);

        await Assert.That(mapped).IsGreaterThan(0L);
        await Assert.That(Math.Abs(tryMapped - mapped)).IsLessThanOrEqualTo(OneTimeInitSlack);
    }

    [Test]
    public async Task TryMap_Paths_Add_No_Allocations_For_Sized_Arrays()
    {
        var source = new PathArraySource
        {
            Items = [.. Enumerable.Range(0, 100).Select(_ => new PathAddress { City = "Paris" })],
        };

        var mapped = AllocationGate.MeasureBytes(() => source.Map().To<PathArrayMemberTarget>(), 1000);
        var tryMapped = AllocationGate.MeasureBytes(() => source.TryMap().To<PathArrayMemberTarget>().Value, 1000);

        await Assert.That(mapped).IsGreaterThan(0L);
        await Assert.That(Math.Abs(tryMapped - mapped)).IsLessThanOrEqualTo(OneTimeInitSlack);
    }

    [Test]
    public async Task TryMap_Paths_Add_No_Allocations_For_Dictionaries()
    {
        var source = new PathDictionarySource
        {
            Items = Enumerable.Range(0, 100).ToDictionary(
                i => i.ToString(System.Globalization.CultureInfo.InvariantCulture),
                _ => new PathAddress { City = "Paris" }),
        };

        var mapped = AllocationGate.MeasureBytes(() => source.Map().To<PathDictionaryTarget>(), 1000);
        var tryMapped = AllocationGate.MeasureBytes(() => source.TryMap().To<PathDictionaryTarget>().Value, 1000);

        await Assert.That(mapped).IsGreaterThan(0L);
        await Assert.That(Math.Abs(tryMapped - mapped)).IsLessThanOrEqualTo(OneTimeInitSlack);
    }

    [Test]
    public async Task TryMap_Paths_Do_Not_Exceed_Map_Allocations_For_Unknown_Size()
    {
        // The Map path keeps the measured-fast LINQ ToArray; TryMap uses a pooled buffer to gain
        // [i] paths. The pool is reused, so TryMap must not allocate more than Map.
        var items = new[] { new PathAddress { City = "Paris" }, new PathAddress { City = "London" } };

        var mapped = AllocationGate.MeasureBytes(
            () => new PathIteratorSource { Items = Iterate(items) }.Map().To<PathArrayTarget>(), 1000);
        var tryMapped = AllocationGate.MeasureBytes(
            () => new PathIteratorSource { Items = Iterate(items) }.TryMap().To<PathArrayTarget>().Value, 1000);

        await Assert.That(mapped).IsGreaterThan(0L);
        await Assert.That(tryMapped - mapped).IsLessThanOrEqualTo(OneTimeInitSlack);
    }

    private static IEnumerable<PathAddress> Iterate(params PathAddress[] items)
    {
        foreach (var item in items)
        {
            yield return item;
        }
    }

    public enum PathCity
    {
        Paris,
        London,
    }

    public class PathAddress
    {
        public string City { get; set; } = string.Empty;
    }

    public class PathAddressDto
    {
        public PathCity City { get; set; }
    }

    public class PathCustomer
    {
        public PathAddress Address { get; set; } = new();
    }

    public class PathCustomerDto
    {
        public PathAddressDto Address { get; set; } = new();
    }

    public class PathOrder
    {
        public PathCustomer Customer { get; set; } = new();
    }

    public class PathOrderDto
    {
        public PathCustomerDto Customer { get; set; } = new();
    }

    public class PathDictionarySource
    {
        public Dictionary<string, PathAddress> Items { get; set; } = [];
    }

    public class PathDictionaryTarget
    {
        public Dictionary<string, PathAddressDto> Items { get; set; } = [];
    }

    public class PathIteratorSource
    {
        public IEnumerable<PathAddress> Items { get; set; } = [];
    }

    public class PathListTarget
    {
        public List<PathAddressDto> Items { get; set; } = [];
    }

    public class PathArrayTarget
    {
        public PathAddressDto[] Items { get; set; } = [];
    }

    public class PathArraySource
    {
        public PathAddress[] Items { get; set; } = [];
    }

    public class PathArrayMemberTarget
    {
        public PathAddressDto[] Items { get; set; } = [];
    }

    public class PathNestedArraySource
    {
        public PathAddress[][] Items { get; set; } = [];
    }

    public class PathNestedArrayTarget
    {
        public PathAddressDto[][] Items { get; set; } = [];
    }

    public record PathRecordTarget(PathCity City);

    public class PathNullableSource
    {
        public int? Value { get; set; }
    }

    public class PathNonNullableTarget
    {
        public int Value { get; set; }
    }

    public class PathValidatedChild
    {
        public string Name { get; set; } = string.Empty;
    }

    public class PathValidatedChildTarget
    {
        public PathValidatedChildTarget(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                throw new ArgumentException("Name is required.", nameof(name));
            }

            Name = name;
        }

        public string Name { get; }
    }

    public class PathValidatedSource
    {
        public PathValidatedChild Child { get; set; } = new();
    }

    public class PathValidatedTarget
    {
        public PathValidatedChildTarget Child { get; set; } = null!;
    }

    internal class PathConversionSource
    {
        public UserConversionTests.ConvRaw Item { get; set; } = new();
    }

    internal class PathConversionTarget
    {
        public UserConversionTests.ConvParsed Item { get; set; } = new();
    }
}
