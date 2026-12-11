using FusionMapper.Testing;

namespace FusionMapper.Tests;

// Allocation budgets are regression gates: the generated path must not allocate more
// than a hand-written mapping measured in the same process (self-calibrating across
// TFMs and architectures). Update-in-place of a flat object must allocate nothing.
public class AllocationBudgetTests
{
    private const int FlatIterations = 1000;
    private const int CollectionIterations = 200;
    private const int ItemCount = 16;

    [Test]
    public async Task Flat_Map_Allocates_Only_Destination()
    {
        var source = new SimpleSource { Name = "Test", Value = 42 };

        var mapped = AllocationGate.MeasureBytes(() => source.Map().To<SimpleTarget>(), FlatIterations);
        var handWritten = AllocationGate.MeasureBytes(
            () => new SimpleTarget { Name = source.Name, Value = source.Value }, FlatIterations);

        await Assert.That(handWritten).IsGreaterThan(0L);
        await Assert.That(mapped).IsEqualTo(handWritten);
    }

    [Test]
    public async Task Update_In_Place_Flat_Allocates_Nothing()
    {
        var source = new SimpleSource { Name = "Test", Value = 42 };
        var target = new SimpleTarget();

        var mapped = AllocationGate.MeasureBytes(() => source.Map().To(target), FlatIterations);

        await Assert.That(mapped).IsEqualTo(0L);
    }

    [Test]
    public async Task Flattening_Allocates_Only_Destination()
    {
        var source = new FlattenSource { Nested = new NestedObject { City = "Berlin" } };

        var mapped = AllocationGate.MeasureBytes(() => source.Map().To<FlattenTarget>(), FlatIterations);
        var handWritten = AllocationGate.MeasureBytes(
            () => new FlattenTarget { NestedCity = source.Nested.City }, FlatIterations);

        await Assert.That(handWritten).IsGreaterThan(0L);
        await Assert.That(mapped).IsEqualTo(handWritten);
    }

    [Test]
    public async Task Nested_Map_Allocates_Only_Destinations()
    {
        var source = new Level1Source
        {
            Name = "L1",
            Level2 = new Level2Source
            {
                Title = "L2",
                Level3 = new Level3Source
                {
                    Description = "L3",
                    Level4 = new Level4Source { Value = 4 },
                },
            },
            ExtraData = new ExtraData { Metadata = "M" },
        };

        var mapped = AllocationGate.MeasureBytes(() => source.Map().To<Level1Target>(), FlatIterations);
        var handWritten = AllocationGate.MeasureBytes(
            () => new Level1Target
            {
                Name = source.Name,
                Level2 = new Level2Target
                {
                    Title = source.Level2.Title,
                    Level3 = new Level3Target
                    {
                        Description = source.Level2.Level3.Description,
                        Level4 = new Level4Target { Value = source.Level2.Level3.Level4.Value },
                    },
                },
                ExtraData = source.ExtraData,
            },
            FlatIterations);

        await Assert.That(handWritten).IsGreaterThan(0L);
        await Assert.That(mapped).IsEqualTo(handWritten);
    }

    [Test]
    public async Task Record_Constructor_Map_Allocates_Only_Destination()
    {
        var source = new RecordSource("Test", 42);

        var mapped = AllocationGate.MeasureBytes(() => source.Map().To<RecordTarget>(), FlatIterations);
        var handWritten = AllocationGate.MeasureBytes(
            () => new RecordTarget(source.Name, source.Value), FlatIterations);

        await Assert.That(handWritten).IsGreaterThan(0L);
        await Assert.That(mapped).IsEqualTo(handWritten);
    }

#if FUSION_MAPPER_SOURCE_GENERATOR
    // The runtime fallback materializes collections through Select+ToList/ToArray
    // (iterator allocations), so exact collection budgets apply to the generated path only.

    [Test]
    public async Task Same_Type_List_Map_Returns_Source_Without_Allocation()
    {
        var source = new List<string> { "a", "b", "c" };
        List<string>? result = null;

        var mapped = AllocationGate.MeasureBytes(() => result = source.Map().To<List<string>>(), CollectionIterations);

        await Assert.That(mapped).IsEqualTo(0L);
        await Assert.That(result).IsSameReferenceAs(source);
    }

