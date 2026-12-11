using FusionMapper.Testing;

namespace FusionMapper.Tests;

public class TryMapTests
{
    [Test]
    public async Task TryMap_Success_Maps_Values()
    {
        var source = new SimpleSource { Name = "Test", Value = 42 };

        var result = source.TryMap().To<SimpleTarget>();

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.Error).IsNull();
        await Assert.That(result.Value!.Name).IsEqualTo("Test");
        await Assert.That(result.Value.Value).IsEqualTo(42);
    }

    [Test]
    public async Task TryMap_Null_Source_Returns_Success_With_Default()
    {
        SimpleSource? source = null;

        var result = source.TryMap().To<SimpleTarget?>();

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.Value).IsNull();
    }

    [Test]
    public async Task TryMap_Constructor_Throws_Returns_Failure_With_Original_Exception()
    {
        var source = new ValidatedSource { Name = "" };

        var result = source.TryMap().To<ValidatedTarget>();

        await Assert.That(result.IsSuccess).IsFalse();
        await Assert.That(result.Value).IsNull();
        await Assert.That(result.Error!.Code).IsEqualTo("mapping.failed");
        await Assert.That(result.Error.PropertyPath).IsEqualTo("(root)");
        await Assert.That(result.Error.Exception).IsTypeOf<ArgumentException>();
    }

    [Test]
    public async Task TryMap_Enum_Parse_Failure_Returns_Rejected()
    {
        var source = new EnumValueSource { Color = "NotAColor" };

        var result = source.TryMap().To<EnumValueTarget>();

        await Assert.That(result.IsSuccess).IsFalse();
        await Assert.That(result.Error!.Code).IsEqualTo("mapping.rejected");
        await Assert.That(result.Error.Exception).IsTypeOf<MappingException>();
    }

    [Test]
    public async Task TryMap_Nullable_To_NonNullable_Null_Returns_Failure()
    {
        var source = new NullableValueSource { Value = null };

        var result = source.TryMap().To<NonNullableValueTarget>();

        await Assert.That(result.IsSuccess).IsFalse();
        await Assert.That(result.Error!.Code).IsEqualTo("mapping.failed");
        await Assert.That(result.Error.Exception).IsTypeOf<InvalidOperationException>();
    }

    [Test]
    public async Task TryMap_Flat_Allocates_Only_Destination()
    {
        var source = new SimpleSource { Name = "Test", Value = 42 };

        var mapped = AllocationGate.MeasureBytes(() => source.TryMap().To<SimpleTarget>().Value, 1000);
        var handWritten = AllocationGate.MeasureBytes(
            () => new SimpleTarget { Name = source.Name, Value = source.Value }, 1000);

        await Assert.That(handWritten).IsGreaterThan(0L);
        await Assert.That(mapped).IsEqualTo(handWritten);
    }

#if FUSION_MAPPER_SOURCE_GENERATOR
    [Test]
    public async Task TryMap_Collection_Element_Failure_Has_Element_Path()
    {
        var source = new List<EnumItemSource>
        {
            new() { Color = "Red" },
            new() { Color = "NotAColor" },
        };

        var result = source.TryMap().To<List<EnumItemTarget>>();

        await Assert.That(result.IsSuccess).IsFalse();
        await Assert.That(result.Error!.PropertyPath).IsEqualTo("[1].Color");
        await Assert.That(result.Error.Code).IsEqualTo("mapping.rejected");
    }

    [Test]
    public async Task TryMap_Nested_Collection_Element_Failure_Has_Full_Path()
    {
        var source = new EnumOrderSource
        {
            Items =
            [
                new EnumItemSource { Color = "Red" },
                new EnumItemSource { Color = "NotAColor" },
            ],
        };

        var result = source.TryMap().To<EnumOrderTarget>();

        await Assert.That(result.IsSuccess).IsFalse();
        await Assert.That(result.Error!.PropertyPath).IsEqualTo("Items[1].Color");
    }
#else
    [Test]
    public async Task Rewrite_TryMap_Inside_Expression_Throws()
    {
        var source = new[] { new SimpleSource() }.AsQueryable();

        var query = source.Select(x => x.TryMap().To<SimpleTarget>().Value!);

        await Assert.That(() => ExpressionRewriter.Rewrite(query).ToList())
            .Throws<MappingException>();
    }
#endif

    public enum TryColor
    {
        Red,
        Green,
    }

    public class ValidatedSource
    {
        public string Name { get; set; } = string.Empty;
    }

    public class ValidatedTarget
    {
        public ValidatedTarget(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                throw new ArgumentException("Name is required.", nameof(name));
            }

            Name = name;
        }

        public string Name { get; }
    }

    public class EnumValueSource
    {
        public string Color { get; set; } = string.Empty;
    }

    public class EnumValueTarget
    {
        public TryColor Color { get; set; }
    }

    public class NullableValueSource
    {
        public int? Value { get; set; }
    }

    public class NonNullableValueTarget
    {
        public int Value { get; set; }
    }

    public class EnumItemSource
    {
        public string Color { get; set; } = string.Empty;
    }

    public class EnumItemTarget
    {
        public TryColor Color { get; set; }
    }

    public class EnumOrderSource
    {
        public List<EnumItemSource> Items { get; set; } = [];
    }

    public class EnumOrderTarget
    {
        public List<EnumItemTarget> Items { get; set; } = [];
    }
}
