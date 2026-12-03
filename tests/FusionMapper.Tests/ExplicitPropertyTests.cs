namespace FusionMapper.Tests;

public class ExplicitPropertyTests
{
    [Test]
    public async Task Explicit_Path_Renames_Member()
    {
        var source = new PropSource { FullName = "Alice", Value = 1 };

        var result = source.Map().To<PropRenamedTarget>();

        await Assert.That(result.Name).IsEqualTo("Alice");
        await Assert.That(result.Value).IsEqualTo(1);
    }

    [Test]
    public async Task Explicit_Path_Beats_Name_Convention()
    {
        var source = new PropAmbiguousSource { Name = "convention", FullName = "explicit" };

        var result = source.Map().To<PropRenamedTarget>();

        await Assert.That(result.Name).IsEqualTo("explicit");
    }

    [Test]
    public async Task Explicit_Nested_Path_Flattens()
    {
        var source = new PropOrder
        {
            Customer = new PropCustomer
            {
                Address = new PropAddress { City = "Paris" },
            },
        };

        var result = source.Map().To<PropFlatTarget>();

        await Assert.That(result.City).IsEqualTo("Paris");
    }

    [Test]
    public async Task Explicit_Nested_Path_Null_Intermediate_Gives_Default()
    {
        var source = new PropOrder { Customer = null };

        var result = source.Map().To<PropFlatTarget>();

        await Assert.That(result.City).IsNull();
    }

    [Test]
    public async Task Explicit_Path_Applies_To_Record_Constructor()
    {
        var source = new PropSource { FullName = "Bob", Value = 2 };

        var result = source.Map().To<PropRecordTarget>();

        await Assert.That(result.Name).IsEqualTo("Bob");
        await Assert.That(result.Value).IsEqualTo(2);
    }

    [Test]
    public async Task Explicit_Path_Combines_With_User_Conversion()
    {
        var source = new PropConversionSource { Payload = new UserConversionTests.ConvRaw { Code = "9" } };

        var result = source.Map().To<PropConversionTarget>();

        await Assert.That(result.Number.Code).IsEqualTo(9);
    }

    [Test]
    public async Task Explicit_Path_With_Ignore_Leaves_Member_Unmapped()
    {
        var source = new PropSource { FullName = "Alice", Value = 3 };

        var result = source.Map().To<PropIgnoredBadPathTarget>();

        await Assert.That(result.Value).IsEqualTo(3);
        await Assert.That(result.Ignored).IsNull();
    }

    // Прямой вызов статического API без fluent-вызовов: работает рантайм-фолбэк.
    [Test]
    public async Task Runtime_Fallback_Honors_Explicit_Path()
    {
        var source = new PropRuntimeSource { FullName = "Carol" };

        var result = FusionMapper<PropRuntimeSource, PropRuntimeTarget>.Map(source);

        await Assert.That(result.Name).IsEqualTo("Carol");
    }

    internal class PropSource
    {
        public string FullName { get; set; } = string.Empty;
        public int Value { get; set; }
    }

    internal class PropAmbiguousSource
    {
        public string Name { get; set; } = string.Empty;
        public string FullName { get; set; } = string.Empty;
        public int Value { get; set; }
    }

    internal class PropRenamedTarget
    {
        [FusionMapperProperty("FullName")]
        public string Name { get; set; } = string.Empty;

        public int Value { get; set; }
    }

    internal record PropRecordTarget([property: FusionMapperProperty("FullName")] string Name, int Value);

    internal class PropOrder
    {
        public PropCustomer? Customer { get; set; }
    }

    internal class PropCustomer
    {
        public PropAddress? Address { get; set; }
    }

    internal class PropAddress
    {
        public string City { get; set; } = string.Empty;
    }

    internal class PropFlatTarget
    {
        [FusionMapperProperty("Customer.Address.City")]
        public string? City { get; set; }
    }

    internal class PropConversionSource
    {
        public UserConversionTests.ConvRaw Payload { get; set; } = new();
    }

    internal class PropConversionTarget
    {
        [FusionMapperProperty("Payload")]
        public UserConversionTests.ConvParsed Number { get; set; } = new();
    }

    internal class PropIgnoredBadPathTarget
    {
        public int Value { get; set; }

        [FusionMapperIgnore]
        [FusionMapperProperty("DoesNotExist")]
        public string? Ignored { get; set; }
    }

    internal class PropRuntimeSource
    {
        public string FullName { get; set; } = string.Empty;
    }

    internal class PropRuntimeTarget
    {
        [FusionMapperProperty("FullName")]
        public string Name { get; set; } = string.Empty;
    }
}
