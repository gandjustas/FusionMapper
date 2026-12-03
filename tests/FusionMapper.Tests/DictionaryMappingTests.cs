namespace FusionMapper.Tests;

public class DictionaryMappingTests
{
    [Test]
    public async Task Dictionary_Maps_Values()
    {
        var source = new Dictionary<string, DictItem>
        {
            ["a"] = new DictItem { Name = "A", Value = 1 },
            ["b"] = new DictItem { Name = "B", Value = 2 },
        };

        var result = source.Map().To<Dictionary<string, DictItemDto>>();

        await Assert.That(result.Count).IsEqualTo(2);
        await Assert.That(result["a"].Name).IsEqualTo("A");
        await Assert.That(result["b"].Value).IsEqualTo(2);
    }

    [Test]
    public async Task Dictionary_Maps_Keys_And_Values()
    {
        var source = new Dictionary<int, string> { [1] = "one", [2] = "two" };

        var result = source.Map().To<Dictionary<long, string>>();

        await Assert.That(result[1L]).IsEqualTo("one");
        await Assert.That(result[2L]).IsEqualTo("two");
    }

    [Test]
    public async Task Dictionary_To_ReadOnly_Interface()
    {
        var source = new Dictionary<string, DictItem> { ["x"] = new DictItem { Name = "X", Value = 10 } };

        var result = source.Map().To<IReadOnlyDictionary<string, DictItemDto>>();

        await Assert.That(result["x"].Value).IsEqualTo(10);
    }

    [Test]
    public async Task Dictionary_To_Mutable_Interface()
    {
        var source = new Dictionary<string, DictItem> { ["x"] = new DictItem { Name = "X", Value = 10 } };

        var result = source.Map().To<IDictionary<string, DictItemDto>>();

        await Assert.That(result["x"].Value).IsEqualTo(10);
    }

    [Test]
    public async Task Dictionary_To_SortedDictionary()
    {
        var source = new Dictionary<string, int> { ["b"] = 2, ["a"] = 1 };

        var result = source.Map().To<SortedDictionary<string, int>>();

        await Assert.That(result.Count).IsEqualTo(2);
        await Assert.That(result["a"]).IsEqualTo(1);
    }

    [Test]
    public async Task Dictionary_Member_Maps()
    {
        var source = new DictHolderSource
        {
            Items = new Dictionary<string, DictItem> { ["k"] = new DictItem { Name = "N", Value = 5 } },
        };

        var result = source.Map().To<DictHolderTarget>();

        await Assert.That(result.Items["k"].Name).IsEqualTo("N");
    }

    [Test]
    public async Task Dictionary_Existing_Is_Mutated_In_Place()
    {
        var source = new Dictionary<string, DictItem> { ["new"] = new DictItem { Name = "N", Value = 1 } };
        var target = new Dictionary<string, DictItemDto> { ["old"] = new DictItemDto { Name = "stale" } };

        var result = source.Map().To(target);

        await Assert.That(result).IsSameReferenceAs(target);
        await Assert.That(target.Count).IsEqualTo(1);
        await Assert.That(target["new"].Value).IsEqualTo(1);
        await Assert.That(target.ContainsKey("old")).IsFalse();
    }

    [Test]
    public async Task Dictionary_Member_Existing_Is_Mutated_In_Place()
    {
        var source = new DictHolderSource
        {
            Items = new Dictionary<string, DictItem> { ["k"] = new DictItem { Name = "N", Value = 5 } },
        };
        var target = new DictHolderTarget
        {
            Items = new Dictionary<string, DictItemDto> { ["stale"] = new DictItemDto() },
        };
        var existingItems = target.Items;

        source.Map().To(target);

        await Assert.That(target.Items).IsSameReferenceAs(existingItems);
        await Assert.That(target.Items.Count).IsEqualTo(1);
        await Assert.That(target.Items["k"].Value).IsEqualTo(5);
    }

    [Test]
    public async Task TryMap_Dictionary_Element_Failure_Has_Key_Path()
    {
        var source = new Dictionary<string, string>
        {
            ["ok"] = "Red",
            ["bad"] = "NotAColor",
        };

        var result = source.TryMap().To<Dictionary<string, DictColor>>();

        await Assert.That(result.IsSuccess).IsFalse();
        await Assert.That(result.Error!.PropertyPath).IsEqualTo("[bad]");
        await Assert.That(result.Error.Code).IsEqualTo("mapping.rejected");
    }

    [Test]
    public async Task Dictionary_Values_Use_User_Conversion()
    {
        var source = new Dictionary<string, UserConversionTests.ConvRaw>
        {
            ["k"] = new UserConversionTests.ConvRaw { Code = "21" },
        };

        var result = source.Map().To<Dictionary<string, UserConversionTests.ConvParsed>>();

        await Assert.That(result["k"].Code).IsEqualTo(21);
    }

    [Test]
    public async Task Dictionary_Null_Source_Returns_Default()
    {
        Dictionary<string, int>? source = null;

        var result = source.Map().To<Dictionary<string, int>>();

        await Assert.That(result).IsNull();
    }

    // Прямой вызов статического API без fluent-вызовов: работает рантайм-фолбэк.
    [Test]
    public async Task Runtime_Fallback_Maps_Dictionary()
    {
        var source = new Dictionary<string, DictRuntimeItem> { ["k"] = new DictRuntimeItem { Value = 3 } };

        var result = FusionMapper<Dictionary<string, DictRuntimeItem>, Dictionary<string, DictRuntimeItemDto>>.Map(source);

        await Assert.That(result["k"].Value).IsEqualTo(3);
    }

    [Test]
    public async Task Runtime_Fallback_Mutates_Existing_Dictionary()
    {
        var source = new Dictionary<string, DictRuntimeItem> { ["new"] = new DictRuntimeItem { Value = 1 } };
        var target = new Dictionary<string, DictRuntimeItemDto> { ["old"] = new DictRuntimeItemDto { Value = 99 } };

        var result = FusionMapper<Dictionary<string, DictRuntimeItem>, Dictionary<string, DictRuntimeItemDto>>.Map(source, target);

        await Assert.That(result).IsSameReferenceAs(target);
        await Assert.That(target.Count).IsEqualTo(1);
        await Assert.That(target["new"].Value).IsEqualTo(1);
    }

    internal class DictItem
    {
        public string Name { get; set; } = string.Empty;
        public int Value { get; set; }
    }

    internal class DictItemDto
    {
        public string Name { get; set; } = string.Empty;
        public int Value { get; set; }
    }

    internal class DictHolderSource
    {
        public Dictionary<string, DictItem> Items { get; set; } = [];
    }

    internal class DictHolderTarget
    {
        public Dictionary<string, DictItemDto> Items { get; set; } = [];
    }

    internal enum DictColor
    {
        Red,
        Green,
    }

    internal class DictRuntimeItem
    {
        public int Value { get; set; }
    }

    internal class DictRuntimeItemDto
    {
        public int Value { get; set; }
    }
}
