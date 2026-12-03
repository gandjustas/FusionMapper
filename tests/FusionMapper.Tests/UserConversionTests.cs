using System.Globalization;

namespace FusionMapper.Tests;

public class UserConversionTests
{
    [Test]
    public async Task Conversion_Overrides_Conventions()
    {
        var source = new ConvRaw { Code = "42" };

        var result = source.Map().To<ConvParsed>();

        await Assert.That(result.Code).IsEqualTo(42);
    }

    [Test]
    public async Task Conversion_Applies_To_Members()
    {
        var source = new ConvHolderSource { Item = new ConvRaw { Code = "7" } };

        var result = source.Map().To<ConvHolderTarget>();

        await Assert.That(result.Item.Code).IsEqualTo(7);
    }

    [Test]
    public async Task Conversion_Applies_To_Collection_Elements()
    {
        var source = new List<ConvRaw> { new() { Code = "1" }, new() { Code = "2" } };

        var result = source.Map().To<List<ConvParsed>>();

        await Assert.That(result.Count).IsEqualTo(2);
        await Assert.That(result[0].Code).IsEqualTo(1);
        await Assert.That(result[1].Code).IsEqualTo(2);
    }

    [Test]
    public async Task Conversion_Breaks_Recursive_Graph()
    {
        var source = new ConvA
        {
            Name = "a",
            B = new ConvB { Name = "b", A = null },
        };

        var result = source.Map().To<ConvADto>();

        await Assert.That(result.Name).IsEqualTo("a");
        await Assert.That(result.B!.Name).IsEqualTo("b");
        await Assert.That(result.B.A).IsNull();
    }

    [Test]
    public async Task Conversion_Same_Type_Produces_Copy()
    {
        var source = new ConvSame { Value = 5 };

        var result = source.Map().To<ConvSame>();

        await Assert.That(result.Value).IsEqualTo(5);
        await Assert.That(result).IsNotSameReferenceAs(source);
    }

    [Test]
    public async Task Conversion_Null_Source_Returns_Default()
    {
        ConvRaw? source = null;

        var result = source.Map().To<ConvParsed>();

        await Assert.That(result).IsNull();
    }

    [Test]
    public async Task TryMap_Conversion_Failure_Returns_Failure()
    {
        var source = new ConvRaw { Code = "not-a-number" };

        var result = source.TryMap().To<ConvParsed>();

        await Assert.That(result.IsSuccess).IsFalse();
        await Assert.That(result.Error!.Code).IsEqualTo("mapping.failed");
        await Assert.That(result.Error.Exception).IsTypeOf<FormatException>();
    }

    [Test]
    public async Task TryMap_Conversion_Failure_In_Collection_Has_Indexed_Path()
    {
        var source = new List<ConvRaw> { new() { Code = "1" }, new() { Code = "bad" } };

        var result = source.TryMap().To<List<ConvParsed>>();

        await Assert.That(result.IsSuccess).IsFalse();
        await Assert.That(result.Error!.PropertyPath).IsEqualTo("[1]");
    }

    // Прямой вызов статического API: пара нигде не используется через fluent-вызовы,
    // поэтому генератор её не регистрирует и работает рантайм-фолбэк.
    [Test]
    public async Task Runtime_Fallback_Finds_User_Conversion()
    {
        var source = new ConvRuntimeSource { Code = "13" };

        var result = FusionMapper<ConvRuntimeSource, ConvRuntimeTarget>.Map(source);

        await Assert.That(result.Code).IsEqualTo(13);
    }

    internal class ConvRaw
    {
        public string Code { get; set; } = string.Empty;
    }

    internal class ConvParsed
    {
        public int Code { get; set; }
    }

    internal class ConvHolderSource
    {
        public ConvRaw Item { get; set; } = new();
    }

    internal class ConvHolderTarget
    {
        public ConvParsed Item { get; set; } = new();
    }

    internal class ConvA
    {
        public string Name { get; set; } = string.Empty;
        public ConvB? B { get; set; }
    }

    internal class ConvB
    {
        public string Name { get; set; } = string.Empty;
        public ConvA? A { get; set; }
    }

    internal class ConvADto
    {
        public string Name { get; set; } = string.Empty;
        public ConvBDto? B { get; set; }
    }

    internal class ConvBDto
    {
        public string Name { get; set; } = string.Empty;
        public ConvADto? A { get; set; }
    }

    internal class ConvSame
    {
        public int Value { get; set; }
    }

    internal class ConvRuntimeSource
    {
        public string Code { get; set; } = string.Empty;
    }

    internal class ConvRuntimeTarget
    {
        public int Code { get; set; }
    }

    internal static class ConvConversions
    {
        [FusionMapperConversion]
        public static ConvParsed Parse(ConvRaw raw) =>
            new() { Code = int.Parse(raw.Code, CultureInfo.InvariantCulture) };

        // Разрывает цикл A -> B -> A: генератор не анализирует тело метода.
        [FusionMapperConversion]
        public static ConvBDto MapB(ConvB b) =>
            new() { Name = b.Name, A = null };

        [FusionMapperConversion]
        public static ConvSame Clone(ConvSame value) =>
            new() { Value = value.Value };

        [FusionMapperConversion]
        public static ConvRuntimeTarget ParseRuntime(ConvRuntimeSource raw) =>
            new() { Code = int.Parse(raw.Code, CultureInfo.InvariantCulture) };
    }
}