    [Test]
    public async Task Array_Map_With_Conversion_Allocates_Only_Elements_And_Array()
    {
        var source = CreateItems(ItemCount).ToArray();

        var mapped = AllocationGate.MeasureBytes(() => source.Map().To<ItemTarget[]>(), CollectionIterations);
        var handWritten = AllocationGate.MeasureBytes(
            () =>
            {
                var destination = new ItemTarget[source.Length];
                for (var i = 0; i < source.Length; i++)
                {
                    var item = source[i];
                    destination[i] = new ItemTarget { Name = item.Name, Value = item.Value };
                }

                return destination;
            },
            CollectionIterations);

        await Assert.That(handWritten).IsGreaterThan(0L);
        await Assert.That(mapped).IsEqualTo(handWritten);
    }

    [Test]
    public async Task List_To_Array_Map_With_Conversion_Allocates_Only_Elements_And_Array()
    {
        var source = CreateItems(ItemCount);

        var mapped = AllocationGate.MeasureBytes(() => source.Map().To<ItemTarget[]>(), CollectionIterations);
        var handWritten = AllocationGate.MeasureBytes(
            () =>
            {
                var destination = new ItemTarget[source.Count];
                for (var i = 0; i < source.Count; i++)
                {
                    var item = source[i];
                    destination[i] = new ItemTarget { Name = item.Name, Value = item.Value };
                }

                return destination;
            },
            CollectionIterations);

        await Assert.That(handWritten).IsGreaterThan(0L);
        await Assert.That(mapped).IsEqualTo(handWritten);
    }

    [Test]
    public async Task List_Map_With_Conversion_Allocates_Only_Elements_And_List()
    {
        var source = CreateItems(ItemCount);

        var mapped = AllocationGate.MeasureBytes(() => source.Map().To<List<ItemTarget>>(), CollectionIterations);
        var handWritten = AllocationGate.MeasureBytes(
            () =>
            {
                var destination = new List<ItemTarget>(source.Count);
                foreach (var item in source)
                {
                    destination.Add(new ItemTarget { Name = item.Name, Value = item.Value });
                }

                return destination;
            },
            CollectionIterations);

        await Assert.That(handWritten).IsGreaterThan(0L);
        await Assert.That(mapped).IsEqualTo(handWritten);
    }

    [Test]
    public async Task List_To_ReadOnlyList_Map_With_Conversion_Allocates_Only_Elements_And_Array()
    {
        var source = CreateItems(ItemCount);

        var mapped = AllocationGate.MeasureBytes(() => source.Map().To<IReadOnlyList<ItemTarget>>(), CollectionIterations);
        var handWritten = AllocationGate.MeasureBytes(
            () =>
            {
                var destination = new ItemTarget[source.Count];
                for (var i = 0; i < source.Count; i++)
                {
                    var item = source[i];
                    destination[i] = new ItemTarget { Name = item.Name, Value = item.Value };
                }

                return destination;
            },
            CollectionIterations);

        await Assert.That(handWritten).IsGreaterThan(0L);
        await Assert.That(mapped).IsEqualTo(handWritten);
    }

    [Test]
    public async Task Update_In_Place_Collection_Matches_HandWritten_Materialize_And_Refill()
    {
        var source = new OrderSource { Items = CreateItems(ItemCount) };
        var target = new OrderTarget();

        var mapped = AllocationGate.MeasureBytes(() => source.Map().To(target), CollectionIterations);
        var handWritten = AllocationGate.MeasureBytes(
            () =>
            {
                var mappedItems = new List<ItemTarget>(source.Items.Count);
                foreach (var item in source.Items)
                {
                    mappedItems.Add(new ItemTarget { Name = item.Name, Value = item.Value });
                }

                target.Items.Clear();
                target.Items.AddRange(mappedItems);
                return target;
            },
            CollectionIterations);

        await Assert.That(handWritten).IsGreaterThan(0L);
        await Assert.That(mapped).IsEqualTo(handWritten);
    }

    [Test]
    public async Task Update_In_Place_Same_Type_Collection_Matches_HandWritten_Clear_And_AddRange()
    {
        var source = new EmployeeSource { Name = "E", Age = 30, Skills = new List<string> { "c#", "sql" } };
        var target = new EmployeeTarget { Skills = new List<string>() };

        var mapped = AllocationGate.MeasureBytes(() => source.Map().To(target), CollectionIterations);
        var handWritten = AllocationGate.MeasureBytes(
            () =>
            {
                target.Name = source.Name;
                target.Age = source.Age;
                target.Skills.Clear();
                target.Skills.AddRange(source.Skills);
                return target;
            },
            CollectionIterations);

        await Assert.That(mapped).IsEqualTo(handWritten);
    }
#endif

    private static List<ItemSource> CreateItems(int count)
    {
        var items = new List<ItemSource>(count);
        for (var i = 0; i < count; i++)
        {
            items.Add(new ItemSource { Name = "Item", Value = i, Price = i * 10 });
        }

        return items;
    }
}
