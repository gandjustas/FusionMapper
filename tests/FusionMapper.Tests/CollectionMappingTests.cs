namespace FusionMapper.Tests;

public class CollectionMappingTests
{
    [Test]
    public async Task Map_Object_With_List_Property()
    {
        var source = new OrderSource();
        source.Items.Add(new ItemSource { Name = "A", Value = 1m });
        source.Items.Add(new ItemSource { Name = "B", Value = 2m });

        var result = source.Map().To<OrderTarget>();

        await Assert.That(result.Items.Count).IsEqualTo(2);
        await Assert.That(result.Items[0].Name).IsEqualTo("A");
        await Assert.That(result.Items[1].Name).IsEqualTo("B");
    }

    [Test]
    public async Task Map_Null_Collection_To_Null_Collection()
    {
        var source = new NullItemsSource
        {
            Items = null
        };

        var result = source.Map().To<NullItemsTarget>();

        await Assert.That(result.Items).IsNull();
    }

    [Test]
    public async Task Map_Source_List_To_Target_List()
    {
        var source = new List<ItemSource>
        {
            new() { Name = "A" },
            new() { Name = "B" }
        };

        var result = source.Map().To<List<ItemTarget>>();

        await Assert.That(result.Count).IsEqualTo(2);
        await Assert.That(result[0].Name).IsEqualTo("A");
        await Assert.That(result[1].Name).IsEqualTo("B");
    }

    [Test]
    public async Task Map_Source_Array_To_Target_Array()
    {
        var source = new[]
        {
            new ItemSource { Name = "A" },
            new ItemSource { Name = "B" }
        };

        var result = source.Map().To<ItemTarget[]>();

        await Assert.That(result.Length).IsEqualTo(2);
        await Assert.That(result[0].Name).IsEqualTo("A");
        await Assert.That(result[1].Name).IsEqualTo("B");
    }

    [Test]
    public async Task Map_Source_List_To_IReadOnlyList()
    {
        var source = new List<ItemSource>
        {
            new() { Name = "A" },
            new() { Name = "B" }
        };

        var result = source.Map().To<IReadOnlyList<ItemTarget>>();

        await Assert.That(result.Count).IsEqualTo(2);
        await Assert.That(result[0].Name).IsEqualTo("A");
        await Assert.That(result[1].Name).IsEqualTo("B");
    }

    [Test]
    public async Task Map_Source_List_To_IEnumerable()
    {
        var source = new List<ItemSource>
        {
            new() { Name = "A" },
            new() { Name = "B" }
        };

        var result = source.Map().To<IEnumerable<ItemTarget>>();

        await Assert.That(result.Count()).IsEqualTo(2);
        await Assert.That(result.First().Name).IsEqualTo("A");
        await Assert.That(result.Last().Name).IsEqualTo("B");
    }

    [Test]
    public async Task Map_Source_Array_To_IReadOnlyList()
    {
        var source = new[]
        {
            new ItemSource { Name = "A" },
            new ItemSource { Name = "B" }
        };

        var result = source.Map().To<IReadOnlyList<ItemTarget>>();

        await Assert.That(result.Count).IsEqualTo(2);
        await Assert.That(result[0].Name).IsEqualTo("A");
        await Assert.That(result[1].Name).IsEqualTo("B");
    }

    [Test]
    public async Task Map_ReadOnlyList_Source_To_IReadOnlyList()
    {
        IReadOnlyList<ItemSource> source = new List<ItemSource>
        {
            new() { Name = "A" },
            new() { Name = "B" }
        };

        var result = source.Map().To<IReadOnlyList<ItemTarget>>();

        await Assert.That(result.Count).IsEqualTo(2);
        await Assert.That(result[0].Name).IsEqualTo("A");
        await Assert.That(result[1].Name).IsEqualTo("B");
    }

    [Test]
    public async Task Map_HashSet_To_IReadOnlyList()
    {
        var source = new HashSet<ItemSource>
        {
            new() { Name = "A" },
            new() { Name = "B" }
        };

        var result = source.Map().To<IReadOnlyList<ItemTarget>>();

        var names = result.Select(static x => x.Name).OrderBy(static x => x).ToList();
        await Assert.That(result.Count).IsEqualTo(2);
        await Assert.That(names[0]).IsEqualTo("A");
        await Assert.That(names[1]).IsEqualTo("B");
    }

    [Test]
    public async Task Map_Unknown_Size_Enumerable_To_IReadOnlyList()
    {
        var source = new List<ItemSource>
        {
            new() { Name = "A" },
            new() { Name = "B" }
        }.Where(static x => true);

        var result = source.Map().To<IReadOnlyList<ItemTarget>>();

        await Assert.That(result.Count).IsEqualTo(2);
        await Assert.That(result[0].Name).IsEqualTo("A");
        await Assert.That(result[1].Name).IsEqualTo("B");
    }

    [Test]
    public async Task ItemsCount_ShouldMap_CollectionCount()
    {
        var source = new SourceWithItems
        {
            Items = [new ItemSource { Price = 10 }, new ItemSource { Price = 20 }]
        };

        var target = source.Map().To<TargetWithItemsCount>();

        await Assert.That(target.ItemsCount).IsEqualTo(2);
    }

    [Test]
    public async Task ItemsNameFirstOrDefault_ShouldMap_SelectedElementMember()
    {
        var source = new SourceWithItems
        {
            Items =
            [
                new ItemSource { Name = "A" },
            new ItemSource { Name = "B" }
            ]
        };

        var target = source.Map().To<TargetWithItemsNameFirstOrDefault>();

        await Assert.That(target.ItemsNameFirstOrDefault).IsEqualTo("A");
    }

    internal sealed class SourceWithItems
    {
        public IEnumerable<ItemSource>? Items { get; set; }
    }

    internal sealed class TargetWithItemsCount
    {
        public int ItemsCount { get; set; }
    }

    internal sealed class TargetWithItemsNameFirstOrDefault
    {
        public string? ItemsNameFirstOrDefault { get; set; }
    }

    [Test]
    public async Task Map_Source_Array_To_Target_Array_With_Element_Conversion()
    {
        var source = new int[] { 1, 2, 3 };

        var result = source.Map().To<long[]>();

        await Assert.That(result.Length).IsEqualTo(3);
        await Assert.That(result[2]).IsEqualTo(3L);
    }

    [Test]
    public async Task Map_Source_IReadOnlyCollection_To_Array_With_Element_Conversion()
    {
        IReadOnlyCollection<int> source = new List<int> { 1, 2, 3 };

        var result = source.Map().To<long[]>();

        await Assert.That(result.Length).IsEqualTo(3);
        await Assert.That(result[2]).IsEqualTo(3L);
    }

    [Test]
    public async Task Map_Source_ICollection_To_Array_SameType()
    {
        ICollection<string> source = new List<string> { "A", "B" };

        var result = source.Map().To<string[]>();

        await Assert.That(result.Length).IsEqualTo(2);
        await Assert.That(result[1]).IsEqualTo("B");
    }

    [Test]
    public async Task Map_Source_List_To_List_SameType()
    {
        var source = new List<string> { "A", "B" };

        var result = source.Map().To<List<string>>();

        await Assert.That(result.Count).IsEqualTo(2);
        await Assert.That(result[1]).IsEqualTo("B");
    }
}
